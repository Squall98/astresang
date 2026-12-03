using System;
using System.Collections.Generic;
using System.Text;

namespace Astresang.World.Quests
{
    /// <summary>Where one character has got to on one quest.</summary>
    public sealed class QuestRun
    {
        public QuestRun(int questId, int stepId)
        {
            QuestId = questId;
            StepId = stepId;
        }

        public int QuestId { get; }

        /// <summary>The step being worked on. Zero once the quest is over.</summary>
        public int StepId { get; internal set; }

        /// <summary>Whether the whole quest is done.</summary>
        public bool Finished { get; internal set; }

        /// <summary>
        /// The objectives ticked off on the step in hand.
        /// </summary>
        /// <remarks>
        /// Cleared when the step changes, on purpose: the client is told the objectives of the
        /// current step and nothing else, and keeping the old ones would mean a repeatable quest's
        /// second run started with everything already done.
        /// </remarks>
        public HashSet<int> Done { get; } = new HashSet<int>();

        /// <summary>
        /// How far along an objective that needs several of something is.
        /// </summary>
        /// <remarks>
        /// Only the objectives that count things ever appear here, and only while they are part
        /// way: as soon as one reaches what it needs it moves to <see cref="Done"/> and its tally
        /// is dropped. Keeping finished tallies would double the size of the row for no gain, and
        /// would make "is it done" answerable two different ways, which is how the two answers end
        /// up disagreeing.
        /// </remarks>
        public Dictionary<int, int> Counted { get; } = new Dictionary<int, int>();

        /// <summary>
        /// Étape D1b-235 : les cibles déjà comptées d'un objectif lié « N différents » (« fouiller 3 tonneaux ») :
        /// objectif → éléments, PNJ ou monstres déjà faits. Comme <see cref="Counted"/>, seulement en cours de route,
        /// vidé au changement d'étape, et propre au personnage (la ligne de sa quête).
        /// </summary>
        public Dictionary<int, HashSet<int>> Seen { get; } = new Dictionary<int, HashSet<int>>();

        public override string ToString()
            => Finished ? $"quest {QuestId} finished" : $"quest {QuestId} on step {StepId}";
    }

    /// <summary>What ticking an objective off changed.</summary>
    /// <remarks>
    /// <see cref="FinishedStep"/> is carried rather than worked out afterwards on purpose. The
    /// packet that tells the client a step is done names the step that <em>was</em> in hand, and
    /// by the time the caller sees this the log has already moved on — so the caller would have to
    /// find it by walking the quest's step list backwards from the new one, which is both fiddly
    /// and wrong for the last step of a quest, where there is no new one to walk back from.
    /// </remarks>
    public readonly struct QuestMove
    {
        public QuestMove(bool objectiveTicked, int finishedStep, int nextStep, bool questFinished)
        {
            ObjectiveTicked = objectiveTicked;
            FinishedStep = finishedStep;
            NextStep = nextStep;
            QuestFinished = questFinished;
        }

        /// <summary>False when the objective was already done, or was not part of this step.</summary>
        public bool ObjectiveTicked { get; }

        /// <summary>The step that was just completed. Zero when none was.</summary>
        public int FinishedStep { get; }

        /// <summary>True when that was the last objective the step wanted.</summary>
        public bool StepFinished => FinishedStep != 0;

        /// <summary>The step now in hand. Zero when the quest is over.</summary>
        public int NextStep { get; }

        public bool QuestFinished { get; }

        /// <summary>Nothing happened, so nothing needs sending to the client.</summary>
        public bool Nothing => !ObjectiveTicked && !StepFinished && !QuestFinished;

        public static QuestMove None => new QuestMove(false, 0, 0, false);
    }

    /// <summary>
    /// One character's quest log: what is under way, how far, and what is over.
    /// </summary>
    /// <remarks>
    /// Deliberately knows nothing about the server, the database or the wire. It is the piece that
    /// decides <em>what happened</em>, and everything about telling the client and writing it down
    /// is somebody else's job — which is what lets the whole thing be tested without a running
    /// server, and lets the editor show a character's progress without linking against one.
    ///
    /// It implements <see cref="IQuestFacts"/> so that a start condition can be judged straight
    /// against it. Level and map are not its business, so they come in from outside.
    ///
    /// <b>Not thread-safe, on purpose.</b> One of these belongs to one character and is touched
    /// from that character's connection. Locking it would suggest it can be shared, which would be
    /// a worse mistake than the one the lock prevents.
    /// </remarks>
    public sealed class QuestLog : IQuestFacts
    {
        private readonly Dictionary<int, QuestRun> _runs = new Dictionary<int, QuestRun>();
        private readonly QuestCatalogue _book;

