using System.IO;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Tests.Content;
using Astresang.World.Quests;
using Xunit;
using QuestsServeur = Astresang.Server.Managers.Quests;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-83 : l'XP des quêtes reçoit le bonus que la fenêtre de quête affiche.
    /// </summary>
    /// <remarks>
    /// Suite de D1b-78 (succès). La fenêtre de quête (<c>ld.nyf</c>, <c>ld.hqe</c>) passe à <c>lg.nza</c>
    /// l'emplacement 0x5e de <c>ezw</c>, soit <c>eet+0x214</c> = <c>hox.f1 − 100</c> ; les succès lisent
    /// l'emplacement 0x60, <c>eet+0x218</c> = <c>hox.f2 − 100</c>. La part (f4) est la même. Le serveur
    /// rejoue <c>hox {1: 105, 2: 105, 4: 100}</c> : +5 % des deux côtés aujourd'hui, mais chacun suit son champ.
    /// </remarks>
    [Collection(EntreeEnJeu.Nom)]
    public class QuestBonusTests
    {
        /// <summary>Le hox de la capture : f1 = 105, f2 = 105, f4 = 100.</summary>
        private static readonly byte[] HoxCapture = { 0x08, 0x69, 0x10, 0x69, 0x20, 0x64 };

        private static QuestStep Step(int level, double duration, double xpRatio, double kamasRatio)
            => new QuestStep
            {
                Id = 1, OptimalLevel = level, Duration = duration,
                Rewards = new[] { new QuestReward { ExperienceRatio = xpRatio, KamasRatio = kamasRatio } },
            };

        [Fact]
        public void La_fenetre_de_quete_lit_son_bonus_dans_le_champ_1_du_hox()
        {
            Assert.Equal((5, 100), Achievements.ExperienceModifierOf(HoxCapture, Achievements.QuestRateField));

            // f1 = 110, f2 = 105 : la quête prend 10 %, le succès garde 5 %.
            byte[] differents = { 0x08, 0x6E, 0x10, 0x69, 0x20, 0x64 };
            Assert.Equal((10, 100), Achievements.ExperienceModifierOf(differents, Achievements.QuestRateField));
            Assert.Equal((5, 100), Achievements.ExperienceModifierOf(differents));

            // f1 absent : comme le client, −100 (rien d'affiché, rien de payé).
            Assert.Equal((-100, 100), Achievements.ExperienceModifierOf(new byte[] { 0x10, 0x69, 0x20, 0x64 },
                                                                        Achievements.QuestRateField));
        }

        [Fact]
        public void Le_bonus_s_applique_a_l_xp_de_quete_et_pas_aux_kamas()
        {
            var step = Step(10, 1, 1, 1);
            var reward = step.Rewards[0];

            // Base(10) = 7 200 ; × 1.05f en flottants comme lg.nza : 7 559.
            Assert.Equal((7_559L, 280L), QuestsServeur.Amounts(step, reward, 10, 5, 100));
            Assert.Equal((7_200L, 280L), QuestsServeur.Amounts(step, reward, 10));

            // La part : moitié, rien.
            Assert.Equal(3_600, QuestsServeur.Amounts(step, reward, 10, 0, 50).Experience);
            Assert.Equal(0, QuestsServeur.Amounts(step, reward, 10, 5, 0).Experience);
        }

        [Fact]
        public void Une_vraie_etape_de_quete_paie_ce_que_la_fenetre_affiche()
        {
            if (!File.Exists(Paths.QuestsJson)) return;

            var step = new QuestCatalogue().Step(227);
            Assert.NotNull(step);
            Assert.Equal(30, step!.OptimalLevel);
            var reward = QuestsServeur.RewardFor(step, 30);
            Assert.NotNull(reward);

            // Niveau 30, durée 1, ratio 1 : Base(30) = 38 400, affiché avec +5 % = 40 320 (calcul
            // flottant refait à part, essais\emplacements.txt) ; kamas 30² + 600 − 20 = 1 480.
            Assert.Equal((40_320L, 1_480L), QuestsServeur.Amounts(step, reward!, 30, 5, 100));
            // Ce que le serveur payait avant D1b-83.
            Assert.Equal(38_400L, QuestsServeur.Amounts(step, reward!, 30).Experience);
        }

        [Fact]
        public void Le_serveur_paie_les_quetes_avec_le_hox_qu_il_envoie_a_l_entree_en_jeu()
        {
            string manifest = Paths.ContentFile(WorldEntryContent.AuthoredFile);
            if (!File.Exists(manifest)) return;

            WorldEntryContent.Load(manifest);
            Assert.True(WorldEntryContent.Ready);

            // entry.json rejoue le hox officiel : +5 % et toute la part pour les quêtes, comme les succès.
            Assert.Equal((5, 100), Achievements.ExperienceModifier(Achievements.QuestRateField));
            Assert.Equal((5, 100), Achievements.ExperienceModifier());
        }
    }
}
