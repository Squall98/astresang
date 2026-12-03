using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.World.Content;

namespace Astresang.World.Achievements
{
    /// <summary>One thing that happened, and that may have earned something.</summary>
    /// <param name="Code">The letters of the terms it wakes up.</param>
    /// <param name="Id">The id they name; <see cref="AchievementCriterion.Whatever"/> for all of them.</param>
    public readonly record struct AchievementSignal(string Code, int Id = AchievementCriterion.Whatever);

    /// <summary>
    /// Judges an achievement's criteria and its rewards' (étape D1b-135).
    /// </summary>
    /// <remarks>
    /// Each meaning was read in the client 3.6.10.11, never guessed from its letters
    /// (<c>docs/achievements.md</c>, § 5): the class its criterion factory <c>mw.ood</c> builds for the
    /// two letters, and, where the class is the server's business only, the sentence the client shows
    /// for the objectives that carry them.
    ///
    /// Three answers (<see cref="Criterion"/>). A type that is not in the table below, an arity nobody
    /// measured, a fact the caller does not have: Unknown. Only True earns or pays, so the old
    /// rule stands, "what cannot be judged is not granted". A known true branch of an OR does decide:
    /// <c>SC=0|(SC=5&amp;ST!7)</c> is true on a classic server whatever the season is.
    /// </remarks>
    public static class AchievementCriterion
    {
        public const int Whatever = -1;

        /// <summary>The third argument of <c>EM</c>: in a dungeon.</summary>
        private const string InDungeon = "d";

        /// <summary>The job argument of <c>PJ&gt;a,199</c>: any job.</summary>
        private const string AnyJob = "a";

        /// <summary>The dreams' last intensity, Cauchemar III (InfiniteDreamIntensities).</summary>
        private const int LastIntensity = 10;

        /// <summary>On an epic server a once-per-account reward is paid every time (AchievementAccountCriterion.omh).</summary>
        private const int EpicServer = 4;

        /// <summary>
        /// The types whose first argument is an id worth indexing on: everything else is indexed on
        /// its letters alone.
        /// </summary>
        private static readonly HashSet<string> ById = new HashSet<string>(StringComparer.Ordinal)
        {
            "Qf", "Qc", "QF", "OA", "EM", "Ef", "EH", "EC", "ES", "PO", "HD", "BRISE", "EI",
            "PARLER", "CARTE",                                                    // étape D1b-310
            "RECRUE",                                                             // étape D1b-313
        };

        /// <summary>Every type judged here. The rest is refused, and listed in docs/achievements.md.</summary>
        public static IReadOnlyCollection<string> Judged { get; } = new[]
        {
            "PL", "Qf", "Qc", "Qa", "Qo", "Pm", "OA", "Oa", "Ob", "Ps", "Pa", "SC", "QQ", "QF", "PO", "PJ",
            "EM", "Ef", "EH", "EA", "Ea", "ES", "EC", "Eu", "Et", "Ez", "HD", "METIERS", "BRISE", "EI",
            // Étape D1b-297 : les systèmes ajoutés à la V1 (rang d'ordre, élevage, missions de guilde, ligues, songes).
            "Pr", "EB", "NC", "NT", "lB", "EJ", "ET", "EY", "EW", "EZ",
            // Étape D1b-310 : PNJ parlé, carte vue, hall de sa guilde (objectifs BI et HP du client).
            "PARLER", "CARTE", "HP",
            // Étape D1b-313 : recrue des Justiciers entraînée (objectifs BI du succès 1030).
            "RECRUE",
        };

        /// <summary>The character's side of the judgement.</summary>
        public readonly struct Who
        {
            public Who(Quests.IQuestFacts facts, Func<int, bool> has, Func<int> points,
                       IReadOnlyCollection<int>? itemsToObtain = null)
            {
                Facts = facts;
                Has = has;
                Points = points;
                ItemsToObtain = itemsToObtain ?? Array.Empty<int>();
            }

            public Quests.IQuestFacts Facts { get; }
            public Func<int, bool> Has { get; }
            public Func<int> Points { get; }
            public IReadOnlyCollection<int> ItemsToObtain { get; }
        }

        /// <summary>An empty criterion is True; one that does not read is Unknown.</summary>
        public static Answer Judge(string criterion, Who who)
        {
            if (string.IsNullOrWhiteSpace(criterion)) return Answer.True;
            return Balanced(criterion)
                ? Criterion.Evaluate(criterion, condition => Resolve(condition, who))
                : Answer.Unknown;
        }

