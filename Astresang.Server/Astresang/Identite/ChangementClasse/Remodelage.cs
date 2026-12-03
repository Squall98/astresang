using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Identite.ChangementClasse
{
    /// <summary>
    /// Ce qu'un personnage pourra changer à son prochain passage par l'écran des personnages (étape D1b-296).
    /// Valeurs internes au serveur (nom 1, couleurs 2, visage 4, classe 8, sexe 16), rangées dans la table
    /// <see cref="Remodelage.Table"/> ; le jeu, lui, reçoit seulement le type de fenêtre (<see cref="ProtocoleRemodelage"/>).
    /// </summary>
    [Flags]
    public enum ChangementsPermis
    {
        Aucun = 0,
        Nom = 1,
        Couleurs = 2,
        Visage = 4,
        Classe = 8,
        Sexe = 16,
    }

    /// <summary>
    /// Ce que le joueur a choisi dans la fenêtre (les champs absents valent null) : <paramref name="Tete"/> est la tête que le
    /// client calcule pour (classe, sexe), <paramref name="Cosmetique"/> le visage choisi ; le premier valable est gardé.
    /// </summary>
    public sealed record ChoixRemodelage(int? Classe = null, int? Sexe = null, int? Tete = null, string? Nom = null,
                                          IReadOnlyList<long>? Couleurs = null, int? Cosmetique = null);

    /// <summary>
    /// Les potions de remodelage (étape D1b-296) : l'effet de l'objet, ce qu'il permet de changer.
    /// <list type="bullet">
    /// <item>854 « changement de classe » (11 potions, palier par la condition <c>PL&lt;n</c> du modèle) : classe, et avec
    /// elle sexe, visage et couleurs, comme l'écran de création ;</item>
    /// <item>850 « changement de nom » : le nom ; 851 « changement de couleurs » : les couleurs ; 852 « changement de sexe » :
    /// le sexe (et le visage, qui dépend du sexe).</item>
    /// </list>
    /// </summary>
    public static class Remodelage
    {
        public const int EffetNom = 850, EffetCouleurs = 851, EffetSexe = 852, EffetClasse = 854;

        public const string Table = "RemodelagesEnAttente";

        /// <summary>Ce que donne un effet de potion, ou <see cref="ChangementsPermis.Aucun"/>.</summary>
        public static ChangementsPermis DeLEffet(int effet) => effet switch
        {
            EffetClasse => ChangementsPermis.Classe | ChangementsPermis.Sexe | ChangementsPermis.Visage | ChangementsPermis.Couleurs,
            EffetNom => ChangementsPermis.Nom,
            EffetCouleurs => ChangementsPermis.Couleurs,
            EffetSexe => ChangementsPermis.Sexe | ChangementsPermis.Visage,
            _ => ChangementsPermis.Aucun,
        };

        /// <summary>Ce que l'effet est obligé de faire changer (la classe pour 854, le nom pour 850…).</summary>
        public static ChangementsPermis ObligatoireDe(int effet) => effet switch
        {
            EffetClasse => ChangementsPermis.Classe,
            EffetNom => ChangementsPermis.Nom,
            EffetCouleurs => ChangementsPermis.Couleurs,
            EffetSexe => ChangementsPermis.Sexe,
            _ => ChangementsPermis.Aucun,
        };

        public static void CreerTable(SqliteConnection c, SqliteTransaction? transaction = null)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = $@"CREATE TABLE IF NOT EXISTS {Table} (
                CharacterId INTEGER PRIMARY KEY,
                Permis INTEGER NOT NULL,
                Obligatoire INTEGER NOT NULL,
                Objet INTEGER NOT NULL DEFAULT 0,
                Depuis TEXT NOT NULL DEFAULT '');";
            cmd.ExecuteNonQuery();
        }

        /// <summary>Ce qui attend ce personnage : (permis, obligatoire), ou (Aucun, Aucun).</summary>
        public static (ChangementsPermis Permis, ChangementsPermis Obligatoire) EnAttente(SqliteConnection c, long personnage, SqliteTransaction? transaction = null)
        {
            CreerTable(c, transaction);
            using var cmd = c.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = $"SELECT Permis, Obligatoire FROM {Table} WHERE CharacterId = $id;";
            cmd.Parameters.AddWithValue("$id", personnage);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return (ChangementsPermis.Aucun, ChangementsPermis.Aucun);
            return ((ChangementsPermis)r.GetInt32(0), (ChangementsPermis)r.GetInt32(1));
        }

        /// <summary>Ajoute ce qu'une potion permet (cumulé avec ce qui attend déjà). Vrai si quelque chose de neuf s'ajoute.</summary>
        public static bool Ajouter(SqliteConnection c, long personnage, int effet, int objet, SqliteTransaction? transaction = null)
        {
            var (permis, obligatoire) = EnAttente(c, personnage, transaction);
            var nouveau = DeLEffet(effet);
            if (nouveau == ChangementsPermis.Aucun) return false;
            if ((permis | nouveau) == permis && (obligatoire | ObligatoireDe(effet)) == obligatoire) return false;   // déjà en attente
            using var cmd = c.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = $@"INSERT INTO {Table} (CharacterId, Permis, Obligatoire, Objet, Depuis)
                VALUES ($id, $p, $o, $obj, $d)
                ON CONFLICT(CharacterId) DO UPDATE SET Permis = $p, Obligatoire = $o, Objet = $obj, Depuis = $d;";
            cmd.Parameters.AddWithValue("$id", personnage);
            cmd.Parameters.AddWithValue("$p", (int)(permis | nouveau));
            cmd.Parameters.AddWithValue("$o", (int)(obligatoire | ObligatoireDe(effet)));
            cmd.Parameters.AddWithValue("$obj", objet);
            cmd.Parameters.AddWithValue("$d", DateTime.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
            return true;
        }

        public static void Effacer(SqliteConnection c, long personnage, SqliteTransaction? transaction = null)
        {
            CreerTable(c, transaction);
            using var cmd = c.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = $"DELETE FROM {Table} WHERE CharacterId = $id;";
            cmd.Parameters.AddWithValue("$id", personnage);
            cmd.ExecuteNonQuery();
        }

        /// <summary>Les personnages de cette liste qui ont un remodelage en attente.</summary>
        public static Dictionary<long, (ChangementsPermis Permis, ChangementsPermis Obligatoire)> DeLaListe(SqliteConnection c, IEnumerable<long> personnages)
        {
            CreerTable(c);
            var ids = personnages.Distinct().ToList();
            var res = new Dictionary<long, (ChangementsPermis, ChangementsPermis)>();
            if (ids.Count == 0) return res;
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT CharacterId, Permis, Obligatoire FROM {Table} WHERE CharacterId IN ({string.Join(",", ids)});";
            using var r = cmd.ExecuteReader();
            while (r.Read()) res[r.GetInt64(0)] = ((ChangementsPermis)r.GetInt32(1), (ChangementsPermis)r.GetInt32(2));
            return res;
        }

        /// <summary>
        /// Juge un choix contre ce qui est permis (règle pure) : ce qui n'est pas permis est ignoré, ce qui est obligatoire
        /// doit changer. Rend le refus (« rien_en_attente », « classe_obligatoire », « nom_obligatoire »…) ou null.
        /// </summary>
        public static string? Juger(ChangementsPermis permis, ChangementsPermis obligatoire, ChoixRemodelage choix,
                                    int classeActuelle, int sexeActuel, string nomActuel)
        {
            if (permis == ChangementsPermis.Aucun) return "rien_en_attente";
            if (obligatoire.HasFlag(ChangementsPermis.Classe) && (choix.Classe is not int k || k == classeActuelle))
                return "classe_obligatoire";
            if (obligatoire.HasFlag(ChangementsPermis.Nom)
                && (string.IsNullOrWhiteSpace(choix.Nom) || string.Equals(choix.Nom, nomActuel, StringComparison.Ordinal)))
                return "nom_obligatoire";
            if (obligatoire.HasFlag(ChangementsPermis.Sexe) && (choix.Sexe is not int s || s == sexeActuel))
                return "sexe_obligatoire";
            return null;
        }
    }
}
