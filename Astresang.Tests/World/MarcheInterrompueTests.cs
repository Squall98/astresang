using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Marche;
using Astresang.Server.Securite.Controles;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>Étape D1b-132 (INV-300) : changer de route en marchant, mesuré au vrai clic.</summary>
    public sealed class MarcheInterrompueTests
    {
        // La marche mesurée : 311 -> 506 au Temple des Douze, arrêt, puis reprise depuis l'arrêt.
        private static List<int> Chemin() => MarcheInterrompue.Deplier(new long[] { 311, 506 });

        [Fact]
        public void Le_chemin_se_deplie_case_par_case()
        {
            var chemin = Chemin();

            Assert.Equal(311, chemin[0]);
            Assert.Equal(506, chemin[^1]);
            for (int i = 1; i < chemin.Count; i++)
            {
                var (x, y) = MapGeometry.CellToPoint(chemin[i - 1]);
                var (u, v) = MapGeometry.CellToPoint(chemin[i]);
                Assert.True(System.Math.Abs(u - x) <= 1 && System.Math.Abs(v - y) <= 1);
            }
        }

        [Fact]
        public void On_s_arrete_sur_une_case_que_l_on_a_eu_le_temps_d_atteindre()
        {
            var chemin = Chemin();

            Assert.Equal(3, MarcheInterrompue.PasDeLArret(chemin, chemin[3], 120, 60));
            Assert.Equal(1, MarcheInterrompue.PasDeLArret(chemin, chemin[1], 5, 60));      // celle où il entre
        }

        [Fact]
        public void Pas_plus_vite_que_le_controle_de_marche()
        {
            var chemin = Chemin();

            Assert.Equal(-1, MarcheInterrompue.PasDeLArret(chemin, chemin[3], 119, 60));
            Assert.Equal(-1, MarcheInterrompue.PasDeLArret(chemin, chemin[^1], 10, 60));
        }

        [Fact]
        public void Jamais_hors_du_chemin_accepte()
        {
            var chemin = Chemin();
            int dehors = Enumerable.Range(0, MapGeometry.MaxCells).First(c => !chemin.Contains(c));

            Assert.Equal(-1, MarcheInterrompue.PasDeLArret(chemin, dehors, 100_000, 60));
        }

        [Fact]
        public void Le_controle_refuse_toujours_un_depart_qui_n_est_pas_l_arret()
        {
            var chemin = Chemin();

            Assert.False(ControleMarche.Chemin(chemin[2], new[] { chemin[4], chemin[5] }, _ => true).Accepte);
            Assert.True(ControleMarche.Chemin(chemin[4], new[] { chemin[4], chemin[5] }, _ => true).Accepte);
        }

        [Fact]
        public void Pas_d_arret_derriere_un_mur_du_depliage()
        {
            var chemin = Chemin();
            int mur = chemin[2];

            Assert.True(MarcheInterrompue.CasesMarchables(chemin, 1, c => c != mur));
            Assert.False(MarcheInterrompue.CasesMarchables(chemin, 3, c => c != mur));
        }

        [Fact]
        public void La_case_d_avance_est_pretee_pas_donnee()
        {
            // Relecture croisée du 23/11 : arrêts au 1er pas en boucle. Avec la dette d'une case reportée sur
            // le chemin suivant, le 2e arrêt immédiat est refusé : il faut le temps d'une case.
            var chemin = Chemin();
            const long ms = 60;
            int dette = 1;

            Assert.Equal(1, MarcheInterrompue.PasDeLArret(chemin, chemin[1], 0, ms));
            Assert.Equal(-1, MarcheInterrompue.PasDeLArret(chemin, chemin[1], 0 - dette * ms, ms));
            Assert.Equal(1, MarcheInterrompue.PasDeLArret(chemin, chemin[1], 60 - dette * ms, ms));
        }

        [Fact]
        public void Une_case_traversable_compte_en_chemin_jamais_a_l_arrivee()
        {
            // Mesuré au vrai clic le 23/11 (carte 153880323) : le jeu passe par la case 411, mov = 1 et
            // nonWalkableDuringRP = 1. Chemin 282 -> 383 -> 411 -> 469 -> 473 en points clés.
            var chemin = new[] { 282, 383, 411, 469, 473 };
            System.Func<int, bool> marchable = c => c != 411;
            System.Func<int, bool> traversable = c => c == 411;

            Assert.False(ControleMarche.Chemin(282, chemin, marchable).Accepte);
            Assert.True(ControleMarche.Chemin(282, chemin, marchable, traversable).Accepte);
            Assert.False(ControleMarche.Chemin(282, new[] { 282, 383, 411 }, marchable, traversable).Accepte);
        }

        [Fact]
        public void Pas_d_arret_sur_une_case_traversable()
        {
            var chemin = Chemin();
            int t = chemin[2];

            Assert.True(MarcheInterrompue.CasesMarchables(chemin, 3, c => c != t, c => c == t));
            Assert.False(MarcheInterrompue.CasesMarchables(chemin, 2, c => c != t, c => c == t));
        }
    }
}
