using System;
using System.IO;
using Astresang.Protocol;
using Astresang.Server.Network;
using Astresang.Server.Ajouts.CombatsGroupe;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-246 : les kae du placement annoncent le CHEF de chaque camp (ce qui allume les verrous
    /// chez lui seul), les verrous gardent leur état pour qui entre, et la case « rejoindre
    /// automatiquement les combats du groupe » est gardée par personnage.
    /// </summary>
    
    public class VerrousEtRejoindreAutoTests
    {
        private static FightInstance Combat(long id, int joueurs)
        {
            var f = new FightInstance(id, 154010883, 153883910) { DefenderLeaderId = -5 };
            for (int i = 1; i <= joueurs; i++)
                f.AddPlayer(new Fighter { Id = i, Name = "J" + i, Level = 50, MaxHP = 100, CurrentHP = 100 });
            f.AddMonster(new Fighter { Id = -1, Name = "M", IsMonster = true, MonsterId = 3273, MaxHP = 10, CurrentHP = 10 });
            return f;
        }

        [Fact]
        public void Seul_le_kae_porte_le_joueur_comme_avant()
        {
            var f = Combat(9401, 1);
            Assert.Equal(new long[] { 1 }, RejoindreCombat.ChefsDesCamps(f, 1));
        }

        [Fact]
        public void A_plusieurs_le_kae_porte_le_chef_pour_tout_le_monde()
        {
            var f = Combat(9402, 3);
            // Avant : un kae par joueur (1, 2, 3) et le dernier, 3, devenait le chef chez tous.
            Assert.Equal(new long[] { 1 }, RejoindreCombat.ChefsDesCamps(f, 1));
            Assert.Equal(new long[] { 1 }, RejoindreCombat.ChefsDesCamps(f, 3));
        }

        [Fact]
        public void En_duel_chacun_recoit_son_camp_en_dernier()
        {
            var f = new FightInstance(9403, 1, 2);
            f.AddPlayer(new Fighter { Id = 10, Name = "A", Level = 50, MaxHP = 100, CurrentHP = 100 });
            f.AddOpponent(new Fighter { Id = 20, Name = "B", Level = 50, MaxHP = 100, CurrentHP = 100 });
            Assert.Equal(new long[] { 20, 10 }, RejoindreCombat.ChefsDesCamps(f, 10));
            Assert.Equal(new long[] { 10, 20 }, RejoindreCombat.ChefsDesCamps(f, 20));
        }

        [Fact]
        public void Qui_entre_voit_les_verrous_du_chef()
        {
            var f = Combat(9404, 1);
            var o = new RejoindreCombat.Ouvert { Combat = 9404, Carte = 154010883 };
            RejoindreCombat.Poser(o);
            try
            {
                Assert.False(RejoindreCombat.EtatOption(9404, RejoindreCombat.OptionFerme));
                Assert.True(RejoindreCombat.Basculer(f, 1, RejoindreCombat.OptionFerme));
                Assert.True(RejoindreCombat.EtatOption(9404, RejoindreCombat.OptionFerme));
                // Le kau d'entrée porte l'état (f4 = 1) : f3 option 2, f4 1, f5 combat.
                var kau = ProtoMessage.Parse(RejoindreCombat.OptionMaj(9404, RejoindreCombat.OptionFerme, true));
                Assert.Contains(kau.Fields, x => x.FieldNumber == 4 && x.VarIntValue == 1);
                Assert.False(RejoindreCombat.EtatOption(1, RejoindreCombat.OptionFerme));   // combat inconnu
            }
            finally { RejoindreCombat.Oublier(9404); }
        }

        [Fact]
        public void L_entree_d_office_ne_vaut_que_pour_qui_a_coche()
        {
            Assert.False(RejoindreAutomatique.EntreDOffice(forceParLeServeur: false, coche: false));
            Assert.True(RejoindreAutomatique.EntreDOffice(false, true));
            Assert.True(RejoindreAutomatique.EntreDOffice(true, false));
        }

        [Fact]
        public void La_case_est_gardee_par_personnage_en_base()
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"auto-{Guid.NewGuid():N}.db");
            var avant = RejoindreAutomatique.ConnexionForcee;
            try
            {
                RejoindreAutomatique.ConnexionForcee = $"Data Source={fichier};Pooling=False";
                RejoindreAutomatique.Oublier();
                Assert.False(RejoindreAutomatique.Coche(7));          // non par défaut
                Assert.True(RejoindreAutomatique.Changer(7, true));
                Assert.False(RejoindreAutomatique.Coche(8));
                RejoindreAutomatique.Oublier();                       // relu de la base, pas du cache
                Assert.True(RejoindreAutomatique.Coche(7));
                Assert.True(RejoindreAutomatique.Changer(7, false));
                RejoindreAutomatique.Oublier();
                Assert.False(RejoindreAutomatique.Coche(7));
            }
            finally
            {
                RejoindreAutomatique.ConnexionForcee = avant;
                RejoindreAutomatique.Oublier();
                try { File.Delete(fichier); } catch { }
            }
        }

        [Fact]
        public void Le_verrou_et_la_case_du_groupe_ont_leur_route()
        {
            // Le jzx n'atteignait jamais la chaîne du combat (vu en jeu : « PAQUET CLIENT NON GÉRÉ »).
            var codes = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(
                Astresang.Server.Ajouts.Commun.Aiguillage.RoutesDeclarees(typeof(RejoindreCombat).Assembly), r => r.Type));
            Assert.Contains(RejoindreCombat.OpBasculer, codes);
            Assert.Contains(RejoindreAutomatique.OpActiver, codes);
            Assert.Contains(RejoindreAutomatique.OpDesactiver, codes);
        }

        [Fact]
        public void Les_etats_envoyes_au_groupe_ont_la_forme_lue_dans_le_client()
        {
            // ilc / ijy { f1 : le membre }.
            byte[] on = RejoindreAutomatique.Etat(42, true), off = RejoindreAutomatique.Etat(42, false);
            Assert.Contains("type.ankama.com/ilc", System.Text.Encoding.ASCII.GetString(on));
            Assert.Contains("type.ankama.com/ijy", System.Text.Encoding.ASCII.GetString(off));
        }
    }
}
