using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Forge;
using Astresang.Server.Managers;
using Xunit;
using Effect = Astresang.Server.Managers.Equipment.ItemEffect;
using VueMod = AstresangFix.Astresang.ForgeLisible.VueForge;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Étape D1b-64 : « Fusionner tout » du jeu branché sur la forge lisible (<see cref="FusionTout"/>,
    /// la boucle de <c>WorkshopHandler.MergeSlottedAsync</c> rejouée ici sur le vrai moteur), et ce que
    /// la fenêtre montre de plus : cases « S'arrêter si une ligne baisse » et « Poids », poids des
    /// runes et de l'objet, stabilisant et orbes du sac.
    /// </summary>
    [Collection("forgemagic")]
    public class FusionToutTests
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

        private static List<Effect> Jet(int force = 15) => new() { new(Force, force, 0, 0), new(Vitalite, 150, 0, 0), new(Sagesse, 20, 0, 0) };

        /// <summary>L'objet posé (ligne annoncée tirée à <paramref name="u"/>), enregistré puis relu.</summary>
        private static IReadOnlyList<Effect> Pose(double u, int force = 15)
            => Equipment.ParseEffects(Forgemagic.Serialize(ForgeServeur.Preparer(Ceinture, Jet(force), new HasardRejoue(new[] { u }))!));

        private static long Valeur(IEnumerable<Effect> effets, int effet) => effets.Where(e => e.Effect == effet && e.Text == null).Sum(e => e.Value);

        /// <summary>La boucle de « Fusionner tout » du serveur, sans réseau : runes Fo +1 une à une.</summary>
        private static (int Posees, int Reussies, string? Fin, IReadOnlyList<Effect> Effets) FusionnerTout(
            IReadOnlyList<Effect> effets, int nombre, bool arret, IHasard hasard)
        {
            var rune = new Forgemagic.Rune(1, Force, 1);
            bool sousLeMax = FusionTout.SousLeMax(Ceinture, effets, Force);
            int posees = 0, reussies = 0;
            string? fin = null;
            for (int n = 0; n < nombre; n++)
            {
                var r = ForgeServeur.Fusionner(Ceinture, effets, rune, hasard, new OptionsForge { NiveauMetier = 200, ArretSiBaisse = arret });
                if (r.Refusal == null) { posees++; if (r.Succeeded) reussies++; effets = r.Effects; }
                fin = FusionTout.Arret(Ceinture, effets, Force, r, arret, sousLeMax);
                if (fin != null) break;
            }
            return (posees, reussies, fin, effets);
        }

        [Fact]
        public void Fusionner_tout_s_arrete_au_maximum_de_la_ligne()
        {
            Poids();
            // Force 15 → 20 : cinq réussites (tirage 0 = réussite, 0,5 = la ligne annoncée suivante).
            var hasard = new HasardRejoue(Enumerable.Repeat(new[] { 0.0, 0.5 }, 5).SelectMany(x => x));
            var (posees, reussies, fin, effets) = FusionnerTout(Pose(0.3), 30, arret: true, hasard);
            Assert.Equal(5, posees);
            Assert.Equal(5, reussies);
            Assert.Equal("maximum atteint", fin);
            Assert.Equal(20, Valeur(effets, Force));
            Assert.Equal(0, hasard.Restants);   // pas une rune de trop
        }

        [Fact]
        public void Fusionner_tout_s_arrete_si_une_ligne_baisse_quand_la_case_est_cochee()
        {
            Poids();
            // 0,99 rate, 0 = la perte a lieu (Vitalité, annoncée par 0,3), 0,5 = la ligne annoncée suivante.
            var (posees, reussies, fin, effets) = FusionnerTout(Pose(0.3), 30, arret: true, new HasardRejoue(new[] { 0.99, 0.0, 0.5 }));
            Assert.Equal(1, posees);
            Assert.Equal(0, reussies);
            Assert.Equal("arrêt : Vitalité a baissé", fin);
            Assert.Equal(145, Valeur(effets, Vitalite));
            Assert.Equal(15, Valeur(effets, Force));
        }

        [Fact]
        public void Fusionner_tout_continue_si_la_case_est_decochee()
        {
            Poids();
            // Rune 1 ratée (Vitalité −5, +1 au reliquat) ; rune 2 payée par le reliquat (un seul tirage : la
            // ligne annoncée) ; rune 3 réussie. Les trois runes demandées sont posées.
            var hasard = new HasardRejoue(new[] { 0.99, 0.0, 0.5, 0.5, 0.0, 0.5 });
            var (posees, reussies, fin, effets) = FusionnerTout(Pose(0.3), 3, arret: false, hasard);
            Assert.Equal(3, posees);
            Assert.Equal(2, reussies);
            Assert.Null(fin);
            Assert.Equal(17, Valeur(effets, Force));
            Assert.Equal(0, hasard.Restants);
        }

        [Fact]
        public void Fusionner_tout_s_arrete_sur_une_rune_refusee_sans_la_depenser()
        {
            Poids();
            // Métier niveau 50 : une rune Ra (niveau 60) est refusée tout de suite.
            var effets = Pose(0.3);
            var r = ForgeServeur.Fusionner(Ceinture, effets, new Forgemagic.Rune(3, Force, 10), new HasardRejoue(System.Array.Empty<double>()),
                                           new OptionsForge { NiveauMetier = 50 });
            Assert.NotNull(r.Refusal);
            Assert.StartsWith("rune bloquée (", FusionTout.Arret(Ceinture, r.Effects, Force, r, true, true));
        }

        [Fact]
        public void Une_ligne_deja_au_maximum_continue_en_over_et_une_exo_posee_arrete()
        {
            Poids();
            var reussie = new Forgemagic.Result { Outcome = Forgemagic.Outcome.Clean };
            var ratee = new Forgemagic.Result { Outcome = Forgemagic.Outcome.Failure };
            var over = Jet(21);
            // Partie sous le maximum : arrêt ; partie déjà au maximum : on continue en over.
            Assert.Equal("maximum atteint", FusionTout.Arret(Ceinture, over, Force, reussie, true, partiSousLeMax: true));
            Assert.Null(FusionTout.Arret(Ceinture, over, Force, reussie, true, partiSousLeMax: false));
            Assert.False(FusionTout.SousLeMax(Ceinture, Jet(20), Force));
            Assert.True(FusionTout.SousLeMax(Ceinture, Jet(19), Force));
            // Une exo PA (la ceinture n'a pas de ligne PA) : posée → fin ; ratée → on continue.
            Assert.Equal("exo posée", FusionTout.Arret(Ceinture, Jet(), PA, reussie, true, false));
            Assert.Null(FusionTout.Arret(Ceinture, Jet(), PA, ratee, true, false));
        }

        [Fact]
        public void Le_nombre_de_runes_est_borne_par_le_sac_et_par_le_reglage()
        {
            Assert.Equal(30, FusionTout.Nombre(500, 30));
            Assert.Equal(ReglagesForge.FusionToutMaxParDefaut, FusionTout.Nombre(5000, 5000));
            Assert.Equal(1, FusionTout.Nombre(0, 5));
            Assert.Equal("Forge : « Fusionner tout » : 3 runes posées, 1 réussie ; arrêt : Vitalité a baissé.",
                         FusionTout.Bilan(3, 1, "arrêt : Vitalité a baissé"));
            Assert.Equal("Forge : « Fusionner tout » : 1 rune posée, 1 réussie.", FusionTout.Bilan(1, 1, null));
        }

        [Fact]
        public void La_case_poids_se_coche_sans_toucher_aux_autres()
        {
            const long perso = 990001;
            ForgeServeur.Cocher(perso, reliquat: false, arret: false);
            ForgeServeur.Cocher(perso, poids: true);
            Assert.Equal((false, false, true), ForgeServeur.CasesDe(perso));
            ForgeServeur.Cocher(perso, arret: true);
            Assert.Equal((false, true, true), ForgeServeur.CasesDe(perso));
        }

        [Fact]
        public void La_vue_avancee_donne_les_poids_le_stabilisant_et_les_orbes_et_le_mod_les_ecrit()
        {
            Poids();
            var sac = new Dictionary<int, int> { [ReglagesForge.StabilisantParDefaut] = 2, [17272] = 1 };
            var vue = Server.Ajouts.Forge.VueForge.De(Ceinture, Pose(0.3), new HasardRejoue(System.Array.Empty<double>()),
                new OptionsForge { NiveauMetier = 200 }, g => sac.TryGetValue(g, out int n) ? n : 0, avance: true);

            Assert.True(vue.Avance);
            var force = vue.Lignes.Single(l => l.Effet == Force);
            Assert.Equal(new[] { 1.0, 3.0, 10.0 }, force.Runes.Select(r => r.Poids));
            Assert.Equal(1.0, force.PoidsPoint);
            Assert.Equal(2, vue.Outils.Count);
            Assert.Equal("", vue.Outils[0].Bloque);
            Assert.Equal(2, vue.Outils[0].DansLeSac);
            // L'orbe de niveau 60 ne remet pas à zéro une ceinture de niveau 100.
            Assert.Equal("objets jusqu'au niveau 60 seulement", vue.Outils[1].Bloque);

            var mod = VueMod.Lire(ForgeMod.Ecrire(vue));
            Assert.True(mod.Avance);
            Assert.Equal(2, mod.Outils.Count);
            var forceMod = mod.LigneDe(Force);
            Assert.Equal(3.0, forceMod.Runes[1].Poids);
            Assert.Equal("75 % · 3", mod.ChanceAvecPoids(new VueMod.Rune { Chance = 75, Poids = 3 }, couleur: false));
            Assert.Contains("Stabilisant ×2 : chaleur à 0", mod.TexteOutils());
            Assert.Contains("Orbe : objets jusqu'au niveau 60 seulement", mod.TexteOutils());
            Assert.StartsWith("Poids ", mod.TextePoids());
            Assert.Contains("1/pt", mod.SuffixePoids(forceMod));

            // Sans la case « Poids », rien de plus ; un orbe du bon niveau sert.
            sac[17273] = 1;
            var simple = VueMod.Lire(ForgeMod.Ecrire(Server.Ajouts.Forge.VueForge.De(Ceinture, Pose(0.3), new HasardRejoue(System.Array.Empty<double>()),
                new OptionsForge { NiveauMetier = 200 }, g => sac.TryGetValue(g, out int n) ? n : 0)));
            Assert.False(simple.Avance);
            Assert.Equal("", simple.TextePoids());
            Assert.Equal("75 %", simple.ChanceAvecPoids(new VueMod.Rune { Chance = 75, Poids = 3 }, couleur: false));
            Assert.Contains("Orbe ×1 : jets d'origine", simple.TexteOutils());
        }
    }
}
