using System.IO;
using Astresang.Launcher;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-235 (lot 14) : « moves » de supplements.json, où le jeu emmène le personnage quand un objectif est fait.
    /// Quête 1595 : Elvis Irr envoie en prison (9161), le squelette en fait sortir (9162) ; la cellule n'a ni porte ni bord.
    /// </summary>
    public class DeplacementsApresObjectifTests
    {
        [Fact]
        public void La_prison_de_1595_est_ecrite_et_rien_d_autre_n_emmene()
        {
            var complements = QuestSupplements.Load(Paths.ContentFile(QuestSupplements.AuthoredFile));
            Assert.Equal((145229569L, 303), complements.MoveAfter(9161));
            Assert.Equal(145229569L, complements.MoveAfter(9162)?.Map);
            Assert.Null(complements.MoveAfter(9163));
        }

        [Fact]
        public void Une_ligne_moves_se_lit_avec_sa_carte_et_sa_case()
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"supplements-moves-{System.Guid.NewGuid():N}.json");
            try
            {
                File.WriteAllText(fichier, "{ \"moves\": [ { \"objective\": 12, \"map\": 34, \"cell\": 56 } ] }");
                var lu = QuestSupplements.Load(fichier);
                Assert.Equal((34L, 56), lu.MoveAfter(12));
                Assert.Null(lu.MoveAfter(13));
            }
            finally
            {
                File.Delete(fichier);
            }
        }
    }
}
