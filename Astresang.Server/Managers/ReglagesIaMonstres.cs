using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Réglages du choix de la cible (étape D1a-29) : les boss qui visent exprès les dresseurs
    /// (décision MA.18 : aucun au départ, un interrupteur par boss) et les états qui provoquent
    /// (décision S10.17 : Rogne de l'Ouginak).
    /// </summary>
    internal sealed class ReglagesIaMonstres : IDeclareReglages
    {
        public const string BossVisentLeDresseur = "ia.boss_visent_dresseur";
        public const string EtatsDeProvocation = "ia.etats_provocation";

        public IEnumerable<Reglage> Declarer()
        {
            yield return ListeDeNombres(BossVisentLeDresseur,
                "Boss qui visent les dresseurs avant tout le monde : leurs numéros de monstre, séparés par " +
                "des virgules. Le panel en fera un interrupteur par boss (aucun au départ).", "");

            yield return ListeDeNombres(EtatsDeProvocation,
                "États qui attirent les coups des monstres sur celui qui les porte (4146 : Rogne de l'Ouginak).",
                MonsterTactics.RogneState.ToString(CultureInfo.InvariantCulture));
        }

        private static Reglage ListeDeNombres(string cle, string libelle, string defaut)
            => Reglage.Texte(cle, "IA des monstres", libelle, defaut) with
            {
                Verifier = Normaliser,
                Attendu = "des numéros séparés par des virgules, ou rien",
            };

        /// <summary>« 12, 7,7 » devient « 7,12 » ; ce qui n'est pas une liste de numéros : null.</summary>
        internal static string? Normaliser(string texte)
        {
            var nombres = new SortedSet<int>();
            foreach (var morceau in texte.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(morceau, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return null;
                nombres.Add(n);
            }
            return string.Join(",", nombres);
        }

        private static HashSet<int> Lire(string cle)
            => (Normaliser(ReglagesServeur.Valeur(cle)) ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(n => int.Parse(n, CultureInfo.InvariantCulture))
                .ToHashSet();

        /// <summary>Si ce monstre a son interrupteur allumé.</summary>
        public static bool ViseLeDresseur(int monstre) => monstre != 0 && Lire(BossVisentLeDresseur).Contains(monstre);

        public static IReadOnlyCollection<int> EtatsQuiProvoquent() => Lire(EtatsDeProvocation);
    }
}