        public QuestLog(QuestCatalogue book, Func<int> level, Func<long> map)
        {
            _book = book;
            _level = level;
            _map = map;
        }

        private readonly Func<int> _level;
        private readonly Func<long> _map;

        public int Level => _level();
        public long MapId => _map();

        /// <summary>
        /// Who knows this character's alignment (étape D1b-118): its side and level, for the
        /// <c>Ps</c> and <c>Pa</c> of a start condition. Null, or a null answer: not known, and
        /// those terms are let through and reported, as they always were.
        /// </summary>
        public Func<(int Side, int Level)?>? Alignment { get; set; }

        public int? AlignmentSide => Alignment?.Invoke()?.Side;
        public int? AlignmentLevel => Alignment?.Invoke()?.Level;
        public Func<int?>? Rank { get; set; }
        public int? AlignmentRank => Rank?.Invoke();

        /// <summary>Qui connaît le type du serveur, pour <c>SC</c> (étape D1b-235, DV.214). Null : laissé passer.</summary>
        public Func<int?>? ServerTypeOf { get; set; }
        public int? ServerType => ServerTypeOf?.Invoke();
        public Func<Quest, bool>? StartAllowed { get; set; }

        public void Oublier(IEnumerable<int> quetes)
        {
            foreach (int quete in quetes) _runs.Remove(quete);
        }

        /// <summary>
        /// Who counts what this character carries (étape D1b-172), for the <c>PO</c> of a start
        /// condition. Null, or a null answer: not known, and <c>PO</c> is let through and reported,
        /// as it always was.
        /// </summary>
        public Func<int, long?>? Items { get; set; }

        public long? HeldItems(int itemId) => Items?.Invoke(itemId);

        /// <summary>
        /// Étape D1b-235 (lot 6) : qui connaît les succès de ce personnage, pour le <c>OA</c> d'une condition de prise.
        /// Huit quêtes en ont un (1517, 1614, 2048, 2051, 2084, 2409, 2420, 2449) : sans lui, <c>OA</c> valait toujours
        /// faux et ces quêtes ne se prenaient jamais. Null, ou une réponse nulle : pas connu, faux comme avant.
        /// </summary>
        public Func<int, bool?>? Achievements { get; set; }

        public bool AchievementDone(int achievementId) => Achievements?.Invoke(achievementId) ?? false;

        /// <summary>Who knows this character's class (étape D1b-172), for <c>PG</c>; null: let through.</summary>
        public Func<int?>? BreedOf { get; set; }

        public int? Breed => BreedOf?.Invoke();

        /// <summary>Every quest this character has touched, finished or not.</summary>
        public IReadOnlyDictionary<int, QuestRun> Runs => _runs;

        public bool Finished(int questId) => _runs.TryGetValue(questId, out var run) && run.Finished;

        public bool Active(int questId) => _runs.TryGetValue(questId, out var run) && !run.Finished;

        public bool ObjectiveDone(int objectiveId)
        {
            foreach (var run in _runs.Values)
            {
                if (run.Done.Contains(objectiveId)) return true;
            }

            return false;
        }

        /// <summary>
        /// Whether an objective is waiting to be done right now: it belongs to the step in hand of a
        /// quest under way and has not been ticked off. What a drop's <c>Qo=</c> asks (D1a-24).
        /// </summary>
        public bool ObjectiveOpen(int objectiveId)
        {
            foreach (var run in _runs.Values)
            {
                if (run.Finished || run.Done.Contains(objectiveId)) continue;
                var step = _book.Step(run.StepId);
                if (step == null) continue;
                foreach (var objective in step.Objectives)
                {
                    if (objective.Id == objectiveId) return true;
                }
            }

            return false;
        }

        public QuestRun? Run(int questId) => _runs.TryGetValue(questId, out var run) ? run : null;

