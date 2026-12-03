using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Percepteurs
{
    /// <summary>
    /// Les réglages des percepteurs (étape D1b-18), tous dans le panel (S4.21). Valeurs de départ :
    /// celles d'Altérya (cahier 6.9 : 1 % des kamas, pas d'XP, 3 000 pods, 300 de prospection) et
    /// la fiche de l'étape (10 par guilde, 1 par sous-zone, posé par une potion).
    /// </summary>
    internal sealed class ReglagesPercepteurs : IDeclareReglages
    {
        public const string Module = "Percepteurs";
        public const string Actif = "percepteurs.actif";
        public const string MaxParGuilde = "percepteurs.max_par_guilde";
        public const string UnParSousZone = "percepteurs.un_par_sous_zone";
        public const string PartKamas = "percepteurs.part_kamas_pourcent";
        public const string PartXp = "percepteurs.part_xp_pourcent";
        public const string Pods = "percepteurs.pods";
        public const string Prospection = "percepteurs.prospection";
        public const string RangsPose = "percepteurs.rangs_pose";
        public const string RangsRecolte = "percepteurs.rangs_recolte";
        public const string PotionObligatoire = "percepteurs.potion_obligatoire";
        public const string GenreFenetre = "percepteurs.fenetre_genre";

        /// <summary>La part de l'XP donnée à la guilde que prend le percepteur dans Dofus 2.x (D1b-221).</summary>
        public const int PartXpDofus2 = 5;

        /// <summary>
        /// Le genre de la fenêtre de récolte (D1b-221, DV.173) : 16, celle de la banque, qui marche. Essayés en jeu le
        /// 26/11/2026 par <c>.percepteurmj fenetre N</c> : 18 ouvre le module du prisme d'alliance (<c>PrismModuleUi</c>,
        /// plante chez le client sur la sous-zone), 17 la poubelle, 19 un coffre sans nom, 13 une exception, 5 à 8, 15,
        /// 20 et 21 rien. La vraie fenêtre du percepteur (<c>TaxCollectorBehavior</c>, comportement 3 de <c>eqt.bbni</c>)
        /// ne s'ouvre pas par <c>kci</c> : un autre message, à trouver. Essayés aussi le 1/12/2026 (D1b-221b) : 0 à 3,
        /// 9 à 12 et 14 rien, 4 un stockage sans titre (<c>Storage</c>) ; aucun <c>kci</c> ne l'ouvre. Voir <c>docs/percepteurs.md</c>.
        /// </summary>
        public const int GenrePercepteur = 16;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actif, Module, "Les guildes peuvent poser des percepteurs, et ils récoltent (non = rien ne se pose ni ne se récolte ; ceux posés restent).", true);
            yield return Reglage.Nombre(MaxParGuilde, Module, "Percepteurs posés en même temps par une guilde, quand les boosts de guilde sont coupés (Altérya : 10).", 10, 0, 1000);
            // Les boosts selon le niveau de la guilde (D1b-221).
            foreach (var b in BoostsPercepteurs.Declarer(Module)) yield return b;
            yield return Reglage.OuiNon(UnParSousZone, Module, "Un seul percepteur par sous-zone, toutes guildes confondues (non : un par carte).", true);
            yield return Reglage.Nombre(PartKamas, Module, "Part des kamas gagnés en combat dans la sous-zone que prend le percepteur, en % (Altérya : 1).", 1, 0, 100);
            yield return Reglage.Nombre(PartXp, Module, "Part de l'XP donnée à leur guilde par les joueurs qui combattent dans sa sous-zone que prend le percepteur, en % (Dofus 2.x : 5 ; sa sagesse la multiplie) ; il la verse à sa guilde quand on le récolte. 0 : pas d'XP.", PartXpDofus2, 0, 100);
            yield return Reglage.Nombre(Pods, Module, "Ce que porte un percepteur, en pods, quand les boosts de guilde sont coupés (Altérya : 3 000) ; plein, il ne ramasse plus d'objets.", 3000, 0, 1_000_000);
            yield return Reglage.Nombre(Prospection, Module, "Prospection du percepteur pour ses tirages de butin, quand les boosts de guilde sont coupés (Altérya : 300).", 300, 0, 10_000);
            yield return Reglage.Texte(RangsPose, Module, "Rangs de guilde qui peuvent poser un percepteur (numéros séparés par des virgules ; 1 = meneur, 2 = bras droit).", "1,2");
            yield return Reglage.Texte(RangsRecolte, Module, "Rangs de guilde qui récoltent tous les percepteurs de la guilde ; chacun récolte toujours celui qu'il a posé.", "1,2");
            yield return Reglage.OuiNon(PotionObligatoire, Module, "Poser demande une potion de percepteur du bon niveau, prise dans le sac (non : posé sans potion).", true);
            yield return Reglage.Nombre(GenreFenetre, Module, "Type de fenêtre de stockage ouverte pour récolter (16 = celle de la banque, qui marche ; 18 = module du prisme, plante chez le client : ne pas prendre).", GenrePercepteur, 0, 64);

            // Les attaques (étape D1b-19).
            var d = new ReglesCombatPercepteur();
            yield return Reglage.OuiNon(AttaquesActives, Module, "Les percepteurs peuvent être attaqués (non : plus aucune attaque).", d.AttaquesActives);
            foreach (var r in Horaires.Horaires.Declarer(HorairesAttaques, Module, "on peut attaquer un percepteur", d.Horaires)) yield return r;
            yield return Reglage.Nombre(NiveauMinAttaque, Module, "Niveau minimum pour attaquer un percepteur (officiel : 50).", d.NiveauMinAttaque, 1, 200);
            yield return Reglage.Nombre(AttenteDefense, Module, "Secondes laissées à la guilde pour venir défendre (.percepteur defendre) avant que le combat commence (officiel : 45).", d.AttenteDefenseS, 0, 600);
            yield return Reglage.Nombre(MaxAttaquants, Module, "Attaquants au plus (S10.9 : 4).", d.MaxAttaquants, 1, 8);
            yield return Reglage.Nombre(MaxDefenseurs, Module, "Défenseurs au plus, en plus du percepteur (S10.9 : 4).", d.MaxDefenseurs, 0, 8);
            yield return Reglage.Nombre(ProtectionMin, Module, "Minutes pendant lesquelles des attaquants vaincus ne peuvent plus attaquer ce percepteur (officiel : 60).", d.ProtectionMin, 0, 24 * 60);
            yield return Reglage.Nombre(NiveauMinCombat, Module, "Niveau du percepteur en combat : celui de sa sous-zone, jamais moins que ceci.", d.NiveauMin, 1, 200);
            yield return Reglage.Nombre(VieParNiveau, Module, "Points de vie du percepteur par niveau (officiel : environ 100 ; départ prudent 50).", d.VieParNiveau, 1, 10_000);
            yield return Reglage.Nombre(Puissance, Module, "Puissance du percepteur en combat, en % (vie et caractéristiques).", d.PuissancePourcent, 1, 1000);
            yield return Reglage.Nombre(Pa, Module, "PA du percepteur en combat (officiel : 6).", d.Pa, 1, 20);
            yield return Reglage.Nombre(Pm, Module, "PM du percepteur en combat (officiel : 5).", d.Pm, 0, 20);
            // D1b-74.
            yield return Reglage.OuiNon(Pilote, Module, "Le premier défenseur pilote le percepteur pendant son tour (officiel) ; non : il est toujours joué par l'ordinateur.", d.Pilote);
            yield return Reglage.Texte(NiveauSource, Module, "Niveau du percepteur en combat : zone (celui de sa sous-zone), guilde (celui de sa guilde), plus_haut (le plus haut des deux).", d.NiveauSource);
        }

        public const string AttaquesActives = "percepteurs.attaques_actives";
        public const string HorairesAttaques = "percepteurs.attaques";
        public const string NiveauMinAttaque = "percepteurs.niveau_min_attaque";
        public const string AttenteDefense = "percepteurs.defense_attente_s";
        public const string MaxAttaquants = "percepteurs.max_attaquants";
        public const string MaxDefenseurs = "percepteurs.max_defenseurs";
        public const string ProtectionMin = "percepteurs.protection_min";
        public const string NiveauMinCombat = "percepteurs.combat_niveau_min";
        public const string VieParNiveau = "percepteurs.combat_vie_par_niveau";
        public const string Puissance = "percepteurs.combat_puissance_pourcent";
        public const string Pa = "percepteurs.combat_pa";
        public const string Pm = "percepteurs.combat_pm";
        public const string Pilote = "percepteurs.combat_pilote";
        public const string NiveauSource = "percepteurs.combat_niveau_source";

        /// <summary>Les réglages des attaques du moment (D1b-19).</summary>
        internal static ReglesCombatPercepteur Combat()
        {
            var d = new ReglesCombatPercepteur();
            return new ReglesCombatPercepteur
            {
                AttaquesActives = OuiNon(AttaquesActives, d.AttaquesActives),
                Horaires = Horaires.Horaires.Lire(HorairesAttaques, d.Horaires),
                NiveauMinAttaque = (int)Entier(NiveauMinAttaque, d.NiveauMinAttaque),
                AttenteDefenseS = (int)Entier(AttenteDefense, d.AttenteDefenseS),
                MaxAttaquants = (int)Entier(MaxAttaquants, d.MaxAttaquants),
                MaxDefenseurs = (int)Entier(MaxDefenseurs, d.MaxDefenseurs),
                ProtectionMin = (int)Entier(ProtectionMin, d.ProtectionMin),
                NiveauMin = (int)Entier(NiveauMinCombat, d.NiveauMin),
                VieParNiveau = (int)Entier(VieParNiveau, d.VieParNiveau),
                PuissancePourcent = (int)Entier(Puissance, d.PuissancePourcent),
                Pa = (int)Entier(Pa, d.Pa),
                Pm = (int)Entier(Pm, d.Pm),
                Pilote = OuiNon(Pilote, d.Pilote),
                NiveauSource = Lire(() => ReglagesServeur.Valeur(NiveauSource), d.NiveauSource) ?? d.NiveauSource,
            };
        }

        internal static bool EstActif() => Lire(() => ReglagesServeur.Booleen(Actif), true);
        internal static long Entier(string cle, long defaut) => Lire(() => ReglagesServeur.Entier(cle), defaut);
        internal static bool OuiNon(string cle, bool defaut) => Lire(() => ReglagesServeur.Booleen(cle), defaut);

        internal static IReadOnlySet<int> Rangs(string cle, string defaut)
        {
            string texte = Lire(() => ReglagesServeur.Valeur(cle), defaut) ?? defaut;
            var rangs = new HashSet<int>();
            foreach (var morceau in texte.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (int.TryParse(morceau, out int r)) rangs.Add(r);
            return rangs;
        }

        /// <summary>Les valeurs du moment, en un seul objet (les règles se testent avec un autre).</summary>
        internal static ReglesPercepteurs Actuelles() => new()
        {
            Actif = EstActif(),
            MaxParGuilde = (int)Entier(MaxParGuilde, 10),
            UnParSousZone = OuiNon(UnParSousZone, true),
            PartKamasPourcent = (int)Entier(PartKamas, 1),
            PartXpPourcent = (int)Entier(PartXp, PartXpDofus2),
            Pods = (int)Entier(Pods, 3000),
            Prospection = (int)Entier(Prospection, 300),
            RangsPose = Rangs(RangsPose, "1,2"),
            RangsRecolte = Rangs(RangsRecolte, "1,2"),
            PotionObligatoire = OuiNon(PotionObligatoire, true),
        };

        /// <summary>Sans service de réglages (tests, outil), la valeur de départ.</summary>
        private static T Lire<T>(Func<T> lire, T defaut)
        {
            try { return lire(); }
            catch { return defaut; }
        }
    }

    /// <summary>Les réglages des percepteurs à un moment donné (valeurs de départ = Altérya ; XP : Dofus 2.x).</summary>
    public sealed record ReglesPercepteurs
    {
        public bool Actif { get; init; } = true;
        public int MaxParGuilde { get; init; } = 10;
        public bool UnParSousZone { get; init; } = true;
        public int PartKamasPourcent { get; init; } = 1;
        public int PartXpPourcent { get; init; } = ReglagesPercepteurs.PartXpDofus2;
        /// <summary>Sagesse du percepteur (D1b-221) : +1 % d'XP gardée par point, comme Dofus 2.x.</summary>
        public int Sagesse { get; init; }
        public int Pods { get; init; } = 3000;
        public int Prospection { get; init; } = 300;
        public IReadOnlySet<int> RangsPose { get; init; } = new HashSet<int> { 1, 2 };
        public IReadOnlySet<int> RangsRecolte { get; init; } = new HashSet<int> { 1, 2 };
        public bool PotionObligatoire { get; init; } = true;
    }
}
