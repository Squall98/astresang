using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Astresang.Launcher;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Étape D1b-236 : les salles annexes des donjons (datos\salles_annexes.json), hors du parcours linéaire
    /// (DungeonRooms) : les 4 salles thématiques du Kolosso, les 4 salles royales du Clos des Blops. Leurs
    /// monstres sont posés (MobSpawnManager.SallesDuClient) ; une salle peut dire où mène sa victoire
    /// (« apres_victoire » : les salles royales mènent à la Sixième salle, la sortie du Clos).
    /// </summary>
    public static class SallesAnnexes
    {
        public const string Fichier = "salles_annexes.json";

        public sealed record Salle(long Carte, int Donjon, long ApresVictoire);

        private static Dictionary<long, Salle>? _salles;
        private static readonly object _verrou = new();

        public static IReadOnlyDictionary<long, Salle> Toutes
        {
            get
            {
                lock (_verrou)
                {
                    return _salles ??= Lire(Paths.Resolve(Fichier));
                }
            }
        }

        /// <summary>La carte où mène une victoire dans cette salle annexe, ou 0.</summary>
        public static long ApresVictoire(long carte)
            => Toutes.TryGetValue(carte, out var s) ? s.ApresVictoire : 0;

        internal static Dictionary<long, Salle> Lire(string chemin)
        {
            var salles = new Dictionary<long, Salle>();
            try
            {
                if (!File.Exists(chemin)) return salles;
                using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                if (!doc.RootElement.TryGetProperty("salles", out var liste)) return salles;
                foreach (var s in liste.EnumerateArray())
                {
                    if (!s.TryGetProperty("carte", out var c) || !c.TryGetInt64(out long carte)) continue;
                    int donjon = s.TryGetProperty("donjon", out var d) && d.TryGetInt32(out int dj) ? dj : 0;
                    long apres = s.TryGetProperty("apres_victoire", out var a) && a.TryGetInt64(out long av) ? av : 0;
                    salles[carte] = new Salle(carte, donjon, apres);
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                Console.WriteLine($"[Donjon] {Fichier} illisible : {ex.Message}");
            }
            return salles;
        }
    }
}
