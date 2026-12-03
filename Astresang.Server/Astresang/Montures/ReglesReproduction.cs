using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>Les réglages de la reproduction (module « Montures », étape D1b-294).</summary>
    internal sealed class ReglagesReproduction : IDeclareReglages
    {
        public const string ChanceCible = "montures.reproduction_chance_cible";
        public const string CapaciteTransmise = "montures.reproduction_capacite_pourcent";
        public const string ReproductionsMax = "montures.reproductions_max";
        public const string JaugesAZero = "montures.reproduction_jauges_a_zero";

        public IEnumerable<Reglage> Declarer()
        {
            var d = new ReglesReproduction();
            const string m = ReglagesMontures.Module;
            yield return Reglage.Nombre(ChanceCible, m, "Chance, en %, que le petit soit la génération visée choisie dans la fenêtre d'accouplement (valeur supposée : le client ne la donne pas). Sans génération visée, le tirage suit le poids de chaque monture possible.", d.ChanceCiblePourcent, 0, 100);
            yield return Reglage.Nombre(CapaciteTransmise, m, "Chance, en %, qu'un petit hérite d'une capacité de ses parents (Caméléon, Reproductrice, Sage, Endurante, Amoureuse, Précoce ; valeur supposée).", d.CapacitePourcent, 0, 100);
            yield return Reglage.Nombre(ReproductionsMax, m, "Nombre d'accouplements après lequel une monture devient sénile (plus de reproduction ; valeur supposée).", d.ReproductionsMax, 1, 1000);
            yield return Reglage.OuiNon(JaugesAZero, m, "Après un accouplement, l'amour, la maturité et l'endurance des deux parents repartent de zéro : il faut les remplir à l'enclos pour qu'ils redeviennent féconds (supposé).", d.JaugesAZero);
        }

        internal static ReglesReproduction Actuelles()
        {
            var d = new ReglesReproduction();
            return new ReglesReproduction
            {
                ChanceCiblePourcent = (int)Lire(() => ReglagesServeur.Entier(ChanceCible), d.ChanceCiblePourcent),
                CapacitePourcent = (int)Lire(() => ReglagesServeur.Entier(CapaciteTransmise), d.CapacitePourcent),
                ReproductionsMax = (int)Lire(() => ReglagesServeur.Entier(ReproductionsMax), d.ReproductionsMax),
                JaugesAZero = Lire(() => ReglagesServeur.Booleen(JaugesAZero), d.JaugesAZero),
            };
        }

        private static T Lire<T>(Func<T> lire, T defaut)
        {
            try { return lire(); }
            catch { return defaut; }
        }
    }

    /// <summary>Pourquoi deux montures ne peuvent pas s'accoupler.</summary>
    public enum RefusAccouplement
    {
        Aucun, Inconnue, MemeMonture, PasAuPersonnage, HorsElevage, MemeSexe, PasFeconde, Senile, AutreFamille, EtablePleine, SansDonnees,
    }

    /// <summary>Une monture que peut donner un accouplement, et sa chance (0 à 1).</summary>
    internal readonly record struct Possible(ModeleMonture Modele, double Chance);

    /// <summary>
    /// Les règles de la reproduction (étape D1b-294), sans base ni réseau.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>Client 3.6.10.11 (textes 1171172, 1178286) : un mâle et une femelle, féconds (jauges d'amour, de maturité et
    /// d'endurance pleines), non séniles, de la même famille.</item>
    /// <item>Client (texte 1171597) : la capacité Reproductrice (3824) d'un des parents donne deux petits.</item>
    /// <item>Client (RidesDataRoot) : chaque monture a ses couples de parents et un poids ; un accouplement peut donner l'un des
    /// deux parents ou une monture née de leur croisement ; la fenêtre laisse choisir une « génération visée ».</item>
    /// <item>Supposé, réglable : tirage selon le poids ; génération visée à 50 % ; une capacité des parents transmise à 50 % (une
    /// au plus) ; jauges des parents à zéro et fécondité perdue après l'accouplement ; sénile après 20 accouplements.</item>
    /// </list>
    /// </remarks>
    public sealed record ReglesReproduction
    {
        public int ChanceCiblePourcent { get; init; } = 50;
        public int CapacitePourcent { get; init; } = 50;
        public int ReproductionsMax { get; init; } = 20;
        public bool JaugesAZero { get; init; } = true;

        public const int CapaciteReproductrice = 3824;

        /// <summary>Le père (mâle, sexe 0) et la mère d'un couple, dans l'ordre.</summary>
        internal static (Monture Pere, Monture Mere) Couple(Monture a, Monture b) => a.Sexe == 0 ? (a, b) : (b, a);

        /// <summary>Le refus d'un accouplement entre deux montures (sans regarder le propriétaire ni le lieu).</summary>
        internal static RefusAccouplement Verifier(Monture a, Monture b, DonneesMontures? d)
        {
            if (a.Id == b.Id) return RefusAccouplement.MemeMonture;
            if (a.Sexe == b.Sexe) return RefusAccouplement.MemeSexe;
            if (a.Senile || b.Senile) return RefusAccouplement.Senile;
            if (!a.Fertile || !b.Fertile) return RefusAccouplement.PasFeconde;
            if (d == null || !d.Modeles.TryGetValue(a.Modele, out var ma) || !d.Modeles.TryGetValue(b.Modele, out var mb))
                return RefusAccouplement.SansDonnees;
            if (ma.Espece != mb.Espece) return RefusAccouplement.AutreFamille;
            return RefusAccouplement.Aucun;
        }

        /// <summary>Le nombre de petits : deux si un parent est Reproducteur (3824).</summary>
        internal static int Petits(Monture a, Monture b)
            => a.Capacites.Contains(CapaciteReproductrice) || b.Capacites.Contains(CapaciteReproductrice) ? 2 : 1;

        /// <summary>
        /// Ce que peut donner l'accouplement, avec la chance de chacun : les deux parents et leurs croisements, au poids. Une cible
        /// (modèle « m&lt;n°&gt; » ou génération visée) prend <see cref="ChanceCiblePourcent"/>, partagée au poids entre les montures
        /// qui y répondent ; les autres se partagent le reste.
        /// </summary>
        internal List<Possible> Possibles(Monture pere, Monture mere, DonneesMontures d, Cible? cible = null)
        {
            var modeles = new List<ModeleMonture>();
            void Ajouter(ModeleMonture? m) { if (m != null && modeles.All(x => x.Id != m.Id)) modeles.Add(m); }
            Ajouter(d.Modeles.GetValueOrDefault(pere.Modele));
            Ajouter(d.Modeles.GetValueOrDefault(mere.Modele));
            foreach (var m in d.Croisements(pere.Modele, mere.Modele)) Ajouter(m);
            if (modeles.Count == 0) return new List<Possible>();

            var visees = cible == null ? new List<ModeleMonture>() : modeles.Where(cible.Vise).ToList();
            var autres = modeles.Where(m => !visees.Contains(m)).ToList();
            double partVisee = visees.Count == 0 ? 0 : autres.Count == 0 ? 1 : Math.Clamp(ChanceCiblePourcent, 0, 100) / 100.0;
            var l = new List<Possible>();
            void Partager(List<ModeleMonture> groupe, double part)
            {
                double total = groupe.Sum(m => (double)Math.Max(1, m.Poids));
                foreach (var m in groupe) l.Add(new Possible(m, part * Math.Max(1, m.Poids) / total));
            }
            if (visees.Count > 0) Partager(visees, partVisee);
            if (autres.Count > 0) Partager(autres, 1 - partVisee);
            return l;
        }

        /// <summary>Le modèle tiré dans <paramref name="possibles"/> avec <paramref name="tirage"/> entre 0 et 1.</summary>
        internal static ModeleMonture Tirer(IReadOnlyList<Possible> possibles, double tirage)
        {
            double cumul = 0;
            foreach (var p in possibles)
            {
                cumul += p.Chance;
                if (tirage < cumul) return p.Modele;
            }
            return possibles[^1].Modele;
        }

        /// <summary>Un petit : niveau 1, sexe tiré, une capacité des parents peut-être, ses parents notés.</summary>
        internal Monture Petit(Monture pere, Monture mere, ModeleMonture modele, Random hasard)
        {
            var capacites = pere.Capacites.Concat(mere.Capacites)
                                .Where(x => Array.IndexOf(ReglesMontures.EffetsCapacites, x) >= 0).Distinct().OrderBy(x => x).ToList();
            var herite = new List<int>();
            if (capacites.Count > 0 && hasard.Next(100) < CapacitePourcent) herite.Add(capacites[hasard.Next(capacites.Count)]);
            return new Monture
            {
                Personnage = pere.Personnage, Modele = modele.Id, Objet = modele.Objet, Sexe = hasard.Next(2), Niveau = 1, Xp = 0,
                Capacites = herite, Pere = pere.Id, Mere = mere.Id, PereModele = pere.Modele, MereModele = mere.Modele,
                Lieu = LieuMonture.Etable, Origine = Origines.Naissance,
            };
        }

        /// <summary>Un parent après l'accouplement : plus fécond, une reproduction de plus, sénile au maximum.</summary>
        internal Monture Apres(Monture parent)
        {
            int n = parent.Reproductions + 1;
            var r = parent with { Fertile = false, Reproductions = n, Senile = parent.Senile || n >= Math.Max(1, ReproductionsMax) };
            return JaugesAZero ? r with { Amour = 0, Maturite = 0, Endurance = 0 } : r;
        }
    }

    /// <summary>Ce que vise le joueur : un modèle précis, ou une génération (fenêtre d'accouplement, « génération visée »).</summary>
    internal sealed record Cible(int? Modele = null, int? Generation = null)
    {
        public bool Vise(ModeleMonture m) => (Modele is int id && m.Id == id) || (Generation is int g && m.Generation == g);

        /// <summary>« m33 » ou « 33 » : le modèle 33 ; « g4 » : la génération 4 ; sinon rien.</summary>
        public static Cible? Lire(string? texte)
        {
            string t = (texte ?? "").Trim().ToLowerInvariant();
            if (t.Length == 0) return null;
            bool gen = t.StartsWith('g');
            if (t.StartsWith('g') || t.StartsWith('m')) t = t[1..];
            if (!int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) || n <= 0) return null;
            return gen ? new Cible(Generation: n) : new Cible(Modele: n);
        }
    }

    /// <summary>Les origines d'une ligne <c>Rides</c> posées par la reproduction.</summary>
    internal static class Origines
    {
        public const string Naissance = "naissance";
    }
}
