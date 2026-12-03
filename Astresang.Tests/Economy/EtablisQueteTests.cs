using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Astresang.Server.Securite.Controles;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Étape D1b-65 (reprise de D1a-34 et D1b-42) : établis posés par élément, catalogue des
    /// établis de quête sans place, portée des compétences de récolte, import des recettes.
    /// </summary>
    [Collection("forgemagic")]
    public class EtablisQueteTests
    {
        [Fact]
        public void Un_etabli_pose_sur_un_element_offre_sa_competence()
        {
            Workshops.ResetPlaced();
            try
            {
                using var doc = JsonDocument.Parse(@"{ ""100:7"": { ""tipo"": 13, ""habilidades"": [421], ""fuente"": ""test"" },
                                                       ""mal:8"": { ""tipo"": 13, ""habilidades"": [151] } }");
                Workshops.LoadPlaced(doc.RootElement);
                Assert.Equal(1, Workshops.PlacedCount);   // la clé illisible est ignorée
                Assert.True(Workshops.TryGetPlaced(100L, 7, out var etabli));
                Assert.Equal(new[] { 421 }, etabli.Skills);
                Assert.Contains(421, Workshops.OfferedSkills());
                var (connues, inconnues) = Workshops.SkillsWithoutStation(new[] { 421 });
                Assert.Empty(connues);
                Assert.Empty(inconnues);
            }
            finally { Workshops.ResetPlaced(); }
        }

        [Fact]
        public void Une_competence_sans_etabli_hors_catalogue_est_signalee()
        {
            Workshops.ResetPlaced();
            string fichier = Path.Combine(Path.GetTempPath(), $"etablis-{System.Guid.NewGuid():N}.json");
            try
            {
                File.WriteAllText(fichier, @"{ ""competences"": { ""999001"": { ""raison"": ""quête"" } } }");
                Workshops.LoadUnplaced(fichier);
                var (connues, inconnues) = Workshops.SkillsWithoutStation(new[] { 999001, 999002 });
                Assert.Equal(new[] { 999001 }, connues);
                Assert.Equal(new[] { 999002 }, inconnues);
            }
            finally
            {
                Workshops.ResetPlaced();
                File.Delete(fichier);
            }
        }

        [Fact]
        public void Le_catalogue_du_jeu_ne_liste_que_des_competences_sans_atelier()
        {
            if (!File.Exists(Paths.Resolve(Workshops.UnplacedFile)) || !File.Exists(Paths.WorkshopsJson)) return;
            Workshops.Initialize();
            Assert.Equal(15, Workshops.Unplaced.Count);           // D1b-69 : 14 posées sur 72 ; D1b-42 : 21 de plus ; D1b-103 : 12 posées, 1 non fabricable ; D1b-235 lot 16 : 9 posées (supposées)
            Assert.Contains(206, Workshops.Unplaced.Keys);        // huile de foie (candidats ambigus)
            Assert.DoesNotContain(390, Workshops.Unplaced.Keys);  // bière forte : posée au lot 16 de D1b-235 (supposée)
            var offertes = Workshops.OfferedSkills();
            Assert.DoesNotContain(Workshops.Unplaced.Keys, s => offertes.Contains(s));
        }

        [Fact]
        public void La_peche_se_juge_a_la_portee_de_sa_competence()
        {
            // Case 0 et case 6 : six pas d'écart, aucune case marchable connue.
            Assert.False(ControleInteractifs.APortee(0, 6).Accepte);
            Assert.True(ControleInteractifs.APortee(0, 6, null, porteeCompetence: 10).Accepte);
            Assert.False(ControleInteractifs.APortee(0, 13, null, porteeCompetence: 10).Accepte);
        }

        [Fact]
        public void Les_recettes_ne_se_reimportent_que_si_le_reglage_le_permet()
        {
            Assert.False(RecipeManager.ShouldImport(fileExists: true, allowed: false));
            Assert.False(RecipeManager.ShouldImport(fileExists: false, allowed: true));
            Assert.True(RecipeManager.ShouldImport(fileExists: true, allowed: true));
        }
    }
}
