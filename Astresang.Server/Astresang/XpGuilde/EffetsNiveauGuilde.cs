using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.XpGuilde
{
    /// <summary>
    /// Ce que le niveau de la guilde donne à ses membres (étape D1b-73), d'après les récompenses de
    /// niveau du client 3.6.10.11 (<c>GuildLevelRewards</c>) : « 1000 Pods » au niveau 5, « 2000 Pods »
    /// au 12, « 3000 Pods » au 19 (« Augmente les pods de tous les membres de la guilde » ; le bonus
    /// du plus haut palier atteint, pas la somme). Les onglets du coffre (niveaux 3, 7, 11) sont dans
    /// <c>CoffreGuilde.NiveauxCoffre</c> ; le hall, les marchands et l'entraînement n'existent pas encore.
    ///
    /// Réglage <c>guilde_xp.pods</c> : « niveau:pods » séparés par des virgules (vide : aucun bonus).
    /// Ajouté au poids maximal du personnage par <see cref="PodsPersonnage"/>, le seul calcul des
    /// pods du serveur (étape D1b-86).
    /// </summary>
    public static class EffetsNiveauGuilde
    {
        public const string ReglagePods = "guilde_xp.pods";
        public const string PodsOfficiels = "5:1000,12:2000,19:3000";

        /// <summary>Lit « 5:1000,12:2000 » (couples faux ignorés), rangé par niveau.</summary>
        public static List<(int Niveau, long Pods)> Lire(string? texte)
        {
            var sortie = new List<(int, long)>();
            foreach (var morceau in (texte ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var p = morceau.Split(':', StringSplitOptions.TrimEntries);
                if (p.Length == 2
                    && int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 1
                    && long.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long pods) && pods >= 0)
                    sortie.Add((n, pods));
            }
            return sortie.OrderBy(x => x.Item1).ToList();
        }

        /// <summary>Le bonus de pods d'une guilde de ce niveau (celui du plus haut palier atteint).</summary>
        public static long BonusPods(int niveau, string? reglage = null)
        {
            long bonus = 0;
            foreach (var (n, pods) in Lire(reglage ?? Valeur()))
                if (niveau >= n) bonus = pods;
            return bonus;
        }

        /// <summary>Le bonus de pods de ce personnage (0 sans guilde).</summary>
        public static long BonusPodsDe(long personnage)
        {
            try
            {
                var g = GuildStore.GuildOf(personnage);
                return g == null ? 0 : BonusPods(g.Level);
            }
            catch
            {
                return 0;
            }
        }

        private static string Valeur()
        {
            try { return ReglagesServeur.Valeur(ReglagePods); }
            catch { return PodsOfficiels; }
        }
    }

    /// <summary>Le réglage des pods donnés par le niveau de guilde (étape D1b-73).</summary>
    internal sealed class ReglagesEffetsNiveauGuilde : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Texte(EffetsNiveauGuilde.ReglagePods, ReglagesXpGuilde.Module,
                "Pods donnés à tous les membres selon le niveau de la guilde, « niveau:pods » (officiel : 5:1000,12:2000,19:3000 ; le plus haut palier atteint compte).",
                EffetsNiveauGuilde.PodsOfficiels);
        }
    }
}
