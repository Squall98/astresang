using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Astresang.Launcher;

namespace Astresang.World.Achievements
{
    /// <summary>
    /// What the client's achievement tables leave out (étape D1b-135), read from
    /// <c>datos/succes_supplements.json</c>.
    /// </summary>
    /// <remarks>
    /// The client 3.6.10.11 names 322 objectives it does not ship: levels, zones to discover, the
    /// dopeuls. Its own achievement window still says what they ask, in the achievement's description,
    /// so the file holds that sentence next to the criterion it ties to the client's ids by exact name.
    /// An objective the file does not know stays absent, and its achievement refused.
    ///
    /// It also holds the visibility criterion of the categories: the 754 achievements of Temporis
    /// (<c>SC=5</c>) are not shown on a classic server and must not be earned on one.
    /// </remarks>
    public sealed class AchievementSupplement
    {
        public const string FileName = "succes_supplements.json";

        private readonly Dictionary<int, string> _visibility = new Dictionary<int, string>();
        private readonly Dictionary<int, (int Achievement, string Criterion)> _objectives
            = new Dictionary<int, (int, string)>();
        private readonly Dictionary<int, (int Achievement, string Was, string Criterion)> _replaced
            = new Dictionary<int, (int, string, string)>();
        private readonly HashSet<int> _itemsToObtain = new HashSet<int>();

        /// <summary>A supplement that adds nothing: the client's tables as they are.</summary>
        public static AchievementSupplement None => new AchievementSupplement();

        /// <summary>The items an <c>HD</c> term is proven to mean "obtained" for (the Dungeon Rusher shields).</summary>
        public IReadOnlyCollection<int> ItemsToObtain => _itemsToObtain;

        public int ObjectiveCount => _objectives.Count;

        /// <summary>What has to hold for a category to be shown. Empty: always shown.</summary>
        public string VisibilityOf(int categoryId)
            => _visibility.TryGetValue(categoryId, out string? criterion) ? criterion : "";

        /// <summary>The criterion of an objective the client does not ship, or null.</summary>
        public string? Missing(int achievementId, int objectiveId)
            => _objectives.TryGetValue(objectiveId, out var found) && found.Achievement == achievementId
                ? found.Criterion
                : null;

        /// <summary>
        /// The criterion that stands for one only Ankama's server could answer, proven from a capture.
        /// Only when the catalogue still says what the proof was made on.
        /// </summary>
        public string? Replaced(int achievementId, int objectiveId, string criterion)
            => _replaced.TryGetValue(objectiveId, out var found) && found.Achievement == achievementId
               && found.Was == criterion
                ? found.Criterion
                : null;

        public static AchievementSupplement Load(Action<string>? report = null, string? path = null)
        {
            var supplement = new AchievementSupplement();
            string file = path ?? Paths.Resolve(FileName);
            if (!File.Exists(file))
            {
                report?.Invoke($"{Path.GetFileName(file)} absent : les objectifs que le client ne porte pas restent refusés.");
                return supplement;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;

                foreach (var (id, row) in Entries(root, "categories"))
                {
                    supplement._visibility[id] = row.GetString() ?? "";
                }

                foreach (var (id, row) in Entries(root, "objectifs"))
                {
                    supplement._objectives[id] = (row.GetProperty("succes").GetInt32(),
                                                  row.GetProperty("critere").GetString() ?? "");
                }

                foreach (var (id, row) in Entries(root, "remplaces"))
                {
                    supplement._replaced[id] = (row.GetProperty("succes").GetInt32(),
                                                row.GetProperty("avant").GetString() ?? "",
                                                row.GetProperty("critere").GetString() ?? "");
                }

                if (root.TryGetProperty("objets_a_obtenir", out var items))
                {
                    foreach (var item in items.EnumerateArray()) supplement._itemsToObtain.Add(item.GetInt32());
                }
            }
            catch (Exception ex)
            {
                // All or nothing: half a file would hide Temporis' categories and not the others.
                report?.Invoke($"{Path.GetFileName(file)} illisible ({ex.Message}) : ignoré en entier.");
                return new AchievementSupplement();
            }

            return supplement;
        }

        private static IEnumerable<(int Id, JsonElement Row)> Entries(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var table)) yield break;
            foreach (var entry in table.EnumerateObject())
            {
                if (int.TryParse(entry.Name, out int id)) yield return (id, entry.Value);
            }
        }
    }
}
