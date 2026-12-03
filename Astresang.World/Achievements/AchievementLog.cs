using System;
using System.Collections.Generic;
using Astresang.World.Content;

namespace Astresang.World.Achievements
{
    /// <summary>What happened when an achievement was looked at.</summary>
    public readonly struct AchievementMove
    {
        public AchievementMove(int achievementId, bool earned, IReadOnlyList<int> alsoEarned)
        {
            AchievementId = achievementId;
            Earned = earned;
            AlsoEarned = alsoEarned;
        }

        public int AchievementId { get; }

        /// <summary>True when it was earned just now, false when it already was or is not yet.</summary>
        public bool Earned { get; }

        /// <summary>
        /// The achievements that fell out of this one being earned, and the ones after those.
        /// </summary>
        /// <remarks>
        /// Achievement 8520 is nothing but "have 8518 and 8519", so earning the second of those
        /// earns 8520 in the same breath, and whatever is built on 8520 after it. The cascade is
        /// returned rather than announced from inside because the caller is the only thing that
        /// knows how to tell the client, and because a rule that sends packets is a rule that
        /// cannot be tested without a socket.
        /// </remarks>
        public IReadOnlyList<int> AlsoEarned { get; }

        public static AchievementMove Nothing(int id)
            => new AchievementMove(id, false, Array.Empty<int>());
    }

    /// <summary>
    /// One character's achievements: what is earned, and what has been paid for.
    /// </summary>
    /// <remarks>
    /// Two facts per achievement and they are not the same fact. <b>Earned</b> is the game saying
    /// you did it. <b>Claimed</b> is the reward having been handed over, and it is separate because
    /// Ankama's client asks for the reward with a packet of its own — the capture
    /// <c>Logros\aceptar recompensas de un logro</c> is nothing but the player pressing that
    /// button. An engine that paid on earning would be a different game, and one that lost the
    /// distinction would pay twice.
    ///
    /// Knows nothing about the server, the database or the wire, the same as the quest log, and for
    /// the same reason: the cascade is the part that has to be right and it should be testable
    /// without any of them.
    /// </remarks>
    public sealed class AchievementLog
    {
        private readonly AchievementCatalogue _book;
        private readonly Quests.IQuestFacts _facts;

        private readonly HashSet<int> _earned = new HashSet<int>();
        private readonly HashSet<int> _claimed = new HashSet<int>();

        /// <summary>The sum of the earned ones' points, kept because <c>Oa</c> asks it often.</summary>
        private int _points;

        /// <summary>
        /// One at a time: a fight's clock and the player's own messages can both wake the same log
        /// (étape D1b-135).
        /// </summary>
        private readonly object _gate = new object();

        public AchievementLog(AchievementCatalogue book, Quests.IQuestFacts facts)
        {
            _book = book;
            _facts = facts;
        }

        /// <summary>The character this log was built on.</summary>
        public Quests.IQuestFacts Character => _facts;

        public IReadOnlyCollection<int> Earned
        {
            get { lock (_gate) return new List<int>(_earned); }
        }

        public IReadOnlyCollection<int> Claimed
        {
            get { lock (_gate) return new List<int>(_claimed); }
        }

        public bool Has(int achievementId)
        {
            lock (_gate) return _earned.Contains(achievementId);
        }

        public bool WasClaimed(int achievementId)
        {
            lock (_gate) return _claimed.Contains(achievementId);
        }

        /// <summary>Everything earned and not yet paid for.</summary>
        public IReadOnlyList<int> Unclaimed()
        {
            var owed = new List<int>();
            lock (_gate)
            {
                foreach (int id in _earned)
                {
                    if (!_claimed.Contains(id)) owed.Add(id);
                }
            }

            return owed;
        }

        /// <summary>What the achievement points add up to. The number the client shows as a score.</summary>
        public int Points
        {
            get { lock (_gate) return _points; }
        }

        /// <summary>Puts one back on from the database, asking nothing.</summary>
        public void Restore(int achievementId, bool claimed)
        {
            lock (_gate)
            {
                Earn(achievementId);
                if (claimed) _claimed.Add(achievementId);
            }
        }

        /// <summary>
        /// Takes back one that could not be written down (étape D1b-135): nothing was announced, and
        /// the next look at it earns it again.
        /// </summary>
        public void Forget(int achievementId)
        {
            lock (_gate)
            {
                if (_claimed.Contains(achievementId) || !_earned.Remove(achievementId)) return;
                _points -= _book.Of(achievementId)?.Points ?? 0;
            }
        }

        /// <summary>Marks the reward as handed over. Returns false when there was nothing to pay.</summary>
        public bool MarkClaimed(int achievementId)
        {
            lock (_gate) return _earned.Contains(achievementId) && _claimed.Add(achievementId);
        }

        private bool Earn(int achievementId)
        {
            if (!_earned.Add(achievementId)) return false;
            _points += _book.Of(achievementId)?.Points ?? 0;
            return true;
        }

