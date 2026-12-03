using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>Étape D1b-134 (G060) : les bourses et les coffres donnent leurs kamas (effet 194 du client).</summary>
    [Collection("Réglages du serveur")]
    public sealed class EffetKamasTests : System.IDisposable
    {
        public EffetKamasTests() => EffetKamas.ActifPourTests = () => true;
        public void Dispose() => EffetKamas.ActifPourTests = null;

        private const long Mille = 1000, CoffreMin = 2001, CoffreMax = 4000;
        private const int ObjetDuTresor = 11308;
        private const int GroupeAbsent = 999_041;   // groupe absent des tables du client et de datos/boites_supposees.json (le 41 y a un contenu supposé depuis D1b-303)

        private static EtatUsage Etat() => new(50, 0, new Dictionary<int, int>(), 100, _ => 0);
        private static long AuPlusHaut(long min, long max) => max;

        [Fact]
        public void Une_bourse_donne_le_montant_de_sa_fiche()
        {
            var plan = UsageObjets.Planifier(new[] { new Equipment.ItemEffect(194, 0, Mille, 0) }, "", Etat(), false, AuPlusHaut);
            Assert.True(plan.Consomme);
            Assert.Equal(Mille, Assert.Single(plan.Actions).Montant);
            Assert.Empty(plan.Inconnus);
        }

        [Fact]
        public void Un_coffre_tire_entre_ses_deux_nombres()
        {
            var effet = new[] { new Equipment.ItemEffect(194, 0, CoffreMin, CoffreMax) };
            Assert.Equal(CoffreMax, UsageObjets.Planifier(effet, "", Etat(), false, AuPlusHaut).Actions.Single().Montant);
            Assert.Equal(CoffreMin, UsageObjets.Planifier(effet, "", Etat(), false, (min, max) => min).Actions.Single().Montant);
        }

        [Fact]
        public void Un_coffre_au_contenu_inconnu_reste_entier()
        {
            var plan = UsageObjets.Planifier(new[]
            {
                new Equipment.ItemEffect(222, GroupeAbsent, 1, 0),
                new Equipment.ItemEffect(194, 0, CoffreMin, CoffreMax),
            }, "", Etat(), false, AuPlusHaut);
            Assert.False(plan.Consomme);
            Assert.Empty(plan.Actions);
        }

        [Fact]
        public void Allume_au_depart_comme_l_officiel_et_eteint_une_bourse_reste_dans_le_sac()
        {
            // D1b-242 : allumé au départ (à l'officiel, une bourse donne ses kamas) ; éteint au panel, comme avant.
            EffetKamas.ActifPourTests = null;
            Assert.Equal("true", Astresang.Server.Reglages.ReglagesServeur.DeclaresDans(typeof(EffetKamas).Assembly)
                .Single(r => r.Cle == EffetKamas.Cle).Defaut);
            EffetKamas.ActifPourTests = () => false;

            var bourse = UsageObjets.Planifier(new[] { new Equipment.ItemEffect(194, 0, Mille, 0) }, "", Etat(), false, AuPlusHaut);
            Assert.False(bourse.Consomme);

            var tresor = UsageObjets.Planifier(new[]
            {
                new Equipment.ItemEffect(194, 0, CoffreMin, CoffreMax),
                new Equipment.ItemEffect(193, 0, ObjetDuTresor, 0),
            }, "", Etat(), false, AuPlusHaut);
            Assert.True(tresor.Consomme);
            Assert.Equal(193, Assert.Single(tresor.Actions).Effet.Effect);
        }

        [Fact]
        public void En_combat_une_bourse_reste_fermee()
        {
            var plan = UsageObjets.Planifier(new[] { new Equipment.ItemEffect(194, 0, Mille, 0) }, "", Etat(), true, AuPlusHaut);
            Assert.Equal(MessageJeu.ImpossibleEnCombat, plan.Refus);
        }

        [Fact]
        public void Les_kamas_arrivent_au_joueur()
        {
            var s = GameSession.SinSocket();
            s.State.Kamas = 5;
            using (SessionContext.Push(s))
            {
                var objet = new Equipment.Item { Uid = 1, Template = 8815 };
                var traitement = UsageObjets.Traitement(194);
                Assert.NotNull(traitement);
                traitement!.Appliquer(new ContexteUsage(null, null, objet), new Equipment.ItemEffect(194, 0, Mille, 0), Mille).Wait();
                Assert.Equal(5 + Mille, s.State.Kamas);
            }
        }
    }
}
