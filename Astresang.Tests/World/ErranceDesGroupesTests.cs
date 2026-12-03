using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Errance;
using Astresang.Server.Managers;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>Étape D1b-132 (INV-024, INV-032) : le chemin d'un groupe qui erre ; D1b-243 : rythme, laisse, réglages.</summary>
    public sealed class ErranceDesGroupesTests
    {
        private const int Depart = 286;

        [Fact]
        public void Le_chemin_part_du_groupe_et_avance_case_par_case()
        {
            var permises = Enumerable.Range(0, MapGeometry.MaxCells).ToHashSet();
            var hasard = new Random(132);
            for (int i = 0; i < 200; i++)
            {
                var chemin = ErranceDesGroupes.Choisir(Depart, 3, permises, _ => true, new HashSet<int> { Depart }, hasard);

                Assert.InRange(chemin.Count, 2, 4);
                Assert.Equal(Depart, chemin[0]);
                for (int j = 1; j < chemin.Count; j++)
                {
                    Assert.Equal(1, MapGeometry.Distance(chemin[j - 1], chemin[j]));
                    Assert.Contains(ErranceDesGroupes.Sens(chemin[j - 1], chemin[j]), new[] { 1, 3, 5, 7 });
                }
            }
        }

        [Fact]
        public void Il_ne_finit_que_sur_une_case_permise_et_libre()
        {
            int libre = MapGeometry.GetNeighbors(Depart).First();
            int prise = MapGeometry.GetNeighbors(Depart).Last();
            var permises = new HashSet<int> { libre, prise };
            var hasard = new Random(132);
            for (int i = 0; i < 50; i++)
            {
                var chemin = ErranceDesGroupes.Choisir(Depart, 3, permises, _ => true, new HashSet<int> { Depart, prise }, hasard);
                Assert.Equal(libre, chemin[^1]);
            }
        }

        [Fact]
        public void Enferme_il_reste_ou_il_est()
        {
            var permises = Enumerable.Range(0, MapGeometry.MaxCells).ToHashSet();

            Assert.Empty(ErranceDesGroupes.Choisir(Depart, 3, permises, c => c == Depart, new HashSet<int> { Depart }, new Random(1)));
        }

        [Fact]
        public void L_errance_est_allumee_au_depart_avec_des_valeurs_supposees()
        {
            var r = new ReglagesErrance().Declarer().ToDictionary(x => x.Cle);
            Assert.Equal("true", r[ErranceDesGroupes.CleActif].Defaut, ignoreCase: true);
            Assert.Equal(ErranceDesGroupes.PauseDefaut.ToString(), r[ErranceDesGroupes.ClePause].Defaut);
            Assert.Equal(ErranceDesGroupes.PasDefaut.ToString(), r[ErranceDesGroupes.ClePas].Defaut);
            Assert.Equal(ErranceDesGroupes.RayonDefaut.ToString(), r[ErranceDesGroupes.CleRayon].Defaut);
        }

        [Fact]
        public void Le_delai_d_un_groupe_tombe_entre_la_moitie_et_une_fois_et_demie_de_la_pause()
        {
            var hasard = new Random(243);
            for (int i = 0; i < 500; i++)
                Assert.InRange(ErranceDesGroupes.Delai(30, hasard), 15_000, 45_000);
        }

        [Fact]
        public void Un_groupe_vu_pour_la_premiere_fois_attend_son_delai_puis_bouge_puis_rattend()
        {
            ErranceDesGroupes.Oublier();
            var g = new MobSpawnManager.MobGroup { MobId = -9_243_001, CellId = Depart };
            var hasard = new Random(1);

            Assert.Empty(ErranceDesGroupes.Prets(new[] { g }, 30, 0, hasard));
            Assert.Empty(ErranceDesGroupes.Prets(new[] { g }, 30, 14_000, hasard));
            var prets = ErranceDesGroupes.Prets(new[] { g }, 30, 46_000, hasard);
            Assert.Single(prets);
            Assert.Equal(Depart, prets[0].Suivi.Origine);
            Assert.Empty(ErranceDesGroupes.Prets(new[] { g }, 30, 46_001, hasard));
            ErranceDesGroupes.Oublier();
        }

        [Fact]
        public void Pas_plus_de_deux_groupes_par_carte_dans_la_meme_seconde()
        {
            ErranceDesGroupes.Oublier();
            var groupes = Enumerable.Range(1, 5).Select(i => new MobSpawnManager.MobGroup { MobId = -9_243_100 - i, CellId = 200 + i }).ToList();
            var hasard = new Random(2);
            ErranceDesGroupes.Prets(groupes, 30, 0, hasard);
            Assert.Equal(ErranceDesGroupes.MaxParCarte, ErranceDesGroupes.Prets(groupes, 30, 100_000, hasard).Count);
            Assert.Equal(ErranceDesGroupes.MaxParCarte, ErranceDesGroupes.Prets(groupes, 30, 100_000, hasard).Count);
            ErranceDesGroupes.Oublier();
        }

        [Fact]
        public void La_laisse_garde_le_groupe_pres_de_sa_case_d_origine()
        {
            var toutes = Enumerable.Range(0, MapGeometry.MaxCells).ToHashSet();
            var laisse = ErranceDesGroupes.DansLaLaisse(toutes, Depart, 5);
            Assert.Contains(Depart, laisse);
            Assert.All(laisse, c => Assert.True(MapGeometry.Distance(Depart, c) <= 5));
            Assert.DoesNotContain(toutes.First(c => MapGeometry.Distance(Depart, c) > 5), laisse);

            // Parti de loin de son origine, il ne peut que s'en rapprocher.
            int loin = toutes.First(c => MapGeometry.Distance(Depart, c) == 7);
            var hasard = new Random(3);
            for (int i = 0; i < 50; i++)
            {
                var chemin = ErranceDesGroupes.Choisir(loin, 3, laisse, _ => true, new HashSet<int> { loin }, hasard);
                Assert.True(MapGeometry.Distance(Depart, chemin[^1]) <= 5);
            }
        }

    }
}
