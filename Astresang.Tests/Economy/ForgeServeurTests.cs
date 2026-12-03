using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Forge;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Xunit;
using Effect = Astresang.Server.Managers.Equipment.ItemEffect;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// La forge lisible branchée sur le serveur (étape D1b-25) : l'état gardé sur l'objet (ligne
    /// annoncée stable après une déconnexion), la fusion par <see cref="Forgemagic.Apply"/>, les
    /// refus, le stabilisant, l'orbe, et les plafonds de l'équipement (12 PA, 6 PM, 6 PO, une exo de
    /// chaque type).
    /// </summary>
    [Collection("forgemagic")]
    public class ForgeServeurTests
    {
        private const int Force = 118, Vitalite = 125, Sagesse = 124, PA = 111, PM = 128, Portee = 117;

        private static void Poids()
        {
            Forgemagic.Declare(Force, 1);
            Forgemagic.Declare(Vitalite, 0.2);
            Forgemagic.Declare(Sagesse, 3);
            Forgemagic.Declare(PA, 100, useDice: false);
            Forgemagic.Declare(PM, 90, useDice: false);
            Forgemagic.Declare(Portee, 51, useDice: false);
            ForgeServeur.DeclarerFamilles(new Dictionary<int, int[]>
            {
                [Force] = new[] { 1, 3, 10 }, [Vitalite] = new[] { 5, 15, 50 }, [Sagesse] = new[] { 1, 3, 10 },
                [PA] = new[] { 1 }, [PM] = new[] { 1 }, [Portee] = new[] { 1 },
            });
        }

        /// <summary>Une ceinture de niveau 100 : Force 10 à 20, Vitalité 100 à 200, Sagesse 10 à 30.</summary>
        private static Forgemagic.Template Ceinture => new()
        {
            Gid = 900201, Level = 100, Type = 10,
            Lines = new List<Forgemagic.TemplateLine> { new(Force, 10, 20, 0), new(Vitalite, 100, 200, 0), new(Sagesse, 10, 30, 0) },
        };

        private static List<Effect> Jet() => new() { new(Force, 15, 0, 0), new(Vitalite, 150, 0, 0), new(Sagesse, 20, 0, 0) };

        private static OptionsForge Options(int niveau = 200) => new() { NiveauMetier = niveau };

        private static long Valeur(IEnumerable<Effect> effets, int effet) => effets.Where(e => e.Effect == effet).Sum(e => e.Value);

        /// <summary>L'objet posé, enregistré en base puis relu (ce qui se passe à une déconnexion).</summary>
        private static IReadOnlyList<Effect> PoseEtRelu(double u)
        {
            var prepare = ForgeServeur.Preparer(Ceinture, Jet(), new HasardRejoue(new[] { u }))!;
            return Equipment.ParseEffects(Forgemagic.Serialize(prepare));
        }

        private static string? LigneAnnoncee(IReadOnlyList<Effect> effets, double siNouveau)
        {
            var o = ForgeServeur.Objet(Ceinture);
            var etat = ForgeServeur.Lire(o, effets, new HasardRejoue(new[] { siNouveau }), out _);
            var m = new MoteurForge(new ReglesForge(), new HasardRejoue(System.Array.Empty<double>()));
            return m.Victime(o, etat, ForgeServeur.IndexDe(o, Force), 1)?.Nom;
        }

        [Fact]
        public void La_ligne_annoncee_reste_la_meme_apres_une_deconnexion()
        {
            Poids();
            // Une rune de Force : Vitalité pèse 30, Sagesse 60. Tirage 0,3 → Vitalité ; 0,9 → Sagesse.
            var relu = PoseEtRelu(0.3);
            Assert.Contains(relu, e => e.Effect == ForgeServeur.EtatEffet && e.Text != null);
            Assert.Equal("Vitalité", LigneAnnoncee(relu, 0.9));
            Assert.Equal("Vitalité", LigneAnnoncee(Equipment.ParseEffects(Forgemagic.Serialize(relu)), 0.9));
            // Sans état gardé, un nouveau tirage change la ligne : c'était l'exploit.
            Assert.Equal("Sagesse", LigneAnnoncee(Jet(), 0.9));
            // Et l'objet déjà préparé ne l'est pas deux fois.
            Assert.Null(ForgeServeur.Preparer(Ceinture, relu, new HasardRejoue(new[] { 0.9 })));
        }

        [Fact]
        public void Une_rune_ratee_fait_baisser_la_ligne_annoncee_et_remplit_le_reliquat()
        {
            Poids();
            var relu = PoseEtRelu(0.3);
            // Chance à Force 15 sur 10-20 : 68 %. 0,95 rate ; 0 = la perte a lieu ; 0,9 = la prochaine ligne annoncée.
            var r = ForgeServeur.Fusionner(Ceinture, relu, new Forgemagic.Rune(1, Force, 1), new HasardRejoue(new[] { 0.95, 0.0, 0.9 }), Options());
            Assert.Null(r.Refusal);
            Assert.Equal(Forgemagic.Outcome.Failure, r.Outcome);
            Assert.Equal(0.68, r.Odds.Clean, 6);
            Assert.Equal(15, Valeur(r.Effects, Force));
            Assert.Equal(145, Valeur(r.Effects, Vitalite));            // 1 de poids ÷ 0,2 = 5 points
            Assert.Equal(5, r.Lost[Vitalite]);
            Assert.Equal(1.0, r.Pool, 6);
            Assert.Equal(Forgemagic.PoolChange.Up, r.PoolChange);
            Assert.Contains("Vitalité −5", r.Notice);
            // La nouvelle ligne annoncée est gardée : 0,9 → Sagesse, relue telle quelle.
            var apres = Equipment.ParseEffects(Forgemagic.Serialize(r.Effects));
            Assert.Equal("Sagesse", LigneAnnoncee(apres, 0.1));
        }

        [Fact]
        public void Une_rune_reussie_monte_la_ligne_et_le_reliquat_paie_ce_qu_il_couvre()
        {
            Poids();
            var relu = PoseEtRelu(0.3);
            var r = ForgeServeur.Fusionner(Ceinture, relu, new Forgemagic.Rune(1, Force, 1), new HasardRejoue(new[] { 0.1, 0.5 }), Options());
            Assert.Equal(Forgemagic.Outcome.Clean, r.Outcome);
            Assert.Equal(16, Valeur(r.Effects, Force));

            // Un reliquat de 5 couvre une rune Pa Force (3) : réussite sûre, sans tirage de chance.
            var avecReliquat = relu.Where(e => e.Effect != Forgemagic.PoolEffect).Append(new Effect(Forgemagic.PoolEffect, 500, 0, 0)).ToList();
            var sure = ForgeServeur.Fusionner(Ceinture, avecReliquat, new Forgemagic.Rune(1, Force, 3), new HasardRejoue(new[] { 0.5 }), Options());
            Assert.Equal(Forgemagic.Outcome.Clean, sure.Outcome);
            Assert.Equal(18, Valeur(sure.Effects, Force));
            Assert.Equal(2.0, sure.Pool, 6);
        }

        [Fact]
        public void L_exo_PA_se_pose_chauffe_l_objet_et_une_seule_exo_par_objet()
        {
            Poids();
            var relu = PoseEtRelu(0.3);
            var r = ForgeServeur.Fusionner(Ceinture, relu, new Forgemagic.Rune(1, PA, 1), new HasardRejoue(new[] { 0.05, 0.5 }), Options());
            Assert.Equal(Forgemagic.Outcome.Clean, r.Outcome);
            Assert.Equal(0.10, r.Odds.Clean, 6);
            Assert.Equal(1, Valeur(r.Effects, PA));
            string etat = r.Effects.Single(e => e.Effect == ForgeServeur.EtatEffet).Text!;
            Assert.Contains("c=10;", etat);
            Assert.Contains("n=1;", etat);

            var relue = Equipment.ParseEffects(Forgemagic.Serialize(r.Effects));
            var pm = ForgeServeur.Fusionner(Ceinture, relue, new Forgemagic.Rune(1, PM, 1), new HasardRejoue(new[] { 0.0 }), Options());
            Assert.NotNull(pm.Refusal);
            Assert.Contains("déjà une exo", pm.Refusal);
            Assert.Equal(Forgemagic.Serialize(relue), Forgemagic.Serialize(pm.Effects));

            // Une exo sur autre chose que PA, PM ou Portée n'existe pas.
            var autre = ForgeServeur.Fusionner(new Forgemagic.Template { Gid = 900202, Level = 50, Type = 10, Lines = new List<Forgemagic.TemplateLine> { new(Force, 1, 5, 0) } },
                new List<Effect> { new(Force, 3, 0, 0) }, new Forgemagic.Rune(1, Vitalite, 5), new HasardRejoue(new[] { 0.1, 0.1 }), Options());
            Assert.NotNull(autre.Refusal);
        }

        [Fact]
        public void Les_niveaux_du_metier_bloquent_sans_depenser_la_rune()
        {
            Poids();
            var relu = PoseEtRelu(0.3);
            var ra = ForgeServeur.Fusionner(Ceinture, relu, new Forgemagic.Rune(1, Force, 10), new HasardRejoue(new[] { 0.1 }), Options(50));
            Assert.Contains("niveau 60", ra.Refusal);
            Assert.Equal(Forgemagic.Serialize(relu), Forgemagic.Serialize(ra.Effects));
            var exo = ForgeServeur.Fusionner(Ceinture, relu, new Forgemagic.Rune(1, PA, 1), new HasardRejoue(new[] { 0.1 }), Options(99));
            Assert.Contains("niveau 100", exo.Refusal);
        }

        [Fact]
        public void L_orbe_rend_le_jet_d_origine_et_le_stabilisant_refroidit()
        {
            Poids();
            var relu = PoseEtRelu(0.3);
            var monte = ForgeServeur.Fusionner(Ceinture, relu, new Forgemagic.Rune(1, Force, 1), new HasardRejoue(new[] { 0.1, 0.5 }), Options());
            var exo = ForgeServeur.Fusionner(Ceinture, monte.Effects, new Forgemagic.Rune(1, PA, 1), new HasardRejoue(new[] { 0.05, 0.5 }), Options());
            Assert.Equal(16, Valeur(exo.Effects, Force));
            Assert.Equal(1, Valeur(exo.Effects, PA));

            var stabilise = ForgeServeur.Outil(Ceinture, exo.Effects, ReglagesForge.StabilisantParDefaut, new HasardRejoue(System.Array.Empty<double>()), Options());
            Assert.Null(stabilise.Refusal);
            string etat = stabilise.Effects.Single(e => e.Effect == ForgeServeur.EtatEffet).Text!;
            Assert.Contains("c=0;", etat);
            Assert.Contains("b=5;", etat);
            Assert.NotNull(ForgeServeur.Outil(Ceinture, exo.Effects, ReglagesForge.StabilisantParDefaut, new HasardRejoue(System.Array.Empty<double>()), Options(80)).Refusal);

            Assert.NotNull(ForgeServeur.Outil(Ceinture, exo.Effects, 17272, new HasardRejoue(new[] { 0.4 }), Options()).Refusal); // orbe mineur : niveau 60
            var orbe = ForgeServeur.Outil(Ceinture, exo.Effects, 17273, new HasardRejoue(new[] { 0.4 }), Options());
            Assert.Null(orbe.Refusal);
            Assert.Equal(15, Valeur(orbe.Effects, Force));
            Assert.Equal(0, Valeur(orbe.Effects, PA));
            Assert.Equal(0, Forgemagic.PoolOf(orbe.Effects), 6);
        }

        [Fact]
        public void Apply_passe_par_la_forge_lisible()
        {
            Poids();
            var r = Forgemagic.Apply(Ceinture, Jet(), new Forgemagic.Rune(1, Force, 1), new System.Random(3));
            Assert.Null(r.Refusal);
            Assert.Contains(r.Effects, e => e.Effect == ForgeServeur.EtatEffet);
            Assert.NotNull(r.Notice);
        }

        [Fact]
        public void Plafonds_12_PA_6_PM_6_PO_et_une_seule_exo_de_chaque_type()
        {
            Assert.Equal(5, PlafondsEquipement.BonusPlafonne("PA", 6, 7, new int[0]));      // 13 PA → 12
            Assert.Equal(4, PlafondsEquipement.BonusPlafonne("PA", 4, 7, new int[0]));      // 11 PA : rien ne change
            Assert.Equal(1, PlafondsEquipement.BonusPlafonne("PA", 2, 7, new[] { 1, 1 })); // deux exos PA = une
            Assert.Equal(3, PlafondsEquipement.BonusPlafonne("PM", 4, 3, new int[0]));
            Assert.Equal(6, PlafondsEquipement.BonusPlafonne("Portée", 7, 0, new int[0]));
        }

        [Fact]
        public void La_fiche_du_personnage_suit_les_plafonds()
        {
            Poids();
            Forgemagic.Declare(new Forgemagic.Template { Gid = 900211, Level = 100, Type = 1, Lines = new List<Forgemagic.TemplateLine> { new(PA, 1, 7, 0) } });
            Forgemagic.Declare(new Forgemagic.Template { Gid = 900212, Level = 100, Type = 1, Lines = new List<Forgemagic.TemplateLine> { new(Force, 1, 7, 0) } });
            var session = GameSession.SinSocket();
            using (SessionContext.Push(session))
            {
                // 7 PA d'un objet qui les donne : 6 + 7 = 13 PA, la fiche en montre 12.
                Equipment.Add(9002110, template: 900211, quantity: 1, 0, "[[111,7,0,0]]");
                Equipment.RememberWorn(9002110, 0, Equipment.ByUid(9002110)!.Effects);
                Assert.Equal(12, StatsHandler.GetPlayerMaxAp());
                // La fiche que le jeu affiche (Equipment.Bonuses) suit la même règle.
                if (Equipment.Bonuses().TryGetValue(1, out long affiche)) Assert.Equal(12 - StatsHandler.PlayerInnateAp(), affiche);

                Equipment.Move(9002110, Equipment.Bag);
                Equipment.RememberWorn(9002110, Equipment.Bag, Equipment.ByUid(9002110)!.Effects);

                // Deux objets avec chacun une exo PA : une seule compte.
                Equipment.Add(9002121, template: 900212, quantity: 1, 2, "[[118,5,0,0],[111,1,0,0]]");
                Equipment.Add(9002122, template: 900212, quantity: 1, 4, "[[118,5,0,0],[111,1,0,0]]");
                Equipment.RememberWorn(9002121, 2, Equipment.ByUid(9002121)!.Effects);
                Equipment.RememberWorn(9002122, 4, Equipment.ByUid(9002122)!.Effects);
                Assert.Equal(1, StatsHandler.GetEquipBonus(1));
                if (Equipment.Bonuses().TryGetValue(1, out long deuxExos)) Assert.Equal(1, deuxExos);
            }
        }
    }
}
