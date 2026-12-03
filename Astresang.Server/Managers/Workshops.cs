using Astresang.Launcher;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// The workshop stations of the world: the oven, the anvil, the sewing machine, the magus
    /// tables. Recognised by their graphic, the way <see cref="Resources"/> recognises a wheat.
    /// </summary>
    /// <remarks>
    /// The client knows where each element stands and what it looks like; its type and its skills
    /// come from the server, in the jss. tools/extract_workshops.py crosses every capture with the
    /// client's element dump and writes, per graphic, the type and the craft skills its element
    /// offers. One graphic can offer several: the forgemagus table of Bonta (49506) declares
    /// Forjamagiar, Escultomaguear and Maguear escudo at once.
    ///
    /// A station is not a resource: it does not run out and it is never busy. In the alchemists'
    /// capture another player opens the same alembic while the first one still has it open, and
    /// the server announces both.
    /// </remarks>
    public static class Workshops
    {
        /// <summary>What a station graphic is.</summary>
        public sealed class Station
        {
            public int Gfx { get; init; }
            public int Type { get; init; }
            public IReadOnlyList<int> Skills { get; init; } = Array.Empty<int>();

            /// <summary>jss, use, pr44 or inferred: where the row came from.</summary>
            public string Source { get; init; } = "";
        }

        private static readonly Dictionary<int, Station> _byGfx = new Dictionary<int, Station>();

        /// <summary>
        /// Stations placed on one element only (étape D1b-65): "elementos" of the same file,
        /// "map:element" -> type and skills. For the quest benches, whose graphic is shared with
        /// plain decor: placing one is a line of data, never code.
        /// </summary>
        private static readonly Dictionary<(long Map, int Element), Station> _byElement = new Dictionary<(long, int), Station>();

        /// <summary>Recipe skills known to have no station yet (datos/etablis_quete.json), with why.</summary>
        private static readonly Dictionary<int, string> _unplaced = new Dictionary<int, string>();

        /// <summary>Name of the catalogue of the benches nobody has placed yet.</summary>
        public const string UnplacedFile = "etablis_quete.json";

        /// <summary>The artisans' book: graphic -> (type, skill). "Consultar", skill 170.</summary>
        private static readonly Dictionary<int, (int Type, int Skill)> _books = new Dictionary<int, (int, int)>();

        /// <summary>Which jobs the book of each map opens.</summary>
        private static readonly Dictionary<long, IReadOnlyList<int>> _bookJobs = new Dictionary<long, IReadOnlyList<int>>();

        /// <summary>"Consultar": the skill of every artisans' book.</summary>
        public const int BookSkill = 170;

        public static int Count => _byGfx.Count;
        public static int PlacedCount => _byElement.Count;
        public static IReadOnlyDictionary<int, string> Unplaced => _unplaced;
        public static int BookMaps => _bookJobs.Count;

        public static void Initialize()
        {
            _byGfx.Clear();
            _books.Clear();
            _bookJobs.Clear();
            _byElement.Clear();
            _unplaced.Clear();
            LoadUnplaced(Paths.Resolve(UnplacedFile));
            string path = Paths.WorkshopsJson;
            if (!File.Exists(path))
            {
                Console.WriteLine($"[Ateliers] {Path.GetFileName(path)} manque ; aucun atelier ne peut " +
                                  "servir. Le générer avec tools/extract_workshops.py.");
                return;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("graficos", out var list)) return;
                foreach (var entry in list.EnumerateObject())
                {
                    if (!int.TryParse(entry.Name, out int gfx)) continue;
                    var skills = new List<int>();
                    foreach (var s in entry.Value.GetProperty("habilidades").EnumerateArray())
                        skills.Add(s.GetInt32());
                    _byGfx[gfx] = new Station
                    {
                        Gfx = gfx,
                        Type = entry.Value.GetProperty("tipo").GetInt32(),
                        Skills = skills,
                        Source = entry.Value.TryGetProperty("fuente", out var f) ? f.GetString() ?? "" : "",
                    };
                }
                if (doc.RootElement.TryGetProperty("libros", out var books))
                {
                    foreach (var entry in books.GetProperty("graficos").EnumerateObject())
                    {
                        if (int.TryParse(entry.Name, out int gfx))
                            _books[gfx] = (entry.Value.GetProperty("tipo").GetInt32(), entry.Value.GetProperty("habilidad").GetInt32());
                    }
                    foreach (var entry in books.GetProperty("mapas").EnumerateObject())
                    {
                        if (!long.TryParse(entry.Name, out long mapId)) continue;
                        var jobs = new List<int>();
                        foreach (var j in entry.Value.EnumerateArray()) jobs.Add(j.GetInt32());
                        _bookJobs[mapId] = jobs;
                    }
                }
                if (doc.RootElement.TryGetProperty("elementos", out var placed)) LoadPlaced(placed);
                Console.WriteLine($"[Ateliers] {_byGfx.Count} graphismes d'ateliers, {_byElement.Count} ateliers placés, " +
                                  $"livres sur {_bookJobs.Count} cartes.");
                ReportSkillsWithoutStation();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Ateliers] Impossible de lire {Path.GetFileName(path)} : {ex.Message}");
            }
        }

        /// <summary>The station a graphic is, if it is one.</summary>
        public static bool TryGet(int gfx, out Station station) => _byGfx.TryGetValue(gfx, out station!);

        /// <summary>The stations standing on a map, with the element each one is.</summary>
        public static IEnumerable<(Interactives.Element Element, Station Station)> On(long mapId)
        {
            foreach (var element in Interactives.ElementsOf(mapId))
            {
                // A placed station wins over its graphic: that element is the bench.
                if (_byElement.TryGetValue((mapId, element.Id), out var placed)) yield return (element, placed);
                else if (_byGfx.TryGetValue(element.Gfx, out var station)) yield return (element, station);
            }
        }

        /// <summary>The station placed on this very element, if any.</summary>
        public static bool TryGetPlaced(long mapId, int elementId, out Station station)
            => _byElement.TryGetValue((mapId, elementId), out station!);

        /// <summary>"elementos": "map:element" -> { tipo, habilidades, fuente }.</summary>
        internal static void LoadPlaced(JsonElement placed)
        {
            foreach (var entry in placed.EnumerateObject())
            {
                string[] parts = entry.Name.Split(':');
                if (parts.Length != 2 || !long.TryParse(parts[0], out long map) || !int.TryParse(parts[1], out int element))
                    continue;
                var skills = new List<int>();
                foreach (var s in entry.Value.GetProperty("habilidades").EnumerateArray()) skills.Add(s.GetInt32());
                _byElement[(map, element)] = new Station
                {
                    Type = entry.Value.TryGetProperty("tipo", out var t) ? t.GetInt32() : -1,
                    Skills = skills,
                    Source = entry.Value.TryGetProperty("fuente", out var f) ? f.GetString() ?? "" : "",
                };
            }
        }

        /// <summary>
        /// datos/etablis_quete.json: "competences" -> { raison, ... } (benches nobody has found),
        /// and "etablis" -> "map:element" -> { tipo, habilidades, fuente } (benches found in the
        /// client's own data, étape D1b-69), read like "elementos" of the workshops file.
        /// </summary>
        internal static void LoadUnplaced(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("etablis", out var found)) LoadPlaced(found);
                if (!doc.RootElement.TryGetProperty("competences", out var list)) return;
                foreach (var entry in list.EnumerateObject())
                {
                    if (!int.TryParse(entry.Name, out int skill)) continue;
                    _unplaced[skill] = entry.Value.TryGetProperty("raison", out var r) ? r.GetString() ?? "" : "";
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Ateliers] Impossible de lire {Path.GetFileName(path)} : {ex.Message}");
            }
        }

        /// <summary>Every skill some station (by graphic or placed) offers.</summary>
        public static HashSet<int> OfferedSkills()
        {
            var offered = new HashSet<int>();
            foreach (var station in _byGfx.Values) offered.UnionWith(station.Skills);
            foreach (var station in _byElement.Values) offered.UnionWith(station.Skills);
            return offered;
        }

        /// <summary>
        /// Recipe skills no station offers, split into those the catalogue already explains and
        /// those nobody knows about (a regression, or a new set of recipes).
        /// </summary>
        public static (List<int> Known, List<int> Unknown) SkillsWithoutStation(IEnumerable<int> recipeSkills)
        {
            var offered = OfferedSkills();
            var known = new List<int>();
            var unknown = new List<int>();
            foreach (int skill in new SortedSet<int>(recipeSkills))
            {
                if (offered.Contains(skill)) continue;
                if (_unplaced.ContainsKey(skill)) known.Add(skill); else unknown.Add(skill);
            }
            return (known, unknown);
        }

        private static void ReportSkillsWithoutStation()
        {
            if (RecipeManager.Count == 0) return;
            var skills = new HashSet<int>();
            foreach (var recipe in RecipeManager.All) skills.Add(recipe.SkillId);
            var (known, unknown) = SkillsWithoutStation(skills);
            int recipes = 0;
            foreach (int s in known) recipes += RecipeManager.ForSkill(s).Count;
            foreach (int s in unknown) recipes += RecipeManager.ForSkill(s).Count;
            Console.WriteLine($"[Ateliers] {known.Count + unknown.Count} compétences de recette sans atelier ({recipes} recettes), " +
                              $"{known.Count} listées dans {UnplacedFile}" +
                              (unknown.Count > 0 ? $" ; NON listées : {string.Join(", ", unknown)}." : "."));
        }

        /// <summary>The artisans' books standing on a map, with their type and skill.</summary>
        public static IEnumerable<(Interactives.Element Element, int Type, int Skill)> BooksOn(long mapId)
        {
            if (!_bookJobs.ContainsKey(mapId)) yield break;
            foreach (var element in Interactives.ElementsOf(mapId))
            {
                if (_books.TryGetValue(element.Gfx, out var book)) yield return (element, book.Type, book.Skill);
            }
        }

        /// <summary>The jobs whose directory the book of this map opens.</summary>
        public static IReadOnlyList<int> BookJobsOn(long mapId)
            => _bookJobs.TryGetValue(mapId, out var jobs) ? jobs : Array.Empty<int>();

        /// <summary>For tests: a station graphic declared by hand.</summary>
        internal static void Declare(int gfx, int type, params int[] skills)
            => _byGfx[gfx] = new Station { Gfx = gfx, Type = type, Skills = skills, Source = "test" };

        /// <summary>For tests: a station placed by hand on one element.</summary>
        internal static void DeclarePlaced(long mapId, int elementId, int type, params int[] skills)
            => _byElement[(mapId, elementId)] = new Station { Type = type, Skills = skills, Source = "test" };

        /// <summary>For tests: forget the placed stations and the catalogue.</summary>
        internal static void ResetPlaced() { _byElement.Clear(); _unplaced.Clear(); }
    }
}