        /// <summary>What has to happen for a criterion to be worth looking at again.</summary>
        public static List<AchievementSignal> WakesOn(string criterion)
        {
            var signals = new List<AchievementSignal>();
            Criterion.Evaluate(criterion, condition =>
            {
                int id = ById.Contains(condition.Code) && Number(condition.Args[0], out long value)
                    ? (int)value
                    : Whatever;
                var signal = new AchievementSignal(condition.Code, id);
                if (!signals.Contains(signal)) signals.Add(signal);
                return Answer.Unknown;
            });
            return signals;
        }

        private static bool Balanced(string criterion)
        {
            int open = 0;
            foreach (char c in criterion)
            {
                if (c == '(') open++;
                else if (c == ')' && --open < 0) return false;
            }

            return open == 0;
        }

        private static bool Number(string text, out long value)
            => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

        private static Answer Resolve(Condition condition, Who who)
        {
            var args = condition.Args;
            char op = condition.Operator;
            bool numeric = Number(args[0], out long first);

            switch (args.Count)
            {
                case 1:
                    return numeric ? One(condition.Code, op, first, who) : Answer.Unknown;
                case 2:
                    if (!Number(args[1], out long second)) return Answer.Unknown;
                    if (condition.Code == "PJ" && args[0] == AnyJob) return AnyJobAt(op, second, who);
                    return numeric ? Two(condition.Code, op, (int)first, second, who) : Answer.Unknown;
                case 3:
                    if (condition.Code != "EM" || args[2] != InDungeon || !numeric
                        || !Number(args[1], out long times)) return Answer.Unknown;
                    return who.Facts is IAchievementFacts facts
                        ? Criterion.Compare(op, facts.Count(AchievementCounters.BeatenInDungeon, (int)first), times)
                        : Answer.Unknown;
                default:
                    return Answer.Unknown;
            }
        }

        private static Answer One(string code, char op, long value, Who who)
        {
            var quests = who.Facts;
            switch (code)
            {
                case "PL": return Criterion.Compare(op, quests.Level, value);       // LevelCriterion
                case "Pm": return Criterion.Compare(op, quests.MapId, value);       // MapCriterion
                case "Qf":
                case "Qc": return YesNo(op, quests.Finished((int)value));
                case "Qa": return YesNo(op, quests.Active((int)value));
                case "OA": return YesNo(op, who.Has((int)value));                   // AchievementCriterion
                case "Oa": return Criterion.Compare(op, who.Points(), value);       // AchievementPointsCriterion
                case "Qo":                                                          // QuestObjectiveCriterion
                    return op == '>' ? Is(quests.ObjectiveDone((int)value)) : YesNo(op, quests.ObjectiveDone((int)value));
                case "Ps":                                                          // AlignmentCriterion
                    return quests.AlignmentSide is int side ? Criterion.Compare(op, side, value) : Answer.Unknown;
                case "Pa":                                                          // AlignmentLevelCriterion
                    return quests.AlignmentLevel is int rank ? Criterion.Compare(op, rank, value) : Answer.Unknown;
                case "Pr":                                                          // AlignmentRankCriterion (D1b-297)
                    return quests.AlignmentRank is int order ? Criterion.Compare(op, order, value) : Answer.Unknown;
            }

            if (quests is not IAchievementFacts facts) return Answer.Unknown;

            switch (code)
            {
                case "SC": return Criterion.Compare(op, facts.ServerType, value);   // ServerTypeCriterion
                case "QQ": return Criterion.Compare(op, facts.FinishedQuests, value);
                case "EA":                                                          // MonsterGroupChallengeCriterion
                    return Criterion.Compare(op, facts.Count(AchievementCounters.HardChallenge, AchievementCounters.Any), value);
                case "Ea":
                    return Criterion.Compare(op, facts.Count(AchievementCounters.HardDungeonChallenge, AchievementCounters.Any), value);

                // AchievementAccountCriterion.omh: "=" another character of the account has it, "!" none
                // has, and "!" always on an epic server.
                case "Ob":
                    bool other = facts.EarnedByAnotherOfTheAccount((int)value);
                    return op switch
                    {
                        '=' => Is(other),
                        '!' => Is(!other || facts.ServerType == EpicServer),
                        _ => Answer.Unknown,
                    };

                // ObjectCriterion.omh without a quantity: "=" some, "!" none, ">" more than none,
                // "<" fewer than one.
                case "PO":
                    long held = facts.ItemCount((int)value);
                    return op switch
                    {
                        '=' or '>' => Is(held > 0),
                        '!' or '<' => Is(held == 0),
                        _ => Answer.Unknown,
                    };

                // Guildatons obtenus (D1b-297) : ceux remis au sac, toutes semaines.
                case "NT":
                    return Criterion.Compare(op, facts.Count(code, AchievementCounters.Any), value);

                // La ligue du Kolizéum (D1b-297) : « = » le personnage est (dans un mode) dans cette ligue.
                case "lB":
                    long inLeague = facts.Count(code, (int)value);
                    return op switch
                    {
                        '=' => Is(inLeague > 0),
                        '!' => Is(inLeague == 0),
                        _ => Answer.Unknown,
                    };

                default: return Answer.Unknown;
            }
        }

