using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Forge;
using Astresang.Server.Managers;
using Xunit;
using Effect = Astresang.Server.Managers.Equipment.ItemEffect;
using VueMod = AstresangFix.Astresang.ForgeLisible.VueForge;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// La forge lisible dans la vraie fenêtre (étape D1b-26) : la vue que le serveur donne au mod
    /// (<see cref="Server.Ajouts.Forge.VueForge"/>, <see cref="ForgeMod"/>), relue par le mod
    /// (<see cref="VueMod"/>), et les textes écrits dans la fenêtre.
    /// </summary>
    [Collection("forgemagic")]
    public class ForgeModTests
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

        private static Forgemagic.Template Ceinture => new()
        {
            Gid = 900201, Level = 100, Type = 10,
            Lines = new List<Forgemagic.TemplateLine> { new(Force, 10, 20, 0), new(Vitalite, 100, 200, 0), new(Sagesse, 10, 30, 0) },
        };

        private static List<Effect> Jet() => new() { new(Force, 15, 0, 0), new(Vitalite, 150, 0, 0), new(Sagesse, 20, 0, 0) };

        private static IReadOnlyList<Effect> Pose(double u)
            => Equipment.ParseEffects(Forgemagic.Serialize(ForgeServeur.Preparer(Ceinture, Jet(), new HasardRejoue(new[] { u }))!));

        [Fact]
        public void La_vue_du_serveur_donne_les_memes_chances_que_le_moteur_et_le_mod_la_relit()
        {
            Poids();
            var effets = Pose(0.3);
            var opt = new OptionsForge { NiveauMetier = 200 };
            var vue = Server.Ajouts.Forge.VueForge.De(Ceinture, effets, new HasardRejoue(System.Array.Empty<double>()), opt);

            Assert.True(vue.Ouverte);
            Assert.Equal(3, vue.Lignes.Count);
            var force = vue.Lignes.Single(l => l.Effet == Force);
            Assert.Equal(15, force.Valeur);
            Assert.Equal(new[] { 1, 3, 10 }, force.Runes.Select(r => r.Gain));
            // Force 15 sur 10-20 : 68 % (comme dans ForgeServeurTests), la Pa −10, la Ra −20.
            Assert.Equal(new[] { 68, 58, 48 }, force.Runes.Select(r => r.Chance));
            // Tirage 0,3 : une rune de Force qui rate fait baisser la Vitalité (la ligne annoncée).
            Assert.Equal("Vitalité", force.Runes[0].RateNom);
            Assert.True(force.Runes[0].RatePoints >= 1);
            Assert.Equal(3, vue.Exos.Count);
            Assert.Equal(30, vue.Garantie);

            var lue = VueMod.Lire(ForgeMod.Ecrire(vue));
            Assert.True(lue.Ouverte);
            Assert.Equal(900201, lue.Objet);
            var l = lue.LigneDe(Force)!;
            Assert.Equal(new[] { 68, 58, 48 }, l.Runes.Select(r => r.Chance));
            Assert.Equal("Vitalité", l.Runes[0].RateNom);
            Assert.Equal(force.Runes[0].RatePoints, l.Runes[0].RatePoints);
            Assert.Equal(3, lue.Exos.Count);
            Assert.True(lue.UtiliserReliquat);
            Assert.StartsWith("Reliquat 0 / 101", lue.TexteReliquat());
            Assert.Contains("Exo (essai", lue.TexteReliquat());
            Assert.Contains("Si une exo rate :", lue.TexteConseil());
        }

        [Fact]
        public void Les_textes_de_la_fenetre()
        {
            var r = new VueMod.Rune { Gain = 1, Chance = 90, RateNom = "Force", RatePoints = 2 };
            Assert.Equal("90 %", VueMod.Chance(r, couleur: false));
            Assert.Contains(VueMod.Vert, VueMod.Chance(r));
            Assert.Equal("sûre", VueMod.Chance(new VueMod.Rune { Sure = true }, couleur: false));
            Assert.Equal("—", VueMod.Chance(new VueMod.Rune { Bloquee = "niveau 60" }, couleur: false));
            Assert.Equal(VueMod.Orange, VueMod.CouleurDe(25));

            var l = new VueMod.Ligne { Effet = Vitalite, Nom = "Vitalité" };
            l.Runes.Add(r);
            Assert.Contains("si ça rate : Force −2", VueMod.SuffixeNom(l, avecChances: false));
            Assert.DoesNotContain("90 %", VueMod.SuffixeNom(l, avecChances: false));
            Assert.Contains("90 %", VueMod.SuffixeNom(l, avecChances: true));
            Assert.Equal("", VueMod.SuffixeNom(new VueMod.Ligne(), true));
            Assert.Equal("Utiliser le reliquat : oui", VueMod.TexteCase("Utiliser le reliquat", true));
            Assert.Equal("Utiliser le reliquat : non", VueMod.TexteCase("Utiliser le reliquat", false));
            // Une rune sûre (payée par le reliquat) n'annonce pas de ligne qui baisse.
            var sure = new VueMod.Ligne { Effet = Force };
            sure.Runes.Add(new VueMod.Rune { Sure = true, RateNom = "Force", RatePoints = 2 });
            Assert.Equal("", VueMod.SuffixeNom(sure, avecChances: false));

            var v = new VueMod { ExoPosee = "PA", Reliquat = 12.5, ReliquatMax = 101, Chaleur = 30, Bonus = 5, UtiliserReliquat = false, Conseil = "Ton reliquat suffit pour une exo PM : garde-le." };
            Assert.Equal("Reliquat 12,5 / 101 (gardé)   ·   Chaleur 30 (stabilisé +5)   ·   Exo PA posée", v.TexteReliquat());
            Assert.Equal("Ton reliquat suffit pour une exo PM : garde-le.", v.TexteConseil());
            Assert.Equal("Reliquat : 12,5 / 101 (gardé)", v.TexteReliquatCourt());
        }

        [Fact]
        public async Task La_forge_d_un_joueur_demande_la_cle_de_son_compte()
        {
            Assert.Equal(401, (await ForgeMod.RepondreAsync(0, "GET", "vue.json", null, null)).Code);
            Assert.Equal(404, (await ForgeMod.RepondreAsync(42, "GET", "autre", null, null)).Code);
            Assert.Equal(404, (await ForgeMod.RepondreAsync(42, "GET", "cases", "non", null)).Code);
            // Un compte sans personnage dans le monde : rien à lire.
            if (ForgeServeur.Active) Assert.Equal(404, (await ForgeMod.RepondreAsync(987654321, "GET", "vue.json", null, null)).Code);
            Assert.Contains("\"ouverte\":false", ForgeMod.Ecrire(Server.Ajouts.Forge.VueForge.Vue.Fermee));
        }
    }
}