        /// <summary>
        /// What a quest's start condition is judged against, when it is not this log itself.
        /// </summary>
        /// <remarks>
        /// Étape D1b-43. The 43 wave quests ask for quests before them that cannot be played on this
        /// server; the server answers "done" for those, for that quest only. Null, or a null answer,
        /// is the log itself, which is how every other quest is judged.
        /// </remarks>
        public Func<int, IQuestFacts?>? FactsFor { get; set; }

        /// <summary>
        /// Whether a finished, repeatable quest may be taken again now (étape D1b-36). Null: always,
        /// as before.
        /// </summary>
        /// <remarks>
        /// Static, like the day itself, because what it answers lives outside the log: the 377
        /// Almanax quests are the only ones with repeatType 3, once a day, and when a character
        /// last made an offering is not in CharacterQuests. The server's Almanax module answers it.
        /// </remarks>
        public static Func<int, bool>? RepeatAllowed { get; set; }

        /// <summary>
        /// Raised when a quest of this log is over (étape D1b-36), with its id, after the run is
        /// marked finished and before anything is written down.
        /// </summary>
        public static event Action<int>? QuestCompleted;

        /// <summary>The quests under way, for the list the client asks for on login.</summary>
        public IEnumerable<QuestRun> Doing()
        {
            foreach (var run in _runs.Values)
            {
                if (!run.Finished) yield return run;
            }
        }

        /// <summary>
        /// Whether this character could be offered a quest right now.
        /// </summary>
        /// <remarks>
        /// Three questions, in the order that costs least: is it already in hand or over, does the
        /// quest exist and have a step to start on, and only then the condition, which is the
        /// expensive one because it walks a parsed expression.
        ///
        /// A finished quest can be offered again only when it says it is repeatable. Ankama's own
        /// repeat limit is not enforced here beyond that, because the count of how many times a
        /// character has done a quest is not kept — a deliberate gap, noted rather than faked.
        /// </remarks>
        public bool CanStart(int questId, out CriterionVerdict verdict)
        {
            verdict = new CriterionVerdict(false, Array.Empty<string>());

            var quest = _book.Of(questId);
            if (quest == null || quest.Steps.Count == 0 || StartAllowed?.Invoke(quest) == false) return false;

            if (_runs.TryGetValue(questId, out var run))
            {
                if (!run.Finished) return false;
                if (!quest.Repeatable) return false;
                if (RepeatAllowed != null && !RepeatAllowed(questId)) return false;
            }

            verdict = QuestCriterion.Judge(quest.Criterion, FactsFor?.Invoke(questId) ?? this);
            return verdict.Met;
        }

        /// <summary>
        /// Puts a quest in hand at its first step. Returns null when it could not be started.
        /// </summary>
        public QuestRun? Start(int questId, Func<QuestRun?, QuestRun, bool>? enregistrer = null)
        {
            if (!CanStart(questId, out _)) return null;

            var quest = _book.Of(questId)!;
            var run = new QuestRun(questId, quest.Steps[0].Id);
            if (enregistrer != null && !enregistrer(Run(questId), run)) return null;
            _runs[questId] = run;
            return run;
        }

        /// <summary>
        /// Puts a quest in hand without asking whether it is allowed. For loading from the database.
        /// </summary>
        /// <remarks>
        /// Separate from <see cref="Start"/> and named so that the difference is impossible to miss.
        /// Loading has to be unconditional: a character who started a quest at level 30 and has
        /// since been reset, or whose quest's condition has changed under them in a patch, still
        /// has that quest in their log, and silently dropping it on login would lose their
        /// progress with no message anywhere.
        /// </remarks>
        public QuestRun Restore(int questId, int stepId, string? packed, bool finished)
        {
            var run = new QuestRun(questId, stepId) { Finished = finished };
            Unpack(packed, run);
            _runs[questId] = run;
            return run;
        }

