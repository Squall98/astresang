using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Astresang.Server.Network;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using static Astresang.Server.Network.NetworkEnvelope;
using static Astresang.Protocol.NetworkMessage;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    // Una parte de FightHandler (clase parcial, etapa D1a-05). El turno de los monstruos: qué hacen cuando les toca (lo decide MonsterTactics, esto lo manda).
    // Las reglas de FightArchitectureTests valen para todas las partes.
    public static partial class FightHandler
    {
        /// <summary>
        /// El turno de un monstruo: se acerca y pega hasta que se le acaben los puntos.
        ///
        /// No es una inteligencia gran cosa —va a por el enemigo vivo más cercano, se le pone al
        /// lado gastando PM y le lanza lo que pueda pagar con los PA que tenga— pero hace lo que
        /// tiene que hacer y respeta los puntos, que es lo que el cliente comprueba.
        /// </summary>
        /// <summary>
        /// A monster's turn: <see cref="Managers.MonsterTactics"/> decides, this sends. While there
        /// is something worth doing it walks where it has to and casts; then it places itself.
        /// </summary>
        private static async Task MonsterTurnAsync(NetworkStream stream, FightInstance fight,
                                                   Fighter monster)
        {
            var spells = TacticsOf(monster, fight.RoundNumber);
            var board = BoardOf(fight);
            bool placed = false;

            // Étape D1a-84 : le sort qu'un membre du staff a imposé à ce monstre part d'abord, puis son tour normal.
            if (!await SortImposeAsync(stream, fight, monster, spells, board)) return;

            for (int step = 0; step < TopeDeLanzamientosPorTurno; step++)
            {
                // Only the spells whose level allows it as he stands now: Kontatrás's Jaquemart
                // asks for Invulnerable (HS=56) and Multicuenta for its absence (HS!56).
                var usable = spells.FindAll(s => Managers.SpellCriteria.Allows(monster, s.Id, s.Grade));
                var action = Managers.MonsterTactics.Next(board, monster, usable);
                if (action == null) break;

                // What ends the turn leaves no walk after it: the walk goes first, once.
                if (action.Spell.EndsTurn && !placed)
                {
                    placed = true;
                    var before = Managers.MonsterTactics.Reposition(board, monster, spells);
                    if (before.Count > 1)
                    {
                        if (!await MonsterWalkAsync(stream, fight, monster, before)) return;
                        continue;
                    }
                }
                Program.LogDebug($"[IA] {monster.Id} en {monster.CellId} choisit {action.Target.Id} ; ennemis : " +
                                 string.Join(", ", board.Fighters.Where(f => f.IsAlive && f.TeamId != monster.TeamId)
                                     .OrderBy(f => Managers.MonsterTactics.Rank(board, monster, f))
                                     .Select(f => $"{f.Id} à {MapGeometry.Distance(monster.CellId, f.CellId)} ({(f.EsInvocado ? "invocation" : "personnage")}, groupe {Managers.MonsterTactics.Rank(board, monster, f).Group})")) + ".");

                if (action.Path.Count > 1)
                {
                    if (!await MonsterWalkAsync(stream, fight, monster, new List<int>(action.Path))) return;

                    // Tackled short of where it wanted to cast from: it thinks again from here.
                    if (monster.CellId != action.Path[action.Path.Count - 1]) continue;
                }

                Program.LogDebug($"[IA] {monster.Id} lance {action.Spell.Id} sur {action.Target.Id} " +
                                 $"(case {action.TargetCell}) depuis {monster.CellId}, valeur {action.Score:0.0}.");
                await MonsterCastAsync(stream, fight, monster, action.Spell, action.Target, action.TargetCell);
                if (!monster.IsAlive)
                {
                    await EndMonsterTurnAsync(stream, fight);
                    return;
                }

                // "Hace pasar de turno" (1031) in its own spell: the turn is over.
                if (fight.EndTurnRequested)
                {
                    fight.EndTurnRequested = false;
                    Program.LogDebug($"[IA] {monster.Id} passe son tour à cause de son sort {action.Spell.Id}.");
                    await EndMonsterTurnAsync(stream, fight);
                    return;
                }
            }

            var place = Managers.MonsterTactics.Reposition(board, monster, spells);
            if (place.Count > 1 && !await MonsterWalkAsync(stream, fight, monster, place)) return;

            await EndMonsterTurnAsync(stream, fight);
        }

        /// <summary>
        /// Étape D1a-84 : le sort imposé par le staff (<see cref="Astresang.Staff.SortImpose"/>, mode essai), lancé
        /// par le même <see cref="MonsterCastAsync"/> que l'IA, depuis sa case, sans marcher. Faux si le tour est fini.
        /// </summary>
        internal static async Task<bool> SortImposeAsync(NetworkStream stream, FightInstance fight, Fighter monster,
                                                         List<Managers.MonsterTactics.Spell> spells,
                                                         Managers.MonsterTactics.Board? board)
        {
            if (Ajouts.Staff.SortImpose.Prendre(fight, monster, spells) is not { } impose) return true;
            var (target, cell) = Ajouts.Staff.SortImpose.Viser(fight, monster, impose.Sort, impose.Ordre.Cible, board);
            var paid = Ajouts.Staff.SortImpose.Paye(impose.Sort, monster.CurrentAP);
            Program.LogDebug($"[Staff] Sort imposé : {monster.Id} lance {paid.Id} (grade {paid.Grade}) sur {target.Id} " +
                             $"(case {cell}) depuis {monster.CellId}, {paid.Cost} PA (base {impose.Sort.Cost}), " +
                             $"demandé par le personnage {impose.Ordre.Personnage}.");
            int lifeBefore = target.CurrentHP;
            await MonsterCastAsync(stream, fight, monster, paid, target, cell);
            // What it did, for the bot to read: the target's life, and the challenges it made fail (2877).
            Program.LogDebug($"[Staff] Sort imposé {paid.Id} fini : {target.Id} passe de {lifeBefore} à {target.CurrentHP} PV" +
                             (fight.ChallengesInvalidated.Count > 0
                                 ? $", défi(s) invalidé(s) : {string.Join(", ", fight.ChallengesInvalidated)}."
                                 : "."));
            if (!monster.IsAlive)
            {
                await EndMonsterTurnAsync(stream, fight);
                return false;
            }
            if (fight.EndTurnRequested)
            {
                fight.EndTurnRequested = false;
                await EndMonsterTurnAsync(stream, fight);
                return false;
            }
            return true;
        }

        /// <summary>
        /// Étape D1a-86 : le placement du staff (<see cref="Astresang.Staff.PlacementStaff"/>, mode essai). Le combattant
        /// passe sur la case (déjà contrôlée : sur la carte, marchable, libre), et tout le combat le voit comme un saut
        /// (jwe 4, celui des téléportations, dans une séquence d'action au nom de celui dont c'est le tour). Rien ne se
        /// déclenche : ni piège, ni glyphe, ni réaction « téléporté » ; la case d'avant n'est pas gardée pour un retour
        /// (effet 1100) : c'est une mise en place, pas un sort.
        /// </summary>
        internal static async Task PlacerParLeStaffAsync(FightInstance fight, Fighter quien, int casilla)
        {
            int desde = quien.CellId;
            long dueno = fight.CurrentFighter?.Id ?? quien.Id;
            quien.CellId = casilla;
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(dueno, Network.FightProtocol.ActionSequence)));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildTeleport(quien.Id, quien.Id, casilla)));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), dueno, Network.FightProtocol.ActionSequence)));
            Program.LogDebug($"[Staff] Placement : {quien.Id} ({(quien.IsMonster ? quien.MonsterId.ToString() : "personnage")}) " +
                             $"passe de la case {desde} à la case {casilla} au combat {fight.FightId}.");
        }

        /// <summary>Étape D1a-86 : si une case se marche en combat (la liste de l'arène), pour le placement du staff.</summary>
        internal static bool PisablePourLeStaff(FightInstance fight, int cell) => PisableEnCombate(fight, cell);

        /// <summary>The board as the tactics see it: the fight's floor, its line of sight, its fighters.</summary>
        private static Managers.MonsterTactics.Board BoardOf(FightInstance fight)
        {
            var blockers = MapManager.GetLosBlockers(fight.ArenaMapId);
            return new Managers.MonsterTactics.Board
            {
                Walkable = cell => PisableEnCombate(fight, cell),
                Sees = (from, to) => MapGeometry.HasLineOfSight(from, to, blockers),
                Fighters = TodosLosCombatientes(fight).ToList(),
                Tackle = (quien, celda) => TacleAlSalir(fight, quien, celda),
                Provocations = Managers.ReglagesIaMonstres.EtatsQuiProvoquent(),
                AimsAtCharacters = quien => Managers.ReglagesIaMonstres.ViseLeDresseur(quien.MonsterId),
            };
        }

        /// <summary>What leaving this cell would cost him now: the sum PasarElPlacajeAsync will pay.</summary>
        internal static Placaje.Perdida TacleAlSalir(FightInstance fight, Fighter quien, int celda)
        {
            // Étape D1b-233p : la même porte que la marche (invisible, intaclable, sous contrôle), ou l'IA d'un
            // monstre invisible prévoyait un tacle que PasarElPlacajeAsync ne lui fait jamais payer.
            if (!TacleAllume || NadieLePlaca(quien)) return default;
            var alrededor = Placaje.Quienes(fight, quien, celda, PuedePlacar);
            return alrededor.Count == 0
                ? default
                : Placaje.Calcular(quien.CurrentAP, quien.CurrentMP, HuidaDe(fight, quien),
                                   alrededor.Select(f => BloqueoDe(fight, f)));
        }

        /// <summary>
        /// A monster's spells as the tactics weigh them, from the same data the fight casts them
        /// with: the cost, the range and the limits of its grade, the blow and the element of its
        /// damage line, and what its effects do to whom by their target masks.
        /// </summary>
        internal static List<Managers.MonsterTactics.Spell> TacticsOf(Fighter monster, int round = 0)
        {
            var spells = new List<Managers.MonsterTactics.Spell>();
            // A monster's attacks, or a summon's own spells when it is one.
            var suyos = monster.SpellIds.Count > 0 || monster.HechizosDeInvocado == null
                ? monster.SpellIds.Select(s => (Spell: s, Grade: monster.SpellGrades.TryGetValue(s, out int g) ? g : 1)).ToList()
                : monster.HechizosDeInvocado.Select(h => (h.Spell, h.Grade)).ToList();
            foreach (var (spell, grade) in suyos)
            {
                var data = DatabaseManager.GetSpellCombatData(spell, grade);
                if (data == null || data.APCost < 0) continue;
                var limits = LimitesDeGrado(spell, grade);
                var rows = new ModificadoresDelHechizo(monster, spell, round);

                bool damages = false, hurtsAllies = false, summons = false, mechanics = false, mechanicsOnEnemies = false;
                bool alLanzar = false, enEspera = false, enEsperaAEnemigos = false, paraLosSuyos = false, acaba = false;
                int zone = 0, removal = 0, buff = 0, mechanicsZone = 0, lasts = 0;
                double heal = 0;
                var masks = new Dictionary<int, string>();
                var alliesALiberer = new HashSet<int>();
                bool leveSonInvulnerable = false;
                foreach (var effect in Managers.SpellEffects.De(spell, grade))
                {
                    string mask = effect.TargetMask ?? "";
                    masks.TryAdd(effect.EffectId, mask);
                    if (effect.EffectId == Astresang.World.Combat.EffectSupport.EndsTheTurn) acaba = true;
                    bool enemies = HasMask(mask, "A"), own = HasMask(mask, "a") || HasMask(mask, "g");
                    double average = effect.DiceSide > effect.DiceNum ? (effect.DiceNum + effect.DiceSide) / 2.0 : effect.DiceNum;
                    bool marker = Managers.EffectEngine.EsMarcadorDeGuion(effect.EffectId);
                    if (own || HasMask(mask, "C") || HasMask(mask, "c")) paraLosSuyos = true;

                    // A row that waits on a trigger does nothing at the cast but be armed, whatever
                    // it is: its blow or its heal is not this spell's to weigh.
                    if (!marker && !effect.Disparadores().Contains(Managers.EffectEngine.AlLanzar))
                    {
                        enEspera = mechanics = true;
                        if (enemies || HasMask(mask, "L") || HasMask(mask, "H")) enEsperaAEnemigos = true;
                        if (effect.Forma != 'P') mechanicsZone = Math.Max(mechanicsZone, effect.Tamano);
                        lasts = Math.Max(lasts, effect.Duration < 0 ? DuraTodoElCombate : effect.Duration);
                        continue;
                    }
                    if (!marker) alLanzar = true;
                    // D1b-309c : au lancer, il s'ôte son propre Invulnérable (951/952 de l'état 56 sur « C »).
                    if ((effect.EffectId == Astresang.World.Combat.EffectSupport.DisableState || effect.EffectId == 951)
                        && effect.Value == Managers.Vagues.EtatInvulnerable && HasMask(mask, "C"))
                        leveSonInvulnerable = true;
                    if (effect.EffectId == Astresang.World.Combat.EffectSupport.DisableState
                        && effect.Value == Managers.Vagues.EtatInvulnerable
                        && mask.StartsWith("a,F", StringComparison.Ordinal)
                        && int.TryParse(mask.AsSpan(3), out int allie))
                        alliesALiberer.Add(allie);

                    if (effect.EffectId >= Astresang.World.Combat.EffectSupport.FirstDamage &&
                        effect.EffectId <= Astresang.World.Combat.EffectSupport.LastDamage)
                    {
                        if (enemies || (!own && !HasMask(mask, "C"))) damages = true;
                        if (own) hurtsAllies = true;
                        if (effect.Forma != 'P') zone = Math.Max(zone, effect.Tamano);
                    }
                    else if (effect.EffectId is Astresang.World.Combat.EffectSupport.FireHeal
                        or Astresang.World.Combat.EffectSupport.BestElementHeal)
                        heal = Math.Max(heal, average);
                    else if (effect.EffectId == Astresang.World.Combat.EffectSupport.HealPercent)
                        heal = Math.Max(heal, monster.MaxHP * average / 100.0);
                    else if (Managers.EffectEngine.EsInvocacion(effect.EffectId) ||
                             effect.EffectId is Astresang.World.Combat.EffectSupport.IllusionsAround
                                 or Astresang.World.Combat.EffectSupport.CasterDouble
                                 or Astresang.World.Combat.EffectSupport.CasterDoubleWithSlot)
                        summons = true;
                    else if (!marker)
                    {
                        // Anything else it does when cast: a state, a glyph, a teleport, a sub-cast.
                        mechanics = true;
                        if (enemies || HasMask(mask, "L") || HasMask(mask, "H")) mechanicsOnEnemies = true;
                        if (effect.Forma != 'P') mechanicsZone = Math.Max(mechanicsZone, effect.Tamano);
                    }
                }
                bool armed = enEspera && !alLanzar;

                foreach (var stat in data.StatEffects)
                {
                    if (armed) break;
                    string mask = masks.TryGetValue(stat.EffectId, out var m) ? m : "";
                    // D1b-309d : « L » et « H » (les personnages d'en face) sont des ennemis aussi. Le Golosfulgor du
                    // Golosorak 3373 (2545 : état 93 et 776 sur « L,e94 ») se comptait un bonus pour les siens : les
                    // deux Golosoraks se le lançaient l'un à l'autre, aucun joueur n'était jamais marqué.
                    bool onEnemies = HasMask(mask, "A") || HasMask(mask, "L") || HasMask(mask, "H");
                    if (stat.Value < 0 && onEnemies &&
                        (stat.Characteristic == ActionPointsCharacteristic || stat.Characteristic == MovementPointsCharacteristic))
                        removal += -stat.Value;
                    else if (stat.Value > 0 && !onEnemies)
                        buff += stat.Value;
                }

                int allieImpose = Parcours.AllieDuSort(spell);
                spells.Add(new Managers.MonsterTactics.Spell
                {
                    Id = spell,
                    Grade = grade,
                    // Le Pantin retourné agit quels que soient ses PA (étape D1a-38).
                    Cost = allieImpose != 0 ? 0 : rows.Coste(data.APCost),
                    MinRange = rows.Minimo(data.MinRange),
                    MaxRange = rows.Maximo(data.MaxRange + (rows.PorteeModifiable
                        ? monster.Buffs.De(AlcanceCaracteristica, round) : 0)),
                    NeedsLineOfSight = data.NeedsLineOfSight && !rows.SinVista,
                    NeedsVisibleTarget = rows.CibleVisibleRequise,
                    InLine = data.CastInLine && !rows.SinLinea,
                    PerTurn = rows.PorTurno(limits.PorTurno > 0 ? limits.PorTurno : data.MaxCastPerTurn),
                    PerTarget = rows.PorObjetivo(limits.PorObjetivo > 0 ? limits.PorObjetivo : data.MaxCastPerTarget),
                    Damage = damages ? (data.BaseDamageMin + data.BaseDamageMax) / 2.0 : 0,
                    Element = (Astresang.World.Fights.ElementType)Math.Clamp(data.Element, 0, 4),
                    Zone = zone,
                    HurtsAllies = hurtsAllies,
                    Heal = heal,
                    Removal = removal,
                    Buff = buff,
                    Summons = summons,
                    NeedsFreeCell = rows.CasillaLibre(limits.NeedFreeCell),
                    EndsTurn = acaba,
                    Utility = !damages && heal == 0 && removal == 0 && buff == 0 && !summons && mechanics
                        ? 25 + monster.Level / 10.0 : 0,
                    // At its own feet on one cell, rows that name its side too are for itself: Fijación de Hormigón, "a,A".
                    OnlyAlly = allieImpose != 0 ? allieImpose
                        : alliesALiberer.Count == 1 ? alliesALiberer.Single() : 0,
                    UtilityOnEnemies = (armed ? enEsperaAEnemigos : mechanicsOnEnemies)
                                       && !(data.MaxRange <= 0 && mechanicsZone == 0 && paraLosSuyos),
                    UtilityZone = mechanicsZone,
                    Armed = armed,
                    Lasts = lasts,
                    LeveSonInvulnerable = leveSonInvulnerable,
                });
            }
            return spells;
        }

        private static bool HasMask(string mask, string who)
        {
            foreach (var part in mask.Split(','))
                if (part.Trim().TrimStart('*') == who) return true;
            return false;
        }

        /// <summary>
        /// A monster walks a path: the move announced, and what lies on the ground where it ends.
        /// False when the ground killed it -- the turn is over then, and has been ended.
        /// </summary>
        internal static async Task<bool> MonsterWalkAsync(NetworkStream stream, FightInstance fight, Fighter monster,
                                                         List<int> walked)
        {
            Portails.TronquerMarche(fight, monster, walked);
            // Leaving an enemy's side costs first, and may cut the walk short. D1a-26.
            walked = await PasarElPlacajeAsync(stream, fight, monster, walked);
            if (!monster.IsAlive)
            {
                await EndMonsterTurnAsync(stream, fight);
                return false;
            }
            if (walked.Count < 2) return true;

            var path = walked.ConvertAll(c => (long)c);
            int steps = walked.Count - 1;
            int destination = walked[walked.Count - 1];
            monster.CurrentMP -= steps;
            monster.CellId = destination;
            FightEvents.AvisarCaminaMonstruo(fight, monster, walked);

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(monster.Id,
                                                         Network.FightProtocol.WalkSequence)));
            await ATodosAsync(fight,
                ConnectionProtocol.BuildActorMoved(monster.Id, path, FacingOf(fight, monster)));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildAction(monster.Id, Network.FightProtocol.Walked,
                                                  Network.FightProtocol.Spent(monster.Id, steps),
                                                  Network.FightProtocol.PointsDetail)));
            bool aTraverse = await SortieDeMarcheParPortailAsync(fight, monster);
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), monster.Id,
                                                       Network.FightProtocol.WalkSequence)));
            if (aTraverse) await DispararLePassageAsync(stream, fight, monster);

            // D1b-233 : what waits on its walking, ONCE A CELL, as for a player (WalkAsync). A monster's
            // walk never fired it: the Sadida's 13517 hooks 29640 grade 3 (« 1160 A CCMPARR ») on its
            // target, and the monster walked away without its poison ever being armed (seen 29/11).
            for (int paso = 0; paso < steps; paso++)
            {
                if (!monster.IsAlive) break;
                await EngancheAsync(stream, fight, monster, EffectEngine.AlAndar);
            }
            if (!monster.IsAlive)
            {
                await EndMonsterTurnAsync(stream, fight);
                return false;
            }

            // Y lo que hubiera en el suelo donde ha ido a parar. Esto NO estaba: el
            // monstruo cambiaba de casilla y se anunciaba, y ahí se acababa. Ni los muros
            // de bombas ni las trampas ni los glifos del feca le saltaban nunca a nadie
            // que no fuera un jugador.
            // AND IF THE GROUND KILLED IT, THE TURN STILL HAS TO END. These two were
            // bare returns, and a bare return out of a monster turn hangs the fight the
            // same way the one in ConfirmAsync did -- and worse, because when the monster
            // was the LAST one alive nothing got round to checking that the fight was
            // over either. Measured in the log: "-2 pisa el glifo 3 [...] 170 de dano
            // [...] -2 se queda sin vida" at 00:12:30.960, and not one packet after it.
            await WalkThroughTheWallsAsync(stream, fight, monster, walked);
            if (!monster.IsAlive)
            {
                await EndMonsterTurnAsync(stream, fight);
                return false;
            }

            await ReconciliarLosMurosAsync(stream, fight);
            await DispararLosGlifosAsync(stream, fight, monster, alPisar: true,
                                         skipWalls: true);
            if (!monster.IsAlive)
            {
                await EndMonsterTurnAsync(stream, fight);
                return false;
            }
            return true;
        }

        /// <summary>
        /// A monster casts a spell at a cell: the cast announced, its damage and its effects, and
        /// the fight's limits counted -- per turn, per target, and the cooldown, which monsters
        /// never had, so a spell meant for every third turn came out every turn.
        /// </summary>
        private static async Task MonsterCastAsync(NetworkStream stream, FightInstance fight, Fighter monster,
                                                   Managers.MonsterTactics.Spell chosen, Fighter objetivo, int aim)
        {
            int spell = chosen.Id;
            int monsterGrade = chosen.Grade;
            var data = DatabaseManager.GetSpellCombatData(spell, monsterGrade);
            if (data == null) return;

            // What rows change (Motivation captivante). Étape D1a-67 : un monstre tire son critique
            // comme un joueur, au taux du sort (CriticalHitProbability du grade, 5 923 niveaux de
            // sorts de monstres en ont un, avec leur liste d'effets critiques), plus le 287 et la
            // caractéristique 18 des envoûtements. Avant, le dé ne roulait que si un 287 le demandait.
            // Réglage « combat.critiques_monstres » (coupé : l'ancien comportement).
            var rows = new ModificadoresDelHechizo(monster, spell, fight.RoundNumber);
            if (rows.CibleVisibleRequise && !Managers.MonsterTactics.CibleVisible(monster, VictimAt(fight, monster, aim)))
                return;
            int probabiliteCritique = ProbabiliteCritiqueDuMonstre(monster, LimitesDeGrado(spell, monsterGrade).CriticoPropio,
                                                                  rows.Critico, fight.RoundNumber,
                                                                  ReglagesCritiquesMonstres.Allumes());
            bool critico = TirerCritiqueDuMonstre(fight.Dado, probabiliteCritique);
            if (critico)
                Program.LogDebug($"[IA] {monster.Id} lance {spell} : CRITIQUE ! ({probabiliteCritique} %).");

            if (chosen.Cost != data.APCost || rows.Relance != 0 || rows.Critico != 0 || rows.SinVista)
                Program.LogDebug($"[IA] {monster.Id} lance {spell} modifié : {chosen.Cost} PA (base {data.APCost}), relance -{rows.Relance}, " +
                                 $"critique +{rows.Critico}{(critico ? " OBTENU" : "")}, par tour {chosen.PerTurn}, par cible {chosen.PerTarget}, ligne de vue {chosen.NeedsLineOfSight}.");

            monster.CurrentAP -= chosen.Cost;
            FightEvents.AvisarLanzaMonstruo(fight, monster,
                new Lanzamiento(spell, monsterGrade, aim, objetivo?.Id ?? 0, critico, chosen.Cost));

            // Y su identificador, para que su lanzamiento también diga QUÉ se lanza.
            int spellLevel = data.SpellLevelId;

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(monster.Id,
                                                         Network.FightProtocol.ActionSequence)));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildAction(
                    monster.Id, Network.FightProtocol.Cast,
                    Network.FightProtocol.CastAt(monster.Id, objetivo.Id, aim,
                                                 spell, spellLevel, critical: critico),
                    Network.FightProtocol.CastDetail)));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildAction(monster.Id,
                                                  Network.FightProtocol.SpentActionPoints,
                                                  Network.FightProtocol.Spent(monster.Id, chosen.Cost),
                                                  Network.FightProtocol.PointsDetail)));

            var tirada = Managers.EffectEngine.EfectosSorteados(spell, monsterGrade, critico);
            if (!Managers.PlayerSpells.Contains(spell))
            {
                // A monster's own spell: its rows in the order they are written.
                await LanzarPorOrdenAsync(stream, fight, monster, spell, monsterGrade, objetivo, aim,
                                          Managers.EffectEngine.AlLanzar, tirada, critico: critico);
            }
            else
            {
                using var lancer = fight.EmpezarLaTirada(monster.Id, spell);
                // Le critique suit aussi un sort de classe lancé par un monstre (étape D1a-67 : il
                // était tiré puis oublié ici, les lignes critiques ne partaient jamais).
                await HurtAsync(stream, fight, monster, spell, monsterGrade, objetivo,
                                aim, critico: critico, tirada: tirada);

                // Y sus efectos, igual que cuando lanza el jugador. Esto faltaba: el turno del
                // monstruo sólo calculaba daño, así que los malus que dejan sus hechizos —el
                // alcance que quita el Picoteo, por ejemplo— no se aplicaban ni se anunciaban, y
                // en el panel del jugador no aparecía nunca nada puesto por un bicho.
                await AplicarEfectosAsync(stream, fight, monster, spell, monsterGrade, objetivo,
                                          Managers.EffectEngine.AlLanzar, aim, critico,
                                          tirada: tirada);
            }
            if (critico) await DispararElCriticoAsync(stream, fight, monster, objetivo);   // CC (D1b-233s)

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), monster.Id,
                                                       Network.FightProtocol.ActionSequence)));

            monster.LanzadosEsteTurno.TryGetValue(spell, out int esteTurno);
            monster.LanzadosEsteTurno[spell] = esteTurno + 1;
            if (objetivo != null && objetivo.Id != monster.Id)
            {
                monster.LanzadosPorObjetivo.TryGetValue((spell, objetivo.Id), out int sobreEse);
                monster.LanzadosPorObjetivo[(spell, objetivo.Id)] = sobreEse + 1;
            }
            int intervalo = Math.Max(0, LimitesDeGrado(spell, monsterGrade).Intervalo - rows.Relance);
            if (chosen.Armed) intervalo = Math.Max(intervalo, Math.Max(EsperaDeUnArmado, chosen.Lasts));
            if (intervalo > 0) monster.Recarga[spell] = intervalo;
        }

        /// <summary>
        /// The one way out of a monster turn: see whether the fight ended, and if it did not,
        /// hand the turn on. A monster has nobody to press the button for it.
        /// </summary>
        /// <remarks>
        /// Worth a name of its own because it has now been forgotten twice in the same file, and
        /// forgetting it does not throw or log: the fight simply stops, with the clock not
        /// running and no way out but quitting.
        /// </remarks>
        private static async Task EndMonsterTurnAsync(NetworkStream stream, FightInstance fight)
        {
            if (await CheckFightOverAsync(stream, fight)) return;
            await PassTurnAsync(stream);
        }

        /// <summary>
        /// El tope de lanzamientos de un turno de monstruo.
        ///
        /// No es una regla del juego: es un tornillo de seguridad. Desde que se respeta el
        /// MaxCastPerTurn, un hechizo sin límite se lanza mientras haya puntos de acción, y aunque
        /// el coste siempre es mayor que cero —está comprobado antes— más vale que un dato raro no
        /// pueda dejar al servidor dando vueltas dentro del turno de un pío.
        /// </summary>
        private const int TopeDeLanzamientosPorTurno = 20;

        /// <summary>A row without an end, in rounds: more than any fight lasts.</summary>
        private const int DuraTodoElCombate = 1000;

        /// <summary>An armed spell goes first, so not every turn: its points are for the blows too.</summary>
        private const int EsperaDeUnArmado = 2;

        /// <summary>
        /// Étape D1a-67 : le % de critique d'un monstre pour un lancer. Allumé (officiel) : le taux
        /// du sort, plus le 287 (Motivation captivante, phase 2 du Supervizœuf) et la
        /// caractéristique 18 (équipement nul pour un monstre, envoûtements compris). Coupé :
        /// seulement quand un 287 le demande, comme avant D1a-67.
        /// Étape D1b-233p : allumé, un sort à 0 % ne sort jamais en critique, quoi qu'on y ajoute (règle du
        /// jeu : le bonus de critique ne vaut que pour un sort qui en a un). Le +20 % (115) de la phase 2 du
        /// Supervizœuf passait sur Bzovolution 31093, Carapabz 31089, Clonabz 31090 et Invokabombz 31406, tous
        /// à 0 % et sans liste critique : un critique annoncé, aux effets normaux.
        /// </summary>
        internal static int ProbabiliteCritiqueDuMonstre(Fighter monstre, int critiqueDuSort, int critiqueDesLignes,
                                                         int ronde, bool allume)
        {
            if (!allume) return critiqueDesLignes > 0 ? critiqueDuSort + critiqueDesLignes : 0;
            if (critiqueDuSort <= 0) return 0;
            return critiqueDuSort + critiqueDesLignes +
                   ConBonos(monstre, CriticoCaracteristica, monstre.CriticalBonus, ronde);
        }

        /// <summary>
        /// Le dé du critique d'un monstre : celui du combat (rejouable), un tirage de 0 à 99 contre le %.
        /// 0 ou moins : jamais, sans tirer (aucun combat sans critique ne change de série).
        /// </summary>
        internal static bool TirerCritiqueDuMonstre(Astresang.World.Fights.DadoDeCombate dado, int porciento)
        {
            if (porciento <= 0) return false;
            if (porciento >= 100) return true;
            return dado.Entre(0, 100) < porciento;
        }
    }

    /// <summary>
    /// Étape D1a-67 : le critique des monstres (officiel : allumé). Coupé, un monstre ne tire son
    /// critique que sur un sort qui porte un 287.
    /// </summary>
    internal sealed class ReglagesCritiquesMonstres : Astresang.Server.Reglages.IDeclareReglages
    {
        public const string Cle = "combat.critiques_monstres";

        public IEnumerable<Astresang.Server.Reglages.Reglage> Declarer()
        {
            yield return Astresang.Server.Reglages.Reglage.OuiNon(Cle, "Combat",
                "Coups critiques des monstres, au taux de leurs sorts (officiel : allumé). Coupé : un monstre " +
                "ne fait un critique que sur un sort qui en ajoute (287).", true);
        }

        public static bool Allumes() => Astresang.Server.Reglages.ReglagesServeur.Booleen(Cle);
    }
}