        private static Answer Two(string code, char op, int id, long value, Who who)
        {
            if (who.Facts is not IAchievementFacts facts) return Answer.Unknown;

            switch (code)
            {
                case "EM":
                case "Ef":
                case "EH":
                case "ES":
                case "EC":                                                          // an item, or 0 for any
                case "BRISE":
                case "EI":                                                          // an item used (étape D1b-255)
                    return Criterion.Compare(op, facts.Count(code, id), value);

                case "Eu":                                                          // RuneByBreakingCriterion
                    return id == AchievementCounters.Any
                        ? Criterion.Compare(op, facts.Count(code, id), value)
                        : Answer.Unknown;

                case "QF":
                    return Criterion.Compare(op, Math.Max(facts.Count(code, id), who.Facts.Finished(id) ? 1 : 0), value);

                case "HD":
                    long obtenu = facts.Count(code, id);
                    if (who.ItemsToObtain.Contains(id))
                        return Criterion.Compare(op, Math.Max(obtenu, facts.ItemCount(id) > 0 ? 1 : 0), value);
                    // D1b-313 : « capturer » (monture sauvage) n'est prouvé que par le compteur que pose la capture ;
                    // un objet seulement détenu (certificat acheté) ne dit rien.
                    return obtenu > 0 ? Criterion.Compare(op, obtenu, value) : Answer.Unknown;

                // D1b-297 : naissances d'un modèle de monture (0 : toutes), missions de guilde faites d'une
                // supercatégorie, épreuve des Songes gagnée (clé = n° du succès).
                case "EB":
                case "NC":
                case "EJ":
                case "PARLER":                                                      // PNJ parlé (D1b-310)
                case "CARTE":                                                       // carte vue (D1b-310)
                case "HP":                                                          // hall de sa guilde (D1b-310)
                case "RECRUE":                                                      // recrue entraînée (D1b-313)
                    return Criterion.Compare(op, facts.Count(code, id), value);

                case "Et":
                case "Ez":
                case "ET":                                                          // bribes de rêve (D1b-297)
                case "EY":                                                          // … sans sable
                case "EW":                                                          // … sans achat
                case "EZ":                                                          // … ni l'un ni l'autre
                    long total = 0;
                    for (int at = Math.Max(1, id); at <= LastIntensity; at++) total += facts.Count(code, at);
                    return Criterion.Compare(op, total, value);

                case "PO":                                                          // ObjectCriterion with a quantity
                    long held = facts.ItemCount(id);
                    return op == '<'
                        ? Criterion.Compare(op, held, Math.Max(value, 1))
                        : Criterion.Compare(op, held, op == '>' ? Math.Max(value, 0) : value);

                case "PJ":                                                          // SkillCriterion
                    int level = facts.Jobs.Where(job => job.Job == id).Select(job => job.Level).DefaultIfEmpty(1).First();
                    return Criterion.Compare(op, level, value);

                case "METIERS":                                                     // how many jobs above that level
                    return Criterion.Compare(op, facts.Jobs.Count(job => job.Level > id), value);

                default: return Answer.Unknown;
            }
        }

        private static Answer AnyJobAt(char op, long value, Who who)
        {
            if (who.Facts is not IAchievementFacts facts || op != '>') return Answer.Unknown;
            return Is(facts.Jobs.Any(job => job.Level > value));
        }

        private static Answer Is(bool holds) => holds ? Answer.True : Answer.False;

        private static Answer YesNo(char op, bool holds) => op switch
        {
            '=' => Is(holds),
            '!' => Is(!holds),
            _ => Answer.Unknown,
        };
    }
}
