using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.World.Fights;
using Astresang.World.Maps;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// A monster's turn, thought out: what is worth doing, from where, to whom -- and where to
    /// stand when it is done.
    /// </summary>
    /// <remarks>
    /// The turn it replaces walked once toward the nearest enemy and then went down its spell
    /// list in the order of its sheet, casting the first that reached as often as it could and
    /// giving up on any that was out of range or out of sight. So monsters repeated one spell,
    /// stood still behind a pillar, and never moved after attacking.
    ///
    /// This one weighs every spell it can pay for, against every target it can reach, from every
    /// cell its movement points can take it to, and takes the best -- again and again while it
    /// has points. What a spell is worth:
    ///
    ///   damage   the blow as the fight would roughly deal it, against the target's resistance,
    ///            with the zone's other enemies; a kill is worth half the victim's life on top,
    ///            and the weaker the victim the more it is worth -- they all go for the same one
    ///   heal     the life it gives back to the most wounded of its side, if any is wounded
    ///   debuff   AP and MP taken from an enemy that still has them
    ///   buff     once a turn, and only when nothing better is at hand
    ///   summon   once a turn, when a cell next to it is free
    ///
    /// divided by what it costs, and a little less for every cell it has to walk. The fight's
    /// own limits apply: per turn, per target, and the cooldown.
    ///
    /// WHOM it goes for comes before what the blow is worth (decisions S10.13, S10.17, MA.18): the
    /// one who provokes, else -- for a boss with the switch on -- the characters, else the nearest,
    /// and at equal distance a summon before a character. The worth only decides between targets of
    /// the same rank, and between spells on the chosen one. See <see cref="Rank"/>.
    ///
    /// When it has nothing left worth casting it places itself: a ranged one at the reach of its
    /// best spell and as far from the enemy as that allows, a melee one next to the weakest enemy
    /// it can reach -- where it locks -- and one with little life left and no heal, as far away
    /// as it can get.
    /// </remarks>
    public static class MonsterTactics
    {
        /// <summary>One of the monster's spells, as the tactics see it.</summary>
        public sealed class Spell
        {
            public int Id { get; init; }
            public int Grade { get; init; }
            public int Cost { get; init; }
            public int MinRange { get; init; }
            public int MaxRange { get; init; }
            public bool NeedsLineOfSight { get; init; }
            public bool NeedsVisibleTarget { get; init; }
            public bool InLine { get; init; }
            public int PerTurn { get; init; }
            public int PerTarget { get; init; }

            /// <summary>Average base damage of the spell's blow to enemies, and its element.</summary>
            public double Damage { get; init; }
            public ElementType Element { get; init; }

            /// <summary>The cells around the aimed one the blow also reaches: 0 for one cell.</summary>
            public int Zone { get; init; }

            /// <summary>Whether its blow also hurts the caster's side inside the zone.</summary>
            public bool HurtsAllies { get; init; }

            /// <summary>Life given back to one of its side.</summary>
            public double Heal { get; init; }

            /// <summary>AP and MP taken from an enemy.</summary>
            public int Removal { get; init; }

            /// <summary>Points of characteristics given to one of its side.</summary>
            public int Buff { get; init; }

            public bool Summons { get; init; }

            /// <summary>
            /// What a spell of pure mechanics is worth -- a state, a glyph, a teleport, a sub-cast,
            /// nothing that hurts or heals: the boss's own moves, which scored nothing and were
            /// never cast. Cast once a turn, on the enemy when its rows are for enemies
            /// (<see cref="UtilityOnEnemies"/>), on itself otherwise.
            /// </summary>
            public double Utility { get; init; }

            /// <summary>
            /// Its own rows end the turn (1031, Chafer Rōnin's Bunshin: "à chaque fin de tour"): it
            /// goes last, with its points kept for it, or nothing else is ever cast. D1a-25.
            /// </summary>
            public bool EndsTurn { get; init; }

            /// <summary>The level asks for a free cell: a leap lands NEXT to its target, never on him.</summary>
            public bool NeedsFreeCell { get; init; }
            public bool UtilityOnEnemies { get; init; }

            /// <summary>
            /// Le monstre allié que ce sort vise, seul, sans condition de portée ni de ligne de vue
            /// (<c>sorts_vers_allie</c> de parcours.json, 0 sinon) : le Dénouement du Pantin sur Dramak
            /// partait sur le joueur, et le Pantin se tuait pour rien (D1a-38).
            /// </summary>
            public int OnlyAlly { get; init; }

            /// <summary>The cells around the aimed one that its rows of mechanics reach.</summary>
            public int UtilityZone { get; init; }

            /// <summary>
            /// All its rows wait on a trigger: casting it arms them and does nothing else (Nileza's
            /// Reactivo, Rata Negra's Kakemata). No blow to weigh it against, and if it waited for
            /// the points the blows leave over it would never be cast: it goes first, and then not
            /// again until <see cref="Lasts"/> has run out.
            /// </summary>
            public bool Armed { get; init; }

            /// <summary>
            /// D1b-309c : lancé, il ôte au lanceur son propre Invulnérable (951 ou 952 de l'état 56 sur « C »,
            /// au lancer) : Assimilation d'énergies de Coldbru'Selas (8551, 16 PA, vulnérable 2 tours),
            /// Glouton du YeCh'Ti (2191, il mange une créature collée et reste vulnérable 1 tour). Rien ne le
            /// faisait passer devant les coups : 60 rondes sans jamais le lancer, invulnérable pour toujours.
            /// Tant que le monstre porte le 56, il passe d'abord, comme un sort armé.
            /// </summary>
            public bool LeveSonInvulnerable { get; init; }

            /// <summary>The rounds an armed spell holds for; the turn after next at the least.</summary>
            public int Lasts { get; init; }

            private SpellEffect? _blowRow;
            private bool _blowRowRead;

            /// <summary>The row its <see cref="Zone"/> comes from: its widest blow, at the cast.</summary>
            internal SpellEffect? BlowRow()
            {
                if (_blowRowRead) return _blowRow;
                _blowRowRead = true;
                _blowRow = SpellEffects.De(Id, Grade)
                    .Where(e => e.EffectId >= Astresang.World.Combat.EffectSupport.FirstDamage
                                && e.EffectId <= Astresang.World.Combat.EffectSupport.LastDamage
                                && e.Forma != 'P' && e.Disparadores().Contains(EffectEngine.AlLanzar))
                    .OrderByDescending(e => e.Tamano).FirstOrDefault();
                return _blowRow;
            }

            private readonly Dictionary<(int, int), HashSet<int>> _zoneCells = new();

            /// <summary>The cells its blow covers from there to there: weighed for every cell it can reach, so kept.</summary>
            internal HashSet<int> ZoneCells(SpellEffect row, int from, int aim)
            {
                if (!_zoneCells.TryGetValue((from, aim), out var cells))
                    _zoneCells[(from, aim)] = cells = new HashSet<int>(EffectEngine.CasillasDelEfecto(row, from, aim));
                return cells;
            }

            /// <summary>Cast on itself only: range zero.</summary>
            public bool OnSelf => MaxRange <= 0;

            public bool Offensive => Damage > 0 || Removal > 0;
            public bool Supportive => Heal > 0 || Buff > 0;
        }

        /// <summary>What the board says: where one can stand, who stands where, who sees whom.</summary>
        public sealed class Board
        {
            public Func<int, bool> Walkable { get; init; } = _ => true;
            public Func<int, int, bool> Sees { get; init; } = (_, _) => true;
            public IReadOnlyList<Fighter> Fighters { get; init; } = Array.Empty<Fighter>();

            /// <summary>What leaving this cell would cost this fighter in tackle: nothing by default.</summary>
            public Func<Fighter, int, Placaje.Perdida> Tackle { get; init; } = (_, _) => default;

            /// <summary>The states that draw the blows on their bearer: Rogne's by default.</summary>
            public IReadOnlyCollection<int> Provocations { get; init; } = new[] { RogneState };

            /// <summary>Whether this monster goes for the characters first (a boss's switch).</summary>
            public Func<Fighter, bool> AimsAtCharacters { get; init; } = _ => false;

            public bool Occupied(int cell) => Fighters.Any(f => f.IsAlive && f.CellId == cell);
        }

        /// <summary>A step of the turn: walk this path, then cast this spell at this cell.</summary>
        public sealed record Action(IReadOnlyList<int> Path, Spell Spell, Fighter Target, int TargetCell, double Score)
        {
            public int From => Path[Path.Count - 1];
        }

        /// <summary>Rogne's state, spell 13803 of the Ouginak (decision S10.17).</summary>
        public const int RogneState = 4146;

        /// <summary>
        /// Keeps an armed spell ahead of any blow: no blow in the data is worth this much a point,
        /// and what is left of the score still orders the armed ones between them.
        /// </summary>
        private const double ArmedFirst = 1_000_000;

        /// <summary>L'Invulnérable (56).</summary>
        private const int Invulnerable = 56;

        /// <summary>
        /// Keeps a spell of pure mechanics ahead of the blows when the points cover both: weighed by
        /// the point against them it came last and never left on a monster with blows for all its AP.
        /// </summary>
        private const double MechanicsFirst = 100_000;

        private const int MapCells = 560;

        /// <summary>Walking a cell costs a little of what an action is worth: it spends the MP that places the monster afterwards.</summary>
        private const double WalkPenalty = 0.06;

        /// <summary>However long the walk, what is at the end of it is still worth something.</summary>
        private const double MinWalk = 0.1;

        /// <summary>The next thing worth doing, or null when there is none.</summary>
        public static Action? Next(Board board, Fighter monster, IReadOnlyList<Spell> spells)
        {
            var enemies = board.Fighters.Where(f => f.IsAlive && f.TeamId != monster.TeamId && Seen(f)).ToList();
            if (enemies.Count == 0) return null;
            var allies = board.Fighters.Where(f => f.IsAlive && !f.EsIlusion && f.TeamId == monster.TeamId).ToList();

            var reach = Reachable(board, monster);
            var leaving = board.Tackle(monster, monster.CellId);
            Action? best = null;
            Action? onEnemy = null;
            (int, int, int) onEnemyRank = default;
            int cheapestBlow = spells.Where(s => s.Damage > 0).Select(s => s.Cost).DefaultIfEmpty(0).Min();

            // What ends the turn waits for the rest, and the rest leaves it its points: first without it.
            var endsTurn = spells.Where(s => s.EndsTurn && s.Cost <= monster.CurrentAP
                                             && !(monster.Recarga.TryGetValue(s.Id, out int w) && w > 0)).ToList();
            if (endsTurn.Count > 0)
            {
                int kept = endsTurn.Min(s => s.Cost);
                var first = Next(board, monster, spells.Where(s => !s.EndsTurn && s.Cost + kept <= monster.CurrentAP).ToList());
                if (first != null) return first;
                spells = endsTurn;
            }

            foreach (var spell in spells)
            {
                if (spell.Cost < 0 || spell.Cost > monster.CurrentAP) continue;
                // D1b-314 : un sort que la fiche envoie à un allié nommé (sorts_vers_allie) coûte 0 exprès ; sans
                // utilité comptée (il donne un bonus), il était toujours sauté : Kimbo 1045 ne lançait jamais 1075/1076
                // sur son Disciple 1088, le damier ne venait jamais et Kimbo gardait ses 400 % de résistances.
                if (spell.Cost == 0 && spell.Utility <= 0 && !spell.Offensive && spell.OnlyAlly == 0) continue;
                if (monster.Recarga.TryGetValue(spell.Id, out int wait) && wait > 0) continue;
                monster.LanzadosEsteTurno.TryGetValue(spell.Id, out int thisTurn);
                if (spell.PerTurn > 0 && thisTurn >= spell.PerTurn) continue;
                // Support once a turn: a monster that buffs itself three times has wasted two.
                // And anything free once a turn too, or a free spell is cast until the cap.
                if ((!spell.Offensive || spell.Cost == 0) && thisTurn > 0) continue;

                foreach (var (cell, path) in reach)
                {
                    // Walking out of a tackle spends points before the spell is paid for.
                    bool walks = path.Count > 1;
                    if (walks && spell.Cost > monster.CurrentAP - leaving.PA) continue;
                    int spent = path.Count - 1 + (walks ? leaving.PA + leaving.PM : 0);
                    double walk = Math.Max(MinWalk, 1.0 - WalkPenalty * spent);
                    foreach (var (target, aim) in Targets(spell, monster, cell, enemies, allies))
                    {
                        if (!CanCast(board, spell, monster, cell, aim, target)) continue;
                        double value = Value(spell, monster, target, aim, cell, enemies, allies, board);
                        bool leve = spell.LeveSonInvulnerable && monster.Buffs.TieneEstado(Invulnerable);
                        if (leve) value = Math.Max(value, 1);
                        if (value <= 0) continue;

                        double score = value / Math.Max(1, spell.Cost) * walk;
                        if (spell.Armed || leve)
                            score += ArmedFirst - MapGeometry.Distance(monster.CellId, target.CellId);
                        bool mechanics = spell.Utility > 0 && !spell.Armed && spell.Cost + cheapestBlow <= monster.CurrentAP;
                        if (mechanics) score += MechanicsFirst;

                        // Whom before how much: at an enemy, the best rank it can reach wins, and
                        // the score only decides inside that rank.
                        if (target.TeamId != monster.TeamId && !spell.Armed && !mechanics && !leve)
                        {
                            var rank = Rank(board, monster, target);
                            int order = onEnemy == null ? -1 : rank.CompareTo(onEnemyRank);
                            if (order < 0 || (order == 0 && score > onEnemy!.Score))
                            {
                                onEnemy = new Action(path, spell, target, aim, score);
                                onEnemyRank = rank;
                            }
                        }
                        else if (best == null || score > best.Score)
                            best = new Action(path, spell, target, aim, score);
                    }
                }
            }
            if (onEnemy != null && (best == null || onEnemy.Score > best.Score)) return onEnemy;
            return best;
        }

        /// <summary>
        /// Whom a monster goes for, the lowest first: whoever provokes; for a boss with the switch
        /// on, the characters; then everybody else; inside each, the nearest; at equal distance a
        /// summon before a character (a tamer in front of his creatures gets hit, and that is meant:
        /// decision S10.13). Somebody invisible comes last of all: he can still be hit, but it is
        /// not where a monster would look first.
        /// </summary>
        /// <summary>
        /// Whether a monster knows where this enemy is. An invisible one (150) is only where he was
        /// last seen -- where he went invisible, or last cast from --, and a monster only goes for
        /// him while he still stands there: moved away, he is out of its sight, though a blow on
        /// the cells around can still catch him (D1a-66).
        /// </summary>
        internal static bool Seen(Fighter enemy)
            => !enemy.Buffs.Invisible || enemy.CasillaVista == enemy.CellId;

        internal static (int Group, int Distance, int Kind) Rank(Board board, Fighter monster, Fighter enemy)
        {
            int group = enemy.Buffs.Invisible ? 3
                      : board.Provocations.Any(enemy.Buffs.TieneEstado) ? 0
                      : board.AimsAtCharacters(monster) && !enemy.EsInvocado ? 1
                      : 2;
            return (group, MapGeometry.Distance(monster.CellId, enemy.CellId), enemy.EsInvocado ? 0 : 1);
        }

        /// <summary>
        /// Where to stand once the casting is done: the path there, or just the monster's own cell.
        /// </summary>
        public static List<int> Reposition(Board board, Fighter monster, IReadOnlyList<Spell> spells)
        {
            var enemies = board.Fighters.Where(f => f.IsAlive && f.TeamId != monster.TeamId && Seen(f)).ToList();
            var reach = Reachable(board, monster);
            if (enemies.Count == 0 || reach.Count <= 1) return new List<int> { monster.CellId };

            // Un sort qui ne vise qu'un allié nommé, lançable tel qu'il est maintenant : il va vers lui (D1a-38).
            var versAllie = spells.FirstOrDefault(s => s.OnlyAlly != 0 && Available(monster, s)
                                                       && SpellCriteria.Allows(monster, s.Id, s.Grade));
            var allie = versAllie == null ? null
                : board.Fighters.FirstOrDefault(f => f.IsAlive && f.TeamId == monster.TeamId && f.MonsterId == versAllie.OnlyAlly);
            if (allie != null)
                return reach.OrderBy(kv => MapGeometry.Distance(kv.Key, allie.CellId)).ThenBy(kv => kv.Value.Count).First().Value;

            int Nearest(int cell) => enemies.Min(e => MapGeometry.Distance(cell, e.CellId));
            var order = enemies.OrderBy(e => Rank(board, monster, e)).ThenBy(e => e.CurrentHP).ToList();
            int FromFocus(int cell) => MapGeometry.Distance(cell, order[0].CellId);

            bool dying = monster.MaxHP > 0 && monster.CurrentHP * 100 / monster.MaxHP < 25
                         && !spells.Any(s => s.Heal > 0);
            var attack = spells.Where(s => s.Damage > 0 && !s.OnSelf && Available(monster, s))
                               .OrderByDescending(s => s.Damage / Math.Max(1, s.Cost)).FirstOrDefault();
            bool ranged = attack != null && (attack.MinRange >= 2 || attack.MaxRange >= 4);

            IEnumerable<KeyValuePair<int, List<int>>> cells = reach;
            KeyValuePair<int, List<int>> chosen;

            if (dying)
            {
                // Away from all of them, as far as its legs go.
                chosen = cells.OrderByDescending(kv => Nearest(kv.Key)).ThenBy(kv => kv.Value.Count).First();
            }
            else if (ranged)
            {
                // At the reach of its best spell from the one it goes for, no closer than it must be.
                int want = attack!.MaxRange + monster.Range;
                chosen = cells.OrderBy(kv => Math.Abs(FromFocus(kv.Key) - want))
                              .ThenByDescending(kv => Nearest(kv.Key))
                              .ThenBy(kv => kv.Value.Count).First();
            }
            else
            {
                // Next to the first it goes for that it can reach, where it locks him; else toward him.
                chosen = default;
                foreach (var enemy in order.Where(e => Rank(board, monster, e).Group == Rank(board, monster, order[0]).Group))
                {
                    var next = cells.Where(kv => MapGeometry.Distance(kv.Key, enemy.CellId) == 1)
                                    .OrderBy(kv => kv.Value.Count).FirstOrDefault();
                    if (next.Value != null) { chosen = next; break; }
                }
                if (chosen.Value == null)
                    chosen = cells.OrderBy(kv => FromFocus(kv.Key)).ThenBy(kv => kv.Value.Count).First();
            }
            return chosen.Value;
        }

        /// <summary>
        /// Whether it can count on this spell next turn: it can pay for it, its state allows it, its
        /// cooldown is over. Placing itself by a spell it cannot cast kept it out of reach of the
        /// ones it can: monster 1027 stood at 11 cells with a 1-5 spell (D1a-29b).
        /// </summary>
        private static bool Available(Fighter monster, Spell spell)
            => spell.Cost <= Math.Max(monster.MaxAP, monster.CurrentAP)
               && !(monster.Recarga.TryGetValue(spell.Id, out int wait) && wait > 1)
               && SpellCriteria.Allows(monster, spell.Id, spell.Grade);

        /// <summary>
        /// Every cell the monster can stand on this turn, with the path there: a search over the
        /// four neighbours of each cell, as far as its MP go, around whoever stands in the way.
        /// It reads the tackle ahead (seen in D1a-26: they took it, then thought again): leaving
        /// where it stands costs what it costs, and a walk ends at the first cell that would tackle
        /// it, which is where the fight would stop it anyway.
        /// </summary>
        public static Dictionary<int, List<int>> Reachable(Board board, Fighter monster)
        {
            var paths = new Dictionary<int, List<int>> { [monster.CellId] = new List<int> { monster.CellId } };
            var queue = new Queue<int>();
            queue.Enqueue(monster.CellId);
            int mp = monster.CurrentMP - board.Tackle(monster, monster.CellId).PM;
            while (queue.Count > 0)
            {
                int here = queue.Dequeue();
                var path = paths[here];
                if (path.Count - 1 >= mp) continue;
                if (here != monster.CellId && board.Tackle(monster, here).Alguna) continue;
                foreach (int next in MapGeometry.GetNeighbors(here))
                {
                    if (paths.ContainsKey(next) || !board.Walkable(next) || board.Occupied(next)) continue;
                    paths[next] = new List<int>(path) { next };
                    queue.Enqueue(next);
                }
            }
            return paths;
        }

        /// <summary>Whom a spell can be aimed at, and at which cell.</summary>
        private static IEnumerable<(Fighter Target, int Aim)> Targets(Spell spell, Fighter monster, int from,
                                                                     List<Fighter> enemies, List<Fighter> allies)
        {
            // D1b-309c : le sort qui lève son propre Invulnérable se vise comme le jeu le permet : sur une case
            // libre à sa portée s'il en demande une (Assimilation d'énergies saute), sinon sur un ennemi (le Glouton mange qui est collé : jamais un des siens pour rien).
            if (spell.LeveSonInvulnerable && !spell.OnSelf && spell.OnlyAlly == 0)
            {
                if (spell.NeedsFreeCell)
                    foreach (int cell in RingsOfRange(from, spell)) yield return (monster, cell);
                else
                    foreach (var f in enemies) yield return (f, f.CellId);
            }
            if (spell.OnlyAlly != 0)
            {
                foreach (var ally in allies.Where(a => a.MonsterId == spell.OnlyAlly)) yield return (ally, ally.CellId);
                yield break;
            }
            if (spell.OnSelf)
            {
                yield return (monster, from);
                yield break;
            }
            if (spell.Offensive && spell.NeedsFreeCell)
            {
                foreach (var enemy in enemies)
                    foreach (int cell in MapGeometry.GetNeighbors(enemy.CellId))
                        yield return (enemy, cell);
            }
            else if (spell.Offensive)
                foreach (var enemy in enemies) yield return (enemy, enemy.CellId);
            // A blow that also buffs (its rows for the caster) is not cast at an ally for the buff: its
            // blow lands on nobody. Monster 1157 spent its 6 AP so, turn after turn (D1a-29b).
            if (spell.Heal > 0 || (spell.Buff > 0 && !spell.Offensive))
                foreach (var ally in allies) yield return (ally, ally == monster ? from : ally.CellId);
            // A spell that also hits goes at the enemy, its summons where it lands: spell 3789 pulls him,
            // puts its creature on the cell he left and hits him. Next to itself it hit its own creature.
            if (spell.Summons && !spell.Offensive)
            {
                // As near as its range lets it: some summons cannot be cast next to it (spell 885, 4 to 5 cells).
                if (spell.MinRange <= 1)
                    foreach (int cell in MapGeometry.GetNeighbors(from)) yield return (monster, cell);
                else
                    foreach (int cell in RingsOfRange(from, spell)) yield return (monster, cell);
            }
            if (spell.Utility > 0)
            {
                if (spell.UtilityOnEnemies)
                {
                    if (spell.Offensive) { }
                    // A leap (effect 4 under "needs a free cell") lands next to him, never on him: it
                    // was aimed at his own cell, refused, and never left (D1a-29b).
                    else if (spell.NeedsFreeCell)
                    {
                        foreach (var enemy in enemies)
                            foreach (int cell in MapGeometry.GetNeighbors(enemy.CellId))
                                yield return (enemy, cell);
                    }
                    else foreach (var enemy in enemies) yield return (enemy, enemy.CellId);
                }
                else if (spell.NeedsFreeCell)
                {
                    // For its own side on a free cell: aimed at an ally's it was refused every time, and Nagate's
                    // 16847 (13 to 17) never left. As near as its range lets it, as a summon is (D1b-120).
                    foreach (int cell in RingsOfRange(from, spell)) yield return (monster, cell);
                }
                else if (spell.MinRange > 0)
                {
                    // For its own side, and it cannot be aimed at its own feet.
                    foreach (var ally in allies) if (ally != monster) yield return (ally, ally.CellId);
                }
                else yield return (monster, from);
            }
        }

        /// <summary>
        /// The cells of a spell's range, nearest ring first: the first ring alone left it with nothing when
        /// that ring was all taken -- Nagate at 13 cells with 14 to 17 free (D1b-120, relecture croisée).
        /// </summary>
        private static IEnumerable<int> RingsOfRange(int from, Spell spell)
        {
            int near = Math.Max(1, spell.MinRange), far = Math.Max(near, spell.MaxRange);
            for (int ring = near; ring <= far; ring++)
                for (int cell = 0; cell < MapCells; cell++)
                    if (MapGeometry.Distance(from, cell) == ring) yield return cell;
        }

        private static bool CanCast(Board board, Spell spell, Fighter monster, int from, int aim, Fighter target)
        {
            if (spell.NeedsVisibleTarget && (aim != (target == monster ? from : target.CellId)
                || !CibleVisible(monster, target))) return false;
            if (spell.OnlyAlly != 0) return true;
            if (spell.OnSelf) return aim == from;
            if (spell.Summons && target == monster && aim != from)
                return board.Walkable(aim) && !board.Occupied(aim) && MapGeometry.Distance(from, aim) >= spell.MinRange
                       && MapGeometry.Distance(from, aim) <= Math.Max(1, spell.MaxRange);

            if (spell.NeedsFreeCell && (board.Occupied(aim) || !board.Walkable(aim))) return false;

            int distance = MapGeometry.Distance(from, aim);
            if (distance < spell.MinRange || distance > spell.MaxRange + monster.Range) return false;
            if (spell.InLine && !InLine(from, aim)) return false;
            if (spell.NeedsLineOfSight && distance > 1 && !board.Sees(from, aim)) return false;

            if (spell.PerTarget > 0 && monster.LanzadosPorObjetivo.TryGetValue((spell.Id, target.Id), out int onIt)
                && onIt >= spell.PerTarget)
                return false;
            return true;
        }

        internal static bool CibleVisible(Fighter lanceur, Fighter cible)
            => cible is { IsAlive: true }
                && (cible.TeamId == lanceur.TeamId || (!cible.Buffs.Invisible && !cible.HiddenAmongCopies));

        private static double Value(Spell spell, Fighter monster, Fighter target, int aim, int from,
                                    List<Fighter> enemies, List<Fighter> allies, Board board)
        {
            double value = 0;
            bool onEnemy = target.TeamId != monster.TeamId;

            if (spell.Damage > 0 && (onEnemy || spell.OnSelf))
            {
                foreach (var hit in enemies.Where(e => Hit(spell, from, aim, e)))
                    if (!SpellStates.ShieldsFromBlow(hit, MapGeometry.Distance(from, hit.CellId)))
                        value += Worth(spell, monster, hit);
                if (spell.HurtsAllies)
                    foreach (var own in allies.Where(a => Hit(spell, from, aim, a)))
                        value -= Blow(spell, monster, own);
            }

            if (spell.Removal > 0 && onEnemy && (target.CurrentAP > 0 || target.CurrentMP > 0))
                value += spell.Removal * (20 + target.Level / 4.0);

            // At its own feet: on whoever its zone reaches. Its target is itself, so this was worth
            // nothing and the spell was never cast: spell 506 of monster 457, -6 MP and -4 AP all around (D1a-29b).
            if (spell.Removal > 0 && spell.OnSelf)
                foreach (var hit in enemies.Where(e => MapGeometry.Distance(aim, e.CellId) <= spell.UtilityZone
                                                       && (e.CurrentAP > 0 || e.CurrentMP > 0)))
                    value += spell.Removal * (20 + hit.Level / 4.0);

            if (spell.Heal > 0 && !onEnemy)
            {
                int missing = target.MaxHP - target.CurrentHP;
                if (missing * 10 >= target.MaxHP)
                {
                    value += Math.Min(spell.Heal, missing) * (target.CurrentHP * 2 < target.MaxHP ? 1.5 : 1.0);
                }
            }

            if (spell.Buff > 0 && !onEnemy)
                value += 10 + spell.Buff * 2 + monster.Level / 10.0;

            // A spell the dungeon's sheet sends at one ally (parcours.json, sorts_vers_allie) is worth casting on
            // him for that alone: Hamrack's Gouvernail on Ben is written as a blow, worth nothing on a friend,
            // and Hamrack walked up to Ben and stood there (D1b-120, relecture croisée).
            if (spell.OnlyAlly != 0 && !onEnemy && target.MonsterId == spell.OnlyAlly)
                value += Math.Max(spell.Utility, 40 + monster.Level / 2.0);

            // A summons around its own feet (range zero, spell 29789) counts too: it was never cast.
            if (spell.Summons && target == monster && (aim != from || spell.OnSelf))
                value += 40 + monster.Level / 2.0;

            if (spell.Utility > 0)
            {
                // Cast at its own feet with rows for enemies: worth it if one is in the zone.
                bool reaches = spell.OnlyAlly != 0 || spell.UtilityOnEnemies
                    ? (spell.OnlyAlly != 0 || onEnemy || (spell.OnSelf && enemies.Any(e => MapGeometry.Distance(aim, e.CellId) <= spell.UtilityZone)))
                    : !onEnemy;
                // A leap to somebody it already stands next to takes it nowhere.
                if (spell.NeedsFreeCell && onEnemy && MapGeometry.Distance(from, target.CellId) <= 1) reaches = false;
                if (reaches) value += spell.Utility;
            }

            return value;
        }

        /// <summary>
        /// What hitting an enemy is worth: the blow, a kill on top, and more the weaker he is --
        /// which is what makes the whole group go for the same one.
        /// </summary>
        private static double Worth(Spell spell, Fighter monster, Fighter enemy)
        {
            double blow = Blow(spell, monster, enemy);
            double worth = Math.Min(blow, enemy.CurrentHP);
            if (blow >= enemy.CurrentHP) worth += enemy.MaxHP * 0.5;
            if (enemy.MaxHP > 0) worth *= 1.0 + 0.5 * (1.0 - (double)enemy.CurrentHP / enemy.MaxHP);
            return worth;
        }

        /// <summary>
        /// The blow as the fight would roughly deal it: the base, raised by the caster's
        /// characteristic of its element, its power and its fixed damage, cut by the target's
        /// resistance. An estimate to compare spells with, not the fight's own reckoning.
        /// </summary>
        public static double Blow(Spell spell, Fighter caster, Fighter target)
        {
            int characteristic = Math.Max(0, caster.GetStatForElement(spell.Element));
            double raw = spell.Damage * (100 + characteristic + Math.Max(0, caster.Power)) / 100.0 + caster.FlatDamage;
            int resistance = Math.Clamp(target.GetResPctForElement(spell.Element), -100, 100);
            return Math.Max(0, raw * (100 - resistance) / 100.0);
        }

        /// <summary>
        /// Whether the blow reaches him, by the zone it is written with: a cross or a line is not the
        /// circle of the same size, and spell 977 of monster 257 went off every turn on nobody (D1a-29b).
        /// </summary>
        private static bool Hit(Spell spell, int from, int aim, Fighter who)
        {
            if (spell.Zone <= 0) return aim == who.CellId;
            var row = spell.BlowRow();
            return row == null
                ? MapGeometry.Distance(aim, who.CellId) <= spell.Zone
                : spell.ZoneCells(row, from, aim).Contains(who.CellId);
        }

        /// <summary>Same row or same column of the diamond grid: a straight line.</summary>
        private static bool InLine(int a, int b)
        {
            var (ax, ay) = MapGeometry.CellToPoint(a);
            var (bx, by) = MapGeometry.CellToPoint(b);
            return ax == bx || ay == by;
        }
    }
}
