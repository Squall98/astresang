using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;

namespace Astresang.Server.Managers
{
    /// <summary>Branches d'invocation en zone dont le ciblage figure dans les scripts liés du client.</summary>
    internal static class InvocationsEnZone
    {
        private sealed record Regle(int Sort, int SortEnchaine, int GradeCaseVide);
        private static readonly Lazy<Regle[]> Regles = new(Charger);

        internal static bool EstBrancheCaseVide(int sort, SpellEffect effet)
            => Regles.Value.Any(regle => regle.Sort == sort && regle.SortEnchaine == effet.DiceNum
                && regle.GradeCaseVide == effet.DiceSide);

        internal static bool EstSortEnchaine(int sort)
            => Regles.Value.Any(regle => regle.SortEnchaine == sort);

        private static Regle[] Charger()
        {
            string chemin = Paths.Resolve("invocations_en_zone.json");
            return File.Exists(chemin)
                ? JsonSerializer.Deserialize<Regle[]>(File.ReadAllText(chemin)) ?? Array.Empty<Regle>()
                : Array.Empty<Regle>();
        }
    }
}
