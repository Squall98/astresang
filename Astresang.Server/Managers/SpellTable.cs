using Astresang.Launcher;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Qué hechizos tiene un personaje, y cuál de cada pareja.
    ///
    /// Los hechizos no van sueltos: van en PAREJAS de base y variante, y el personaje lleva UNO de
    /// cada pareja, el que haya elegido. Son 22 parejas por raza más 13 comunes —dominio del arma,
    /// zanahowia, las invocaciones de pergamino— que no dependen de la raza.
    ///
    /// Eso se leyó del hms de la captura, que es lo que zanjó el asunto: un sacrogrito de nivel 154
    /// recibía 36 hechizos, no los 44 que tiene apuntados su raza, y los 22 que faltaban eran
    /// exactamente la otra mitad de cada pareja. Mandar las dos mitades es lo que dejaba la barra
    /// de hechizos vacía.
    ///
    ///   spell_variants.json   { breedId, id, spellIds: [base, variante] }
    ///   SpellLevels           una fila por hechizo y grado, con el nivel que pide
    ///   CharacterSpellChoices lo que el jugador ha elegido, que es lo único que no es del cliente
    ///
    /// Una pareja se abre cuando el nivel alcanza el primer grado de alguno de sus dos hechizos.
    /// La variante siempre pide más nivel que la base, así que hasta que no se llega a ella lo que
    /// viaja es la base, se haya elegido lo que se haya elegido.
    /// </summary>
    public static class SpellTable
    {
        /// <summary>La raza que guarda los hechizos comunes, los que no son de ninguna clase.</summary>
        private const int CommonBreed = 19;

        public sealed class Pair
        {
            public int Id { get; init; }
            public int BreedId { get; init; }
            public int Base { get; init; }
            public int Variant { get; init; }

            public bool Holds(int spellId) => spellId == Base || spellId == Variant;
        }

        /// <summary>Las parejas de cada raza, en el orden en que las declara el cliente.</summary>
        private static readonly Dictionary<int, List<Pair>> _pairsByBreed = new Dictionary<int, List<Pair>>();

        /// <summary>Las comunes, que las lleva todo el mundo.</summary>
        private static readonly List<Pair> _common = new List<Pair>();

        /// <summary>spell id -> (grado -> nivel que pide).</summary>
        private static readonly Dictionary<int, SortedDictionary<int, int>> _grades =
            new Dictionary<int, SortedDictionary<int, int>>();

        private static readonly Dictionary<int, Pair> _pairsById = new Dictionary<int, Pair>();

        /// <summary>
        /// Les paires communes qui se gagnent (étape D1b-244) : chargées comme les autres, mais
        /// seulement pour le personnage qui a appris leur base ou leur variante.
        /// </summary>
        private static readonly HashSet<int> _aGagner = new HashSet<int>();

        /// <summary>
        /// Whether the tables are read in and safe to use. Volatile because the fast path in
        /// <see cref="Ensure"/> reads it outside the lock, and raised LAST so a reader never
        /// catches the four collections part-built.
        /// </summary>
        private static volatile bool _loaded;
        private static readonly object _lock = new object();

        public static bool IsLoaded { get { Ensure(); return _pairsByBreed.Count > 0; } }
        public static int PairCount { get { Ensure(); return _pairsById.Count; } }

        /// <summary>
        /// Reads the spell tables, once per run. Kept as a separate call so the server pays for
        /// it at boot, with its log line, and not on the first spell list somebody opens.
        /// </summary>
        public static void Initialize() => Ensure();

        private static void Ensure()
        {
            if (_loaded) return;
            lock (_lock)
            {
                if (_loaded) return;
                try
                {
                    Load();
                }
                finally
                {
                    _loaded = true;   // in a finally so a missing file counts as tried
                }
            }
        }

        private static void Load()
        {
            LoadGrades();
            LoadPairs();

            Console.WriteLine($"[Sorts] {_pairsById.Count} paires de sorts " +
                              $"({_pairsByBreed.Count} classes et {_common.Count} communs), " +
                              $"{_grades.Count} sorts avec leurs niveaux.");
        }

        private static void LoadGrades()
        {
            try
            {
                using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
                connection.Open();

                var levels = connection.CreateCommand();
                levels.CommandText = "SELECT SpellId, Grade, MinPlayerLevel FROM SpellLevels;";
                using var reader = levels.ExecuteReader();
                while (reader.Read())
                {
                    int spell = reader.GetInt32(0);
                    int grade = reader.GetInt32(1);
                    int level = reader.IsDBNull(2) ? 1 : reader.GetInt32(2);

                    if (!_grades.TryGetValue(spell, out var map))
                    {
                        map = new SortedDictionary<int, int>();
                        _grades[spell] = map;
                    }
                    map[grade] = level;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Sorts] Impossible de lire les niveaux de sort : {ex.Message}");
            }
        }

        /// <summary>
        /// Las parejas, de spell_variants.json. Se descartan las que el propio cliente marca con
        /// "[!]" en el nombre, que son las que no están en el juego.
        /// </summary>
        private static void LoadPairs()
        {
            string path = Paths.SpellVariantsJson;
            if (!File.Exists(path))
            {
                Console.WriteLine($"[Sorts] {Path.GetFileName(path)} manquant : sans lui on ne sait pas " +
                                  "quels sorts vont par paire et la barre reste vide.");
                return;
            }

            var names = SpellNames();
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("references", out var references) ||
                    !references.TryGetProperty("RefIds", out var refIds))
                {
                    Console.WriteLine("[Sorts] spell_variants.json n'a pas le bloc references.");
                    return;
                }

                var retires = LireLesRetires();
                var aGagner = LireLesAGagner();
                foreach (var entry in refIds.EnumerateArray())
                {
                    if (!entry.TryGetProperty("data", out var data) ||
                        data.ValueKind != JsonValueKind.Object) continue;
                    if (!data.TryGetProperty("id", out var id) ||
                        !data.TryGetProperty("breedId", out var breed) ||
                        !data.TryGetProperty("spellIds", out var spellIds) ||
                        !spellIds.TryGetProperty("Array", out var array)) continue;

                    var ids = new List<int>();
                    foreach (var value in array.EnumerateArray())
                    {
                        if (value.TryGetInt32(out int spell)) ids.Add(spell);
                    }
                    if (ids.Count != 2) continue;

                    if (Unreleased(names, ids[0]) || Unreleased(names, ids[1])) continue;
                    if (retires.Contains(ids[0]) || retires.Contains(ids[1])) continue;

                    var pair = new Pair
                    {
                        Id = id.GetInt32(),
                        BreedId = breed.GetInt32(),
                        Base = ids[0],
                        Variant = ids[1],
                    };
                    _pairsById[pair.Id] = pair;

                    if (pair.BreedId == CommonBreed)
                    {
                        _common.Add(pair);
                        if (aGagner.Contains(pair.Base) || aGagner.Contains(pair.Variant)) _aGagner.Add(pair.Id);
                    }
                    else
                    {
                        if (!_pairsByBreed.TryGetValue(pair.BreedId, out var list))
                        {
                            list = new List<Pair>();
                            _pairsByBreed[pair.BreedId] = list;
                        }
                        list.Add(pair);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Sorts] Impossible de lire {Path.GetFileName(path)} : {ex.Message}");
            }
        }

        private static bool Unreleased(Dictionary<int, string> names, int spellId)
            => names.TryGetValue(spellId, out string? name) && name.StartsWith("[!]", StringComparison.Ordinal);

        /// <summary>
        /// Les sorts communs retirés du jeu (étape D1a-38, choix du 31/10/2026) :
        /// <c>datos/sorts_communs_retires.json</c>. Une paire retirée n'est plus donnée à personne,
        /// ne peut plus se choisir, et sort de la barre. Sans le fichier, rien n'est retiré.
        /// </summary>
        internal static HashSet<int> LireLesRetires()
        {
            var retires = new HashSet<int>();
            string fichier = Path.Combine(Astresang.Launcher.Paths.Root, "datos", "sorts_communs_retires.json");
            if (!File.Exists(fichier)) return retires;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
                foreach (var sort in doc.RootElement.GetProperty("retires").EnumerateArray())
                    retires.Add(sort.GetProperty("base").GetInt32());
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IOException)
            {
                Console.WriteLine($"[Sorts] sorts_communs_retires.json illisible, rien n'est retiré : {ex.Message}");
                retires.Clear();
            }
            return retires;
        }

        /// <summary>
        /// Les sorts communs qui se gagnent comme à l'officiel (étape D1b-244, DV.190) :
        /// <c>datos/sorts_communs_a_gagner.json</c>. Sans le fichier, ces paires restent données à
        /// tous (comportement d'avant). Un sort aussi retiré reste retiré.
        /// </summary>
        internal static HashSet<int> LireLesAGagner()
        {
            var bases = new HashSet<int>();
            string fichier = Path.Combine(Astresang.Launcher.Paths.Root, "datos", "sorts_communs_a_gagner.json");
            if (!File.Exists(fichier)) return bases;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
                foreach (var sort in doc.RootElement.GetProperty("a_gagner").EnumerateArray())
                    bases.Add(sort.GetProperty("base").GetInt32());
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IOException)
            {
                Console.WriteLine($"[Sorts] sorts_communs_a_gagner.json illisible, ces sorts restent donnés : {ex.Message}");
                bases.Clear();
            }
            return bases;
        }

        /// <summary>Cette paire se gagne-t-elle (étape D1b-244) ?</summary>
        public static bool SeGagne(Pair pair) { Ensure(); return _aGagner.Contains(pair.Id); }

        /// <summary>
        /// La paire est-elle au personnage : toujours, sauf une paire à gagner que ni sa base ni sa
        /// variante n'a été apprise (clé de <see cref="CleDeSortAppris"/>).
        /// </summary>
        public static bool EstOuverte(Pair pair, IReadOnlyDictionary<int, int>? chosen)
        {
            if (!SeGagne(pair)) return true;
            return chosen != null && (chosen.ContainsKey(CleDeSortAppris(pair.Base)) || chosen.ContainsKey(CleDeSortAppris(pair.Variant)));
        }

        private static Dictionary<int, string> SpellNames()
        {
            var names = new Dictionary<int, string>();
            try
            {
                using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
                connection.Open();
                var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT s.Id, t.Text FROM Spells s JOIN Translations t ON t.Key = CAST(s.NameId AS TEXT);";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(1)) names[reader.GetInt32(0)] = reader.GetString(1);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Sorts] Impossible de lire les noms de sorts : {ex.Message}");
            }
            return names;
        }

        /// <summary>
        /// La clé d'un sort appris auprès d'un PNJ parmi les choix du personnage : l'opposé de son
        /// id. Les paires ont des ids positifs, les deux ne se mélangent donc pas.
        /// </summary>
        public static int CleDeSortAppris(int spellId) => -spellId;

        /// <summary>Un hechizo que el personaje tiene, con el grado que su nivel abre.</summary>
        public readonly struct KnownSpell
        {
            public KnownSpell(int pairId, int spellId, int grade)
            {
                PairId = pairId; SpellId = spellId; Grade = grade;
            }

            public int PairId { get; }
            public int SpellId { get; }
            public int Grade { get; }
        }

        /// <summary>
        /// Los hechizos del personaje: uno por pareja, al grado más alto que su nivel alcanza.
        ///
        /// Primero las de su raza y después las comunes, que es el orden del hms de la captura.
        /// Una pareja de la que no se alcanza ningún grado no viaja: eso es lo que hace más corto
        /// el panel de un nivel 50 que el de un nivel 200.
        /// </summary>
        public static List<KnownSpell> KnownFor(int breed, int level, IReadOnlyDictionary<int, int>? chosen = null)
        {
            Ensure();
            var known = new List<KnownSpell>();

            _pairsByBreed.TryGetValue(breed, out var own);
            foreach (var pair in own ?? new List<Pair>()) Add(known, pair, level, chosen);
            foreach (var pair in _common)
            {
                // Une paire à gagner (étape D1b-244) : seulement une fois apprise.
                if (EstOuverte(pair, chosen)) Add(known, pair, level, chosen);
            }

            // Les sorts appris auprès d'un PNJ (étape D1a-53) : hors paires, à clé négative.
            if (chosen != null)
            {
                foreach (var appris in chosen)
                {
                    if (appris.Key != CleDeSortAppris(appris.Value)) continue;
                    // Le sort d'une paire (commun gagné, D1b-244) voyage déjà avec sa paire.
                    if (PairOf(appris.Value) != null) continue;
                    int grade = HighestGrade(appris.Value, level);
                    if (grade > 0) known.Add(new KnownSpell(appris.Key, appris.Value, grade));
                }
            }

            return known;
        }

        private static void Add(List<KnownSpell> into, Pair pair, int level, IReadOnlyDictionary<int, int>? chosen)
        {
            // Lo elegido manda, y si no hay nada elegido va la base. Si el nivel todavía no llega a
            // la elegida —la variante siempre pide más— viaja la otra: la pareja está abierta y el
            // personaje tiene que poder lanzar algo de ella.
            int wanted = pair.Base;
            if (chosen != null && chosen.TryGetValue(pair.Id, out int picked) && pair.Holds(picked))
            {
                wanted = picked;
            }

            int grade = HighestGrade(wanted, level);
            if (grade == 0)
            {
                wanted = wanted == pair.Base ? pair.Variant : pair.Base;
                grade = HighestGrade(wanted, level);
            }
            if (grade > 0) into.Add(new KnownSpell(pair.Id, wanted, grade));
        }

        /// <summary>El grado de este hechizo que abre este nivel, o 0 si no abre ninguno.</summary>
        public static int GradeFor(int spellId, int level) => HighestGrade(spellId, level);

        private static int HighestGrade(int spellId, int level)
        {
            Ensure();
            if (!_grades.TryGetValue(spellId, out var grades)) return 0;

            int best = 0;
            foreach (var pair in grades)
            {
                if (pair.Value <= level && pair.Key > best) best = pair.Key;
            }
            return best;
        }

        /// <summary>La pareja a la que pertenece un hechizo, o null si no es de ninguna.</summary>
        public static Pair? PairOf(int spellId)
        {
            Ensure();
            foreach (var pair in _pairsById.Values)
            {
                if (pair.Holds(spellId)) return pair;
            }
            return null;
        }
    }
}
