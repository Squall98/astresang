using System;
using System.Linq;
using Astresang.Server.Ajouts.Alignements;
using Astresang.World.Fights;
using Xunit;
using M = Astresang.Server.Ajouts.Alignements.Agression.Motif;

namespace Astresang.Tests.Alignements
{
    /// <summary>Étape D1b-276 : l'agression entre joueurs de camps opposés.</summary>
    public class AgressionTests
    {
        private static Agression.Joueur Bontarien(long compte = 1, int niveau = 100, bool ailes = true, long carte = 3333,
            int camp = 1, bool combat = false, bool defi = false)
            => new(compte, compte * 10, niveau, new EtatAlignement(camp, Ailes: ailes), carte, true, combat, defi);

        private static M Juger(Agression.Joueur a, Agression.Joueur? b, bool permise = true, int ecart = 30, bool active = true)
            => Agression.Juger(a, b, active, permise, ecart);

        [Fact]
        public void Deux_camps_opposes_ailes_deployees_sur_une_carte_permise_se_battent()
            => Assert.Equal(M.Acceptee, Juger(Bontarien(), Bontarien(compte: 2, camp: 2)));

        [Fact]
        public void La_carte_sans_agression_refuse()
            => Assert.Equal(M.CarteInterdite, Juger(Bontarien(), Bontarien(compte: 2, camp: 2), permise: false));

        [Theory]
        [InlineData(0, 2, (int)M.AttaquantNeutre)]
        [InlineData(1, 0, (int)M.CibleNeutre)]
        [InlineData(2, 2, (int)M.MemeCamp)]
        public void Camps(int campA, int campB, int attendu)
            => Assert.Equal((M)attendu, Juger(Bontarien(camp: campA), Bontarien(compte: 2, camp: campB)));

        [Fact]
        public void Les_ailes_sont_demandees_des_deux_cotes()
        {
            Assert.Equal(M.AttaquantSansAiles, Juger(Bontarien(ailes: false), Bontarien(compte: 2, camp: 2)));
            Assert.Equal(M.CibleSansAiles, Juger(Bontarien(), Bontarien(compte: 2, camp: 2, ailes: false)));
        }

        [Fact]
        public void L_ecart_de_niveau_se_regle()
        {
            var cible = Bontarien(compte: 2, camp: 2, niveau: 131);
            Assert.Equal(M.EcartDeNiveau, Juger(Bontarien(niveau: 100), cible, ecart: 30));
            Assert.Equal(M.Acceptee, Juger(Bontarien(niveau: 101), cible, ecart: 30));
            Assert.Equal(M.Acceptee, Juger(Bontarien(niveau: 1), Bontarien(compte: 2, camp: 2, niveau: 200), ecart: 200));
        }

        [Fact]
        public void Le_reste_refuse_aussi()
        {
            var b = Bontarien(compte: 2, camp: 2);
            Assert.Equal(M.Coupee, Juger(Bontarien(), b, active: false));
            Assert.Equal(M.CibleAbsente, Juger(Bontarien(), null));
            Assert.Equal(M.CibleAbsente, Juger(Bontarien(), b with { EnMonde = false }));
            Assert.Equal(M.AutreCarte, Juger(Bontarien(), b with { Carte = 5 }));
            Assert.Equal(M.MemeCompte, Juger(Bontarien(), b with { Compte = 1 }));
            Assert.Equal(M.EnCombat, Juger(Bontarien(combat: true), b));
            Assert.Equal(M.EnCombat, Juger(Bontarien(), b with { EnCombat = true }));
            Assert.Equal(M.Occupe, Juger(Bontarien(), b with { EnDefi = true }));
        }

        [Fact]
        public void Les_cartes_viennent_du_client()
        {
            CartesAgression.Remplacement = null;
            Assert.Equal(CartesAgression.NombreDuClient, CartesAgression.Nombre);
            Assert.Equal(8296, CartesAgression.Nombre);
            Assert.True(CartesAgression.Permise(3333));
            Assert.True(CartesAgression.Permise(133132));
            Assert.False(CartesAgression.Permise(5));
            Assert.False(CartesAgression.Permise(-1));
        }

        [Fact]
        public void Le_combat_d_agression_n_a_ni_butin_ni_defi_et_a_son_compte_a_rebours()
        {
            var r = Agression.Regles;
            Assert.Equal(1, r.TipoDelKam);
            Assert.True(r.KaaConCuentaAtras);
            Assert.False(r.HayRetos || r.ReparteBotin || r.PagaElKoliseo || r.EnfrenteHayMonstruos);
            Assert.NotSame(FightRules.Desafio, r);
            Assert.True(Agression.EstAgression(new FightInstance(1, 1, 1) { Reglas = r }));
            Assert.False(Agression.EstAgression(new FightInstance(2, 1, 1) { Reglas = FightRules.Desafio }));
        }

        [Fact]
        public void Chaque_refus_a_son_texte()
        {
            foreach (var m in Enum.GetValues<M>().Where(m => m != M.Acceptee))
                Assert.False(string.IsNullOrWhiteSpace(Agression.Texte("fr", m)));
        }
    }
}
