using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>Les réglages des enclos (module « Montures », étape D1b-293).</summary>
    internal sealed class ReglagesEnclos : IDeclareReglages
    {
        public const string Tick = "montures.enclos_tick_secondes";
        public const string Places = "montures.enclos_places";
        public const string Actives = "montures.enclos_jauges_actives";
        public const string Metier = "montures.enclos_metier";
        public const string Rattrapage = "montures.enclos_rattrapage_heures";

        public IEnumerable<Reglage> Declarer()
        {
            var d = new ReglesEnclos();
            const string m = ReglagesMontures.Module;
            yield return Reglage.Nombre(Tick, m, "Durée d'un tick d'enclos, en secondes : chaque tick, une jauge active perd 10 à 40 points (selon son palier) et chaque monture qui en a besoin les gagne (officiel 3.5 : 10 s).", d.TickSecondes, 1, 3600);
            yield return Reglage.Nombre(Places, m, "Nombre de montures que tient un enclos (officiel 3.5 et fenêtre du jeu : 10).", d.Places, 1, 100);
            yield return Reglage.Nombre(Actives, m, "Nombre de jauges actives à la fois dans un enclos (officiel 3.5 : 2 ; baffeur et caresseur jamais ensemble).", d.ActivesMax, 1, 6);
            yield return Reglage.OuiNon(Metier, m, "Les enclos 2 à 6 s'ouvrent avec le niveau du métier d'éleveur (40, 80, 120, 160, 200), comme l'officiel. Non : les six enclos sont ouverts à tous.", d.Metier);
            yield return Reglage.Nombre(Rattrapage, m, "Temps rattrapé au plus pour un enclos resté sans mise à jour (serveur éteint), en heures.", d.RattrapageHeures, 0, 24 * 365);
        }

        internal static ReglesEnclos Actuelles()
        {
            var d = new ReglesEnclos();
            return new ReglesEnclos
            {
                TickSecondes = (int)Lire(() => ReglagesServeur.Entier(Tick), d.TickSecondes),
                Places = (int)Lire(() => ReglagesServeur.Entier(Places), d.Places),
                ActivesMax = (int)Lire(() => ReglagesServeur.Entier(Actives), d.ActivesMax),
                Metier = Lire(() => ReglagesServeur.Booleen(Metier), d.Metier),
                RattrapageHeures = (int)Lire(() => ReglagesServeur.Entier(Rattrapage), d.RattrapageHeures),
            };
        }

        private static T Lire<T>(Func<T> lire, T defaut)
        {
            try { return lire(); }
            catch { return defaut; }
        }
    }

    /// <summary>Un enclos d'un personnage : ses 6 jauges, ses jauges actives et le dernier tick compté.</summary>
    public sealed record EtatEnclos
    {
        public long Personnage { get; init; }
        public int Numero { get; init; } = 1;
        /// <summary>Les 6 jauges (index 0 = jauge 1, baffeur … index 5 = jauge 6, mangeoire).</summary>
        public int[] Valeurs { get; init; } = new int[6];
        public IReadOnlyList<int> Actives { get; init; } = Array.Empty<int>();
        /// <summary>Le dernier tick compté (millisecondes depuis 1970, UTC).</summary>
        public long DernierTick { get; init; }

        public int Valeur(int jauge) => jauge is >= 1 and <= 6 ? Valeurs[jauge - 1] : 0;

        public EtatEnclos Avec(int jauge, int valeur)
        {
            var v = (int[])Valeurs.Clone();
            v[jauge - 1] = valeur;
            return this with { Valeurs = v };
        }
    }

    /// <summary>Pourquoi un geste d'enclos est refusé.</summary>
    public enum RefusEnclos { Aucun, Ferme, Inconnu, Pleine, TropDActives, Opposees, DejaActive, PasActive, PasUnExtrait, JaugePleine, PasAssez }

    /// <summary>
    /// Les règles des enclos (refonte de l'élevage 3.5, étape D1b-293), sans base ni réseau.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>Client 3.6.10.11 : 6 jauges d'enclos à 4 paliers (jusqu'à 40 000 : 10 points par tick ; 70 000 : 20 ; 90 000 : 30 ;
    /// 100 000 : 40), 3 jauges de monture (maximum 20 000) qui se remplissent selon la sérénité (amour 0 à 5 001, maturité −2 000
    /// à 2 000, endurance −5 000 à −1).</item>
    /// <item>Officiel 3.5 (guides, recherche du 30/11) : un tick dure 10 s ; une jauge active perd ses points du palier et chaque
    /// monture qui en a besoin gagne exactement ce qu'elle a perdu ; une jauge dont aucune monture n'a besoin ne se vide pas ; 2
    /// jauges actives au plus, baffeur et caresseur jamais ensemble ; la mangeoire donne l'XP (1 à 4 par seconde) ; Amoureuse,
    /// Endurante et Sage doublent amour, endurance et XP ; féconde quand amour, maturité et endurance sont à 20 000.</item>
    /// <item>Supposé : sérénité de −5 000 à 5 000 (bornes des jauges du client) ; Précoce double la maturité ; une monture sénile
    /// ne devient pas féconde.</item>
    /// </list>
    /// </remarks>
    public sealed record ReglesEnclos
    {
        public int TickSecondes { get; init; } = 10;
        public int Places { get; init; } = 10;
        public int ActivesMax { get; init; } = 2;
        public bool Metier { get; init; } = true;
        public int RattrapageHeures { get; init; } = 24 * 30;

        public const int SereniteMin = -5000, SereniteMax = 5000;
        public const int JaugeMontureMax = 20000;
        public const int CapaciteSage = 3825, CapaciteEndurante = 3826, CapaciteAmoureuse = 3827, CapacitePrecoce = 3828;

        private static DonneesEnclos D => DonneesEnclos.Actuelles;

        /// <summary>La jauge de monture (amour 1, maturité 2, endurance 3) : son maximum et sa plage de sérénité.</summary>
        private static (int Max, int Min, int MaxHumeur) JaugeMonture(int id)
        {
            var j = DonneesMontures.Actuelles?.Jauges.FirstOrDefault(x => x.Id == id);
            if (j != null) return (j.Max, j.HumeurMin, j.HumeurMax);
            return id switch { 1 => (JaugeMontureMax, 0, 5001), 2 => (JaugeMontureMax, -2000, 2000), _ => (JaugeMontureMax, -5000, -1) };
        }

        /// <summary>Ce qu'une jauge perd (et donne) par tick à cette valeur : le palier où elle est.</summary>
        public static int ParTick(int jauge, int valeur)
        {
            if (valeur <= 0 || !D.Jauges.TryGetValue(jauge, out var j) || j.Paliers.Count == 0) return 0;
            foreach (var p in j.Paliers) if (valeur <= p.Jusqua) return p.ParTick;
            return j.Paliers[^1].ParTick;
        }

        /// <summary>La monture a besoin de cette jauge (elle en gagnerait quelque chose).</summary>
        public static bool ABesoin(int jauge, Monture m)
        {
            bool Dans(int id, out int max)
            {
                var (mx, mi, mh) = JaugeMonture(id);
                max = mx;
                return m.Serenite >= mi && m.Serenite <= mh;
            }
            switch (jauge)
            {
                case DonneesEnclos.Baffeur: return m.Serenite > SereniteMin;
                case DonneesEnclos.Caresseur: return m.Serenite < SereniteMax;
                case DonneesEnclos.Dragofesse: return Dans(1, out int a) && m.Amour < a;
                case DonneesEnclos.Abreuvoir: return Dans(2, out int b) && m.Maturite < b;
                case DonneesEnclos.Foudroyeur: return Dans(3, out int c) && m.Endurance < c;
                case DonneesEnclos.Mangeoire: return m.Xp < ReglesMontures.XpMax;
                default: return false;
            }
        }

        private static int Fois(Monture m, int capacite) => m.Capacites.Contains(capacite) ? 2 : 1;

        /// <summary>La monture reçoit <paramref name="points"/> d'une jauge (capacités comprises).</summary>
        public static Monture Donner(int jauge, Monture m, int points)
        {
            if (points <= 0) return m;
            Monture r = jauge switch
            {
                DonneesEnclos.Baffeur => m with { Serenite = Math.Max(SereniteMin, m.Serenite - points) },
                DonneesEnclos.Caresseur => m with { Serenite = Math.Min(SereniteMax, m.Serenite + points) },
                DonneesEnclos.Dragofesse => m with { Amour = Math.Min(JaugeMonture(1).Max, m.Amour + points * Fois(m, CapaciteAmoureuse)) },
                DonneesEnclos.Abreuvoir => m with { Maturite = Math.Min(JaugeMonture(2).Max, m.Maturite + points * Fois(m, CapacitePrecoce)) },
                DonneesEnclos.Foudroyeur => m with { Endurance = Math.Min(JaugeMonture(3).Max, m.Endurance + points * Fois(m, CapaciteEndurante)) },
                DonneesEnclos.Mangeoire => AvecXp(m, m.Xp + (long)points * Fois(m, CapaciteSage)),
                _ => m,
            };
            if (!r.Fertile && !r.Senile && r.Amour >= JaugeMonture(1).Max && r.Maturite >= JaugeMonture(2).Max && r.Endurance >= JaugeMonture(3).Max)
                r = r with { Fertile = true };
            return r;
        }

        private static Monture AvecXp(Monture m, long xp)
        {
            xp = Math.Clamp(xp, 0, ReglesMontures.XpMax);
            return m with { Xp = xp, Niveau = ReglesMontures.NiveauPour(xp) };
        }

        /// <summary>Ce que des ticks ont fait : l'enclos, ses montures, ce que chaque jauge a donné.</summary>
        public sealed record Avancee(EtatEnclos Enclos, List<Monture> Montures, int Ticks, int[] Donne)
        {
            public bool AChange => Donne.Any(x => x > 0);
        }

        /// <summary>
        /// <paramref name="ticks"/> ticks d'enclos : chaque jauge active dont une monture a besoin perd ses points du palier (au plus ce
        /// qui reste) et chaque monture qui en a besoin les gagne. S'arrête dès qu'un tick ne change plus rien.
        /// </summary>
        public static Avancee Avancer(EtatEnclos e, IEnumerable<Monture> montures, long ticks)
        {
            var l = montures.ToList();
            var donne = new int[6];
            int faits = 0;
            for (long t = 0; t < ticks; t++)
            {
                bool change = false;
                foreach (int jauge in e.Actives.Distinct())
                {
                    int v = e.Valeur(jauge);
                    int perte = Math.Min(v, ParTick(jauge, v));
                    if (perte <= 0) continue;
                    bool aDonne = false;
                    for (int i = 0; i < l.Count; i++)
                    {
                        if (!ABesoin(jauge, l[i])) continue;
                        l[i] = Donner(jauge, l[i], perte);
                        aDonne = true;
                    }
                    if (!aDonne) continue;   // aucune monture n'en a besoin : la jauge ne se vide pas
                    e = e.Avec(jauge, v - perte);
                    donne[jauge - 1] += perte;
                    change = true;
                }
                if (!change) break;
                faits++;
            }
            return new Avancee(e, l, faits, donne);
        }

        /// <summary>Le nombre de ticks entre le dernier compté et <paramref name="maintenant"/> (borné au rattrapage).</summary>
        public long TicksEntre(long dernier, long maintenant)
        {
            long pas = Math.Max(1, TickSecondes) * 1000L;
            if (dernier <= 0 || maintenant <= dernier) return 0;
            long n = (maintenant - dernier) / pas;
            long borne = Math.Max(0, RattrapageHeures) * 3600L * 1000L / pas;
            return Math.Min(n, borne);
        }

        /// <summary>Activer une jauge : 2 au plus (réglable), baffeur et caresseur jamais ensemble.</summary>
        public RefusEnclos PeutActiver(EtatEnclos e, int jauge)
        {
            if (Array.IndexOf(DonneesEnclos.Toutes, jauge) < 0) return RefusEnclos.Inconnu;
            if (e.Actives.Contains(jauge)) return RefusEnclos.DejaActive;
            if (e.Actives.Count >= Math.Max(1, ActivesMax)) return RefusEnclos.TropDActives;
            int opposee = jauge == DonneesEnclos.Baffeur ? DonneesEnclos.Caresseur : jauge == DonneesEnclos.Caresseur ? DonneesEnclos.Baffeur : 0;
            if (opposee != 0 && e.Actives.Contains(opposee)) return RefusEnclos.Opposees;
            return RefusEnclos.Aucun;
        }

        /// <summary>Ce que des objets d'élevage font aux jauges (calcul seul : simulation et application).</summary>
        public sealed record Remplissage(EtatEnclos Enclos, Dictionary<long, int> Utilises, RefusEnclos Refus);

        /// <summary>
        /// Des objets d'élevage (uid → (modèle, quantité voulue)) versés dans les jauges, dans l'ordre : chacun ajoute ses points sans
        /// dépasser son plafond (40 000 pour un extrait, 100 000 pour un élixir) ; un objet qui n'ajouterait rien n'est pas pris.
        /// </summary>
        public static Remplissage Remplir(EtatEnclos e, IEnumerable<(long Uid, int Gid, int Quantite)> objets)
        {
            var utilises = new Dictionary<long, int>();
            var refus = RefusEnclos.Aucun;
            foreach (var (uid, gid, quantite) in objets)
            {
                if (!D.Extraits.TryGetValue(gid, out var x)) { refus = RefusEnclos.PasUnExtrait; continue; }
                int plafond = Math.Min(x.Plafond, D.JaugeMax);
                for (int q = 0; q < quantite; q++)
                {
                    int v = e.Valeur(x.Jauge);
                    if (v >= plafond) { if (q == 0 && !utilises.ContainsKey(uid)) refus = RefusEnclos.JaugePleine; break; }
                    e = e.Avec(x.Jauge, Math.Min(plafond, v + x.Points));
                    utilises[uid] = utilises.GetValueOrDefault(uid) + 1;
                }
            }
            if (utilises.Count > 0) refus = RefusEnclos.Aucun;
            return new Remplissage(e, utilises, refus);
        }

        /// <summary>L'enclos <paramref name="numero"/> est ouvert à ce niveau de métier d'éleveur.</summary>
        public bool Accessible(int numero, int niveauEleveur)
        {
            var m = D.EnclosDe(numero);
            if (m == null) return false;
            return !Metier || niveauEleveur >= m.NiveauMetier;
        }
    }
}
