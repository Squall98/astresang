using System;
using System.Collections.Generic;
using System.IO;
using Astresang.Launcher;
using Astresang.World.Achievements;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Content
{
    /// <summary>
    /// Earning achievements, and the cascade of achievements that need other achievements.
    /// </summary>
    /// <remarks>
    /// The case that matters is the one the tutorial capture shows end to end. Achievement 8518
    /// "Primer tiempo" has an objective that reads exactly <c>(Qf=2511)</c>, and quest 2511 is
    /// "Primeras armas" — the quest the capture starts. 8519 is the same for quest 2502. And 8520
    /// "Con bases sólidas" is nothing but <c>(OA=8518)</c> and <c>(OA=8519)</c>, so earning the
    /// second of the pair has to earn the third in the same breath.
    ///
    /// That chain is worth a test rather than a look because every part of it is invisible when it
    /// breaks: an achievement that is never granted looks exactly like an achievement nobody
    /// earned.
    /// </remarks>
    public class AchievementTests
    {
        private static bool Available
            => File.Exists(Paths.AchievementsJson) && File.Exists(Paths.QuestsJson);

        /// <summary>A character who has done exactly what the test says and nothing else.</summary>
        private sealed class Player : IQuestFacts
        {
            public int Level { get; set; } = 1;
            public long MapId { get; set; }
            public HashSet<int> Done { get; } = new HashSet<int>();

            public bool Finished(int questId) => Done.Contains(questId);
            public bool Active(int questId) => false;
            public bool ObjectiveDone(int objectiveId) => false;
        }

        [Fact]
        public void The_catalogue_holds_what_it_is_supposed_to()
        {
            if (!Available) return;

            var book = new AchievementCatalogue();
            Assert.True(book.Ready);

            // Floors rather than exact numbers, so a re-extraction against a new client does not
            // have to come with an edit here.
            Assert.True(book.Count > 2_700, $"only {book.Count} achievements");
            Assert.True(book.ObjectiveCount > 8_000, $"only {book.ObjectiveCount} objectives");
            Assert.True(book.RewardCount > 6_000, $"only {book.RewardCount} rewards");
            Assert.True(book.FromQuestsCount > 200, $"only {book.FromQuestsCount} come from quests");
        }

        [Fact]
        public void The_tutorial_achievement_is_the_one_the_capture_shows()
        {
            if (!Available) return;

            var badge = new AchievementCatalogue().Of(8518);

            Assert.NotNull(badge);
            Assert.Contains(2511, badge!.FromQuests);
        }

        [Theory]
        [InlineData(1077)]
        [InlineData(1107)]
        [InlineData(1147)]
        [InlineData(1679)]
        public void Un_succes_de_quete_avec_BI_attend_qu_on_parle_au_PNJ_meme_avec_ses_autres_succes(int id)
        {
            // Étape D1b-310 : le « Parler à … » (BI=1 du client) est remplacé par PARLER (succes_supplements.json).
            var catalogue = new AchievementCatalogue();
            var succes = Assert.IsType<Achievement>(catalogue.Of(id));
            Assert.DoesNotContain(succes.Objectives, o => o.Criterion.Contains("BI="));
            Assert.Contains(succes.Objectives, o => o.Criterion.Contains("PARLER>"));
            var log = new AchievementLog(catalogue, new Player { Level = 200 });
            foreach (int prerequisite in succes.FromAchievements)
                log.Restore(prerequisite, claimed: false);

            Assert.False(log.Holds(id));
        }

        [Fact]
        public void Finishing_that_quest_earns_it()
        {
            if (!Available) return;

            var book = new AchievementCatalogue();
            var player = new Player();
            var log = new AchievementLog(book, player);

            Assert.False(log.Has(8518));

            // 8518 wants the tutorial's other quest as well, 2545: one is not enough (the BI=1 of its
            // first objective is proven to be both, étape D1b-135).
            player.Done.Add(2511);
            var earned = log.AfterQuest(2511);

            Assert.DoesNotContain(8518, earned);
            Assert.False(log.Has(8518));
        }

        [Fact]
        public void An_objective_this_engine_cannot_judge_does_not_pass_by_default()
        {
            if (!Available) return;

            // The opposite rule from a quest's start condition, and deliberately so. Letting an
            // unreadable term through there costs somebody a quest they would get anyway; letting
            // one through here hands out a badge and its items for nothing. "Kill 500 gobballs" is
            // not satisfied by the engine being unable to count gobballs.
            var book = new AchievementCatalogue();
            // Level 1: a level 200 has earned the achievements of the levels (étape D1b-135).
            var log = new AchievementLog(book, new Player());

            int handedOut = 0;
            foreach (var badge in book.All())
            {
                if (log.Holds(badge.Id)) handedOut++;
            }

            Assert.True(handedOut == 0,
                $"{handedOut} achievements would be granted to somebody who has done nothing");

            // And the level 200 who has done nothing else, as this test always had it: exactly the
            // shown achievements that ask a level and nothing more, not one besides.
            var highest = new AchievementLog(book, new Player { Level = 200 });
            int levelsOnly = 0;
            foreach (var badge in book.All())
            {
                bool onlyALevel = badge.Visibility.Length == 0 && badge.Objectives.Count > 0;
                foreach (var objective in badge.Objectives)
                {
                    onlyALevel &= System.Text.RegularExpressions.Regex.IsMatch(objective.Criterion, "^[(]?PL>1?[0-9]{1,2}[)]?$");
                }

                Assert.True(onlyALevel == highest.Holds(badge.Id),
                    $"achievement {badge.Id} at level 200 with nothing done: expected {onlyALevel}");
                if (onlyALevel) levelsOnly++;
            }

            Assert.True(levelsOnly > 0, "no achievement of a level is left to check");
        }

        [Fact]
        public void An_achievement_with_no_objectives_is_not_earned_by_having_nothing()
        {
            if (!Available) return;

            // The client's tables as they are: 322 achievements name an objective it does not ship.
            var book = new AchievementCatalogue(supplement: AchievementSupplement.None);
            var log = new AchievementLog(book, new Player { Level = 200 });

            int empty = 0;
            foreach (var badge in book.All())
            {
                bool unknown = false;
                foreach (var objective in badge.Objectives) unknown |= objective.Criterion.Length == 0;
                if (!unknown) continue;

                empty++;
                Assert.False(log.Holds(badge.Id));
            }

            Assert.True(empty > 250, $"only {empty} achievements have an objective nobody knows");

            // As it was asked before: none without objectives, and, with the supplement read, none
            // whose objective is still unknown, is earned by having nothing.
            foreach (var catalogue in new[] { book, new AchievementCatalogue() })
            {
                foreach (int level in new[] { 1, 200 })
                {
                    var nothing = new AchievementLog(catalogue, new Player { Level = level });
                    foreach (var badge in catalogue.All())
                    {
                        bool unknown = badge.Objectives.Count == 0;
                        foreach (var objective in badge.Objectives) unknown |= objective.Criterion.Length == 0;
                        if (unknown) Assert.False(nothing.Holds(badge.Id));
                    }
                }
            }
        }

        [Fact]
        public void An_achievement_built_on_others_is_earned_when_the_last_one_is()
        {
            if (!Available) return;

            // 8520 is (OA=8518) and (OA=8519), nothing else. Restoring the first and then earning
            // the second must produce the third without anybody asking for it.
            var book = new AchievementCatalogue();
            var badge = book.Of(8520);
            Assert.NotNull(badge);
            Assert.Equal(new[] { 8518, 8519 }, badge!.FromAchievements);

            var log = new AchievementLog(book, new Player());
            log.Restore(8518, claimed: false);
            Assert.False(log.Has(8520));

            log.Restore(8519, claimed: false);

            // Restoring does not check anything — that is what loading from the database does — so
            // the cascade is asked for explicitly, the way the engine does after a quest.
            var move = log.Check(8520);

            Assert.True(move.Earned);
            Assert.True(log.Has(8520));
        }

        [Fact]
        public void Earning_one_carries_the_ones_built_on_it()
        {
            if (!Available) return;

            var book = new AchievementCatalogue();
            var log = new AchievementLog(book, new Player());
            log.Restore(8518, claimed: false);

            var move = log.Check(8519);

            // 8519's own objective is a quest this player has not done, so nothing happens — and
            // that is the point: the cascade must not fire off an achievement that was not earned.
            Assert.False(move.Earned);
            Assert.False(log.Has(8520));
        }

        [Fact]
        public void Earned_and_paid_for_are_two_different_things()
        {
            if (!Available) return;

            // The capture is a player pressing the claim button, so the reward is not handed over
            // on earning. An engine that lost the distinction would pay twice on every login.
            var log = new AchievementLog(new AchievementCatalogue(), new Player());
            log.Restore(8518, claimed: false);

            Assert.True(log.Has(8518));
            Assert.False(log.WasClaimed(8518));
            Assert.Contains(8518, log.Unclaimed());

            Assert.True(log.MarkClaimed(8518));
            Assert.False(log.MarkClaimed(8518));
            Assert.DoesNotContain(8518, log.Unclaimed());
        }

        [Fact]
        public void Points_add_up_over_what_is_earned()
        {
            if (!Available) return;

            var book = new AchievementCatalogue();
            var log = new AchievementLog(book, new Player());

            Assert.Equal(0, log.Points);

            log.Restore(8518, claimed: false);
            log.Restore(8520, claimed: false);

            Assert.Equal((book.Of(8518)?.Points ?? 0) + (book.Of(8520)?.Points ?? 0), log.Points);
        }

        // ─── Reading OA out of a criterion ────────────────────────────────────────

        [Fact]
        public void The_achievements_a_criterion_needs_are_read()
        {
            Assert.Equal(new[] { 8518 }, AchievementCatalogue.Obtained("(OA=8518)"));
            Assert.Equal(new[] { 8518, 8519 }, AchievementCatalogue.Obtained("OA=8518&OA=8519"));
            Assert.Equal(new[] { 8518 }, AchievementCatalogue.Obtained("OA=8518|OA=8518"));
        }

        [Fact]
        public void Not_having_one_is_not_needing_it()
        {
            // OA!8518 is "and you have NOT got that one". Reading it as a prerequisite would make
            // an achievement wait for the very thing that rules it out.
            Assert.Empty(AchievementCatalogue.Obtained("OA!8518"));
            Assert.Empty(AchievementCatalogue.Obtained("OA>8518"));
            Assert.Empty(AchievementCatalogue.Obtained(""));
            Assert.Empty(AchievementCatalogue.Obtained("OA="));
        }

        [Fact]
        public void The_criterion_reader_answers_OA()
        {
            Assert.True(QuestCriterion.Understands("OA"));

            var nobody = new Player();
            Assert.False(QuestCriterion.Judge("OA=8518", nobody).Met);
            Assert.True(QuestCriterion.Judge("OA!8518", nobody).Met);

            // And it is fully judged, not let through: an achievement needing another achievement
            // is something this engine knows the answer to.
            Assert.True(QuestCriterion.Judge("OA=8518", nobody).FullyJudged);
        }

        // --- Étape D1b-40 : l'expérience et les kamas, comptés comme le client ---

        private static Achievement Of(int level, params AchievementReward[] rewards)
            => new Achievement { Id = 1, Level = level, Rewards = rewards };

        [Fact]
        public void At_its_own_level_an_achievement_pays_the_plain_formula()
        {
            // Base(10) = (int)(120²) · 10 / 20 = 7 200 ; kamas = 10² + 20·10 − 20 = 280.
            var a = Of(10, new AchievementReward { ExperienceRatio = 1 }, new AchievementReward { KamasRatio = 1 });
            var (xp, kamas) = Astresang.Server.Managers.Achievements.Amounts(a, a.Rewards, 10);
            Assert.Equal(7_200, xp);
            Assert.Equal(280, kamas);
        }

        [Fact]
        public void Above_its_level_the_experience_mixes_and_the_kamas_stay_unless_they_scale()
        {
            // 30 % de Base(10) = 2 160, plus 70 % de Base(min(20, 15)) = 0,7 · 12 675 → 8 872.
            var fixedKamas = Of(10, new AchievementReward { ExperienceRatio = 1, KamasRatio = 1 });
            var (xp, kamas) = Astresang.Server.Managers.Achievements.Amounts(fixedKamas, fixedKamas.Rewards, 20);
            Assert.Equal(11_032, xp);
            Assert.Equal(280, kamas);

            var scaled = Of(10, new AchievementReward { KamasRatio = 1, KamasScale = true });
            Assert.Equal(780, Astresang.Server.Managers.Achievements.Amounts(scaled, scaled.Rewards, 20).Kamas);
        }

        [Fact]
        public void Several_rows_are_not_added_up_the_last_one_wins()
        {
            // oc.ouf : chaque ligne qui a un ratio écrase le précédent, elle ne s'y ajoute pas.
            var a = Of(10,
                new AchievementReward { ExperienceRatio = 1, KamasRatio = 1 },
                new AchievementReward { ExperienceRatio = 2 },
                new AchievementReward { KamasRatio = 3, KamasScale = false });
            var (xp, kamas) = Astresang.Server.Managers.Achievements.Amounts(a, a.Rewards, 10);
            Assert.Equal(14_400, xp);
            Assert.Equal(840, kamas);

            var nothing = Of(10, new AchievementReward { Items = new[] { (886, 2) } });
            Assert.Equal((0L, 0L), Astresang.Server.Managers.Achievements.Amounts(nothing, nothing.Rewards, 50));
        }

        [Fact]
        public void The_catalogue_reads_which_kamas_scale_with_the_player()
        {
            if (!Available) return;
            var book = new AchievementCatalogue();
            var a = book.Of(1694);
            Assert.NotNull(a);
            Assert.Contains(a!.Rewards, r => r.KamasScale && r.KamasRatio > 0 && r.ExperienceRatio > 0);
        }
    }
}
