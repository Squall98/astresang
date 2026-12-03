using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// La taille maximale des groupes de monstres par sous-zone (étape D1b-182, décision DV.164).
    /// </summary>
    /// <remarks>
    /// Les groupes de la base et ceux tirés au hasard vont de 1 à 8 monstres à parts égales partout, y
    /// compris au premier combat d'Incarnam : ce n'est pas une mesure du jeu officiel. Le plafond se
    /// lit dans <c>content/monsters/plafond-groupes.json</c> : une liste de zones, chacune avec ses
    /// sous-zones et sa taille maximale. Une sous-zone absente de la liste, ou un fichier absent, vide
    /// ou illisible, garde l'ancien comportement (aucun plafond).
    /// </remarks>
    internal sealed class PlafondGroupes
    {
        public const string AuthoredFile = "monsters/plafond-groupes.json";

        /// <summary>Aucun plafond nulle part : l'ancien comportement.</summary>
        public static readonly PlafondGroupes Aucun = new(new Dictionary<int, int>());

        private readonly Dictionary<int, int> _parSousZone;

        private PlafondGroupes(Dictionary<int, int> parSousZone) => _parSousZone = parSousZone;

        /// <summary>Les sous-zones plafonnées, pour aller chercher leurs cartes.</summary>
        public IReadOnlyCollection<int> SousZones => _parSousZone.Keys;

        public bool EstVide => _parSousZone.Count == 0;

        /// <summary>La taille maximale d'un groupe dans cette sous-zone ; 0 = aucun plafond.</summary>
        public int TailleMax(int sousZone) => _parSousZone.TryGetValue(sousZone, out var t) ? t : 0;

        /// <summary>Construit depuis des paires sous-zone → taille (tests, ou lecture déjà faite).</summary>
        public static PlafondGroupes De(IEnumerable<KeyValuePair<int, int>> paires)
        {
            var d = new Dictionary<int, int>();
            foreach (var (zone, taille) in paires)
                if (taille >= 1) d[zone] = Math.Min(taille, MobSpawnManager.DungeonGroupSize);
            return new PlafondGroupes(d);
        }

        /// <summary>Lit le fichier ; tout défaut de lecture donne « aucun plafond », dit au journal.</summary>
        public static PlafondGroupes Lire(string chemin, Action<string>? journal = null)
        {
            try
            {
                if (!File.Exists(chemin)) return Aucun;
                using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                var paires = new List<KeyValuePair<int, int>>();
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("plafonds", out var liste) &&
                    liste.ValueKind == JsonValueKind.Array)
                {
                    foreach (var zone in liste.EnumerateArray())
                    {
                        if (!zone.TryGetProperty("taille_max", out var t) || t.ValueKind != JsonValueKind.Number) continue;
                        if (!zone.TryGetProperty("sous_zones", out var sz) || sz.ValueKind != JsonValueKind.Array) continue;
                        foreach (var s in sz.EnumerateArray())
                            if (s.ValueKind == JsonValueKind.Number)
                                paires.Add(new KeyValuePair<int, int>(s.GetInt32(), t.GetInt32()));
                    }
                }
                return De(paires);
            }
            catch (Exception ex)
            {
                journal?.Invoke($"[Apparition des monstres] Plafond des groupes illisible ({AuthoredFile}) : {ex.Message} ; aucun plafond appliqué.");
                return Aucun;
            }
        }
    }
}
