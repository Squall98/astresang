using System;
using System.Collections.Generic;
using System.Linq;

namespace Astresang.Server.Ajouts.Percepteurs
{
    /// <summary>Pourquoi un percepteur ne se pose pas (Aucun = il se pose).</summary>
    public enum MotifRefusPose
    {
        Aucun,
        Coupe,
        SansGuilde,
        Rang,
        GuildePleine,
        DejaSurLaCarte,
        DejaDansLaSousZone,
        LieuInterdit,
        EnCombat,
        SansPotion,
    }

    /// <summary>Ce qu'il faut savoir pour décider d'une pose : la guilde, le lieu, le sac.</summary>
    public sealed record DemandePose
    {
        public long Guilde { get; init; }
        public int Rang { get; init; }
        public long Carte { get; init; }
        public int SousZone { get; init; }
        public int NiveauSousZone { get; init; }

        /// <summary>Donjon, havre-sac, sous-zone inconnue, carte d'arène : pas de percepteur.</summary>
        public bool LieuInterdit { get; init; }

        public bool EnCombat { get; init; }

        /// <summary>Les potions de percepteur du sac (modèles), dans n'importe quel ordre.</summary>
        public IReadOnlyCollection<int> PotionsDuSac { get; init; } = Array.Empty<int>();

        /// <summary>La potion utilisée (double clic) : seule celle-là compte. 0 = la plus petite qui convient.</summary>
        public int PotionChoisie { get; init; }

        public int PercepteursDeLaGuilde { get; init; }
        public bool PercepteurSurLaCarte { get; init; }
        public bool PercepteurDansLaSousZone { get; init; }
    }

    /// <summary>
    /// Les règles de pose (étape D1b-18) : une potion de percepteur du bon niveau, un rang qui en a le
    /// droit, 10 par guilde au plus, un par sous-zone (ou par carte), jamais en donjon ni au havre-sac.
    /// Pures : testées sans base ni connexion.
    /// </summary>
    public static class RegleDePose
    {
        /// <summary>
        /// Les potions de percepteur du client (type 165, effet « Invoque un percepteur ») et le niveau
        /// de sous-zone maximum de chacune. Le client dit « SL&gt;20&amp;SL&lt;41 » (une tranche) ;
        /// choix fait : une potion sert aussi plus bas que sa tranche (source recherche web : « une potion
        /// de niveau supérieur peut convenir »), jamais plus haut.
        /// </summary>
        public static readonly IReadOnlyDictionary<int, int> Potions = new Dictionary<int, int>
        {
            [27635] = 20,   // Potion de Percepteur
            [27905] = 40,   // Remarquable
            [27906] = 60,   // Étonnante
            [14553] = 80,   // Incroyable
            [27907] = 100,  // Formidable
            [27908] = 120,  // Splendide
            [27909] = 140,  // Merveilleuse
            [27910] = 160,  // Grandiose
            [27911] = 180,  // Exceptionnelle
            [27912] = 200,  // Extraordinaire
        };

        public static bool EstUnePotion(int gid) => Potions.ContainsKey(gid);

        /// <summary>La potion à consommer (0 : aucune ne convient).</summary>
        public static int PotionPour(int niveauSousZone, IReadOnlyCollection<int> potions, int choisie = 0)
        {
            if (choisie != 0)
                return Potions.TryGetValue(choisie, out int max) && max >= niveauSousZone && potions.Contains(choisie) ? choisie : 0;
            return potions.Where(g => Potions.TryGetValue(g, out int m) && m >= niveauSousZone)
                          .OrderBy(g => Potions[g]).FirstOrDefault();
        }

        public static (MotifRefusPose Motif, int Potion) Verifier(DemandePose d, ReglesPercepteurs r)
        {
            if (!r.Actif) return (MotifRefusPose.Coupe, 0);
            if (d.Guilde <= 0) return (MotifRefusPose.SansGuilde, 0);
            if (!r.RangsPose.Contains(d.Rang)) return (MotifRefusPose.Rang, 0);
            if (d.EnCombat) return (MotifRefusPose.EnCombat, 0);
            if (d.LieuInterdit || d.SousZone <= 0) return (MotifRefusPose.LieuInterdit, 0);
            if (d.PercepteursDeLaGuilde >= r.MaxParGuilde) return (MotifRefusPose.GuildePleine, 0);
            if (d.PercepteurSurLaCarte) return (MotifRefusPose.DejaSurLaCarte, 0);
            if (r.UnParSousZone && d.PercepteurDansLaSousZone) return (MotifRefusPose.DejaDansLaSousZone, 0);
            if (!r.PotionObligatoire) return (MotifRefusPose.Aucun, 0);
            int potion = PotionPour(d.NiveauSousZone, d.PotionsDuSac, d.PotionChoisie);
            return potion == 0 ? (MotifRefusPose.SansPotion, 0) : (MotifRefusPose.Aucun, potion);
        }

