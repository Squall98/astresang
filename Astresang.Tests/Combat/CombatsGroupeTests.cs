using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.CombatsGroupe;
using Astresang.Server.Handlers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Les combats à plusieurs contre des monstres (étape D1b-07) : qui entre avec le chef,
    /// combien d'XP pour chacun, et qui est encore dans un combat après en être parti.
    /// </summary>
    public class CombatsGroupeTests
    {
        private static CombatsGroupe.Membre Libre(long id, long carte = 100) => new(id, true, true, carte, false);

        // ─── Qui entre ──────────────────────────────────────────────────────

        [Fact]
        public void Les_membres_libres_de_la_meme_carte_suivent_le_chef_dans_l_ordre_du_groupe()
        {
            var membres = new[] { Libre(1), Libre(3), Libre(2) };
            Assert.Equal(new long[] { 3, 2 }, CombatsGroupe.QuiSuit(1, 100, membres, 4));
        }

        [Fact]
        public void Quatre_joueurs_au_plus_chef_compris()
        {
            var membres = Enumerable.Range(1, 8).Select(i => Libre(i)).ToList();
            Assert.Equal(new long[] { 2, 3, 4 }, CombatsGroupe.QuiSuit(1, 100, membres, 4));
            Assert.Empty(CombatsGroupe.QuiSuit(1, 100, membres, 1));
            Assert.Equal(7, CombatsGroupe.QuiSuit(1, 100, membres, 99).Count);
        }

        [Fact]
        public void Ni_ailleurs_ni_deja_en_combat_ni_deconnecte_ni_hors_du_jeu()
        {
            var membres = new[]
            {
                Libre(2, carte: 200),                                   // une autre carte
                new CombatsGroupe.Membre(3, true, true, 100, true),     // déjà en combat
                new CombatsGroupe.Membre(4, false, true, 100, false),   // pas connecté
                new CombatsGroupe.Membre(5, true, false, 100, false),   // à l'écran des personnages
                Libre(6),
            };
            Assert.Equal(new long[] { 6 }, CombatsGroupe.QuiSuit(1, 100, membres, 4));
        }

        // ─── L'XP ───────────────────────────────────────────────────────────

        [Fact]
        public void Seul_rien_ne_change()
        {
            Assert.Equal(1.0, CombatsGroupe.PartDeXp(57, new[] { 57 }));
            Assert.Equal(1.0, CombatsGroupe.PartDeXp(57, new List<int>()));
            Assert.Equal(1234, CombatsGroupe.XpDeBase(1234, 1.0));
        }

        [Theory]
        [InlineData(1, 1.0)]
        [InlineData(2, 1.1)]
        [InlineData(3, 1.5)]
        [InlineData(4, 2.3)]
        [InlineData(5, 3.1)]
        [InlineData(6, 3.6)]
        [InlineData(7, 4.2)]
        [InlineData(8, 4.7)]
        public void Le_coefficient_officiel_par_taille_de_groupe(int joueurs, double attendu)
            => Assert.Equal(attendu, CombatsGroupe.Coefficient(joueurs));

        [Fact]
        public void A_niveaux_egaux_chacun_a_le_coefficient_divise_par_le_nombre()
        {
            // Quatre niveaux 100 : 2,3 × 100 / 400 = 0,575 de l'XP du groupe chacun.
            var niveaux = new[] { 100, 100, 100, 100 };
            Assert.Equal(0.575, CombatsGroupe.PartDeXp(100, niveaux), 6);
            Assert.Equal(575, CombatsGroupe.XpDeBase(1000, CombatsGroupe.PartDeXp(100, niveaux)));
        }

        [Fact]
        public void Le_partage_suit_le_niveau()
        {
            var niveaux = new[] { 150, 50 };
            double haut = CombatsGroupe.PartDeXp(150, niveaux);
            double bas = CombatsGroupe.PartDeXp(50, niveaux);
            Assert.Equal(3 * bas, haut, 6);
            Assert.Equal(1.1, haut + bas, 6);
        }

        [Fact]
        public void Un_petit_niveau_ne_fait_pas_monter_le_bonus()
        {
            // L'exemple du wiki : 180, cinq 80 et deux 40 → les 40 sont sous le tiers (60) : 6 comptés.
            var niveaux = new[] { 180, 80, 80, 80, 80, 80, 40, 40 };
            Assert.Equal(6, CombatsGroupe.Comptes(niveaux));
            Assert.Equal(3.6 * 180 / niveaux.Sum(), CombatsGroupe.PartDeXp(180, niveaux), 6);
        }

        // ─── Partir d'un combat ─────────────────────────────────────────────

        private static FightInstance CombatAQuatre()
        {
            var f = new FightInstance(1, 100, 100);
            f.GeneratePlacementCells(Enumerable.Range(1, 60).ToList());
            for (int i = 1; i <= 4; i++)
                f.AddPlayer(new Fighter { Id = i, Name = "J" + i, Level = 100, MaxHP = 100, CurrentHP = 100 });
            f.AddMonster(new Fighter { Id = -1, Name = "M", IsMonster = true, MaxHP = 10, CurrentHP = 10 });
            return f;
        }

        [Fact]
        public void Celui_qui_part_n_est_plus_dans_le_combat_ni_gagnant()
        {
            var f = CombatAQuatre();
            Assert.True(f.EstaDentro(4));
            f.Salidos.Add(4);
            f.Buscar(4).CurrentHP = 0;
            f.Rojo[0].CurrentHP = 0;

            Assert.False(f.EstaDentro(4));
            Assert.False(f.HaGanado(4));
            Assert.True(f.HaGanado(1));
            Assert.False(f.EstaDentro(0));
        }

        [Fact]
        public void On_part_seul_tant_qu_un_autre_joueur_du_camp_reste_debout()
        {
            var f = CombatAQuatre();
            Assert.True(FightHandler.QuedanCompaneros(f, 1));

            foreach (long id in new long[] { 2, 3 }) f.Buscar(id).CurrentHP = 0;
            f.Salidos.Add(4);
            Assert.False(FightHandler.QuedanCompaneros(f, 1));

            // Seul contre des monstres : jamais (le combat s'arrête comme avant).
            var solo = new FightInstance(2, 100, 100);
            solo.AddPlayer(new Fighter { Id = 9, MaxHP = 1, CurrentHP = 1 });
            Assert.False(FightHandler.QuedanCompaneros(solo, 9));
        }

        // ─── Reprise D1b-51 : placement, tours, défaite d'un seul ──────────

        [Fact]
        public void Deux_prets_en_meme_temps_ne_lancent_le_combat_qu_une_fois()
        {
            // Chaque joueur est servi sous le verrou de sa session : deux « prêt » simultanés
            // voyaient tous les deux « tout le monde est prêt » et lançaient le combat deux fois.
            for (int essai = 0; essai < 200; essai++)
            {
                var f = CombatAQuatre();
                f.SetFighterReady(1);
                f.SetFighterReady(2);
                using var depart = new System.Threading.Barrier(2);
                int lances = 0;
                var t3 = System.Threading.Tasks.Task.Run(() =>
                {
                    depart.SignalAndWait();
                    if (f.SetFighterReady(3)) System.Threading.Interlocked.Increment(ref lances);
                });
                var t4 = System.Threading.Tasks.Task.Run(() =>
                {
                    depart.SignalAndWait();
                    if (f.SetFighterReady(4)) System.Threading.Interlocked.Increment(ref lances);
                });
                System.Threading.Tasks.Task.WaitAll(t3, t4);

                Assert.Equal(1, lances);
                Assert.Equal(FightState.Ongoing, f.State);
            }
        }

        [Fact]
        public void Un_pret_apres_le_depart_ne_relance_pas_le_combat()
        {
            var f = CombatAQuatre();
            for (long id = 1; id <= 3; id++) Assert.False(f.SetFighterReady(id));
            Assert.True(f.SetFighterReady(4));
            Assert.False(f.SetFighterReady(4));
            Assert.False(f.SetFighterReady(0));
        }

        [Fact]
        public void A_quatre_contre_deux_monstres_les_tours_alternent_puis_les_joueurs_finissent()
        {
            var f = new FightInstance(3, 100, 100);
            f.GeneratePlacementCells(Enumerable.Range(1, 60).ToList());
            int[] initJoueurs = { 300, 500, 100, 400 };
            for (int i = 0; i < 4; i++)
                f.AddPlayer(new Fighter { Id = i + 1, Level = 100, MaxHP = 100, CurrentHP = 100, Initiative = initJoueurs[i] });
            f.AddMonster(new Fighter { Id = -1, IsMonster = true, MaxHP = 10, CurrentHP = 10, Initiative = 450 });
            f.AddMonster(new Fighter { Id = -2, IsMonster = true, MaxHP = 10, CurrentHP = 10, Initiative = 200 });

            var ordre = f.BuildAlternatingTurnOrder().Select(x => x.Id).ToList();
            // Le meilleur joueur (500) devant le meilleur monstre (450) : joueur, monstre, joueur,
            // monstre, puis les deux joueurs restants, chaque camp par initiative.
            Assert.Equal(new long[] { 2, -1, 4, -2, 1, 3 }, ordre);
        }

        [Fact]
        public void Un_joueur_mort_d_un_camp_vainqueur_gagne_et_compte_pour_l_xp()
        {
            // Comme l'officiel : un allié tombé pendant le combat gagne avec son camp.
            var f = CombatAQuatre();
            f.Buscar(3).CurrentHP = 0;
            f.Rojo[0].CurrentHP = 0;

            Assert.True(f.HaGanado(3));
            Assert.True(f.EstaDentro(3));
            Assert.Equal(0.575, FightHandler.ParteDeXp(f, 3), 6);
        }

        [Fact]
        public void Tous_les_joueurs_morts_personne_ne_gagne()
        {
            var f = CombatAQuatre();
            for (long id = 1; id <= 4; id++) f.Buscar(id).CurrentHP = 0;

            for (long id = 1; id <= 4; id++) Assert.False(f.HaGanado(id));
            Assert.False(FightHandler.QuedanCompaneros(f, 1));
        }

        [Fact]
        public void La_part_d_xp_compte_les_joueurs_du_camp_restes_jusqu_au_bout()
        {
            var f = CombatAQuatre();
            Assert.Equal(0.575, FightHandler.ParteDeXp(f, 1), 6);

            f.Salidos.Add(4);
            Assert.Equal(1.5 / 3, FightHandler.ParteDeXp(f, 1), 6);

            // Un monstre ou quelqu'un d'absent : la part ne change rien.
            Assert.Equal(1.0, FightHandler.ParteDeXp(f, 77));
        }
    }
}
