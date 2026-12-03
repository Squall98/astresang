using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Étape D1b-235 : les PNJ d'objectif que le monde ne pose nulle part et dont l'objectif ne porte pas la carte,
    /// avec les cartes où ils apparaissent pour qui a l'étape en main (<c>datos/pnj_d_objectif.json</c>).
    /// </summary>
    /// <remarks>
    /// Les 376 Mérydes de l'Almanax : « Aller voir Lucyvan » n'a que des coordonnées ([-4,-24], le sanctuaire) ; le
    /// Méryde du jour apparaît dans la salle de la saison après la prière à l'autel (<see cref="Regle.Apres"/>, l'objectif
    /// « Prier devant l'autel… » de la même étape). Chaque ligne dit sa source.
    /// </remarks>
    public static class PnjsDObjectif
    {
        /// <param name="MemeSiPose">Étape D1b-235 (lot 14) : « meme_si_pose » : le PNJ est posé ailleurs dans le monde, mais
        /// la quête le fait venir sur ces cartes (la garde-chasse 7699 de 2531 et 2535, Ziho 789 de 1466) ; sans lui, une
        /// règle ne vaut que pour un PNJ posé nulle part.</param>
        public sealed record Regle(int Npc, HashSet<long> Cartes, int Apres, string Pourquoi, bool MemeSiPose = false);

        /// <summary>
        /// Étape D1b-235 (lot 14) : ce PNJ, posé ailleurs, apparaît-il quand même sur cette carte pour qui a l'objectif en
        /// main ? Seulement si sa règle le dit (<see cref="Regle.MemeSiPose"/>) et nomme la carte.
        /// </summary>
        public static bool VientMemeSiPose(int npc, long carte) => Of(npc) is { MemeSiPose: true } r && r.Cartes.Contains(carte);

        internal const string Fichier = "pnj_d_objectif.json";
        private static Dictionary<int, Regle>? _regles;

        public static Regle? Of(int npc) => Regles().TryGetValue(npc, out var r) ? r : null;

        public static int Count => Regles().Count;

        internal static void Recharger(string? chemin = null) => _regles = Lire(chemin);

        private static Dictionary<int, Regle> Regles() => _regles ??= Lire(null);

        private static Dictionary<int, Regle> Lire(string? chemin)
        {
            var regles = new Dictionary<int, Regle>();
            chemin ??= Path.Combine(Astresang.Launcher.Paths.Root, "datos", Fichier);
            if (!File.Exists(chemin)) return regles;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                if (!doc.RootElement.TryGetProperty("pnj", out var lignes) || lignes.ValueKind != JsonValueKind.Array) return regles;
                foreach (var l in lignes.EnumerateArray())
                {
                    int npc = l.TryGetProperty("npc", out var n) && n.TryGetInt32(out int v) ? v : 0;
                    if (npc == 0 || !l.TryGetProperty("cartes", out var c) || c.ValueKind != JsonValueKind.Array) continue;
                    var cartes = new HashSet<long>();
                    foreach (var x in c.EnumerateArray()) if (x.TryGetInt64(out long m)) cartes.Add(m);
                    int apres = l.TryGetProperty("apres", out var a) && a.TryGetInt32(out int av) ? av : 0;
                    string pourquoi = l.TryGetProperty("pourquoi", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
                    bool memeSiPose = l.TryGetProperty("meme_si_pose", out var msp) && msp.ValueKind == JsonValueKind.True;
                    regles[npc] = new Regle(npc, cartes, apres, pourquoi, memeSiPose);
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                Console.WriteLine($"[Quêtes] {Fichier} illisible : {ex.Message}");
            }
            return regles;
        }
    }
}
