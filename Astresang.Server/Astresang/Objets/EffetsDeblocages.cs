using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Les objets qui DÉBLOQUENT une apparence ou un décor (étape D1b-177, suite de D1b-162) :
    ///   2031  Popoche de Havre-Sac : « vous permet d'acquérir le thème de Havre-Sac X » (texte du client) ;
    ///         le thème est Value (ex. 22072 Amakna → 2, 27459 Mercenaire → 57), critère OH!thème (« ne
    ///         possède pas ce thème »). Le client dit aussi « La popoche n'est pas distribuée si le thème de
    ///         Havre-Sac … a déjà été débloqué par le personnage » : le déblocage est par personnage.
    ///   3796  « Visage additionnel » : la tête Value (ex. 34142 → 604 et 605, un effet par tête).
    ///   4060  « Débloque un corps » : le corps Value (ex. 34159 → 76 et 77).
    ///   4061  « Débloque une pose » : la pose Value (ex. 34180 → 17).
    /// Ce qui est débloqué est gardé dans la table <c>DeblocagesPersonnage</c> (personnage, genre, id) ; déjà
    /// débloqué : l'effet ne sert pas, et si rien d'autre ne sert l'objet reste dans le sac (« Vous ne
    /// remplissez pas les conditions »), comme le critère OH! du jeu. Le serveur laisse toujours tous les
    /// thèmes, têtes, corps et poses libres (rien n'est fermé, QUESTIONS.md D1b-177) : le déblocage est noté
    /// pour le jour où ils ne le seront plus.
    /// </summary>
    internal sealed class EffetsDeblocages : IDeclareEffetsUsage
    {
        public const int ThemeHavreSac = 2031;
        public const int Visage = 3796;
        public const int Corps = 4060;
        public const int Pose = 4061;

        /// <summary>Le genre gardé en base pour chaque effet (aussi la clé de la phrase dite au joueur).</summary>
        public static string Genre(int effet) => effet switch
        {
            ThemeHavreSac => "theme",
            Visage => "visage",
            Corps => "corps",
            Pose => "pose",
            _ => "autre",
        };

        /// <summary>Déjà débloqué par le personnage en cours ? (remplaçable par les tests)</summary>
        internal static Func<string, int, bool> DejaDebloque { get; set; } =
            (genre, id) => MagasinDeblocages.Possede(SessionContext.State.CharacterId, genre, id);

        /// <summary>Le thème existe-t-il dans le catalogue du havre-sac ? (remplaçable par les tests)</summary>
        internal static Func<int, bool> ThemeConnu { get; set; } = theme => ThemeDuCatalogue(theme, Merkasako.ThemeCount, Merkasako.Connu);

        /// <summary>
        /// Un thème n'est reconnu que par un catalogue chargé : catalogue vide (illisible, absent) = aucun thème, la
        /// popoche reste dans le sac au lieu d'être consommée pour un déblocage invérifiable (D1b-191).
        /// </summary>
        internal static bool ThemeDuCatalogue(int theme, int themesDuCatalogue, Func<int, bool> connu)
            => theme > 0 && themesDuCatalogue > 0 && connu(theme);

        public IEnumerable<EffetUsage> Effets()
        {
            yield return Effet(ThemeHavreSac, "popoche de havre-sac : débloque un thème", id => ThemeConnu(id));
            yield return Effet(Visage, "débloque un visage", _ => true);
            yield return Effet(Corps, "débloque un corps", _ => true);
            yield return Effet(Pose, "débloque une pose", _ => true);
        }

        private static EffetUsage Effet(int effet, string role, Func<int, bool> existe)
            => new(effet, role,
                   (e, etat, t) => Prevoir(Genre(effet), (int)e.Value, existe, DejaDebloque),
                   (c, e, n) => AppliquerAsync(c, Genre(effet), (int)n),
                   (cx, tx, perso, modele, n) => MagasinDeblocages.Ecrire(cx, tx, perso, Genre(effet), (int)n, modele));

        /// <summary>Un id connu et pas encore débloqué : à débloquer ; sinon rien (l'objet reste si rien d'autre ne sert).</summary>
        internal static Prevision Prevoir(string genre, int id, Func<int, bool> existe, Func<string, int, bool> deja)
            => id > 0 && existe(id) && !deja(genre, id)
                ? new Prevision(id) : Prevision.Rien(MessageJeu.PasLesConditions);

        /// <summary>
        /// Le déblocage est déjà écrit, dans la transaction qui a retiré l'objet (<see cref="MagasinDeblocages.Ecrire"/>,
        /// relecture D1b-189) : ici, seulement le journal et l'avis au joueur.
        /// </summary>
        private static Task AppliquerAsync(ContexteUsage c, string genre, int id)
        {
            long perso = SessionContext.State.CharacterId;
            Console.WriteLine($"[Objets] Déblocage {genre} {id} pour le personnage {perso} (objet {c.Objet.Template}).");
            string? langue = c.Session?.State.Language;
            c.Avis.Add(new AvisUsage($"deblocage:{genre}:{id}", 1, id, id,
                                     (n, debut, fin) => TextesDeblocages.Get(langue, genre, debut)));
            return Task.CompletedTask;
        }
    }

    /// <summary>Ce que chaque personnage a débloqué par un objet (étape D1b-177), dans la base du monde.</summary>
    public static class MagasinDeblocages
    {
        /// <summary>Pour les tests : une autre base (null : celle du monde).</summary>
        internal static string? ConnexionForcee { get; set; }

        private static string Connexion => ConnexionForcee ?? DatabaseManager.WorldConnectionString;

        private static readonly object Verrou = new();
        private static string? _tablePrete;

        private static SqliteConnection Ouvrir()
        {
            var cx = new SqliteConnection(Connexion);
            cx.Open();
            lock (Verrou)
            {
                if (_tablePrete != Connexion)
                {
                    CreerTable(cx, null);
                    _tablePrete = Connexion;
                }
            }
            return cx;
        }

        /// <summary>La table, créée avec le schéma du monde (relecture D1b-189) et au besoin ici.</summary>
        public static void CreerTable(SqliteConnection cx, SqliteTransaction? tx)
        {
            using var cmd = cx.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"CREATE TABLE IF NOT EXISTS DeblocagesPersonnage (
                CharacterId INTEGER NOT NULL,
                Genre       TEXT    NOT NULL,
                Ident       INTEGER NOT NULL,
                Objet       INTEGER NOT NULL DEFAULT 0,
                Quand       TEXT,
                PRIMARY KEY (CharacterId, Genre, Ident));";
            cmd.ExecuteNonQuery();
        }

        public static bool Possede(long perso, string genre, int id)
        {
            try
            {
                using var cx = Ouvrir();
                using var cmd = cx.CreateCommand();
                cmd.CommandText = "SELECT 1 FROM DeblocagesPersonnage WHERE CharacterId=$p AND Genre=$g AND Ident=$i";
                cmd.Parameters.AddWithValue("$p", perso);
                cmd.Parameters.AddWithValue("$g", genre);
                cmd.Parameters.AddWithValue("$i", id);
                return cmd.ExecuteScalar() != null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Objets] Déblocages illisibles ({ex.Message}) : l'objet reste.");
                return true;   // prudent : sans réponse, l'objet n'est pas consommé
            }
        }

        /// <summary>
        /// Note le déblocage dans la transaction de l'usage (relecture D1b-189) : vrai seulement s'il est nouveau.
        /// Déjà là, ou refusé par la base : faux ou une exception, et la transaction est annulée (l'objet reste).
        /// </summary>
        public static bool Ecrire(SqliteConnection cx, SqliteTransaction tx, long perso, string genre, int id, int objet)
        {
            CreerTable(cx, tx);
            using var cmd = cx.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR IGNORE INTO DeblocagesPersonnage (CharacterId, Genre, Ident, Objet, Quand) VALUES ($p, $g, $i, $o, $q)";
            cmd.Parameters.AddWithValue("$p", perso);
            cmd.Parameters.AddWithValue("$g", genre);
            cmd.Parameters.AddWithValue("$i", id);
            cmd.Parameters.AddWithValue("$o", objet);
            cmd.Parameters.AddWithValue("$q", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            return cmd.ExecuteNonQuery() == 1;
        }

        /// <summary>Note le déblocage ; faux s'il l'était déjà ou si la base refuse.</summary>
        public static bool Ajouter(long perso, string genre, int id, int objet)
        {
            try
            {
                using var cx = Ouvrir();
                using var cmd = cx.CreateCommand();
                cmd.CommandText = "INSERT OR IGNORE INTO DeblocagesPersonnage (CharacterId, Genre, Ident, Objet, Quand) VALUES ($p, $g, $i, $o, $q)";
                cmd.Parameters.AddWithValue("$p", perso);
                cmd.Parameters.AddWithValue("$g", genre);
                cmd.Parameters.AddWithValue("$i", id);
                cmd.Parameters.AddWithValue("$o", objet);
                cmd.Parameters.AddWithValue("$q", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                return cmd.ExecuteNonQuery() > 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Objets] Déblocage {genre} {id} non noté : {ex.Message}");
                return false;
            }
        }

        /// <summary>Tout ce qu'un personnage a débloqué d'un genre.</summary>
        public static List<int> Liste(long perso, string genre)
        {
            var l = new List<int>();
            try
            {
                using var cx = Ouvrir();
                using var cmd = cx.CreateCommand();
                cmd.CommandText = "SELECT Ident FROM DeblocagesPersonnage WHERE CharacterId=$p AND Genre=$g ORDER BY Ident";
                cmd.Parameters.AddWithValue("$p", perso);
                cmd.Parameters.AddWithValue("$g", genre);
                using var r = cmd.ExecuteReader();
                while (r.Read()) l.Add(r.GetInt32(0));
            }
            catch (Exception ex) { Console.WriteLine($"[Objets] Déblocages illisibles : {ex.Message}"); }
            return l;
        }
    }

    /// <summary>
    /// Les phrases des déblocages (étape D1b-177) : <c>datos/textes_deblocages.json</c>, une langue par objet,
    /// relu quand il change ; ce qui manque prend le français du fichier, puis la phrase de repli.
    /// </summary>
    public static class TextesDeblocages
    {
        public const string Fichier = "textes_deblocages.json";

        private static readonly Dictionary<string, string> Repli = new()
        {
            ["theme"] = "Nouveau thème de havre-sac débloqué ({0}).",
            ["visage"] = "Nouveau visage débloqué ({0}).",
            ["corps"] = "Nouveau corps débloqué ({0}).",
            ["pose"] = "Nouvelle pose débloquée ({0}).",
            ["autre"] = "Apparence débloquée ({0}).",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static DateTime _date;

        internal static IEnumerable<string> Cles => Repli.Keys;

        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            string modele = Brut(langue, cle);
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        private static string Brut(string? langue, string cle)
        {
            var lus = Lire();
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            foreach (string qui in new[] { l, "fr" })
                if (lus != null && lus.TryGetValue(qui, out var phrases) && phrases.TryGetValue(cle, out var phrase)) return phrase;
            return Repli.TryGetValue(cle, out var repli) ? repli : cle;
        }

        private static Dictionary<string, Dictionary<string, string>>? Lire()
        {
            try
            {
                string chemin = Astresang.Launcher.Paths.Resolve(Fichier);
                if (!System.IO.File.Exists(chemin)) return null;
                var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lus != null && _date == date) return _lus;
                    var lus = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                    using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    foreach (var langue in doc.RootElement.EnumerateObject())
                    {
                        if (langue.Value.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                        var phrases = new Dictionary<string, string>();
                        foreach (var p in langue.Value.EnumerateObject())
                            if (p.Value.ValueKind == System.Text.Json.JsonValueKind.String && p.Value.GetString() is { Length: > 0 } texte)
                                phrases[p.Name] = texte;
                        lus[langue.Name] = phrases;
                    }
                    (_lus, _date) = (lus, date);
                    return lus;
                }
            }
            catch (Exception)
            {
                return null;   // un fichier abîmé ne coupe rien : les phrases de repli prennent le relais
            }
        }
    }
}
