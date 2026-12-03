using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Percepteurs
{
    /// <summary>Un percepteur posé, et ce qu'il porte.</summary>
    public sealed record Percepteur(long Id, long Guilde, long Carte, int SousZone, int Case, int Orientation,
                                    int Prenom, int Nom, long PosePar, long PoseLe, long Kamas, long Xp)
    {
        /// <summary>
        /// Son id sur la carte : négatif comme les PNJ et les groupes de monstres, dans une plage à lui
        /// (les PNJ sont vers -20 000, les groupes vers -1 000 000).
        /// </summary>
        public long IdSurCarte => -(PlageIdSurCarte + Id);

        public const long PlageIdSurCarte = 900_000_000L;

        public static long IdDepuisCarte(long contextuel)
            => contextuel <= -PlageIdSurCarte ? -contextuel - PlageIdSurCarte : 0;
    }

    /// <summary>
    /// Les percepteurs, dans <c>world.db</c> (tables <c>percepteurs</c> et <c>percepteurs_objets</c>,
    /// créées au premier besoin), avec une copie en mémoire par carte : la route du clic et l'arrivée
    /// sur une carte demandent « y a-t-il un percepteur ici ? » à chaque fois, sans lire la base.
    /// Les objets ramassés sont gardés par modèle et quantité ; leurs effets (équipements) sont tirés
    /// quand ils arrivent dans le sac de celui qui récolte, comme un butin de combat.
    /// </summary>
    public static class MagasinPercepteurs
    {
        /// <summary>La base ; remplacée dans les tests.</summary>
        internal static Func<string> Chaine { get; set; } = () => DatabaseManager.WorldConnectionString;

        private static readonly object Verrou = new();
        private static string? _cree;
        private static Dictionary<long, Percepteur>? _parId;

        internal const string Schema = @"
CREATE TABLE IF NOT EXISTS percepteurs (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Guilde INTEGER NOT NULL,
    Carte INTEGER NOT NULL,
    SousZone INTEGER NOT NULL,
    CaseCarte INTEGER NOT NULL,
    Orientation INTEGER NOT NULL DEFAULT 1,
    Prenom INTEGER NOT NULL,
    Nom INTEGER NOT NULL,
    PosePar INTEGER NOT NULL,
    PoseLe INTEGER NOT NULL,
    Kamas INTEGER NOT NULL DEFAULT 0,
    Xp INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS percepteurs_carte ON percepteurs(Carte);
CREATE INDEX IF NOT EXISTS percepteurs_guilde ON percepteurs(Guilde);
CREATE TABLE IF NOT EXISTS percepteurs_objets (
    Percepteur INTEGER NOT NULL,
    Gid INTEGER NOT NULL,
    Quantite INTEGER NOT NULL,
    PRIMARY KEY (Percepteur, Gid)
);
CREATE TABLE IF NOT EXISTS percepteurs_protections (
    Perso INTEGER NOT NULL,
    Percepteur INTEGER NOT NULL,
    Defaite INTEGER NOT NULL,
    PRIMARY KEY (Perso, Percepteur)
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
                    _cree = chaine;
                    _parId = null;
                }
            }
            return c;
        }

        /// <summary>Pour les tests : oublie la copie en mémoire et le schéma.</summary>
        internal static void Oublier()
        {
            lock (Verrou) { _cree = null; _parId = null; }
        }

        private static Dictionary<long, Percepteur> Tous()
        {
            lock (Verrou)
            {
                if (_parId != null) return _parId;
            }
            var lus = new Dictionary<long, Percepteur>();
            using (var c = Ouvrir())
            using (var q = c.CreateCommand())
            {
                q.CommandText = "SELECT Id, Guilde, Carte, SousZone, CaseCarte, Orientation, Prenom, Nom, PosePar, PoseLe, Kamas, Xp FROM percepteurs;";
                using var r = q.ExecuteReader();
                while (r.Read())
                {
                    var p = new Percepteur(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5),
                                           r.GetInt32(6), r.GetInt32(7), r.GetInt64(8), r.GetInt64(9), r.GetInt64(10), r.GetInt64(11));
                    lus[p.Id] = p;
                }
            }
            lock (Verrou)
            {
                _parId ??= lus;
                return _parId;
            }
        }

        public static IReadOnlyList<Percepteur> Liste()
        {
            var tous = Tous();
            lock (Verrou) return tous.Values.OrderBy(p => p.Id).ToList();
        }

        public static Percepteur? ParId(long id)
        {
            var tous = Tous();
            lock (Verrou) return tous.TryGetValue(id, out var p) ? p : null;
        }

        public static Percepteur? SurCarte(long carte)
        {
            var tous = Tous();
            lock (Verrou) return tous.Values.FirstOrDefault(p => p.Carte == carte);
        }

        public static Percepteur? DansSousZone(int sousZone)
        {
            if (sousZone <= 0) return null;
            var tous = Tous();
            lock (Verrou) return tous.Values.FirstOrDefault(p => p.SousZone == sousZone);
        }

        public static IReadOnlyList<Percepteur> DeLaGuilde(long guilde)
        {
            var tous = Tous();
            lock (Verrou) return tous.Values.Where(p => p.Guilde == guilde).OrderBy(p => p.Id).ToList();
        }

        /// <summary>Pose un percepteur (les règles sont déjà vérifiées) et le rend avec son id.</summary>
        public static Percepteur Poser(Percepteur p)
        {
            long id;
            using (var c = Ouvrir())
            using (var q = c.CreateCommand())
            {
                q.CommandText = @"INSERT INTO percepteurs (Guilde, Carte, SousZone, CaseCarte, Orientation, Prenom, Nom, PosePar, PoseLe, Kamas, Xp)
                                  VALUES ($g, $c, $s, $k, $o, $p, $n, $by, $le, 0, 0); SELECT last_insert_rowid();";
                q.Parameters.AddWithValue("$g", p.Guilde);
                q.Parameters.AddWithValue("$c", p.Carte);
                q.Parameters.AddWithValue("$s", p.SousZone);
                q.Parameters.AddWithValue("$k", p.Case);
                q.Parameters.AddWithValue("$o", p.Orientation);
                q.Parameters.AddWithValue("$p", p.Prenom);
                q.Parameters.AddWithValue("$n", p.Nom);
                q.Parameters.AddWithValue("$by", p.PosePar);
                q.Parameters.AddWithValue("$le", p.PoseLe);
                id = Convert.ToInt64(q.ExecuteScalar());
            }
            var pose = p with { Id = id, Kamas = 0, Xp = 0 };
            var tous = Tous();
            lock (Verrou) tous[id] = pose;
            return pose;
        }

        /// <summary>
        /// Relecture D1b-192 (E4) : la pose en UNE transaction. La base fait foi pour les limites (plafond de la
        /// guilde, un par carte, un par sous-zone), relues ici et non plus seulement avant ; la potion est prise à
        /// son UID exact dans le sac du poseur ; le percepteur est inséré. Tout passe ou rien : deux poses en même
        /// temps ne se doublent pas, une insertion refusée ne coûte pas la potion. <paramref name="potion"/> null :
        /// pose du staff, sans potion, sous les mêmes limites. La copie en mémoire n'est mise à jour qu'après.
        /// </summary>
        internal static (Percepteur? Pose, MotifRefusPose Motif) PoserSousLimites(Percepteur p, ReglesPercepteurs r,
            (long Personnage, long Uid)? potion)
        {
            // D1b-195b : une seule pose à la fois dans tout le serveur. La transaction seule ne suffisait pas :
            // deux poses ouvraient leur connexion en même temps et l'ouverture, hors de toute attente de SQLite,
            // tombait sur « database is locked » ; la pose était refusée sans raison (5 refus « déjà sur la carte »
            // sur 7, ou 4 « guilde pleine » sur 5, 2 fois sur 3 au test).
            lock (VerrouPose)
            {
                long id;
                try
                {
                    using var c = Ouvrir();
                    using var t = c.BeginTransaction();   // immédiate : une seule pose écrit à la fois
                    using var q = c.CreateCommand();
                    q.Transaction = t;
                    q.Parameters.AddWithValue("$g", p.Guilde);
                    q.Parameters.AddWithValue("$c", p.Carte);
                    q.Parameters.AddWithValue("$s", p.SousZone);

                    q.CommandText = "SELECT COUNT(*) FROM percepteurs WHERE Guilde = $g;";
                    if (Convert.ToInt64(q.ExecuteScalar()) >= r.MaxParGuilde) return (null, MotifRefusPose.GuildePleine);
                    q.CommandText = "SELECT 1 FROM percepteurs WHERE Carte = $c LIMIT 1;";
                    if (q.ExecuteScalar() != null) return (null, MotifRefusPose.DejaSurLaCarte);
                    if (r.UnParSousZone && p.SousZone > 0)
                    {
                        q.CommandText = "SELECT 1 FROM percepteurs WHERE SousZone = $s LIMIT 1;";
                        if (q.ExecuteScalar() != null) return (null, MotifRefusPose.DejaDansLaSousZone);
                    }

                    if (potion is var (personnage, uid))
                    {
                        q.Parameters.AddWithValue("$perso", personnage);
                        q.Parameters.AddWithValue("$uid", uid);
                        q.Parameters.AddWithValue("$sac", Equipment.Bag);
                        q.CommandText = "SELECT Quantity FROM CharacterItems WHERE Uid = $uid AND CharacterId = $perso AND Position = $sac;";
                        if (q.ExecuteScalar() is not long reste || reste <= 0) return (null, MotifRefusPose.SansPotion);
                        q.CommandText = (reste == 1 ? "DELETE FROM CharacterItems" : "UPDATE CharacterItems SET Quantity = Quantity - 1") +
                                        " WHERE Uid = $uid AND CharacterId = $perso AND Position = $sac;";
                        if (q.ExecuteNonQuery() != 1) return (null, MotifRefusPose.SansPotion);
                    }

                    q.CommandText = @"INSERT INTO percepteurs (Guilde, Carte, SousZone, CaseCarte, Orientation, Prenom, Nom, PosePar, PoseLe, Kamas, Xp)
                                      VALUES ($g, $c, $s, $k, $o, $p, $n, $by, $le, 0, 0); SELECT last_insert_rowid();";
                    q.Parameters.AddWithValue("$k", p.Case);
                    q.Parameters.AddWithValue("$o", p.Orientation);
                    q.Parameters.AddWithValue("$p", p.Prenom);
                    q.Parameters.AddWithValue("$n", p.Nom);
                    q.Parameters.AddWithValue("$by", p.PosePar);
                    q.Parameters.AddWithValue("$le", p.PoseLe);
                    id = Convert.ToInt64(q.ExecuteScalar());
                    t.Commit();
                }
                catch (SqliteException ex)
                {
                    Console.WriteLine($"[Percepteurs] Pose sur {p.Carte} refusée en base, rien n'est pris : {ex.Message}");
                    return (null, MotifRefusPose.LieuInterdit);
                }
                var pose = p with { Id = id, Kamas = 0, Xp = 0 };
                var tous = Tous();
                lock (Verrou) tous[id] = pose;
                return (pose, MotifRefusPose.Aucun);
            }
        }

        /// <summary>Verrou global des poses (<see cref="PoserSousLimites"/>), pas par session ni par guilde.</summary>
        private static readonly object VerrouPose = new();

        /// <summary>Ce que porte un percepteur : modèle → quantité.</summary>
        public static Dictionary<int, int> Objets(long id)
        {
            var objets = new Dictionary<int, int>();
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Gid, Quantite FROM percepteurs_objets WHERE Percepteur = $p AND Quantite > 0 ORDER BY Gid;";
            q.Parameters.AddWithValue("$p", id);
            using var r = q.ExecuteReader();
            while (r.Read()) objets[r.GetInt32(0)] = r.GetInt32(1);
            return objets;
        }

        /// <summary>Ajoute un butin, des kamas et de l'XP à un percepteur, en une transaction.</summary>
        public static Percepteur? Ajouter(long id, IReadOnlyDictionary<int, int> objets, long kamas, long xp)
        {
            if (ParId(id) == null) return null;
            using (var c = Ouvrir())
            using (var t = c.BeginTransaction())
            {
                foreach (var (gid, quantite) in objets)
                {
                    if (quantite <= 0) continue;
                    using var q = c.CreateCommand();
                    q.Transaction = t;
                    q.CommandText = @"INSERT INTO percepteurs_objets (Percepteur, Gid, Quantite) VALUES ($p, $g, $q)
                                      ON CONFLICT(Percepteur, Gid) DO UPDATE SET Quantite = Quantite + $q;";
                    q.Parameters.AddWithValue("$p", id);
                    q.Parameters.AddWithValue("$g", gid);
                    q.Parameters.AddWithValue("$q", quantite);
                    q.ExecuteNonQuery();
                }
                if (kamas != 0 || xp != 0)
                {
                    using var q = c.CreateCommand();
                    q.Transaction = t;
                    q.CommandText = "UPDATE percepteurs SET Kamas = MAX(0, Kamas + $k), Xp = MAX(0, Xp + $x) WHERE Id = $p;";
                    q.Parameters.AddWithValue("$p", id);
                    q.Parameters.AddWithValue("$k", kamas);
                    q.Parameters.AddWithValue("$x", xp);
                    q.ExecuteNonQuery();
                }
                t.Commit();
            }
            var tous = Tous();
            lock (Verrou)
            {
                if (!tous.TryGetValue(id, out var p)) return null;
                p = p with { Kamas = Math.Max(0, p.Kamas + kamas), Xp = Math.Max(0, p.Xp + xp) };
                tous[id] = p;
                return p;
            }
        }

        /// <summary>
        /// Retire du percepteur ce qui part (récolte d'une pile, de kamas) ; rend faux si le percepteur
        /// n'a pas assez (déjà pris par quelqu'un d'autre).
        /// </summary>
        public static bool Prendre(long id, int gid, int quantite, long kamas)
        {
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            if (gid > 0 && quantite > 0)
            {
                using var q = c.CreateCommand();
                q.Transaction = t;
                q.CommandText = "UPDATE percepteurs_objets SET Quantite = Quantite - $q WHERE Percepteur = $p AND Gid = $g AND Quantite >= $q;";
                q.Parameters.AddWithValue("$p", id);
                q.Parameters.AddWithValue("$g", gid);
                q.Parameters.AddWithValue("$q", quantite);
                if (q.ExecuteNonQuery() != 1) return false;
                using var vide = c.CreateCommand();
                vide.Transaction = t;
                vide.CommandText = "DELETE FROM percepteurs_objets WHERE Percepteur = $p AND Quantite <= 0;";
                vide.Parameters.AddWithValue("$p", id);
                vide.ExecuteNonQuery();
            }
            if (kamas > 0)
            {
                using var q = c.CreateCommand();
                q.Transaction = t;
                q.CommandText = "UPDATE percepteurs SET Kamas = Kamas - $k WHERE Id = $p AND Kamas >= $k;";
                q.Parameters.AddWithValue("$p", id);
                q.Parameters.AddWithValue("$k", kamas);
                if (q.ExecuteNonQuery() != 1) return false;
            }
            t.Commit();
            if (kamas > 0)
            {
                var tous = Tous();
                lock (Verrou)
                    if (tous.TryGetValue(id, out var p)) tous[id] = p with { Kamas = p.Kamas - kamas };
            }
            return true;
        }

        /// <summary>Le percepteur s'en va (récolté) : rien n'est effacé ailleurs, il disparaît de la base.</summary>
        public static bool Retirer(long id)
        {
            using (var c = Ouvrir())
            using (var t = c.BeginTransaction())
            {
                using (var q = c.CreateCommand())
                {
                    q.Transaction = t;
                    q.CommandText = "DELETE FROM percepteurs_objets WHERE Percepteur = $p;";
                    q.Parameters.AddWithValue("$p", id);
                    q.ExecuteNonQuery();
                }
                int n;
                using (var q = c.CreateCommand())
                {
                    q.Transaction = t;
                    q.CommandText = "DELETE FROM percepteurs WHERE Id = $p;";
                    q.Parameters.AddWithValue("$p", id);
                    n = q.ExecuteNonQuery();
                }
                t.Commit();
                if (n == 0) return false;
            }
            var tous = Tous();
            lock (Verrou) tous.Remove(id);
            return true;
        }

        /// <summary>
        /// Note qu'un attaquant a perdu contre ce percepteur (D1b-74) : la protection survit à un
        /// redémarrage du serveur. L'heure en millisecondes UTC.
        /// </summary>
        public static void NoterProtection(long perso, long percepteur, DateTime defaite)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "INSERT OR REPLACE INTO percepteurs_protections (Perso, Percepteur, Defaite) VALUES (@a, @p, @d);";
            q.Parameters.AddWithValue("@a", perso);
            q.Parameters.AddWithValue("@p", percepteur);
            q.Parameters.AddWithValue("@d", new DateTimeOffset(DateTime.SpecifyKind(defaite, DateTimeKind.Utc)).ToUnixTimeMilliseconds());
            q.ExecuteNonQuery();
        }

        /// <summary>Les défaites notées depuis <paramref name="depuis"/> ; les plus vieilles sont effacées de la table.</summary>
        public static List<(long Perso, long Percepteur, DateTime Defaite)> Protections(DateTime depuis)
        {
            var lues = new List<(long, long, DateTime)>();
            long seuil = new DateTimeOffset(DateTime.SpecifyKind(depuis, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
            using var c = Ouvrir();
            using (var vieux = c.CreateCommand())
            {
                vieux.CommandText = "DELETE FROM percepteurs_protections WHERE Defaite < @s;";
                vieux.Parameters.AddWithValue("@s", seuil);
                vieux.ExecuteNonQuery();
            }
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Perso, Percepteur, Defaite FROM percepteurs_protections;";
            using var r = q.ExecuteReader();
            while (r.Read())
                lues.Add((r.GetInt64(0), r.GetInt64(1), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)).UtcDateTime));
            return lues;
        }
    }
}
