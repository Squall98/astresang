using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>Étape D1b-242 : le kit de départ en objet consommable, réglé au panel (module « Départ »).</summary>
    [Collection("Réglages du serveur")]
    public sealed class KitDepartTests : System.IDisposable
    {
        private readonly Dictionary<string, string> _reglages = new();

        public KitDepartTests() => KitDepart.ReglagesPourTests = c => _reglages.TryGetValue(c, out var v) ? v : null;

        public void Dispose()
        {
            KitDepart.ReglagesPourTests = null;
            KitDepart.ClesPourTests = null;
        }

        private static EtatUsage Etat() => new(1, 0, new Dictionary<int, int>(), 100, _ => 0);

        [Fact]
        public void Quatre_reglages_au_module_Depart_eteint_au_depart()
        {
            var declares = ReglagesServeur.DeclaresDans(typeof(KitDepart).Assembly)
                .Where(r => r.Cle.StartsWith("kit_depart.")).ToDictionary(r => r.Cle);
            Assert.Equal(new[] { KitDepart.CleActif, KitDepart.CleContenu, KitDepart.CleKamas, KitDepart.CleObjet },
                         declares.Keys.OrderBy(k => k));
            Assert.All(declares.Values, r => Assert.Equal("Départ", r.Module));
            Assert.Equal("false", declares[KitDepart.CleActif].Defaut);
            Assert.Equal("27318", declares[KitDepart.CleObjet].Defaut);
            Assert.Equal("", declares[KitDepart.CleContenu].Defaut);
            Assert.Equal("0", declares[KitDepart.CleKamas].Defaut);
        }

        [Fact]
        public void Le_contenu_se_lit_objet_x_quantite()
        {
            Assert.Equal(new[] { (10207, 1), (287, 10) }, KitDepart.LireContenu("10207x1,287x10"));
            Assert.Equal(new[] { (287, 13), (311, 1) }, KitDepart.LireContenu(" 287 x 10 ; 311, 287*3 "));
            Assert.Empty(KitDepart.LireContenu("")!);
            Assert.Null(KitDepart.LireContenu("pain"));
            Assert.Null(KitDepart.LireContenu("287x0"));
            Assert.Null(KitDepart.LireContenu("287x-2"));
        }

        [Fact]
        public void Le_panel_refuse_un_contenu_illisible_et_remet_en_forme()
        {
            var r = ReglagesServeur.DeclaresDans(typeof(KitDepart).Assembly).Single(x => x.Cle == KitDepart.CleContenu);
            Assert.Equal("10207x1,287x10", r.Verifier!("10207, 287 x 10"));
            Assert.Equal("", r.Verifier!(""));
            Assert.Null(r.Verifier!("des pains"));
        }

        [Fact]
        public void Eteint_la_creation_ne_donne_que_le_kit_habituel()
        {
            var kit = new List<(int, int)> { (10207, Equipment.Bag) };
            _reglages[KitDepart.CleContenu] = "287x10";
            Assert.Same(kit, KitDepart.Avec(kit));
        }

        [Fact]
        public void Allume_la_creation_donne_aussi_l_objet_du_kit()
        {
            _reglages[KitDepart.CleActif] = "true";
            _reglages[KitDepart.CleContenu] = "287x10";
            var kit = KitDepart.Avec(new List<(int, int)> { (10207, Equipment.Bag) });
            Assert.Equal(new[] { (10207, Equipment.Bag), (27318, Equipment.Bag) }, kit);
        }

        [Fact]
        public void Allume_mais_vide_aucun_objet_inutile()
        {
            _reglages[KitDepart.CleActif] = "true";
            var kit = new List<(int, int)> { (10207, Equipment.Bag) };
            Assert.Same(kit, KitDepart.Avec(kit));
            _reglages[KitDepart.CleKamas] = "500";
            Assert.Equal(2, KitDepart.Avec(kit).Count);
        }

        [Fact]
        public void L_objet_du_kit_s_ouvre_et_part()
        {
            _reglages[KitDepart.CleContenu] = "287x10";
            Assert.True(KitDepart.EstLeKit(27318));
            Assert.False(KitDepart.EstLeKit(8815));
            var plan = UsageObjets.Planifier(KitDepart.EffetsDuKit, "", Etat(), false);
            Assert.True(plan.Consomme);
            Assert.Equal(KitDepart.Effet, Assert.Single(plan.Actions).Effet.Effect);
            Assert.Empty(plan.Inconnus);
        }

        [Fact]
        public void Un_kit_vide_reste_dans_le_sac_et_en_combat_aussi()
        {
            Assert.Equal(MessageJeu.PasLesConditions, UsageObjets.Planifier(KitDepart.EffetsDuKit, "", Etat(), false).Refus);
            _reglages[KitDepart.CleKamas] = "100";
            Assert.Equal(MessageJeu.ImpossibleEnCombat, UsageObjets.Planifier(KitDepart.EffetsDuKit, "", Etat(), true).Refus);
        }

        [Fact]
        public void Les_kamas_du_kit_arrivent_au_joueur()
        {
            _reglages[KitDepart.CleKamas] = "250";
            var s = GameSession.SinSocket();
            s.State.Kamas = 7;
            using (SessionContext.Push(s))
            {
                var traitement = UsageObjets.Traitement(KitDepart.Effet)!;
                var ctx = new ContexteUsage(null, null, new Equipment.Item { Uid = 1, Template = 27318 });
                traitement.Appliquer(ctx, KitDepart.EffetsDuKit[0], 1).Wait();
                Assert.Equal(257, s.State.Kamas);
                Assert.Single(ctx.Messages);
            }
        }

        [Fact]
        public void Le_kit_ne_porte_pas_les_effets_de_l_objet_du_client()
        {
            var lignes = new[] { new Forgemagic.TemplateLine(209, 1, 27268, 27268) };
            Assert.Empty(Forgemagic.Roll(new Forgemagic.Template { Gid = 27318, Lines = lignes }, new System.Random(1)));
            Assert.Single(Forgemagic.Roll(new Forgemagic.Template { Gid = 27319, Lines = lignes }, new System.Random(1)));
        }

        [Fact]
        public void Le_nom_du_kit_part_au_mod_par_cle_de_texte()
        {
            KitDepart.ClesPourTests = m => m == 27318 ? (959964L, 959965L) : null;
            string json = KitDepart.AvecTextes("{\"textes_du_jeu\":{\"1147964\":{\"fr\":\"Malus de gains\"}}}");
            var textes = JsonNode.Parse(json)!["textes_du_jeu"]!.AsObject();
            Assert.Equal("Kit de départ", (string?)textes["959964"]!["fr"]);
            Assert.Equal("Starter kit", (string?)textes["959964"]!["en"]);
            Assert.NotNull(textes["959965"]);
            Assert.Equal("Malus de gains", (string?)textes["1147964"]!["fr"]);

            Assert.Contains("959964", KitDepart.AvecTextes("{}"));
            KitDepart.ClesPourTests = _ => null;
            Assert.Equal("{}", KitDepart.AvecTextes("{}"));
        }
    }
}
