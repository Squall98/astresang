using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.World.Content;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Identite.ChangementClasse
{
    /// <summary>
    /// Ce que le moteur du changement de classe doit savoir du jeu, séparé pour les tests (étape D1b-295).
    /// L'implémentation du serveur est <see cref="DonneesClasseDuJeu"/>.
    /// </summary>
    public interface IDonneesClasse
    {
        /// <summary>Vrai si un personnage peut être de cette classe (1 à 18 et 20 ; 19 porte les sorts communs).</summary>
        bool Jouable(int classe, int sexe);

        /// <summary>La tête que l'écran de création propose d'abord pour cette classe et ce sexe.</summary>
        int TeteParDefaut(int classe, int sexe);

        /// <summary>L'aspect par défaut (couleurs de la classe), en hexadécimal comme la colonne <c>Characters.Look</c>.</summary>
        string Aspect(int classe, int sexe, int tete, long personnage);

        /// <summary>Tous les sorts d'une classe (bases et variantes).</summary>
        IReadOnlyCollection<int> SortsDeLaClasse(int classe);

        /// <summary>Les conditions d'un modèle d'objet (<c>criterions</c>), vide s'il n'en a pas.</summary>
        string Conditions(int modele);

        /// <summary>Le capital de caractéristiques d'un personnage de ce niveau.</summary>
        int Capital(int niveau);
    }

    /// <summary>Le compte rendu d'un changement de classe fait (ou refusé).</summary>
    public sealed record ResultatChangementClasse
    {
        public bool Fait { get; init; }

        /// <summary>Pourquoi c'est refusé : <c>inconnu</c>, <c>meme_classe</c>, <c>classe_invalide</c>, <c>erreur</c>.</summary>
        public string Refus { get; init; } = "";

        public long Personnage { get; init; }
        public int Ancienne { get; init; }
        public int Nouvelle { get; init; }
        public int Sexe { get; init; }
        public int Niveau { get; init; }
        public int Tete { get; init; }

        /// <summary>Le capital rendu (celui du niveau, toutes les caractéristiques réparties remises à zéro).</summary>
        public int Capital { get; init; }

        /// <summary>Les points qui étaient répartis avant (vitalité, sagesse, force, intelligence, chance, agilité).</summary>
        public int PointsRepartisAvant { get; init; }

        /// <summary>Les choix de variantes de l'ancienne classe effacés.</summary>
        public int ChoixEffaces { get; init; }

        /// <summary>Les cases de barre (et sorts retirés) de l'ancienne classe effacés.</summary>
        public int CasesEffacees { get; init; }

        /// <summary>Les objets portés interdits à la nouvelle classe, remis au sac (uid).</summary>
        public IReadOnlyList<long> ObjetsAuSac { get; init; } = Array.Empty<long>();

        internal static ResultatChangementClasse Refuse(string pourquoi, long personnage, int nouvelle, int ancienne = 0)
            => new() { Refus = pourquoi, Personnage = personnage, Nouvelle = nouvelle, Ancienne = ancienne };
    }

    /// <summary>
    /// Le changement de classe, en <b>une transaction</b> (étape D1b-295, DV.206 / DV.210) : tout passe ou rien.
    /// <list type="bullet">
    /// <item>classe nouvelle, tête par défaut de la classe (même sexe), aspect par défaut (couleurs de la classe) ;</item>
    /// <item>capital rendu : les six caractéristiques réparties à zéro et le capital du niveau à répartir ; les
    /// parchemins (colonnes <c>Scrolled*</c>) sont gardés, comme à l'officiel ;</item>
    /// <item>sorts : les choix de variantes et les cases de barre de l'ancienne classe effacés ; les sorts communs
    /// et les sorts appris auprès d'un PNJ (clés négatives) restent ; la nouvelle classe repart de sa barre par
    /// défaut (le serveur remplit les cases libres) ;</item>
    /// <item>équipements : un objet porté dont la condition de classe (<c>PG</c>) devient fausse retourne au sac
    /// (position 63) ; les autres conditions ne sont pas rejugées ici.</item>
    /// </list>
    /// Le moteur ne touche qu'à la base (connexion donnée) ; la session et le client sont l'affaire de
    /// <see cref="ServiceChangementClasse"/>.
    /// </summary>
    public static class MoteurChangementClasse
    {
        /// <summary>La « classe » qui porte les sorts communs : jamais celle d'un personnage.</summary>
        public const int ClasseDesSortsCommuns = 19;

        /// <summary>Le sac.</summary>
        public const int Sac = 63;

        /// <summary>Les emplacements portés : 0 à 15 et la pierre d'âme (31), comme <c>Equipment.IsWorn</c>.</summary>
        public static bool Porte(int position) => (position >= 0 && position <= 15) || position == 31;

        /// <summary>
        /// Vrai si les conditions de l'objet refusent cette classe. Seule la lettre <c>PG</c> est jugée, le reste
        /// est « inconnu » : « PG=8&amp;CS&gt;100 » refuse une autre classe que 8, « PG=8|PG=9 » accepte 8 et 9.
        /// </summary>
        public static bool InterditALaClasse(string? conditions, int classe)
        {
            if (string.IsNullOrWhiteSpace(conditions) || !conditions.Contains("PG", StringComparison.Ordinal)) return false;
            return Criterion.Evaluate(conditions, c => c.Code == "PG"
                ? Criterion.Compare(c.Operator, classe, c.Value)
                : Answer.Unknown) == Answer.False;
        }

        /// <summary>Change la classe du personnage dans la base ouverte. Rien n'est écrit si quelque chose échoue.</summary>
        public static ResultatChangementClasse Appliquer(SqliteConnection connexion, long personnage, int nouvelle,
                                                         IDonneesClasse donnees)
        {
            ArgumentNullException.ThrowIfNull(connexion);
            ArgumentNullException.ThrowIfNull(donnees);

            int ancienne, sexe, niveau, reparti;
            using (var lire = connexion.CreateCommand())
            {
                lire.CommandText = "SELECT Breed, Sex, Level, Vitality + Wisdom + Strength + Intelligence + Chance + Agility " +
                                   "FROM Characters WHERE Id = $id;";
                lire.Parameters.AddWithValue("$id", personnage);
                using var r = lire.ExecuteReader();
                if (!r.Read()) return ResultatChangementClasse.Refuse("inconnu", personnage, nouvelle);
                ancienne = r.GetInt32(0);
                sexe = r.GetInt32(1);
                niveau = r.GetInt32(2);
                reparti = r.IsDBNull(3) ? 0 : r.GetInt32(3);
            }

            if (nouvelle == ancienne) return ResultatChangementClasse.Refuse("meme_classe", personnage, nouvelle, ancienne);
            if (nouvelle == ClasseDesSortsCommuns || !donnees.Jouable(nouvelle, sexe))
                return ResultatChangementClasse.Refuse("classe_invalide", personnage, nouvelle, ancienne);

            int tete = donnees.TeteParDefaut(nouvelle, sexe);
            string aspect = donnees.Aspect(nouvelle, sexe, tete, personnage);
            int capital = donnees.Capital(niveau);
            var sortsAnciens = new HashSet<int>(donnees.SortsDeLaClasse(ancienne));

            using var transaction = connexion.BeginTransaction();
            try
            {
                using (var ecrire = connexion.CreateCommand())
                {
                    ecrire.Transaction = transaction;
                    ecrire.CommandText = @"
                        UPDATE Characters
                        SET Breed = $classe, HeadId = $tete, Look = $aspect,
                            Vitality = 0, Wisdom = 0, Strength = 0, Intelligence = 0, Chance = 0, Agility = 0,
                            RemainingPoints = $capital
                        WHERE Id = $id;";
                    ecrire.Parameters.AddWithValue("$classe", nouvelle);
                    ecrire.Parameters.AddWithValue("$tete", tete);
                    ecrire.Parameters.AddWithValue("$aspect", aspect ?? "");
                    ecrire.Parameters.AddWithValue("$capital", capital);
                    ecrire.Parameters.AddWithValue("$id", personnage);
                    ecrire.ExecuteNonQuery();
                }

                int choix = EffacerSorts(connexion, transaction, personnage, sortsAnciens,
                    "SELECT PairId, SpellId FROM CharacterSpellChoices WHERE CharacterId = $id AND PairId > 0;",
                    "DELETE FROM CharacterSpellChoices WHERE CharacterId = $id AND PairId = $cle;");
                int cases = EffacerSorts(connexion, transaction, personnage, sortsAnciens,
                    "SELECT Slot, SpellId FROM CharacterSpellBar WHERE CharacterId = $id;",
                    "DELETE FROM CharacterSpellBar WHERE CharacterId = $id AND Slot = $cle;");

                var auSac = new List<long>();
                var portes = new List<(long Uid, int Modele)>();
                using (var objets = connexion.CreateCommand())
                {
                    objets.Transaction = transaction;
                    objets.CommandText = "SELECT Uid, Gid, Position FROM CharacterItems WHERE CharacterId = $id;";
                    objets.Parameters.AddWithValue("$id", personnage);
                    using var r = objets.ExecuteReader();
                    while (r.Read())
                    {
                        int position = r.IsDBNull(2) ? Sac : r.GetInt32(2);
                        if (Porte(position)) portes.Add((r.GetInt64(0), r.GetInt32(1)));
                    }
                }
                foreach (var (uid, modele) in portes)
                {
                    if (!InterditALaClasse(donnees.Conditions(modele), nouvelle)) continue;
                    using var sac = connexion.CreateCommand();
                    sac.Transaction = transaction;
                    sac.CommandText = "UPDATE CharacterItems SET Position = $sac WHERE CharacterId = $id AND Uid = $uid;";
                    sac.Parameters.AddWithValue("$sac", Sac);
                    sac.Parameters.AddWithValue("$id", personnage);
                    sac.Parameters.AddWithValue("$uid", uid);
                    sac.ExecuteNonQuery();
                    auSac.Add(uid);
                }

                transaction.Commit();
                return new ResultatChangementClasse
                {
                    Fait = true,
                    Personnage = personnage,
                    Ancienne = ancienne,
                    Nouvelle = nouvelle,
                    Sexe = sexe,
                    Niveau = niveau,
                    Tete = tete,
                    Capital = capital,
                    PointsRepartisAvant = reparti,
                    ChoixEffaces = choix,
                    CasesEffacees = cases,
                    ObjetsAuSac = auSac,
                };
            }
            catch (Exception ex)
            {
                try { transaction.Rollback(); } catch (Exception) { }
                Console.WriteLine($"[Classe] Changement de classe de {personnage} ({ancienne} -> {nouvelle}) annulé : {ex.Message}");
                return ResultatChangementClasse.Refuse("erreur", personnage, nouvelle, ancienne);
            }
        }

        /// <summary>Efface les lignes (clé, sort) dont le sort est de l'ancienne classe. Rend le nombre effacé.</summary>
        private static int EffacerSorts(SqliteConnection connexion, SqliteTransaction transaction, long personnage,
                                        HashSet<int> sortsAnciens, string choisir, string effacer)
        {
            var cles = new List<int>();
            using (var lire = connexion.CreateCommand())
            {
                lire.Transaction = transaction;
                lire.CommandText = choisir;
                lire.Parameters.AddWithValue("$id", personnage);
                using var r = lire.ExecuteReader();
                while (r.Read())
                    if (sortsAnciens.Contains(r.GetInt32(1))) cles.Add(r.GetInt32(0));
            }
            foreach (int cle in cles)
            {
                using var del = connexion.CreateCommand();
                del.Transaction = transaction;
                del.CommandText = effacer;
                del.Parameters.AddWithValue("$id", personnage);
                del.Parameters.AddWithValue("$cle", cle);
                del.ExecuteNonQuery();
            }
            return cles.Count;
        }
    }
}
