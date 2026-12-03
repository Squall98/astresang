using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.XpGuilde
{
    /// <summary>
    /// L'XP donnée à la guilde (étape D1b-33) : chaque membre choisit la part de son XP de combat
    /// qu'il donne à sa guilde (0 à 90 %, <c>.xpguilde</c>) ; cette part est retirée de son gain,
    /// et la guilde en reçoit une fraction qui baisse quand le personnage dépasse de loin le niveau
    /// de la guilde (la règle de Dofus 2 : 10 % de ce qui est donné quand l'écart est petit, 1 %
    /// au-delà de 70 niveaux). La guilde monte de niveau quand son XP passe un palier.
    /// </summary>
    /// <remarks>
    /// Dofus 3 (refonte des guildes de la 3.4, client 3.6) n'a plus ce don : la guilde y monte au
    /// niveau 20 par les missions de guilde. On garde le niveau maximal de 20 (la fenêtre du client
    /// et ses récompenses de niveau vont de 1 à 20) et le don de Dofus 2, que la fiche de l'étape
    /// demande ; les missions restent pour la phase 3 (D3-22). Tout est réglable dans le panel.
    /// Sources : dofuspourlesnoobs.com/guildes.html (Dofus 3), dofux.org « les guildes » (Dofus 2).
    /// </remarks>
    internal sealed class ReglagesXpGuilde : IDeclareReglages
    {
        public const string Module = "Guilde : XP donnée";
        public const string Actif = "guilde_xp.actif";
        public const string PourcentMax = "guilde_xp.pourcent_max";
        public const string Ecart = "guilde_xp.ecart_niveau";
        public const string NiveauMax = "guilde_xp.niveau_max";
        public const string Paliers = "guilde_xp.paliers";

        public IEnumerable<Reglage> Declarer()
        {
            var d = new ReglesXpGuilde();
            yield return Reglage.OuiNon(Actif, Module, "Les membres peuvent donner une part de leur XP de combat à leur guilde (non : plus rien n'est pris ni donné).", d.Actif);
            yield return Reglage.Nombre(PourcentMax, Module, "Part la plus haute qu'un membre peut donner, en % (Dofus 2 : 90).", d.PourcentMax, 0, 100);
            yield return Reglage.OuiNon(Ecart, Module, "La guilde reçoit moins quand le personnage dépasse de loin le niveau de la guilde (Dofus 2 : 10 % de ce qui est donné, jusqu'à 1 % au-delà de 70 niveaux d'écart ; le niveau de guilde compte pour 10 niveaux). Non : la guilde reçoit tout ce qui est donné.", d.EcartActif);
            yield return Reglage.Nombre(NiveauMax, Module, "Niveau maximal d'une guilde (Dofus 3 : 20).", d.NiveauMax, 1, 200);
            yield return Reglage.Texte(Paliers, Module, "XP de guilde nécessaire pour chaque niveau à partir du 2 (nombres séparés par des virgules ; départ : la table des personnages aux niveaux 10, 20 … 190).", ReglesXpGuilde.PaliersParDefaut);
        }

        internal static ReglesXpGuilde Actuelles()
        {
            var d = new ReglesXpGuilde();
            return new ReglesXpGuilde
            {
                Actif = Lire(() => ReglagesServeur.Booleen(Actif), d.Actif),
                PourcentMax = (int)Lire(() => ReglagesServeur.Entier(PourcentMax), d.PourcentMax),
                EcartActif = Lire(() => ReglagesServeur.Booleen(Ecart), d.EcartActif),
                NiveauMax = (int)Lire(() => ReglagesServeur.Entier(NiveauMax), d.NiveauMax),
                PaliersTexte = Lire(() => ReglagesServeur.Valeur(Paliers), d.PaliersTexte) ?? d.PaliersTexte,
            };
        }

        /// <summary>Sans service de réglages (tests, outil), la valeur de départ.</summary>
        private static T Lire<T>(Func<T> lire, T defaut)
        {
            try { return lire(); }
            catch { return defaut; }
        }
    }

    /// <summary>Les règles du don d'XP à un moment donné, et les calculs (sans base ni réseau).</summary>
    public sealed record ReglesXpGuilde
    {
        /// <summary>Paliers des niveaux 2 à 20 : la table d'XP des personnages aux niveaux 10, 20 … 190.</summary>
        public const string PaliersParDefaut =
            "19200,171000,621600,1780000,5350000,11655000,22385000,38945000,62712000,95886000," +
            "141283000,202507000,284186000,392278000,534476000,720751000,964073000,1281393000,2054975000";

        /// <summary>Dofus 2 (GuildsManager.XpPerGap) : au-delà de tant de niveaux d'écart, tant de %.</summary>
        public static readonly IReadOnlyList<(int Ecart, double Pourcent)> ReductionParEcart = new[]
        {
            (70, 1.0), (60, 1.5), (50, 2.0), (40, 3.0), (30, 4.0), (20, 6.0), (10, 8.0),
        };

        /// <summary>Ce que la guilde reçoit quand l'écart est petit (ou que le personnage est en dessous).</summary>
        public const double PourcentSansEcart = 10.0;

        public bool Actif { get; init; } = true;
        public int PourcentMax { get; init; } = 90;
        public bool EcartActif { get; init; } = true;
        public int NiveauMax { get; init; } = 20;
        public string PaliersTexte { get; init; } = PaliersParDefaut;

        /// <summary>Le palier de chaque niveau (index = niveau, 0 et 1 valent 0), coupé au niveau max.</summary>
        public IReadOnlyList<long> PaliersParNiveau()
        {
            var liste = new List<long> { 0, 0 };
            foreach (var morceau in (PaliersTexte ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (liste.Count > Math.Max(1, NiveauMax)) break;
                if (!long.TryParse(morceau, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v)) continue;
                // Une table mal saisie ne fait jamais redescendre : chaque palier au moins le précédent + 1.
                liste.Add(Math.Max(v, liste[^1] + 1));
            }
            return liste;
        }

        /// <summary>Le pourcentage gardé (borné entre 0 et le maximum).</summary>
        public int Borner(int pourcent) => Math.Clamp(pourcent, 0, Math.Max(0, PourcentMax));

        /// <summary>La part de l'XP de combat que le membre donne (retirée de son gain).</summary>
        public long PartDonnee(long xpDeCombat, int pourcent)
        {
            if (!Actif || xpDeCombat <= 0) return 0;
            int p = Borner(pourcent);
            return p <= 0 ? 0 : xpDeCombat * p / 100;
        }

        /// <summary>
        /// Ce que la guilde reçoit de ce qui est donné. Avec l'écart : 10 % (Dofus 2), moins quand le
        /// personnage dépasse le niveau de la guilde (compté ×10) ; sans : tout.
        /// </summary>
        public long PartRecue(long donnee, int niveauPersonnage, int niveauGuilde)
        {
            if (donnee <= 0) return 0;
            if (!EcartActif) return donnee;
            // D1b-216 : un niveau Oméga compte comme un 200 (sinon un Oméga ne donnerait plus que 1 %).
            int ecart = Managers.NiveauxOmega.NiveauDeJeu(niveauPersonnage) - 10 * Math.Max(1, niveauGuilde);
            double pourcent = PourcentSansEcart;
            foreach (var (seuil, p) in ReductionParEcart)
            {
                if (ecart > seuil) { pourcent = p; break; }
            }
            return (long)Math.Floor(donnee * pourcent / 100.0);
        }

        /// <summary>Le niveau d'une guilde qui a tant d'XP.</summary>
        public int NiveauPour(long xp)
        {
            var paliers = PaliersParNiveau();
            int niveau = 1;
            for (int n = 2; n < paliers.Count; n++)
                if (xp >= paliers[n]) niveau = n;
            return niveau;
        }

        /// <summary>Le palier du niveau, et celui du suivant (le même au niveau max).</summary>
        public (long Plancher, long Suivant) Bornes(int niveau)
        {
            var paliers = PaliersParNiveau();
            int max = paliers.Count - 1;
            int n = Math.Clamp(niveau, 1, Math.Max(1, max));
            long plancher = paliers[n];
            long suivant = n < max ? paliers[n + 1] : plancher;
            return (plancher, suivant);
        }

        /// <summary>L'XP plafonnée au dernier palier (une guilde au niveau max n'accumule plus).</summary>
        public long Plafonner(long xp)
        {
            var paliers = PaliersParNiveau();
            return paliers.Count > 2 ? Math.Min(xp, paliers[^1]) : xp;
        }
    }
}
