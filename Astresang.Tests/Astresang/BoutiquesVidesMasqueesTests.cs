using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.VentePnj;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-215 (DV.167) : les boutiques sans catalogue sont masquées (cosmétiques, action 11, et marchands ordinaires,
    /// action 1) ; le PNJ reste et garde ses autres actions ; un catalogue rend la boutique d'elle-même.
    /// </summary>
    [Collection("BoutiquesVides")]
    public sealed class BoutiquesVidesMasqueesTests : IDisposable
    {
        private readonly Dictionary<int, int> _catalogues = new() { [6831] = 0, [115] = 0, [999] = 12 };

        public BoutiquesVidesMasqueesTests()
        {
            BoutiquesVides.TailleCatalogue = id => _catalogues.TryGetValue(id, out int n) ? n : 0;
            BoutiquesVides.MasquerForce = true;
        }

        public void Dispose()
        {
            BoutiquesVides.TailleCatalogue = null;
            BoutiquesVides.MasquerForce = null;
        }

        private static Npcs.Template Modele(int id, params int[] actions) => new() { Id = id, Actions = actions };

        [Fact]
        public void Une_boutique_sans_catalogue_est_masquee_le_PNJ_garde_ses_autres_actions()
        {
            var cosmetiques = Modele(6831, Npcs.TradeCosmetics, Npcs.Talk);
            var marchand = Modele(115, Npcs.Trade, Npcs.Talk);
            var plein = Modele(999, Npcs.Trade, Npcs.Talk);

            Assert.Equal(new[] { Npcs.Talk }, BoutiquesVides.ActionsMontrees(cosmetiques));
            Assert.Equal(new[] { Npcs.Talk }, BoutiquesVides.ActionsMontrees(marchand));      // la famille : les marchands vides aussi
            Assert.Equal(new[] { Npcs.Trade, Npcs.Talk }, BoutiquesVides.ActionsMontrees(plein));
            Assert.False(BoutiquesVides.Masquee(6831, Npcs.Talk));                           // parler n'est jamais masqué

            var liste = BoutiquesVides.Recenser(new[] { plein, marchand, cosmetiques });
            Assert.Equal(new[] { (115, Npcs.Trade), (6831, Npcs.TradeCosmetics) }, liste);
        }

        [Fact]
        public void Un_catalogue_rend_la_boutique_et_le_reglage_coupe_ne_masque_rien()
        {
            var cosmetiques = Modele(6831, Npcs.TradeCosmetics, Npcs.Talk);
            Assert.True(BoutiquesVides.Masquee(6831, Npcs.TradeCosmetics));
            _catalogues[6831] = 3;                                                            // un catalogue arrive
            Assert.False(BoutiquesVides.Masquee(6831, Npcs.TradeCosmetics));
            Assert.Equal(new[] { Npcs.TradeCosmetics, Npcs.Talk }, BoutiquesVides.ActionsMontrees(cosmetiques));

            _catalogues[6831] = 0;
            BoutiquesVides.MasquerForce = false;
            Assert.False(BoutiquesVides.Masquee(6831, Npcs.TradeCosmetics));
        }

        [Fact]
        public void Le_mod_recoit_les_PNJ_masques_et_leurs_actions_de_boutique_T_acheter()
        {
            var modeles = new[] { Modele(999, Npcs.Trade, Npcs.Talk), Modele(115, Npcs.Trade, Npcs.Talk), Modele(6831, Npcs.TradeCosmetics, Npcs.Talk) };
            string json = System.Text.Json.JsonSerializer.Serialize(BoutiquesVides.PourLeMod(modeles));
            Assert.Equal("{\"actif\":true,\"pnj\":[{\"id\":115,\"actions\":[1]},{\"id\":6831,\"actions\":[11]}]}", json);

            BoutiquesVides.MasquerForce = false;                                              // réglage coupé : le mod ne retire rien
            Assert.Equal("{\"actif\":false,\"pnj\":[]}", System.Text.Json.JsonSerializer.Serialize(BoutiquesVides.PourLeMod(modeles)));

            Assert.Matches("^[a-z0-9][a-z0-9-]{0,40}$", BoutiquesVides.SujetMod);               // nom permis par le canal
        }

        [Fact]
        public void La_phrase_dit_une_boutique_de_cosmetiques_fermee_ou_un_marchand_vide()
        {
            Assert.Equal("Cette boutique de cosmétiques n'est pas encore ouverte.", BoutiquesVides.Phrase("fr", Npcs.TradeCosmetics));
            Assert.Equal("This cosmetics shop is not open yet.", BoutiquesVides.Phrase("en", Npcs.TradeCosmetics));
            Assert.Equal("Ce marchand n'a rien à vendre pour le moment.", BoutiquesVides.Phrase("fr", Npcs.Trade));
            Assert.Contains("boutique.cosmetiques_fermee", TextesVentePnj.Cles);
        }
    }
}
