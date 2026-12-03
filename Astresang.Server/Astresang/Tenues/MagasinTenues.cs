using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Tenues
{
    /// <summary>
    /// Une tenue enregistrée (fenêtre Cosmétique › Tenues) : ses prendes par hueco, son titre et son
    /// ornement. Le client la connaît par son uuid (champ 7 du bloc Outfit), jamais par un nombre.
    /// </summary>
    public sealed record Tenue(string Uuid, long Personnage, string Nom, IReadOnlyList<Wardrobe.Worn> Prendes,
                               int Titre, int Ornement, DateTime ModifieeLe, int Rang, int Icone = 0,
                               int Tete = 0, int Attente = 0);

    /// <summary>
    /// Les tenues de chaque personnage, dans <c>world.db</c> (tables <c>tenues</c> et
    /// <c>tenues_portees</c>, créées au premier besoin). L'aspect « en direct » reste celui de
    /// <see cref="Wardrobe"/> (table <c>CharacterAppearance</c>) : porter une tenue le recopie depuis
    /// elle, sauvegarder le recopie dans la tenue portée.
    ///
    /// Trois choix de la fenêtre vont avec la tenue (étape D1b-60, lus dans le client 3.6.10.11) :
    /// le corps (<c>Icone</c>, champ 5 du bloc Outfit), la tête (<c>Tete</c>, champ 11) et l'attente
    /// (<c>Attente</c>, la pose au repos, champ 8). 0 = pas choisi : le serveur envoie sa valeur de repli.
    /// </summary>
    public static class MagasinTenues
    {
        /// <summary>La base ; remplacée dans les tests.</summary>
        internal static Func<string> Chaine { get; set; } = () => DatabaseManager.WorldConnectionString;

        /// <summary>Nom de la première tenue, celle que tout personnage a (le client dit « Tenue »).</summary>
        public const string NomParDefaut = "Tenue";

        /// <summary>Au plus tant de tenues par personnage (garde-fou ; le jeu officiel en limite aussi le nombre).</summary>
        public const int Maximum = 50;

        private static readonly object Verrou = new();
        private static string? _cree;

        internal const string Schema = @"
CREATE TABLE IF NOT EXISTS tenues (
    Uuid TEXT PRIMARY KEY,
    Personnage INTEGER NOT NULL,
    Nom TEXT NOT NULL,
    Prendes TEXT NOT NULL DEFAULT '',
    Titre INTEGER NOT NULL DEFAULT 0,
    Ornement INTEGER NOT NULL DEFAULT 0,
    ModifieeLe TEXT NOT NULL,
    Rang INTEGER NOT NULL DEFAULT 0,
    Icone INTEGER NOT NULL DEFAULT 0,
    Tete INTEGER NOT NULL DEFAULT 0,
    Attente INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS tenues_personnage ON tenues(Personnage);
CREATE TABLE IF NOT EXISTS tenues_portees (
    Personnage INTEGER PRIMARY KEY,
    Uuid TEXT NOT NULL
);";

        internal static SqliteConnection Ouvrir()
        {
            string chaine = Chaine();
            var c = new SqliteConnection(chaine);
            c.Open();
            lock (Verrou)
            {
                if (_cree != chaine)
                {
                    using var cmd = c.CreateCommand();
                    cmd.CommandText = Schema;
                    cmd.ExecuteNonQuery();
                    // Colonnes venues après les premiers essais (Icone : D1b-05 ; Tete, Attente : D1b-60) :
                    // ajoutées si la table existait sans elles.
                    foreach (var colonne in new[] { "Icone", "Tete", "Attente" })
                    {
                        try
                        {
                            using var alter = c.CreateCommand();
                            alter.CommandText = $"ALTER TABLE tenues ADD COLUMN {colonne} INTEGER NOT NULL DEFAULT 0;";
                            alter.ExecuteNonQuery();
                        }
                        catch (SqliteException) { /* déjà là */ }
                    }
                    _cree = chaine;
                }
            }
            return c;
        }

        // ─── Prendes ↔ texte (« hueco:gid:uid:caché;… ») ─────────────────────────

        internal static string Ecrire(IEnumerable<Wardrobe.Worn> prendes)
            => string.Join(";", prendes.OrderBy(p => p.Slot).Select(p =>
                string.Create(CultureInfo.InvariantCulture, $"{p.Slot}:{p.Gid}:{p.Uid}:{(p.Hidden ? 1 : 0)}")));

        internal static List<Wardrobe.Worn> Lire(string texte)
        {
            var l = new List<Wardrobe.Worn>();
            if (string.IsNullOrWhiteSpace(texte)) return l;
            foreach (var morceau in texte.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = morceau.Split(':');
                if (p.Length < 3) continue;
                if (!int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot)) continue;
                if (!int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int gid)) continue;
                if (!long.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long uid)) continue;
                bool cache = p.Length > 3 && p[3] == "1";
                l.Add(new Wardrobe.Worn(slot, uid, gid, cache));
            }
            return l;
        }

        private static Tenue LireLigne(SqliteDataReader r) => new(
            r.GetString(0), r.GetInt64(1), r.GetString(2), Lire(r.GetString(3)), r.GetInt32(4), r.GetInt32(5),
            DateTime.Parse(r.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
            r.GetInt32(7), r.GetInt32(8), r.GetInt32(9), r.GetInt32(10));

        private const string Colonnes = "Uuid, Personnage, Nom, Prendes, Titre, Ornement, ModifieeLe, Rang, Icone, Tete, Attente";

        private static string Maintenant() => DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

        // ─── Lecture ──────────────────────────────────────────────────────────

        /// <summary>Les tenues du personnage, dans l'ordre où elles ont été créées.</summary>
        public static List<Tenue> De(long personnage)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT {Colonnes} FROM tenues WHERE Personnage = $p ORDER BY Rang, ModifieeLe;";
            cmd.Parameters.AddWithValue("$p", personnage);
            using var r = cmd.ExecuteReader();
            var l = new List<Tenue>();
            while (r.Read()) l.Add(LireLigne(r));
            return l;
        }

        public static Tenue? Une(long personnage, string uuid)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT {Colonnes} FROM tenues WHERE Personnage = $p AND Uuid = $u;";
            cmd.Parameters.AddWithValue("$p", personnage);
            cmd.Parameters.AddWithValue("$u", uuid ?? "");
            using var r = cmd.ExecuteReader();
            return r.Read() ? LireLigne(r) : null;
        }

        /// <summary>L'uuid de la tenue portée, ou null.</summary>
        public static string? Portee(long personnage)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Uuid FROM tenues_portees WHERE Personnage = $p;";
            cmd.Parameters.AddWithValue("$p", personnage);
            return cmd.ExecuteScalar() as string;
        }

        /// <summary>
        /// Les tenues, avec au moins une : un personnage qui n'en a pas encore reçoit sa première,
        /// « Tenue », faite de ce qu'il porte, et elle est portée. Son uuid est celui que le serveur
        /// donnait avant (<paramref name="uuidPremiere"/>), pour qu'un client déjà ouvert la reconnaisse.
        /// </summary>
        public static (List<Tenue> Toutes, string Portee) Assurer(long personnage, string uuidPremiere)
        {
            var toutes = De(personnage);
            if (toutes.Count == 0)
            {
                var (titre, ornement) = Wardrobe.Of(personnage);
                Creer(personnage, uuidPremiere, NomParDefaut, Wardrobe.AppearanceOf(personnage), titre, ornement);
                Porter(personnage, uuidPremiere);
                toutes = De(personnage);
            }
            string? portee = Portee(personnage);
            if (portee == null || toutes.All(t => t.Uuid != portee))
            {
                portee = toutes[0].Uuid;
                Porter(personnage, portee);
            }
            return (toutes, portee);
        }

        // ─── Écriture ─────────────────────────────────────────────────────────

        public static Tenue Creer(long personnage, string uuid, string nom, IEnumerable<Wardrobe.Worn> prendes,
                                  int titre, int ornement, int icone = 0, int tete = 0, int attente = 0)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $@"INSERT INTO tenues ({Colonnes})
                VALUES ($u, $p, $n, $pr, $t, $o, $m,
                        (SELECT COALESCE(MAX(Rang), -1) + 1 FROM tenues WHERE Personnage = $p), $i, $te, $at);";
            cmd.Parameters.AddWithValue("$i", icone);
            cmd.Parameters.AddWithValue("$te", tete);
            cmd.Parameters.AddWithValue("$at", attente);
            cmd.Parameters.AddWithValue("$u", uuid);
            cmd.Parameters.AddWithValue("$p", personnage);
            cmd.Parameters.AddWithValue("$n", NomPropre(nom));
            cmd.Parameters.AddWithValue("$pr", Ecrire(prendes));
            cmd.Parameters.AddWithValue("$t", titre);
            cmd.Parameters.AddWithValue("$o", ornement);
            cmd.Parameters.AddWithValue("$m", Maintenant());
            cmd.ExecuteNonQuery();
            return Une(personnage, uuid)!;
        }

        public static bool Renommer(long personnage, string uuid, string nom)
            => Executer("UPDATE tenues SET Nom = $n, ModifieeLe = $m WHERE Personnage = $p AND Uuid = $u;",
                        personnage, uuid, ("$n", NomPropre(nom)), ("$m", Maintenant())) > 0;

        /// <summary>Recopie l'aspect donné dans la tenue (bouton Sauvegarder).</summary>
        public static bool Enregistrer(long personnage, string uuid, IEnumerable<Wardrobe.Worn> prendes, int titre, int ornement)
            => Executer("UPDATE tenues SET Prendes = $pr, Titre = $t, Ornement = $o, ModifieeLe = $m " +
                        "WHERE Personnage = $p AND Uuid = $u;",
                        personnage, uuid, ("$pr", Ecrire(prendes)), ("$t", titre), ("$o", ornement), ("$m", Maintenant())) > 0;

        /// <summary>
        /// Les choix de la fenêtre (corps, tête, attente) écrits dans la tenue ; un null ne change pas
        /// la valeur, un 0 la remet « pas choisie ».
        /// </summary>
        public static bool Choisir(long personnage, string uuid, int? corps, int? tete, int? attente)
        {
            if (corps == null && tete == null && attente == null) return Une(personnage, uuid) != null;
            return Executer("UPDATE tenues SET Icone = COALESCE($c, Icone), Tete = COALESCE($te, Tete), " +
                            "Attente = COALESCE($at, Attente), ModifieeLe = $m WHERE Personnage = $p AND Uuid = $u;",
                            personnage, uuid, ("$c", (object?)corps ?? DBNull.Value), ("$te", (object?)tete ?? DBNull.Value),
                            ("$at", (object?)attente ?? DBNull.Value), ("$m", Maintenant())) > 0;
        }

        /// <summary>
        /// La tête du personnage sur la carte (<c>Characters.HeadId</c>, étape D1b-79) : celle que
        /// lisent tous les aspects construits ensuite (carte, combat, groupe, portrait). Vrai si écrite.
        /// </summary>
        public static bool EcrireTete(long personnage, int tete)
        {
            if (personnage <= 0 || tete <= 0) return false;
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE Characters SET HeadId = $h WHERE Id = $p;";
            cmd.Parameters.AddWithValue("$h", tete);
            cmd.Parameters.AddWithValue("$p", personnage);
            return cmd.ExecuteNonQuery() > 0;
        }

        public static bool Supprimer(long personnage, string uuid)
            => Executer("DELETE FROM tenues WHERE Personnage = $p AND Uuid = $u;", personnage, uuid) > 0;

        public static void Porter(long personnage, string uuid)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO tenues_portees (Personnage, Uuid) VALUES ($p, $u) " +
                              "ON CONFLICT(Personnage) DO UPDATE SET Uuid = $u;";
            cmd.Parameters.AddWithValue("$p", personnage);
            cmd.Parameters.AddWithValue("$u", uuid);
            cmd.ExecuteNonQuery();
        }

        private static int Executer(string sql, long personnage, string uuid, params (string Nom, object Valeur)[] autres)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$p", personnage);
            cmd.Parameters.AddWithValue("$u", uuid ?? "");
            foreach (var (n, v) in autres) cmd.Parameters.AddWithValue(n, v);
            return cmd.ExecuteNonQuery();
        }

        /// <summary>Un nom sans retour à la ligne, 40 caractères au plus, « Tenue » s'il est vide.</summary>
        public static string NomPropre(string? nom)
        {
            string n = new string((nom ?? "").Where(ch => !char.IsControl(ch)).ToArray()).Trim();
            if (n.Length == 0) n = NomParDefaut;
            return n.Length > 40 ? n[..40] : n;
        }
    }
}
