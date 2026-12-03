using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Familiers
{
    /// <summary>
    /// L'XP des familiers (étape D1b-10, décision S5.34) : le joueur choisit la part de son XP de
    /// combat qu'il donne au familier qu'il porte (<c>.xpfamilier 30</c>) ; elle est retirée de son
    /// gain et fait monter le familier, du niveau 0 au niveau 100, comme dans Dofus 3.
    /// </summary>
    /// <remarks>
    /// Dofus 3 (client 3.6.10.11) : familiers (type 18) et montiliers (type 121) sont des objets
    /// évolutifs de type 1 (<c>EvolutiveItemTypesDataRoot</c> : niveau 0 à 100, table d'XP), et chaque
    /// bonus a sa progression par niveau (<c>EvolutiveEffectsDataRoot</c>) : 7 puissance au départ
    /// puis 0,63 par niveau sur 100 niveaux donne les 70 du modèle. Officiellement le familier monte
    /// en mangeant ; chez nous il monte avec l'XP de combat (S5.34). Le niveau et l'XP voyagent dans
    /// l'objet (effets 2821 « niveau » et 2819 « Expérience »). Données : <see cref="DonneesFamiliers"/>.
    /// </remarks>
    internal sealed class ReglagesFamiliers : IDeclareReglages
    {
        public const string Module = "Familiers : XP";
        public const string Actif = "familiers_xp.actif";
        public const string PourcentMax = "familiers_xp.pourcent_max";
        public const string Ratio = "familiers_xp.ratio_pourcent";
        public const string Nourriture = "familiers_xp.nourriture";
        /// <summary>Le niveau d'un familier obtenu en jeu (étape D1b-68, décisions S5.34 et DV.105).</summary>
        public const string NiveauDepart = "familiers.niveau_depart";
        /// <summary>Les familiers identiques s'empilent dans le sac (étape D1b-75 : non au départ).</summary>
        public const string Empiler = "familiers.empiler";
        /// <summary>Un familier de niveau 0 donne déjà ses bonus de départ (étape D1b-80 : oui, comme Dofus 3).</summary>
        public const string BonusNiveau0 = "familiers.bonus_niveau_0";

        public IEnumerable<Reglage> Declarer()
        {
            var d = new ReglesFamiliers();
            yield return Reglage.OuiNon(Actif, Module, "Les joueurs peuvent donner une part de leur XP de combat à leur familier (non : plus rien n'est pris ni donné).", d.Actif);
            yield return Reglage.Nombre(PourcentMax, Module, "Part la plus haute qu'un joueur peut donner à son familier, en % (comme la guilde : 90).", d.PourcentMax, 0, 100);
            yield return Reglage.Nombre(Ratio, Module, "Ce que le familier reçoit de l'XP donnée, en % (100 : tout ; 10 : un dixième). Le niveau 100 demande 179 592 XP.", d.RatioPourcent, 1, 10000);
            yield return Reglage.OuiNon(Nourriture, Module, "Les croquettes et potions d'expérience (effet 2820) font monter le familier ou le montilier porté (non : elles restent dans le sac).", d.Nourriture);
            yield return Reglage.Nombre(NiveauDepart, Module, "Niveau d'un familier ou montilier obtenu en jeu (butin, achat, fabrication, récompense) : 0 = il part de zéro et monte avec l'XP (officiel) ; 100 = il arrive complet comme avant. Les familiers déjà possédés ne changent pas.", d.NiveauDepart, 0, 100);
            yield return Reglage.OuiNon(Empiler, Module, "Deux familiers ou montiliers du même modèle s'empilent dans le sac (non : chacun garde sa ligne, son niveau et son XP ; oui : comme avant, une pile par modèle). Les piles déjà en sac ne changent pas.", d.Empiler);
            yield return Reglage.OuiNon(BonusNiveau0, Module, "Un familier ou montilier de niveau 0 donne déjà ses bonus de départ, qui montent ensuite jusqu'au niveau 100 (oui : comme Dofus 3, ex. Chacha 7 puissance au niveau 0, 70 au niveau 100 ; non : aucun bonus au niveau 0). Recalculé au prochain gain d'XP ; les familiers déjà possédés gardent leurs bonus écrits jusque-là.", d.BonusNiveau0);
        }

        internal static ReglesFamiliers Actuelles()
        {
            var d = new ReglesFamiliers();
            return new ReglesFamiliers
            {
                Actif = Lire(() => ReglagesServeur.Booleen(Actif), d.Actif),
                PourcentMax = (int)Lire(() => ReglagesServeur.Entier(PourcentMax), d.PourcentMax),
                RatioPourcent = (int)Lire(() => ReglagesServeur.Entier(Ratio), d.RatioPourcent),
                Nourriture = Lire(() => ReglagesServeur.Booleen(Nourriture), d.Nourriture),
                NiveauDepart = (int)Lire(() => ReglagesServeur.Entier(NiveauDepart), d.NiveauDepart),
                Empiler = Lire(() => ReglagesServeur.Booleen(Empiler), d.Empiler),
                BonusNiveau0 = Lire(() => ReglagesServeur.Booleen(BonusNiveau0), d.BonusNiveau0),
            };
        }

        private static T Lire<T>(Func<T> lire, T defaut)
        {
            try { return lire(); }
            catch { return defaut; }
        }
    }

    /// <summary>Les règles à un moment donné, et tous les calculs (sans base ni réseau).</summary>
    public sealed record ReglesFamiliers
    {
        /// <summary>« #1 niveau #3 » : le niveau de l'objet évolutif.</summary>
        public const int EffetNiveau = 2821;

        /// <summary>« Expérience : #3 » : l'XP de l'objet évolutif.</summary>
        public const int EffetXp = 2819;

        public bool Actif { get; init; } = false; // D1b-237 : coupé au départ, comme Dofus 3
        public int PourcentMax { get; init; } = 90;
        public int RatioPourcent { get; init; } = 100;

        /// <summary>Les croquettes (effet 2820) nourrissent le familier porté (étape D1b-63).</summary>
        public bool Nourriture { get; init; } = true;

        /// <summary>
        /// Le niveau d'un familier neuf (étape D1b-68) : 0, le plus bas de la table du client (officiel, il
        /// monte ensuite avec l'XP, S5.34) ; 100 (ou plus) : complet, sans niveau écrit, comme avant D1b-68.
        /// </summary>
        public int NiveauDepart { get; init; } = 0;

        /// <summary>
        /// Les familiers identiques s'empilent dans le sac (étape D1b-75) : non, chacun sa ligne (son niveau
        /// et son XP) ; oui, comme avant (une pile par modèle).
        /// </summary>
        public bool Empiler { get; init; } = false;

        /// <summary>
        /// Le bonus de départ compte dès le niveau 0 (étape D1b-80) : oui, comme Dofus 3 (depuis la 3.0 un
        /// familier de niveau 0 donne déjà une part de ses bonus ; dans le client, la tranche « 0 niveau »
        /// de chaque progression) ; non : aucun bonus au niveau 0, comme D1b-10 à D1b-75.
        /// </summary>
        public bool BonusNiveau0 { get; init; } = true;

        /// <summary>
        /// Les effets d'un familier qui vient d'être créé, au niveau de départ ; null s'il n'y a rien à
        /// changer : réglage à 100, modèle qui n'évolue pas, ou objet qui porte déjà son niveau ou son XP.
        /// </summary>
        public List<Equipment.ItemEffect>? EffetsNeuf(int gid, int type, IReadOnlyList<Equipment.ItemEffect> effets)
        {
            if (NiveauDepart >= NiveauMax || !EstEvolutif(gid, type)) return null;
            if (Lire(effets).Marque) return null;
            int n = Math.Clamp(NiveauDepart, 0, NiveauMax);
            return Effets(gid, effets, DonneesFamiliers.XpParNiveau[n], BonusNiveau0);
        }

        /// <summary>« + point d'expérience » : croquette enrichie (500), potion d'expérience pour monture (4 000).</summary>
        public const int EffetNourriture = 2820;

        public int Borner(int pourcent) => Math.Clamp(pourcent, 0, Math.Max(0, PourcentMax));

        /// <summary>Ce que le familier reçoit de ce que le joueur donne.</summary>
        public long Recu(long donnee) => donnee <= 0 ? 0 : donnee * Math.Max(1, RatioPourcent) / 100;

        public static int NiveauMax => DonneesFamiliers.XpParNiveau.Length - 1;
        public static long XpMax => DonneesFamiliers.XpParNiveau[^1];

        /// <summary>Le niveau d'un familier qui a tant d'XP (0 à 100).</summary>
        public static int NiveauPour(long xp)
        {
            var table = DonneesFamiliers.XpParNiveau;
            int n = 0;
            for (int i = 1; i < table.Length; i++) if (xp >= table[i]) n = i;
            return n;
        }

        /// <summary>Si ce modèle d'objet monte de niveau (familier ou montilier avec sa progression).</summary>
        public static bool EstEvolutif(int gid, int type)
            => Array.IndexOf(DonneesFamiliers.TypesObjets, type) >= 0 && DonneesFamiliers.ProgressionsDe(gid).Count > 0;

        /// <summary>
        /// La valeur d'un bonus au niveau donné : chaque tranche (nombre de niveaux, gain par niveau)
        /// s'ajoute à son tour ; une tranche de 0 niveau est le bonus de départ, déjà donné au niveau 0
        /// (Dofus 3, étape D1b-80 : Chacha 7 puissance au niveau 0, 7 + 0,63 × 50 = 38 au niveau 50, 70 au
        /// niveau 100). <paramref name="bonusNiveau0"/> à non : rien au niveau 0 (ancienne règle de D1b-10).
        /// Arrondi à l'entier inférieur.
        /// </summary>
        public static long Valeur(IReadOnlyList<double> tranches, int niveau, bool bonusNiveau0 = true)
        {
            if (niveau <= 0 && !bonusNiveau0) return 0;
            niveau = Math.Max(0, niveau);
            double total = 0;
            int reste = niveau;
            for (int i = 0; i + 1 < tranches.Count; i += 2)
            {
                int n = (int)tranches[i];
                double parNiveau = tranches[i + 1];
                if (n <= 0) { total += parNiveau; continue; }
                int pris = Math.Min(n, reste);
                if (reste <= 0) continue;            // il reste peut-être des bonus de départ plus loin
                total += pris * parNiveau;
                reste -= pris;
            }
            return (long)Math.Floor(total + 1e-6);
        }

        /// <summary>Le niveau et l'XP lus sur l'objet ; un familier qui n'en porte pas est complet (niveau 100).</summary>
        public static (int Niveau, long Xp, bool Marque) Lire(IEnumerable<Equipment.ItemEffect> effets)
        {
            var liste = effets.ToList();
            bool aXp = liste.Any(e => e.Effect == EffetXp);
            bool aNiveau = liste.Any(e => e.Effect == EffetNiveau);
            if (!aXp && !aNiveau) return (NiveauMax, XpMax, false);
            // Le niveau écrit sans l'XP (objet donné ou réécrit à la main, étape D1b-63) : l'XP du début
            // de ce niveau, pas 0 (sinon le familier retombait au niveau 0 et perdait ses bonus au premier gain).
            long x = aXp
                ? liste.First(e => e.Effect == EffetXp).Value
                : DonneesFamiliers.XpParNiveau[Math.Clamp((int)liste.First(e => e.Effect == EffetNiveau).Value, 0, NiveauMax)];
            x = Math.Clamp(x, 0, XpMax);
            return (NiveauPour(x), x, true);
        }

        /// <summary>
        /// Les effets du familier à cette XP : ses bonus évolutifs recalculés, son niveau et son XP,
        /// le reste de l'objet (signature, lien au compte…) gardé tel quel.
        /// </summary>
        public static List<Equipment.ItemEffect> Effets(int gid, IEnumerable<Equipment.ItemEffect> avant, long xp,
                                                        bool bonusNiveau0 = true)
        {
            xp = Math.Clamp(xp, 0, XpMax);
            int niveau = NiveauPour(xp);
            var progressions = DonneesFamiliers.ProgressionsDe(gid);
            var resultat = new List<Equipment.ItemEffect>();
            foreach (var p in progressions)
            {
                long v = Valeur(p.Tranches, niveau, bonusNiveau0);
                if (v != 0) resultat.Add(new Equipment.ItemEffect(p.Effet, v, 0, 0));
            }
            foreach (var e in avant)
            {
                if (e.Effect == EffetNiveau || e.Effect == EffetXp) continue;
                if (progressions.Any(p => p.Effet == e.Effect)) continue;
                resultat.Add(e);
            }
            resultat.Add(new Equipment.ItemEffect(EffetNiveau, niveau, 0, 0));
            resultat.Add(new Equipment.ItemEffect(EffetXp, xp, 0, 0));
            return resultat;
        }
    }

    internal static partial class DonneesFamiliers
    {
        private static Dictionary<int, List<(int Effet, double[] Tranches)>>? _parModele;

        /// <summary>Les progressions des bonus d'un modèle (vide s'il n'évolue pas).</summary>
        internal static IReadOnlyList<(int Effet, double[] Tranches)> ProgressionsDe(int gid)
        {
            var index = _parModele ??= Progressions
                .GroupBy(p => p.Modele)
                .ToDictionary(g => g.Key, g => g.Select(p => (p.Effet, p.Tranches)).ToList());
            return index.TryGetValue(gid, out var l) ? l : (IReadOnlyList<(int, double[])>)Array.Empty<(int, double[])>();
        }
    }
}
