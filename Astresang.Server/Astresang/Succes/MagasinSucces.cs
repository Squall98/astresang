using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Succes
{
    /// <summary>Un succès gagné, comme la base le garde pour son personnage.</summary>
    /// <param name="Niveau">Le niveau d'obtention ; 0 quand il date d'avant l'étape D1b-135.</param>
    /// <param name="Rang">Sa place dans le registre du compte : le plus petit l'a eu le premier.</param>
    /// <param name="Lignes">Les lignes de récompense retenues à la première demande, ou null.</param>
    internal sealed record SuccesGagne(int Succes, int Niveau, long Rang, int[]? Lignes);

    /// <summary>Une ligne du registre d'un compte : qui a eu quel succès, à quel rang.</summary>
    internal sealed record LigneDuCompte(long Rang, long Personnage, int Succes);

    /// <summary>Où en est une part de récompense.</summary>
    /// <param name="Donne">Ce qui est déjà remis.</param>
    /// <param name="Avant">Ce que le personnage avait avant la remise en cours.</param>
    /// <param name="EnCours">Une remise a commencé et n'a pas noté sa fin (arrêt du serveur au milieu).</param>
    internal sealed record PartDePaiement(int Donne, long Avant, bool EnCours, bool Finie);

    /// <summary>
    /// Ce que les succès gardent en base (étape D1b-135), dans la base du monde :
    ///
    ///   SuccesRegistre   en ajout seul : qui du compte a eu quel succès, dans l'ordre. Il survit au personnage,
    ///                    sinon une récompense « une fois par compte » se referait en recréant le personnage
    ///                    (l'identifiant d'un personnage effacé est repris par le suivant).
    ///   SuccesObtenus    le niveau d'obtention, le rang dans le registre, les lignes retenues pour le paiement.
    ///   SuccesPaiements  une ligne par part de récompense : ce qui est déjà remis ne l'est jamais deux fois.
    ///   SuccesCompteurs  ce que les objectifs comptent.
    ///
    /// Les trois dernières partent avec le personnage (<c>DatabaseManager.CharacterOwnedTables</c>).
    /// </summary>
    internal sealed class MagasinSucces
    {
        private readonly string _connexion;

        internal MagasinSucces(string connexion) => _connexion = connexion;

        private static MagasinSucces? _actuel;

        /// <summary>Celui du serveur (la base du monde) ; les tests en posent un autre.</summary>
        internal static MagasinSucces Actuel
        {
            get => _actuel ??= new MagasinSucces(DatabaseManager.WorldConnectionString);
            set => _actuel = value;
        }

        internal SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }

        private static SqliteCommand Commande(SqliteConnection c, SqliteTransaction? t, string texte,
                                              params (string Nom, object? Valeur)[] valeurs)
        {
            var q = c.CreateCommand();
            q.Transaction = t;
            q.CommandText = texte;
            foreach (var (nom, valeur) in valeurs) q.Parameters.AddWithValue(nom, valeur ?? DBNull.Value);
            return q;
        }

        internal void CreerTables()
        {
            using var c = Ouvrir();
            using var q = Commande(c, null, @"
                CREATE TABLE IF NOT EXISTS SuccesRegistre (
                    Rang       INTEGER PRIMARY KEY AUTOINCREMENT,
                    Compte     INTEGER NOT NULL,
                    Monde      INTEGER NOT NULL,
                    Personnage INTEGER NOT NULL,
                    Succes     INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS SuccesRegistreCompte ON SuccesRegistre (Compte, Monde);
                CREATE TABLE IF NOT EXISTS SuccesObtenus (
                    CharacterId   INTEGER NOT NULL,
                    AchievementId INTEGER NOT NULL,
                    Niveau        INTEGER NOT NULL,
                    Rang          INTEGER NOT NULL,
                    Lignes        TEXT,
                    PRIMARY KEY (CharacterId, AchievementId));
                CREATE TABLE IF NOT EXISTS SuccesPaiements (
                    CharacterId   INTEGER NOT NULL,
                    AchievementId INTEGER NOT NULL,
                    Part          TEXT    NOT NULL,
                    Donne         INTEGER NOT NULL DEFAULT 0,
                    Avant         INTEGER NOT NULL DEFAULT 0,
                    EnCours       INTEGER NOT NULL DEFAULT 0,
                    Finie         INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (CharacterId, AchievementId, Part));
                CREATE TABLE IF NOT EXISTS SuccesCompteurs (
                    CharacterId INTEGER NOT NULL,
                    Genre       TEXT    NOT NULL,
                    Cle         INTEGER NOT NULL,
                    Valeur      INTEGER NOT NULL,
                    PRIMARY KEY (CharacterId, Genre, Cle));");
            q.ExecuteNonQuery();
        }

        /// <summary>
        /// Inscrit au registre les succès d'avant l'étape, qui n'y sont pas : les payés d'abord, puis par
        /// personnage. Rend combien.
        /// </summary>
        /// <param name="compte">Un compte, ou 0 pour tous.</param>
        internal int InscrireLesAnciens(long compte = 0)
        {
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            var anciens = new List<(long Personnage, long Compte, long Monde, int Succes)>();
            using (var q = Commande(c, t, @"
                SELECT a.CharacterId, p.AccountId, COALESCE(p.ServerId, $defaut), a.AchievementId
                FROM CharacterAchievements a
                JOIN Characters p ON p.Id = a.CharacterId
                LEFT JOIN SuccesObtenus o ON o.CharacterId = a.CharacterId AND o.AchievementId = a.AchievementId
                WHERE o.AchievementId IS NULL AND ($compte = 0 OR p.AccountId = $compte)
                ORDER BY a.Claimed DESC, a.CharacterId, a.AchievementId;",
                ("$defaut", DatabaseManager.DefaultServerId), ("$compte", compte)))
            using (var r = q.ExecuteReader())
            {
                while (r.Read()) anciens.Add((r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt32(3)));
            }

            foreach (var (personnage, sonCompte, monde, succes) in anciens)
                Inscrire(c, t, personnage, sonCompte, monde, succes, niveau: 0);

            t.Commit();
            return anciens.Count;
        }

        private static long Inscrire(SqliteConnection c, SqliteTransaction t, long personnage, long compte,
                                     long monde, int succes, int niveau)
        {
            long rang;
            using (var q = Commande(c, t, @"
                INSERT INTO SuccesRegistre (Compte, Monde, Personnage, Succes) VALUES ($k, $m, $p, $s);
                SELECT last_insert_rowid();",
                ("$k", compte), ("$m", monde), ("$p", personnage), ("$s", succes)))
            {
                rang = Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            using (var q = Commande(c, t, @"
                INSERT OR REPLACE INTO SuccesObtenus (CharacterId, AchievementId, Niveau, Rang, Lignes)
                VALUES ($p, $s, $n, $r, NULL);",
                ("$p", personnage), ("$s", succes), ("$n", niveau), ("$r", rang)))
            {
                q.ExecuteNonQuery();
            }

            return rang;
        }

        /// <summary>Note un succès gagné, en une fois. Rend null si la base ne l'a pas gardé : il n'est alors pas annoncé.</summary>
        internal SuccesGagne? Gagner(long personnage, int succes, int niveau)
        {
            try
            {
                using var c = Ouvrir();
                using var t = c.BeginTransaction();

                long compte, monde;
                using (var q = Commande(c, t, "SELECT AccountId, COALESCE(ServerId, $defaut) FROM Characters WHERE Id = $p;",
                                        ("$p", personnage), ("$defaut", DatabaseManager.DefaultServerId)))
                using (var r = q.ExecuteReader())
                {
                    if (!r.Read()) return null;
                    compte = r.GetInt64(0);
                    monde = r.GetInt64(1);
                }

                int nouveau;
                using (var q = Commande(c, t, @"
                    INSERT OR IGNORE INTO CharacterAchievements (CharacterId, AchievementId, Claimed) VALUES ($p, $s, 0);",
                    ("$p", personnage), ("$s", succes)))
                {
                    nouveau = q.ExecuteNonQuery();
                }
                if (nouveau == 0) return null;

                long rang = Inscrire(c, t, personnage, compte, monde, succes, niveau);
                t.Commit();
                return new SuccesGagne(succes, niveau, rang, null);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Succès] Le succès {succes} du personnage {personnage} n'est pas noté, il sera rejugé : {ex.Message}");
                return null;
            }
        }

        internal List<SuccesGagne> Gagnes(long personnage)
        {
            var liste = new List<SuccesGagne>();
            using var c = Ouvrir();
            using var q = Commande(c, null,
                "SELECT AchievementId, Niveau, Rang, Lignes FROM SuccesObtenus WHERE CharacterId = $p;", ("$p", personnage));
            using var r = q.ExecuteReader();
            while (r.Read())
            {
                int[]? lignes = r.IsDBNull(3)
                    ? null
                    : r.GetString(3).Split(',', StringSplitOptions.RemoveEmptyEntries)
                       .Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
                liste.Add(new SuccesGagne(r.GetInt32(0), r.GetInt32(1), r.GetInt64(2), lignes));
            }
            return liste;
        }

        /// <summary>Le registre du compte de ce personnage, sur son serveur.</summary>
        internal List<LigneDuCompte> DuCompte(long personnage)
        {
            var liste = new List<LigneDuCompte>();
            using var c = Ouvrir();
            using var q = Commande(c, null, @"
                SELECT g.Rang, g.Personnage, g.Succes
                FROM Characters p
                JOIN SuccesRegistre g ON g.Compte = p.AccountId AND g.Monde = COALESCE(p.ServerId, $defaut)
                WHERE p.Id = $p
                ORDER BY g.Rang;", ("$p", personnage), ("$defaut", DatabaseManager.DefaultServerId));
            using var r = q.ExecuteReader();
            while (r.Read()) liste.Add(new LigneDuCompte(r.GetInt64(0), r.GetInt64(1), r.GetInt32(2)));
            return liste;
        }

        // ─── Le paiement ──────────────────────────────────────────────────────

        internal void RetenirLignes(long personnage, int succes, IEnumerable<int> lignes)
        {
            using var c = Ouvrir();
            using var q = Commande(c, null,
                "UPDATE SuccesObtenus SET Lignes = $l WHERE CharacterId = $p AND AchievementId = $s;",
                ("$l", string.Join(",", lignes.Select(x => x.ToString(CultureInfo.InvariantCulture)))),
                ("$p", personnage), ("$s", succes));
            if (q.ExecuteNonQuery() != 1)
                throw new InvalidOperationException($"le succès {succes} du personnage {personnage} n'est pas au registre");
        }

        internal PartDePaiement Part(long personnage, int succes, string part)
        {
            using var c = Ouvrir();
            return Part(c, null, personnage, succes, part);
        }

        internal static PartDePaiement Part(SqliteConnection c, SqliteTransaction? t, long personnage, int succes, string part)
        {
            using var q = Commande(c, t, @"
                SELECT Donne, Avant, EnCours, Finie FROM SuccesPaiements
                WHERE CharacterId = $p AND AchievementId = $s AND Part = $part;",
                ("$p", personnage), ("$s", succes), ("$part", part));
            using var r = q.ExecuteReader();
            return r.Read()
                ? new PartDePaiement(r.GetInt32(0), r.GetInt64(1), r.GetInt32(2) != 0, r.GetInt32(3) != 0)
                : new PartDePaiement(0, 0, false, false);
        }

        internal void NoterPart(long personnage, int succes, string part, PartDePaiement etat)
        {
            using var c = Ouvrir();
            NoterPart(c, null, personnage, succes, part, etat);
        }

        internal static void NoterPart(SqliteConnection c, SqliteTransaction? t, long personnage, int succes, string part,
                                      PartDePaiement etat)
        {
            using var q = Commande(c, t, @"
                INSERT OR REPLACE INTO SuccesPaiements (CharacterId, AchievementId, Part, Donne, Avant, EnCours, Finie)
                VALUES ($p, $s, $part, $d, $a, $e, $f);",
                ("$p", personnage), ("$s", succes), ("$part", part), ("$d", etat.Donne), ("$a", etat.Avant),
                ("$e", etat.EnCours ? 1 : 0), ("$f", etat.Finie ? 1 : 0));
            if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException($"Part {part} du succès {succes} non enregistrée.");
        }

        /// <summary>Combien de ce modèle le personnage a en base, sac et porté.</summary>
        internal long Possede(long personnage, int objet)
        {
            using var c = Ouvrir();
            return Possede(c, null, personnage, objet);
        }

        internal static long Possede(SqliteConnection c, SqliteTransaction? t, long personnage, int objet)
        {
            using var q = Commande(c, t,
                "SELECT COALESCE(SUM(Quantity), 0) FROM CharacterItems WHERE CharacterId = $p AND Gid = $g;",
                ("$p", personnage), ("$g", objet));
            return Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        /// <summary>L'XP et les kamas d'une récompense, avec leur marque, dans la même transaction.</summary>
        internal void NoterGains(long personnage, int succes, string part, int niveau, long experience, long kamas,
                                 int points, bool niveauAugmente = false)
        {
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            using (var q = Commande(c, t, @"
                UPDATE Characters SET Level = $n, Experience = $x, Kamas = $k, RemainingPoints = $r" +
                (niveauAugmente ? ", VieManquante = 0" : "") + " WHERE Id = $p;",
                ("$n", niveau), ("$x", experience), ("$k", kamas), ("$r", points), ("$p", personnage)))
            {
                if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException($"personnage {personnage} absent");
            }
            NoterPart(c, t, personnage, succes, part, new PartDePaiement(1, 0, false, true));
            t.Commit();
        }

        internal void Reclamer(long personnage, int succes)
        {
            using var c = Ouvrir();
            using var q = Commande(c, null,
                "UPDATE CharacterAchievements SET Claimed = 1 WHERE CharacterId = $p AND AchievementId = $s;",
                ("$p", personnage), ("$s", succes));
            if (q.ExecuteNonQuery() != 1)
                throw new InvalidOperationException($"le succès {succes} du personnage {personnage} n'est pas en base");
        }

        // ─── Les compteurs ────────────────────────────────────────────────────

        internal List<(string Genre, int Cle, long Valeur)> Compteurs(long personnage)
        {
            var liste = new List<(string, int, long)>();
            using var c = Ouvrir();
            using var q = Commande(c, null,
                "SELECT Genre, Cle, Valeur FROM SuccesCompteurs WHERE CharacterId = $p;", ("$p", personnage));
            using var r = q.ExecuteReader();
            while (r.Read()) liste.Add((r.GetString(0), r.GetInt32(1), r.GetInt64(2)));
            return liste;
        }

        /// <summary>Ajoute, tout d'un coup : un combat fait une transaction, pas une par monstre.</summary>
        internal void Ajouter(long personnage, IReadOnlyDictionary<(string Genre, int Cle), long> ajouts)
        {
            if (ajouts.Count == 0) return;
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            foreach (var ((genre, cle), combien) in ajouts)
            {
                using var q = Commande(c, t, @"
                    INSERT INTO SuccesCompteurs (CharacterId, Genre, Cle, Valeur) VALUES ($p, $g, $k, $n)
                    ON CONFLICT(CharacterId, Genre, Cle) DO UPDATE SET Valeur = Valeur + $n;",
                    ("$p", personnage), ("$g", genre), ("$k", cle), ("$n", combien));
                q.ExecuteNonQuery();
            }
            t.Commit();
        }
    }
}