        /// <summary>
        /// Looks at one achievement and earns it if every objective now holds.
        /// </summary>
        public AchievementMove Check(int achievementId)
        {
            lock (_gate)
            {
                if (_earned.Contains(achievementId)) return AchievementMove.Nothing(achievementId);
                if (!Holds(achievementId)) return AchievementMove.Nothing(achievementId);

                Earn(achievementId);
                return new AchievementMove(achievementId, true, Cascade(achievementId));
            }
        }

        /// <summary>
        /// Everything a finished quest might have earned.
        /// </summary>
        /// <remarks>
        /// Only the achievements that name that quest are looked at — the index exists so this is
        /// a handful rather than 2,780 — and each of those still has to pass all of its objectives,
        /// because an achievement that wants three quests is not earned by the first of them.
        /// </remarks>
        public List<int> AfterQuest(int questId)
        {
            var candidates = new List<int>(_book.WaitingOnQuest(questId));
            candidates.AddRange(_book.WaitingOn(new AchievementSignal("QQ")));
            candidates.AddRange(_book.WaitingOn(new AchievementSignal("QF", questId)));
            candidates.AddRange(_book.WaitingOn(new AchievementSignal("Qo")));
            return CheckAll(candidates);
        }

        /// <summary>Everything these events might have earned (étape D1b-135).</summary>
        public List<int> Wake(IEnumerable<AchievementSignal> signals)
        {
            var candidates = new List<int>();
            foreach (var signal in signals) candidates.AddRange(_book.WaitingOn(signal));
            return CheckAll(candidates);
        }

        /// <summary>
        /// Every achievement there is: once on entering the world, for what a character had already
        /// done before its achievement could be judged (étape D1b-135).
        /// </summary>
        public List<int> Sweep()
        {
            var candidates = new List<int>();
            foreach (var achievement in _book.Every) candidates.Add(achievement.Id);
            candidates.Sort();
            return CheckAll(candidates);
        }

        private List<int> CheckAll(IEnumerable<int> candidates)
        {
            var earned = new List<int>();
            var seen = new HashSet<int>();
            foreach (int candidate in candidates)
            {
                if (!seen.Add(candidate)) continue;

                var move = Check(candidate);
                if (!move.Earned) continue;

                earned.Add(move.AchievementId);
                earned.AddRange(move.AlsoEarned);
            }

            return earned;
        }

        /// <summary>Whether every objective of an achievement holds right now.</summary>
        public bool Holds(int achievementId)
        {
            var achievement = _book.Of(achievementId);
            if (achievement == null) return false;

            // An achievement with no objectives at all is not earned by having nothing, and neither
            // is one whose objective nobody knows: treating an empty criterion as "done" would hand
            // them out on login, with whatever items they carry.
            if (achievement.Objectives.Count == 0) return false;

            lock (_gate)
            {
                var who = Who();

                // Not shown, not earned: Temporis' categories on a classic server (étape D1b-135).
                if (AchievementCriterion.Judge(achievement.Visibility, who) != Answer.True) return false;

                foreach (var objective in achievement.Objectives)
                {
                    if (objective.Criterion.Length == 0) return false;

                    // Unknown is not True: "kill 500 gobballs" is not satisfied by this engine being
                    // unable to count gobballs.
                    if (AchievementCriterion.Judge(objective.Criterion, who) != Answer.True) return false;
                }

                return true;
            }
        }

        /// <summary>Whether one of the achievement's reward rows is for this character (étape D1b-135).</summary>
        public Answer JudgeReward(AchievementReward reward)
        {
            lock (_gate) return AchievementCriterion.Judge(reward.Criterion, Who());
        }

        /// <summary>The achievements that this one being earned has now made possible.</summary>
        private List<int> Cascade(int justEarned)
        {
            var earned = new List<int>();
            var queue = new Queue<int>();
            queue.Enqueue(justEarned);

            // It ends by itself: an achievement is queued once, when it is earned, and an earned one is
            // skipped. A limit of sixteen rounds used to cut it at sixteen achievements, not levels.
            while (queue.Count > 0)
            {
                int at = queue.Dequeue();
                var candidates = new List<int>(_book.WaitingOnAchievement(at));

                // Every achievement is also points, and some achievements are nothing but points.
                candidates.AddRange(_book.WaitingOn(new AchievementSignal("Oa")));

                foreach (int candidate in candidates)
                {
                    if (_earned.Contains(candidate) || !Holds(candidate)) continue;

                    Earn(candidate);
                    earned.Add(candidate);
                    queue.Enqueue(candidate);
                }
            }

            return earned;
        }

        /// <summary>
        /// The character, as the criterion reader sees them.
        /// </summary>
        /// <remarks>
        /// The achievements and their points come from <em>this</em> log. Otherwise an achievement's
        /// own cascade would be judged against whatever the caller happened to pass in, and the
        /// half-built state in the middle of a cascade is exactly when that matters.
        /// </remarks>
        private AchievementCriterion.Who Who()
            => new AchievementCriterion.Who(_facts, _earned.Contains, () => _points, _book.Supplement.ItemsToObtain);
    }
}
