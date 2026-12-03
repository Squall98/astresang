using System.IO;
using System.Linq;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-309d : les gestes que le joueur du banc apprend (datos/banc-monstres.json) : pousser un monstre pour
    /// qu'il bute contre un autre (Draguisla, Sam Sagaz, Qu'Tan), finir collé au boss sous un état (Golosorak),
    /// invoquer puis frapper ce qui lève l'Invulnérable près du boss (Lonyon) ; et le 952 posé sur un allié qui ne
    /// tombe plus avec son lanceur.
    /// </summary>
    public class BancGestesDuJoueurTests
    {
        private static Fighter Monstre(long id, int monstre, int cell) => new()
        {
            Id = id, TeamId = 1, CellId = cell, MonsterId = monstre, MaxHP = 1000, CurrentHP = 1000, IsMonster = true,
        };

        private static int Case(int depuis, int dx, int dy)
        {
            var (x, y) = MapGeometry.CellToPoint(depuis);
            return MapGeometry.PointToCell(x + dx, y + dy);
        }

        [Fact]
        public void Les_nouvelles_regles_se_lisent()
        {
            string fichier = Path.Combine(TrouverLaRacine(), "datos", "banc-monstres.json");
            var plans = BancRejeu.LireManoeuvres(File.ReadAllText(fichier));
            Assert.Equal(new[] { 7174 }, plans[7175].Pousser);
            Assert.Equal(24983, plans[7175].RetraitPA);
            Assert.True(BancRejeu.AdesRegles(plans[7175]));
            Assert.Equal(93, plans[3373].EtatFinirColle);
            Assert.True(BancRejeu.AdesRegles(plans[3373]));
            Assert.Equal(629, plans[3761].Invoquer);
            Assert.Equal(new[] { 3646 }, plans[3761].FrapperPres);
            Assert.True(BancRejeu.AdesRegles(plans[3761]));
            Assert.Equal(new[] { 4266 }, plans[4266].Contre);
        }

        [Fact]
        public void La_poussee_part_d_en_face_et_seulement_si_le_monstre_bute_colle_a_l_autre()
        {
            int pousse = 300;
            var sol = Enumerable.Range(0, MapGeometry.MaxCells).ToHashSet();
            // L'autre à deux cases dans l'axe : une case libre, le pousse bute contre lui.
            int contre = Case(pousse, 2, 0);
            var lanceurs = BancRejeu.LanceursDePoussee(pousse, new[] { contre }, sol, new[] { contre }.ToHashSet());
            Assert.Contains(Case(pousse, -1, 0), lanceurs);
            Assert.Contains(Case(pousse, -BancRejeu.PousseePorteeMax, 0), lanceurs);
            Assert.DoesNotContain(Case(pousse, 0, -1), lanceurs);

            // À cinq cases : la poussée de trois ne le fait pas buter.
            int loin = Case(pousse, 5, 0);
            Assert.Empty(BancRejeu.LanceursDePoussee(pousse, new[] { loin }, sol, new[] { loin }.ToHashSet()));

            // Contre un mur, collé à l'autre sur le côté : la poussée vaut aussi (dégâts de poussée, l'autre à côté).
            int cote = Case(pousse, 0, 1);
            var sansMur = sol.Where(c => c != Case(pousse, 1, 0)).ToHashSet();
            Assert.Contains(Case(pousse, -1, 0),
                BancRejeu.LanceursDePoussee(pousse, new[] { cote }, sansMur, new[] { cote }.ToHashSet()));
        }

        [Fact]
        public void Un_952_sur_un_allie_reste_au_nom_de_celui_qui_le_porte()
        {
            var cascasaure = Monstre(-2, 7174, 300);
            var draguisla = Monstre(-1, 7175, 301);
            var joueur = new Fighter { Id = 10, TeamId = 0, CellId = 302 };
            Assert.True(EffectEngine.DesactiveSurUnAllie(cascasaure, draguisla));
            Assert.False(EffectEngine.DesactiveSurUnAllie(draguisla, draguisla));
            Assert.False(EffectEngine.DesactiveSurUnAllie(cascasaure, joueur));
            Assert.False(EffectEngine.DesactiveSurUnAllie(joueur, new Fighter { Id = 11, TeamId = 0 }));
        }

        [Fact]
        public void Tuer_colle_a_un_autre_du_meme_boss_compte()
        {
            var plan = BancRejeu.LireManoeuvres("{ \"1195\": { \"geste\": \"regles\", \"tuerPres\": [3502] } }")[1195];
            var qutan = Monstre(-1, 1195, 100);
            var jumeau = Monstre(-2, 1195, 300);
            var tain = Monstre(-3, 3502, Case(300, 1, 0));
            var joueur = new Fighter { Id = 10, TeamId = 0, CellId = 400 };
            Assert.False(BancRejeu.PeutFrapper(plan, tain, joueur, qutan));
            Assert.True(BancRejeu.PeutFrapper(plan, tain, joueur, qutan, new[] { jumeau }));
        }

        [Fact]
        public void Hors_ligne_veut_dire_ni_sur_la_ligne_ni_sur_la_diagonale()
        {
            Assert.True(BancRejeu.EnLigneOuDiagonale(300, Case(300, 4, 0)));
            Assert.True(BancRejeu.EnLigneOuDiagonale(300, Case(300, 0, -3)));
            Assert.True(BancRejeu.EnLigneOuDiagonale(300, Case(300, 2, -2)));
            Assert.False(BancRejeu.EnLigneOuDiagonale(300, Case(300, 2, 1)));
            var plans = BancRejeu.LireManoeuvres(File.ReadAllText(Path.Combine(TrouverLaRacine(), "datos", "banc-monstres.json")));
            Assert.True(plans[4016].HorsLigne);
            Assert.True(BancRejeu.AdesRegles(plans[4016]));
        }

        private static string TrouverLaRacine()
        {
            var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Astresang.sln"))) dir = dir.Parent;
            return dir!.FullName;
        }
    }
}