        /// <summary>Qui récolte : les rangs du réglage, et toujours celui qui l'a posé.</summary>
        public static bool PeutRecolter(Percepteur p, long guildeDuJoueur, int rang, long personnage, ReglesPercepteurs r)
            => guildeDuJoueur == p.Guilde && (p.PosePar == personnage || r.RangsRecolte.Contains(rang));

        /// <summary>Le texte du refus, pour le joueur.</summary>
        public static string Texte(MotifRefusPose motif, string? langue, ReglesPercepteurs r, int niveauSousZone = 0) => (langue, motif) switch
        {
            ("en", MotifRefusPose.Coupe) => "Tax collectors are switched off on this server.",
            ("es", MotifRefusPose.Coupe) => "Los recaudadores están desactivados en este servidor.",
            (_, MotifRefusPose.Coupe) => "Les percepteurs sont coupés sur ce serveur.",
            ("en", MotifRefusPose.SansGuilde) => "You need a guild to place a tax collector.",
            ("es", MotifRefusPose.SansGuilde) => "Necesitas un gremio para poner un recaudador.",
            (_, MotifRefusPose.SansGuilde) => "Il faut une guilde pour poser un percepteur.",
            ("en", MotifRefusPose.Rang) => "Your rank in the guild does not allow you to place a tax collector.",
            ("es", MotifRefusPose.Rang) => "Tu rango en el gremio no te permite poner un recaudador.",
            (_, MotifRefusPose.Rang) => "Votre rang dans la guilde ne permet pas de poser un percepteur.",
            ("en", MotifRefusPose.GuildePleine) => $"Your guild already has {r.MaxParGuilde} tax collectors placed.",
            ("es", MotifRefusPose.GuildePleine) => $"Tu gremio ya tiene {r.MaxParGuilde} recaudadores puestos.",
            (_, MotifRefusPose.GuildePleine) => $"Votre guilde a déjà {r.MaxParGuilde} percepteurs posés.",
            ("en", MotifRefusPose.DejaSurLaCarte) => "There is already a tax collector on this map.",
            ("es", MotifRefusPose.DejaSurLaCarte) => "Ya hay un recaudador en este mapa.",
            (_, MotifRefusPose.DejaSurLaCarte) => "Il y a déjà un percepteur sur cette carte.",
            ("en", MotifRefusPose.DejaDansLaSousZone) => "There is already a tax collector in this area.",
            ("es", MotifRefusPose.DejaDansLaSousZone) => "Ya hay un recaudador en esta zona.",
            (_, MotifRefusPose.DejaDansLaSousZone) => "Il y a déjà un percepteur dans cette zone.",
            ("en", MotifRefusPose.LieuInterdit) => "A tax collector cannot be placed here.",
            ("es", MotifRefusPose.LieuInterdit) => "Aquí no se puede poner un recaudador.",
            (_, MotifRefusPose.LieuInterdit) => "Un percepteur ne peut pas être posé ici.",
            ("en", MotifRefusPose.EnCombat) => "Not during a fight.",
            ("es", MotifRefusPose.EnCombat) => "No durante un combate.",
            (_, MotifRefusPose.EnCombat) => "Pas pendant un combat.",
            ("en", MotifRefusPose.SansPotion) => $"You need a tax collector potion of level {Math.Max(20, niveauSousZone)} or more (area level {niveauSousZone}).",
            ("es", MotifRefusPose.SansPotion) => $"Necesitas una poción de recaudador de nivel {Math.Max(20, niveauSousZone)} o más (zona de nivel {niveauSousZone}).",
            (_, MotifRefusPose.SansPotion) => $"Il faut une potion de percepteur de niveau {Math.Max(20, niveauSousZone)} ou plus (zone de niveau {niveauSousZone}).",
            _ => "",
        };

        // ─── Les noms ───────────────────────────────────────────────────────────────────────────

        /// <summary>Les prénoms du client (TaxCollectorFirstnames : 1 à 154 sauf 114, 135, 136).</summary>
        public static readonly int[] Prenoms = Enumerable.Range(1, 154).Where(i => i != 114 && i != 135 && i != 136).ToArray();

        /// <summary>Les noms du client (TaxCollectorNames : 1 à 253, tous présents).</summary>
        public const int Noms = 253;

        public static (int Prenom, int Nom) TirerNom(Random hasard)
            => (Prenoms[hasard.Next(Prenoms.Length)], hasard.Next(1, Noms + 1));
    }
}