        /// <summary>
        /// Ticks one objective off, and works out what that finished.
        /// </summary>
        /// <remarks>
        /// The whole cascade lives here rather than in the handler because it is the part that has
        /// to be right and the part nothing else can check: an objective completes a step, a step
        /// completes a quest, and each of those has a packet the client is waiting for. Splitting
        /// it across the two handlers that can trigger it — the dialogue one and the fight one —
        /// would mean two copies of a rule that must not differ.
        /// </remarks>
        public QuestMove Tick(int questId, int objectiveId, int amount = 0,
                              Func<QuestRun, QuestRun, bool>? enregistrer = null,
                              int cible = 0, int distinctes = 0)
        {
            if (!_runs.TryGetValue(questId, out var run) || run.Finished) return QuestMove.None;

            var step = _book.Step(run.StepId);
            if (step == null) return QuestMove.None;

            // Only an objective of the step in hand counts. One from a step already passed, or from
            // a step still to come, is the client being wrong or a handler being confused, and
            // either way accepting it would move a quest on for the wrong reason.
            QuestObjective? wanted = null;
            foreach (var objective in step.Objectives)
            {
                if (objective.Id == objectiveId) { wanted = objective; break; }
            }

            if (wanted == null || run.Done.Contains(objectiveId)) return QuestMove.None;

            // Étape D1b-235 : « N différents ». Une cible déjà comptée ne fait rien ; une nouvelle compte, et
            // l'objectif ne se ferme qu'à la N-ième.
            if (distinctes > 1 && cible != 0
                && run.Seen.TryGetValue(objectiveId, out var dejaVues) && dejaVues.Contains(cible))
                return QuestMove.None;

            QuestRun avant = run;
            if (enregistrer != null)
            {
                run = new QuestRun(questId, avant.StepId);
                run.Done.UnionWith(avant.Done);
                foreach (var paire in avant.Counted) run.Counted.Add(paire.Key, paire.Value);
                foreach (var paire in avant.Seen) run.Seen.Add(paire.Key, new HashSet<int>(paire.Value));
            }

            QuestMove Appliquer(QuestMove avance)
            {
                if (enregistrer != null)
                {
                    if (!enregistrer(avant, run)) return QuestMove.None;
                    avant.StepId = run.StepId;
                    avant.Finished = run.Finished;
                    avant.Done.Clear();
                    avant.Done.UnionWith(run.Done);
                    avant.Counted.Clear();
                    foreach (var paire in run.Counted) avant.Counted.Add(paire.Key, paire.Value);
                    avant.Seen.Clear();
                    foreach (var paire in run.Seen) avant.Seen.Add(paire.Key, paire.Value);
                }
                if (avance.QuestFinished) Completed(questId);
                return avance;
            }

            // An objective that wants several of something is not finished by one of them. The
            // count comes from the objective itself, so a caller cannot get it wrong by passing
            // the number it happens to have to hand.
            if (amount > 0 && wanted.Needed > 1)
            {
                run.Counted.TryGetValue(objectiveId, out int already);
                int now = already + amount;

                if (now < wanted.Needed)
                {
                    run.Counted[objectiveId] = now;
                    return Appliquer(new QuestMove(true, 0, run.StepId, false));
                }

                run.Counted.Remove(objectiveId);
            }

            if (distinctes > 1 && cible != 0)
            {
                if (!run.Seen.TryGetValue(objectiveId, out var vues)) run.Seen[objectiveId] = vues = new HashSet<int>();
                vues.Add(cible);
                if (vues.Count < distinctes) return Appliquer(new QuestMove(true, 0, run.StepId, false));
                run.Seen.Remove(objectiveId);
            }

            if (!run.Done.Add(objectiveId)) return QuestMove.None;

            foreach (var objective in step.Objectives)
            {
                if (!run.Done.Contains(objective.Id))
                {
                    return Appliquer(new QuestMove(true, 0, run.StepId, false));
                }
            }

            int finished = run.StepId;
            return Appliquer(new QuestMove(true, finished, Advance(run), run.Finished));
        }

        /// <summary>
        /// Finishes the step in hand outright, whatever its objectives say.
        /// </summary>
        /// <remarks>
        /// Needed because the client decides some objectives for itself. In the tutorial capture the
        /// client sends the server "objective 19163 is done" and the server takes its word: those
        /// are free-text objectives — 5,670 of the 15,547 — that ask the player to click something
        /// the server never sees.
        /// </remarks>
        public QuestMove FinishStep(int questId)
        {
            if (!_runs.TryGetValue(questId, out var run) || run.Finished) return QuestMove.None;

            var step = _book.Step(run.StepId);
            if (step != null)
            {
                foreach (var objective in step.Objectives) run.Done.Add(objective.Id);
            }

            int finished = run.StepId;
            var move = new QuestMove(true, finished, Advance(run), run.Finished);
            if (move.QuestFinished) Completed(questId);
            return move;
        }

