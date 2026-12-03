using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Familiers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>Les réglages des montures (module « Montures »).</summary>
    internal sealed class ReglagesMontures : IDeclareReglages
    {
        public const string Module = "Montures";
        public const string XpCombat = "montures.xp_combat";
        public const string PourcentMax = "montures.pourcent_max";
        public const string Ratio = "montures.ratio_pourcent";
        public const string NiveauDepart = "montures.niveau_depart";
        public const string CertificatSenile = "montures.certificat_senile";
        public const string Monter949 = "montures.monter_949";
        public const string EtableMax = "montures.etable_max";

        public IEnumerable<Reglage> Declarer()
        {
            var d = new ReglesMontures();
            yield return Reglage.OuiNon(XpCombat, Module, "Les joueurs peuvent donner une part de leur XP de combat à la monture portée (.xpmonture). Non au départ (étape D1b-293) : comme l'officiel 3.5, la monture gagne son XP à l'enclos (mangeoire).", d.XpCombat);
            yield return Reglage.Nombre(PourcentMax, Module, "Part la plus haute de son XP de combat qu'un joueur peut donner à sa monture, en %.", d.PourcentMax, 0, 100);
            yield return Reglage.Nombre(Ratio, Module, "Ce que la monture reçoit de l'XP donnée, en % (100 : tout).", d.RatioPourcent, 1, 10000);
            yield return Reglage.Nombre(NiveauDepart, Module, "Niveau d'une monture neuve (objet 331 à 333 créé en jeu, certificat converti) : 1 = officiel ; 200 = complète. Les montures déjà possédées ne changent pas.", d.NiveauDepart, 1, 200);
            yield return Reglage.OuiNon(CertificatSenile, Module, "Un certificat de l'ancien élevage déposé à l'étable devient une monture sénile (plus de reproduction), comme les montures d'avant la 3.5.", d.CertificatSenile);
            yield return Reglage.OuiNon(Monter949, Module, "Les objets « Monter / descendre » (effet 949 à 0 : Sifflet 7799, Corne de brume 7651) font monter ou descendre de la monture portée, et l'objet reste.", d.Monter949);
            yield return Reglage.Nombre(EtableMax, Module, "Nombre de montures que tient l'étable d'un personnage (officiel 3.5 : 500).", d.EtableMax, 1, 100000);
        }

        internal static ReglesMontures Actuelles()
        {
            var d = new ReglesMontures();
            return new ReglesMontures
            {
                XpCombat = Lire(() => ReglagesServeur.Booleen(XpCombat), d.XpCombat),
                PourcentMax = (int)Lire(() => ReglagesServeur.Entier(PourcentMax), d.PourcentMax),
                RatioPourcent = (int)Lire(() => ReglagesServeur.Entier(Ratio), d.RatioPourcent),
                NiveauDepart = (int)Lire(() => ReglagesServeur.Entier(NiveauDepart), d.NiveauDepart),
                CertificatSenile = Lire(() => ReglagesServeur.Booleen(CertificatSenile), d.CertificatSenile),
                Monter949 = Lire(() => ReglagesServeur.Booleen(Monter949), d.Monter949),
                EtableMax = (int)Lire(() => ReglagesServeur.Entier(EtableMax), d.EtableMax),
            };
        }

        private static T Lire<T>(Func<T> lire, T defaut)
        {
            try { return lire(); }
            catch { return defaut; }
        }
    }

    /// <summary>
    /// Les règles des montures à un moment donné, et tous les calculs (sans base ni réseau) — étape D1b-291.
    /// </summary>
    /// <remarks>
    /// Client 3.6.10.11 : les montures sont des objets évolutifs de type 2 (types 331 dragodinde, 332 muldo,
    /// 333 volkorne ; <c>EvolutiveItemTypesDataRoot</c> : 200 niveaux). Chaque bonus suit sa progression
    /// (<c>EvolutiveEffectsDataRoot</c>, déjà recopiée dans <see cref="DonneesFamiliers"/>) : Dragodinde amande
    /// (33001) 15 initiative par niveau jusqu'au 100 puis 2 jusqu'au 200 = 1 700, le maximum écrit sur l'objet.
    /// Le niveau et l'XP voyagent dans l'objet comme pour les familiers (2821, 2819). Niveau 1 = 0 XP (index 0
    /// de la table) : lecture supposée, la table ayant 200 entrées pour un niveau maximum de 200.
    /// </remarks>
    public sealed record ReglesMontures
    {
        public static readonly int[] TypesMonture = { 331, 332, 333 };
        public static readonly int[] TypesCertificat = { 97, 196, 207 };

        /// <summary>« Monter / descendre de la monture » (Sifflet, Corne de brume à 0 ; potions et plats à 1).</summary>
        public const int EffetMonter = 949;
        /// <summary>Capacités (Caméléon, Reproductrice, Sage, Endurante, Amoureuse, Précoce).</summary>
        public static readonly int[] EffetsCapacites = { 3823, 3824, 3825, 3826, 3827, 3828 };
        public const int EffetFertile = 3830;
        /// <summary>Marque des montures qui ne se reproduisent pas (Dragodinde à plumes 33000, 33035) : lue « sénile » (supposé).</summary>
        public const int EffetSenile = 3836;

        public bool XpCombat { get; init; } = false;
        public int PourcentMax { get; init; } = 90;
        public int RatioPourcent { get; init; } = 100;
        public int NiveauDepart { get; init; } = 1;
        public bool CertificatSenile { get; init; } = true;
        public bool Monter949 { get; init; } = true;
        public int EtableMax { get; init; } = 500;

        public static bool EstMonture(int type) => Array.IndexOf(TypesMonture, type) >= 0;
        public static bool EstCertificat(int type) => Array.IndexOf(TypesCertificat, type) >= 0;

        private static long[] Table => DonneesMontures.Actuelles?.XpParNiveau is { Length: > 0 } t ? t : new long[] { 0 };

        public static int NiveauMax => Table.Length;
        public static long XpMax => Table[^1];

        /// <summary>L'XP du début d'un niveau (1 à <see cref="NiveauMax"/>).</summary>
        public static long XpPour(int niveau) => Table[Math.Clamp(niveau, 1, NiveauMax) - 1];

        /// <summary>Le niveau d'une monture qui a tant d'XP (1 à <see cref="NiveauMax"/>).</summary>
        public static int NiveauPour(long xp)
        {
            var t = Table;
            int n = 1;
            for (int i = 1; i < t.Length; i++) if (xp >= t[i]) n = i + 1;
            return n;
        }

        public int Borner(int pourcent) => Math.Clamp(pourcent, 0, Math.Max(0, PourcentMax));
        public long Recu(long donnee) => donnee <= 0 ? 0 : donnee * Math.Max(1, RatioPourcent) / 100;

        /// <summary>Le niveau et l'XP lus sur l'objet ; une monture sans niveau écrit (d'avant D1b-291) est complète.</summary>
        public static (int Niveau, long Xp, bool Marque) Lire(IEnumerable<Equipment.ItemEffect> effets)
        {
            var liste = effets.ToList();
            bool aXp = liste.Any(e => e.Effect == ReglesFamiliers.EffetXp);
            bool aNiveau = liste.Any(e => e.Effect == ReglesFamiliers.EffetNiveau);
            if (!aXp && !aNiveau) return (NiveauMax, XpMax, false);
            long x = aXp ? liste.First(e => e.Effect == ReglesFamiliers.EffetXp).Value
                         : XpPour((int)liste.First(e => e.Effect == ReglesFamiliers.EffetNiveau).Value);
            x = Math.Clamp(x, 0, XpMax);
            return (NiveauPour(x), x, true);
        }

        /// <summary>Les bonus de la monture à un niveau : la progression du client, arrondie en dessous.</summary>
        public static List<Equipment.ItemEffect> Bonus(int gid, int niveau)
        {
            var l = new List<Equipment.ItemEffect>();
            foreach (var p in DonneesFamiliers.ProgressionsDe(gid))
            {
                long v = ReglesFamiliers.Valeur(p.Tranches, niveau);
                if (v != 0) l.Add(new Equipment.ItemEffect(p.Effet, v, 0, 0));
            }
            return l;
        }

        /// <summary>
        /// Les effets de la monture à cette XP : ses bonus recalculés, son niveau et son XP, et le reste de l'objet
        /// (capacités, jauges, fertilité, lien au compte…) gardé tel quel.
        /// </summary>
        public static List<Equipment.ItemEffect> Effets(int gid, IEnumerable<Equipment.ItemEffect> avant, long xp)
        {
            xp = Math.Clamp(xp, 0, XpMax);
            int niveau = NiveauPour(xp);
            var progressions = DonneesFamiliers.ProgressionsDe(gid);
            var resultat = Bonus(gid, niveau);
            resultat.AddRange(Reste(gid, avant, progressions));
            resultat.Add(new Equipment.ItemEffect(ReglesFamiliers.EffetNiveau, niveau, 0, 0));
            resultat.Add(new Equipment.ItemEffect(ReglesFamiliers.EffetXp, xp, 0, 0));
            return resultat;
        }

        /// <summary>Ce qui n'est ni un bonus évolutif, ni le niveau, ni l'XP : ce que l'étable garde de l'objet.</summary>
        public static List<Equipment.ItemEffect> Reste(int gid, IEnumerable<Equipment.ItemEffect> effets)
            => Reste(gid, effets, DonneesFamiliers.ProgressionsDe(gid));

        private static List<Equipment.ItemEffect> Reste(int gid, IEnumerable<Equipment.ItemEffect> effets,
                                                        IReadOnlyList<(int Effet, double[] Tranches)> progressions)
            => effets.Where(e => e.Effect != ReglesFamiliers.EffetNiveau && e.Effect != ReglesFamiliers.EffetXp
                                 && !progressions.Any(p => p.Effet == e.Effect)).ToList();

        /// <summary>Les effets d'une monture neuve au niveau de départ ; null si elle porte déjà son niveau.</summary>
        public List<Equipment.ItemEffect>? EffetsNeuf(int gid, IReadOnlyList<Equipment.ItemEffect> effets)
        {
            if (DonneesFamiliers.ProgressionsDe(gid).Count == 0) return null;
            if (Lire(effets).Marque) return null;
            return Effets(gid, effets, XpPour(NiveauDepart));
        }

        /// <summary>Ce qu'un don fait à la monture (calcul seul).</summary>
        public readonly record struct Don(long Donnee, long Recu, int NiveauAvant, int NiveauApres, long XpApres,
                                          List<Equipment.ItemEffect> Effets);

        /// <summary>
        /// La part de <paramref name="pourcent"/> % prise sur <paramref name="baseXp"/> (bornée à <paramref name="reste"/>),
        /// jamais plus que ce qu'il faut pour finir le dernier niveau.
        /// </summary>
        public Don? Calculer(int gid, IReadOnlyList<Equipment.ItemEffect> effets, long baseXp, long reste, int pourcent)
        {
            if (!XpCombat) return null;
            var (niveau, xp, _) = Lire(effets);
            long besoin = XpMax - xp;
            if (besoin <= 0) return null;
            long donnee = PartsXp.Part(baseXp, reste, Borner(pourcent));
            if (donnee <= 0) return null;
            long recu = Recu(donnee);
            if (recu > besoin)
            {
                recu = besoin;
                long ratio = Math.Max(1, RatioPourcent);
                donnee = Math.Min(donnee, (besoin * 100 + ratio - 1) / ratio);
            }
            if (recu <= 0) return null;
            long apres = xp + recu;
            return new Don(donnee, recu, niveau, NiveauPour(apres), apres, Effets(gid, effets, apres));
        }

        /// <summary>
        /// Le 949 d'un objet utilisé : 0 = monter ou descendre (Sifflet, Corne de brume) ; 1 (potions, plats) = l'objet
        /// fait descendre quand son autre effet s'applique (transformations : lot T1), rien ici.
        /// </summary>
        public static bool BasculeParObjet(Equipment.ItemEffect e) => e.Effect == EffetMonter && e.Value == 0;
    }
}
