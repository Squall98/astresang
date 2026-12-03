using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Les tables infinitedream* du client 3.6.10.11 (étape D1b-283) : les intensités, les récompenses
    /// et les épreuves des Songes, lues dans <c>datos\songes_3.6.10.11.json</c>.
    /// </summary>
    /// <remarks>
    /// Le fichier est fabriqué par <c>developpement\D1b-283-…\essais\scripts\faire_songes_json.py</c> depuis
    /// les bundles <c>data_assets_infinitedream*dataroot</c>. Ce que le client ne donne pas :
    ///   - la valeur des effets (le typetree des actions n'en porte pas) : <c>valeurs</c> garde celles des
    ///     captures, et une valeur absente vaut 1 (supposée) ;
    ///   - les actions 14, 17, 38 et 156, absentes de la table des actions : déduites des noms des
    ///     récompenses qui les portent (point de rêve, Sable de Draconiros, Tempête astrale, niveau de songeur).
    /// Sans le fichier, rien ne casse : chaque lecture rend null et l'appelant garde sa valeur mesurée.
    /// </remarks>
    public static class DreamTables
    {
        /// <summary>Une ligne d'InfiniteDreamIntensities.</summary>
        public sealed record Intensity(int Level, string Name, int NameKey, int Fragments, int XpBonus,
                                       int DropBonus, int StartingPoints, int Sands, bool Legendary);

        /// <summary>Une ligne d'InfiniteDreamRewards, ses actions dépliées.</summary>
        public sealed record RewardRow(int Id, string Name, IReadOnlyList<int> Effects, int Points, int Sands,
                                       int Storms, int DreamerLevels);

        /// <summary>Une ligne d'InfiniteDreamTrials.</summary>
        public sealed record Trial(int Id, string Name, string Description, string Seed, int Achievement,
                                   int Intensity);

        private sealed class Contenu
        {
            public Dictionary<int, Intensity> Intensites { get; } = new();
            public Dictionary<int, RewardRow> Recompenses { get; } = new();
            public List<Trial> Epreuves { get; } = new();
            public Dictionary<(int Recompense, int Effet), int> Valeurs { get; } = new();
        }

        /// <summary>Le fichier lu par défaut.</summary>
        public static string Fichier => Path.Combine(Astresang.Launcher.Paths.Root, "datos", "songes_3.6.10.11.json");

        private static Lazy<Contenu> _contenu = new(() => Lire(Fichier));

        /// <summary>Pour les tests : relit les tables depuis un autre fichier (null : celui par défaut).</summary>
        internal static void Recharger(string? fichier = null)
        {
            string chemin = fichier ?? Fichier;
            _contenu = new Lazy<Contenu>(() => Lire(chemin));
        }

        /// <summary>Si les tables du client sont là.</summary>
        public static bool Chargees => _contenu.Value.Intensites.Count > 0;

        public static Intensity? IntensityOf(int level)
            => _contenu.Value.Intensites.TryGetValue(level, out var i) ? i : null;

        public static RewardRow? Reward(int id)
            => _contenu.Value.Recompenses.TryGetValue(id, out var r) ? r : null;

        public static IReadOnlyList<Trial> Trials => _contenu.Value.Epreuves;

        /// <summary>L'épreuve d'une graine (« FONSOCAC »…), sans tenir compte de la casse ; null sinon.</summary>
        public static Trial? TrialBySeed(string? seed)
            => string.IsNullOrWhiteSpace(seed)
                ? null
                : _contenu.Value.Epreuves.FirstOrDefault(t => string.Equals(t.Seed, seed.Trim(), StringComparison.OrdinalIgnoreCase));

        public static Trial? TrialById(int id) => _contenu.Value.Epreuves.FirstOrDefault(t => t.Id == id);

        /// <summary>La valeur d'un effet d'une récompense : mesurée, sinon null.</summary>
        public static int? MeasuredValue(int reward, int effect)
            => _contenu.Value.Valeurs.TryGetValue((reward, effect), out int v) ? v : null;

        /// <summary>Les bribes de rêve d'une fin de songe à cette intensité ; 0 sans table.</summary>
        public static int FragmentsOf(int level) => IntensityOf(level)?.Fragments ?? 0;

        private static Contenu Lire(string fichier)
        {
            var c = new Contenu();
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
                var root = doc.RootElement;

                foreach (var e in root.GetProperty("intensites").EnumerateArray())
                {
                    var i = new Intensity(e.GetProperty("intensite").GetInt32(), Str(e, "nom"), Int(e, "cleNom"),
                                          Int(e, "bribes"), Int(e, "bonusXp"), Int(e, "bonusButin"),
                                          Int(e, "pointsDeDepart"), Int(e, "sables"), Int(e, "legendaire") != 0);
                    c.Intensites[i.Level] = i;
                }

                foreach (var e in root.GetProperty("recompenses").EnumerateArray())
                {
                    var effets = e.GetProperty("effets").EnumerateArray().Select(x => x.GetInt32()).ToList();
                    var r = new RewardRow(Int(e, "id"), Str(e, "nom"), effets, Int(e, "points"), Int(e, "sables"),
                                          Int(e, "tempetes"), Int(e, "niveaux"));
                    c.Recompenses[r.Id] = r;
                }

                foreach (var e in root.GetProperty("epreuves").EnumerateArray())
                    c.Epreuves.Add(new Trial(Int(e, "id"), Str(e, "nom"), Str(e, "description"), Str(e, "graine"),
                                             Int(e, "succes"), Int(e, "intensite")));

                if (root.TryGetProperty("valeurs", out var valeurs))
                    foreach (var parRecompense in valeurs.EnumerateObject())
                        foreach (var parEffet in parRecompense.Value.EnumerateObject())
                            c.Valeurs[(int.Parse(parRecompense.Name), int.Parse(parEffet.Name))] = parEffet.Value.GetInt32();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                           or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                Console.WriteLine($"[Songes] Tables du client illisibles ({Path.GetFileName(fichier)}) : {ex.Message}");
                return new Contenu();
            }
            return c;
        }

        private static int Int(JsonElement e, string nom)
            => e.TryGetProperty(nom, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

        private static string Str(JsonElement e, string nom)
            => e.TryGetProperty(nom, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    }
}