        /// <summary>Moves a run on to the step after the one it is on, or ends it.</summary>
        private int Advance(QuestRun run)
        {
            var quest = _book.Of(run.QuestId);
            if (quest == null)
            {
                run.Finished = true;
                run.StepId = 0;
                return 0;
            }

            int at = -1;
            for (int i = 0; i < quest.Steps.Count; i++)
            {
                if (quest.Steps[i].Id == run.StepId) { at = i; break; }
            }

            if (at < 0 || at + 1 >= quest.Steps.Count)
            {
                run.Finished = true;
                run.StepId = 0;
                run.Done.Clear();
                run.Counted.Clear();
                run.Seen.Clear();
                return 0;
            }

            run.StepId = quest.Steps[at + 1].Id;
            run.Done.Clear();
            run.Counted.Clear();
            run.Seen.Clear();
            return run.StepId;
        }

        /// <summary>Tells whoever listens; a listener that throws does not undo the quest.</summary>
        private static void Completed(int questId)
        {
            var listeners = QuestCompleted;
            if (listeners == null) return;
            foreach (Action<int> listener in listeners.GetInvocationList())
            {
                try { listener(questId); }
                catch (Exception ex) { Console.WriteLine($"[Quêtes] L'écouteur de la quête {questId} a échoué : {ex.Message}"); }
            }
        }

        // ─── Writing it down ──────────────────────────────────────────────────────

        /// <summary>
        /// One run's progress, as the database column holds it.
        /// </summary>
        /// <remarks>
        /// Two halves separated by a bar: the objectives already finished, and then the ones part
        /// way through with their tally. <c>18390,18391|18392:3</c> is two done and a third three
        /// of the way to whatever it needs.
        ///
        /// Text rather than a table of its own because it is only ever read and written whole, for
        /// one quest of one character, and a second table would be a join to maintain for a column
        /// nothing will ever query by.
        /// </remarks>
        public static string Pack(QuestRun run)
        {
            var text = new StringBuilder();
            foreach (int objective in run.Done)
            {
                if (text.Length > 0) text.Append(',');
                text.Append(objective);
            }

            if (run.Counted.Count == 0 && run.Seen.Count == 0) return text.ToString();

            text.Append('|');
            bool first = true;
            foreach (var pair in run.Counted)
            {
                if (!first) text.Append(',');
                text.Append(pair.Key).Append(':').Append(pair.Value);
                first = false;
            }

            // Étape D1b-235 : une troisième moitié pour les cibles « N différents » : 9817:504680.504681
            if (run.Seen.Count == 0) return text.ToString();
            text.Append('|');
            first = true;
            foreach (var pair in run.Seen)
            {
                if (pair.Value.Count == 0) continue;
                if (!first) text.Append(',');
                text.Append(pair.Key).Append(':').Append(string.Join(".", pair.Value));
                first = false;
            }

            return text.ToString();
        }

        /// <summary>
        /// Reads that column back into a run. Anything unreadable in it is dropped, not thrown.
        /// </summary>
        /// <remarks>
        /// It is a text column in a database people poke at by hand, and it is read on login. A
        /// parse that threw would take somebody's character out of the game over a stray comma.
        /// </remarks>
        public static void Unpack(string? packed, QuestRun into)
        {
            if (string.IsNullOrEmpty(packed)) return;

            string[] halves = packed.Split('|');

            foreach (string piece in halves[0].Split(','))
            {
                if (int.TryParse(piece, out int objective)) into.Done.Add(objective);
            }

            if (halves.Length < 2) return;

            foreach (string piece in halves[1].Split(','))
            {
                string[] pair = piece.Split(':');
                if (pair.Length == 2 && int.TryParse(pair[0], out int objective)
                                     && int.TryParse(pair[1], out int count) && count > 0)
                {
                    into.Counted[objective] = count;
                }
            }

            if (halves.Length < 3) return;

            foreach (string piece in halves[2].Split(','))
            {
                string[] pair = piece.Split(':');
                if (pair.Length != 2 || !int.TryParse(pair[0], out int objective)) continue;
                var vues = new HashSet<int>();
                foreach (string une in pair[1].Split('.'))
                    if (int.TryParse(une, out int cible) && cible != 0) vues.Add(cible);
                if (vues.Count > 0) into.Seen[objective] = vues;
            }
        }
    }
}
