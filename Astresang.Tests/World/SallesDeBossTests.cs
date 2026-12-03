using System;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>Salles de boss et ordres des salles (étape D1b-121, point 7 de D1b-126).</summary>
    [Collection("MapManager")]
    public class SallesDeBossTests
    {
        private const long Allumee = 107485184, Eteinte = 107484160;

        private static MobSpawnManager.MobGroup Groupe(long salle)
        {
            using var fiche = JsonDocument.Parse(
                $"{{\"groupes_entiers\": {{\"{Allumee}\": true, \"{Eteinte}\": false}}}}");
            bool entier = Parcours.SallesEntieres(fiche.RootElement).Contains(salle);

            MobSpawnManager.EnsureMonsterData();
            return new MobSpawnManager.MobGroup
            {
                MobId = -1,
                CellId = 300,
                Modular = !entier,
                Members = MobSpawnManager.ComposeRoom(new[] { 744, 745, 749, 756 },
                                                      new[] { 780, 676, 677, 681, 675, 673 }, 4, 5, salle),
            };
        }

        [Theory]
        [InlineData(Allumee, 1, 8)]   // allumée : entier, même seul
        [InlineData(Allumee, 8, 8)]
        [InlineData(Eteinte, 1, 4)]   // éteinte : la règle générale
        [InlineData(Eteinte, 8, 8)]
        public void Le_champ_par_salle_decide_de_la_taille_du_combat(long salle, int joueurs, int monstres)
        {
            Assert.Equal(monstres, MobSpawnManager.MembersFor(Groupe(salle), joueurs).Count);
        }

        [Theory]
        [InlineData(Allumee, false)]
        [InlineData(Eteinte, true)]
        public void L_apercu_du_groupe_suit_le_champ(long salle, bool paliers)
        {
            var groupe = Groupe(salle);
            var alternatives = Pb.New();
            ConnectionProtocol.AddAlternatives(alternatives, groupe.Members);

            string apercu = Convert.ToHexString(ConnectionProtocol.MobGroupActor(groupe).Build());
            string lesPaliers = Convert.ToHexString(alternatives.Build());

            // Allumée : pas de paliers, le jeu montre tout le monde. Éteinte : 1, 5, 6, 7 et 8 joueurs.
            Assert.Equal(paliers, apercu.Contains(lesPaliers, StringComparison.Ordinal));
        }

        [Fact]
        public void Le_champ_est_eteint_partout_tant_qu_aucune_source_ne_l_allume()
        {
            foreach (var (donjon, fiche) in Parcours.Fiches)
            {
                Assert.Empty(fiche.GroupesEntiers);
                foreach (long salle in fiche.Combats) Assert.False(Parcours.GroupeEntier(donjon, salle));
            }
        }

        [Theory]
        [InlineData(46, 107485184L, new[] { 780, 676, 677, 681 })]
        [InlineData(49, 166990850L, new[] { 1188, 1184, 1185, 1186 })]
        [InlineData(10, 149427200L, new[] { 257, 258, 260 })]
        [InlineData(44, 102760963L, new[] { 943, 939, 940 })]
        public void Les_compagnons_obliges_sont_dans_les_quatre_premiers(int donjon, long salle, int[] premiers)
        {
            MobSpawnManager.EnsureMonsterData();
            var chefs = Parcours.ChefsDe(donjon, salle)!;

            var groupe = new MobSpawnManager.MobGroup
            {
                Modular = true,
                Members = MobSpawnManager.ComposeRoom(new[] { 744, 745 }, chefs, 4, 5, salle),
            };

            Assert.Equal(premiers,
                         MobSpawnManager.MembersFor(groupe, 1).Select(m => m.Monster!.Id).Take(premiers.Length));
        }

        [Fact]
        public void Le_Comte_est_seul_et_Qu_Tan_est_le_boss_de_son_temple()
        {

            Assert.Equal(new[] { 3416 }, Parcours.GroupeDe(71, 112203523));
            Assert.Equal(new[] { 1195 }, Parcours.Fiches[96].Boss);
        }

        [Theory]
        [InlineData(19, 193729536L, 5)]
        [InlineData(46, 107485184L, 5)]
        [InlineData(50, 96209926L, 6)]
        [InlineData(52, 116392450L, 5)]
        [InlineData(67, 110101506L, 5)]
        [InlineData(96, 182455296L, 3)]
        [InlineData(105, 181669888L, 5)]
        public void Le_boss_est_dans_la_salle_ou_le_client_le_fait_vaincre(int donjon, long derniere, int salles)
        {
            var combats = Parcours.Fiches[donjon].Combats;

            Assert.Equal(salles, combats.Count);
            Assert.Equal(derniere, combats[^1]);
            Assert.Empty(combats.Intersect(Parcours.CartesSansCombat));
        }
    }
}
