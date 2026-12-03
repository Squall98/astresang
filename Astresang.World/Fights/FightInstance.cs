using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Astresang.World.Fights
{
    public enum FightState
    {
        Placement,
        Ongoing,
        Ended
    }

    public class FightInstance
    {
        public long FightId { get; set; }

        /// <summary>
        /// El azar de este combate. Se cambia por uno nuevo justo antes del primer turno, y su
        /// semilla va al diario junto con la foto del tablero: de ahí en adelante todo se puede
        /// rejugar (étape D1a-16).
        /// </summary>
        public DadoDeCombate Dado { get; set; } = DadoDeCombate.Nuevo();

        /// <summary>The state of the Osavora season this fight drew, zero until a spell asks. D1a-25.</summary>
        public int SaisonDeOsavora { get; set; }

        /// <summary>Las reglas de este combate: qué cambia respecto a pelear contra monstruos.</summary>
        /// <remarks>
        /// Eran dos banderas, <c>IsDuel</c> e <c>IsKoliseo</c>, y el motor las miraba en dieciséis
        /// sitios repartidos por cinco métodos. Ver <see cref="FightRules"/> para por qué esto y no
        /// dos motores.
        /// </remarks>
        public FightRules Reglas { get; set; } = FightRules.ContraMonstruos;
        public bool EstUnRejeu { get; set; }

        /// <summary>Le bonus d'XP et de butin conservé sur une pierre. Null pour une pierre ancienne.</summary>
        public int? BonusGroupeArene { get; set; }

        /// <summary>Si enfrente hay personas y no monstruos. Lo mismo que decía IsDuel.</summary>
        public bool EsPvp => !Reglas.EnfrenteHayMonstruos;

        public long MapId { get; set; }
        /// <summary>Quiénes de este combate ya han recibido la preparación.</summary>
        /// <remarks>
        /// Esto era <c>HasLoadedMap</c>, UN booleano para el combate entero, y funcionaba mientras
        /// sólo hubiera una persona dentro: contra monstruos, el único jugador lo ponía y ya está.
        /// En un desafío hay dos, y el flujo es el mismo para cada uno por su propio socket:
        ///
        /// <code>
        ///   C-&gt;S  kmv          «ya estoy en el mapa de combate, dame los actores»
        ///   S-&gt;C  la preparación: jxg de cada combatiente, kba, jzu, kam, kaa, kae...
        /// </code>
        ///
        /// Con la bandera compartida, el PRIMERO en mandar el kmv la ponía y al segundo le
        /// contestaba que ya no había preparación pendiente. Su cliente se quedaba en modo rol —con
        /// su barra de hechizos, sin combatientes y sin botón de listo— mirando el mapa de antes.
        /// Que el desafío lo lanzara uno u otro no cambiaba nada: fallaba siempre el segundo en
        /// cargar el mapa, que es una carrera y no un papel.
        ///
        /// Por combatiente y no por combate, y con candado porque los dos clientes llegan por dos
        /// conexiones a la vez.
        /// </remarks>
        private readonly HashSet<long> _preparados = new HashSet<long>();

        /// <summary>El último turno cuyo «confírmame» ya se atendió, como ronda y posición.</summary>
        private (int Ronda, int Puesto) _turnoAtendido = (-1, -1);

        /// <summary>
        /// Cuántas veces ha pasado el turno, y en cuál de esas veces se atendió el último «confírmame»
        /// (D1a-33). Ronda y puesto no bastan: una invocación o una resurrección rehace el orden y el
        /// que juega puede retroceder de puesto, y entonces el turno SIGUIENTE cae en la misma ronda y
        /// el mismo puesto que uno ya atendido. Su jwz se ignoraba y el combate se quedaba parado para
        /// siempre, con el servidor vivo (Plateau de Ush, Œil de Vortex).
        /// </summary>
        private int _pasesDeTurno, _paseAtendido = -1;

        public int TurnSequence
        {
            get { lock (_candadoDelTurno) return _pasesDeTurno; }
        }

        /// <summary>Su propio candado: no comparte nada con el de la preparacion.</summary>
        private readonly object _candadoDelTurno = new object();

        /// <summary>
        /// Deja pasar UNA sola confirmación por turno.
        /// </summary>
        /// <remarks>
        /// El servidor manda un «confírmame» (jxh) antes de cada turno y el cliente contesta con su
        /// jwz. Con una sola persona en el combate eso es una pregunta y una respuesta; en un
        /// desafío la pregunta va a los dos y contestan los dos, y lo que cuelga de la respuesta
        /// —deshacer invocados vencidos, barrer embrujos cumplidos, devolver puntos— tiene que
        /// pasar una vez y no dos. Aquí es donde se decide cuál de las dos respuestas hace el
        /// trabajo; a la otra sólo se le ignora.
        /// </remarks>
        public bool AtenderElTurnoUnaVez(int round, int turnIndex)
        {
            lock (_candadoDelTurno)
            {
                if (_turnoAtendido == (round, turnIndex) && _paseAtendido == _pasesDeTurno) return false;
                _turnoAtendido = (round, turnIndex);
                _paseAtendido = _pasesDeTurno;
                return true;
            }
        }

        /// <summary>
        /// Whether the turn at hand has been announced (jzc) or is still waiting for a client to
        /// confirm it (jxh sent, jwz not back). A fight whose only human closed the game parks
        /// here, and somebody reconnecting needs to know which of the two he is walking into.
        /// </summary>
        public bool TurnAwaitingConfirmation
        {
            get { lock (_candadoDelTurno) return _turnoAtendido != (RoundNumber, CurrentTurnIndex) || _paseAtendido != _pasesDeTurno; }
        }

        /// <summary>
        /// Rehace el orden sin reabrir el turno que ya se confirmó (D1a-62).
        /// </summary>
        /// <remarks>
        /// Una invocación, una muerte o una salida a media jugada rehacen el orden y pueden mover
        /// <see cref="CurrentTurnIndex"/>. «Turno ya atendido» se guarda como (ronda, puesto): si el
        /// puesto cambia, <see cref="TurnAwaitingConfirmation"/> creía que un turno NUEVO esperaba y
        /// el siguiente jwz volvía a abrir el del que juega (PA devueltos, trampas de inicio de turno
        /// otra vez, otra invocación). Visto en el banco: rejeu 59 de D1a-59, una trampa del jefe que
        /// invoca mientras el jugador anda. Si el turno ya estaba confirmado antes de rehacer el
        /// orden, se sigue confirmado después, en su nuevo puesto.
        /// </remarks>
        private void ConservarElTurnoAtendido(Action rehacer)
        {
            bool yaAtendido = !TurnAwaitingConfirmation;
            rehacer();
            if (!yaAtendido) return;
            lock (_candadoDelTurno)
            {
                _turnoAtendido = (RoundNumber, CurrentTurnIndex);
                _paseAtendido = _pasesDeTurno;
            }
        }

        /// <summary>
        /// The last turn that went out as a jzc: who, at what index and round, for how long, and
        /// when. It is what a reconnecting client is told first, so that his carousel and his
        /// clock line up with everybody else's. Measured in the reconnection capture: the burst
        /// carries the jzc of the turn IN PROGRESS with f6 = what is left of it, 132 tenths where
        /// 21.8 seconds of a 350 turn had gone by.
        /// </summary>
        public AnnouncedTurn LastAnnouncedTurn { get; set; }

        public readonly record struct AnnouncedTurn(long FighterId, int Index, int Round,
                                                    int Deciseconds, DateTime StartedUtc)
        {
            public bool Announced => FighterId != 0;

            /// <summary>What is left of it, in tenths of a second; never below zero.</summary>
            public int RemainingDeciseconds(DateTime nowUtc)
            {
                if (!Announced) return 0;
                long gone = (long)(nowUtc - StartedUtc).TotalMilliseconds / 100;
                return (int)Math.Max(0, Deciseconds - gone);
            }
        }

        /// <summary>Si a este ya se le mandó la preparación.</summary>
        public bool HasPrepared(long fighterId)
        {
            lock (_preparados) return _preparados.Contains(fighterId);
        }

        /// <summary>Lo apunta como preparado. Devuelve false si ya lo estaba.</summary>
        /// <remarks>
        /// Apuntar y comprobar en la misma llamada es lo que impide que dos tramas del mismo
        /// cliente —el kmv y el kkr llegan casi juntos— manden la preparación dos veces.
        /// </remarks>
        public bool MarkPrepared(long fighterId)
        {
            lock (_preparados) return _preparados.Add(fighterId);
        }

        /// <summary>Lo desapunta, para volver a mandarle la preparación desde cero.</summary>
        public void ForgetPreparation(long fighterId)
        {
            lock (_preparados) _preparados.Remove(fighterId);
        }
        public FightState State { get; private set; } = FightState.Placement;

        // ═══════════════════════════════════════════════════════════════════
        //  Los dos bandos
        // ═══════════════════════════════════════════════════════════════════
        //
        // Se llamaban Team0 y Team1, y al lado ponía «// Players» y «// Monsters». Ciento cinco
        // referencias más adelante eso había dejado de ser un comentario y era una creencia: medio
        // motor daba por hecho que en el azul está quien juega y en el rojo hay bichos.
        //
        // Contra monstruos es verdad. En un desafío es verdad para uno de los dos, y de ahí salió
        // una clase entera de fallos -- el del rojo no podía recolocarse, no recibía sus esperas
        // iniciales, no podía abandonar, y su «listo» no contaba -- que no llevaban ningún «if»
        // porque nadie sabía que eran supuestos.
        //
        // Azul y Rojo son los colores de las casillas de colocación y no prometen nada sobre quién
        // hay dentro. Debajo están las tres preguntas que el motor hacía a mano en sesenta sitios.

        /// <summary>El bando que empieza: quien provoca el combate, o quien reta.</summary>
        public const int Azules = 0;

        /// <summary>El otro: los monstruos, o el retado.</summary>
        public const int Rojos = 1;

        public List<Fighter> Azul { get; } = new List<Fighter>();
        public List<Fighter> Rojo { get; } = new List<Fighter>();

        public List<int> BluePlacementCells { get; } = new List<int>();
        public List<int> RedPlacementCells { get; } = new List<int>();

        /// <summary>Los del bando que se diga.</summary>
        public List<Fighter> Bando(int equipo) => equipo == Rojos ? Rojo : Azul;

        /// <summary>Las casillas de colocación de ese bando.</summary>
        public List<int> CasillasDe(int equipo) => equipo == Rojos ? RedPlacementCells : BluePlacementCells;

        /// <summary>Todos, de los dos bandos.</summary>
        public IEnumerable<Fighter> Todos => Azul.Concat(Rojo);

        /// <summary>Cualquiera del combate, del bando que sea. Null si no está.</summary>
        public Fighter Buscar(long fighterId)
            => Azul.FirstOrDefault(f => f.Id == fighterId)
               ?? Rojo.FirstOrDefault(f => f.Id == fighterId);

        /// <summary>En qué bando está, o -1 si no está en el combate.</summary>
        public int EquipoDe(long fighterId)
        {
            if (Azul.Exists(f => f.Id == fighterId)) return Azules;
            if (Rojo.Exists(f => f.Id == fighterId)) return Rojos;
            return -1;
        }

        /// <summary>El bando contrario al que se diga.</summary>
        public static int Contrario(int equipo) => equipo == Rojos ? Azules : Rojos;

        /// <summary>Los de su lado, él incluido. Vacío si no está en el combate.</summary>
        public List<Fighter> Aliados(long fighterId)
        {
            int suyo = EquipoDe(fighterId);
            return suyo < 0 ? new List<Fighter>() : Bando(suyo);
        }

        /// <summary>Los del otro lado. Vacío si no está en el combate.</summary>
        public List<Fighter> Enemigos(long fighterId)
        {
            int suyo = EquipoDe(fighterId);
            return suyo < 0 ? new List<Fighter>() : Bando(Contrario(suyo));
        }

        /// <summary>Si a ese bando le queda alguien en pie.</summary>
        /// <remarks>
        /// Esto se escribía a mano como <c>Team0.Exists(f =&gt; f.IsAlive)</c> y se llamaba
        /// «alliesAlive», que sólo es verdad si quien pregunta está en el azul. Con el bando por
        /// delante ya no se puede escribir al revés sin darse cuenta.
        /// </remarks>
        public bool SigueVivo(int equipo) => Bando(equipo).Exists(f => f.IsAlive);

        /// <summary>Si ganó quien pregunta. Falso también para quien no estaba, y para quien se fue.</summary>
        public bool HaGanado(long fighterId)
        {
            int suyo = EquipoDe(fighterId);
            return suyo >= 0 && !Salidos.Contains(fighterId) && SigueVivo(suyo);
        }

        /// <summary>
        /// Les joueurs qui ont quitté un combat à plusieurs avant la fin (étape D1b-07) : en
        /// placement ils sont retirés du plateau, en plein combat ils y restent morts pour les
        /// autres. Dans les deux cas le combat n'est plus le leur : ni écran de fin, ni gains, ni
        /// trames, et commencer un autre combat ne doit pas effacer celui-ci.
        /// </summary>
        public HashSet<long> Salidos { get; } = new HashSet<long>();

        /// <summary>Si ce personnage est encore dans ce combat (dans un camp, et pas parti).</summary>
        public bool EstaDentro(long characterId)
            => characterId != 0 && EquipoDe(characterId) >= 0 && !Salidos.Contains(characterId);

        /// <summary>
        /// Si le groupe de monstres vaincu a déjà été retiré de la carte. À plusieurs, l'écran de
        /// fin passe par chaque gagnant : sans ce drapeau, le groupe reparaissait une fois par
        /// joueur (étape D1b-07).
        /// </summary>
        public bool GrupoRetirado { get; set; }

        /// <summary>Si los retos que impone una sala de jefe ya se pusieron (una vez por combate, D1b-07).</summary>
        public bool RetosImpuestos { get; set; }

        /// <summary>Los retos ya rotos cuando se juzgó el final; null hasta entonces (D1b-07).</summary>
        public HashSet<int> RetosFallidos { get; set; }

        public long ChallengerLeaderId => Azul.FirstOrDefault()?.Id ?? 0;
        public long DefenderLeaderId { get; set; } = -20000;

        /// <summary>
        /// Cuántas veces ha lanzado cada uno cada hechizo en el turno que corre.
        /// </summary>
        /// <remarks>
        /// DEL COMBATE, y con el lanzador en la clave. Estaban en dos diccionarios ESTÁTICOS de
        /// FightHandler indexados sólo por el id del hechizo, así que con dos clientes peleando a la
        /// vez los lanzamientos de uno contaban contra los del otro en cuanto compartían hechizo
        /// —los ids de hechizo se repiten entre jugadores—.
        ///
        /// Y peor: no se vaciaban nunca. Lo único que los limpiaba estaba dentro de un método sin un
        /// solo llamante, así que al tercer lanzamiento del PROCESO —sumando todos los jugadores y
        /// todos los combates— el hechizo quedaba rechazado con «ya gastado este turno» para todo el
        /// mundo hasta reiniciar el servidor.
        /// </remarks>
        public Dictionary<(long Caster, long Spell), int> CastsThisTurn { get; }
            = new Dictionary<(long, long), int>();

        /// <summary>Lo mismo, por objetivo: el tope de lanzamientos sobre la misma criatura.</summary>
        public Dictionary<(long Caster, long Spell, long Target), int> CastsPerTargetThisTurn { get; }
            = new Dictionary<(long, long, long), int>();

        public List<Fighter> TurnOrder { get; private set; } = new List<Fighter>();
        public int CurrentTurnIndex { get; private set; } = 0;
        // D1b-236 : jamais hors de la liste (un index resté trop grand après un ordre refait coupait la connexion du
        // joueur : ArgumentOutOfRangeException, Expédition de la Mine de Kéfriho, combat 1730).
        public Fighter CurrentFighter => CurrentTurnIndex >= 0 && CurrentTurnIndex < TurnOrder.Count ? TurnOrder[CurrentTurnIndex] : null;

        public int WinnerTeamId { get; private set; } = -1;

        public long RoleplayMapId { get; set; }
        public long ArenaMapId { get; set; }

        /// <summary>
        /// Cuándo empezó a pelearse de verdad, para saber lo que ha durado: la pantalla de fin de
        /// combate lo enseña arriba a la derecha y sin esto salía 00:00.
        /// </summary>
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// El número que le toca al siguiente embrujo. Es del COMBATE, no de cada luchador: en la
        /// captura los del jugador y los del monstruo van en la misma serie, y es el número con el
        /// que luego se quita cada uno.
        /// </summary>
        private int _ultimoEmbrujo;
        public int SiguienteEmbrujo() => ++_ultimoEmbrujo;

        /// <summary>The number of the last row put in this fight: what follows it was put later (D1b-120).</summary>
        public int UltimoEmbrujo => _ultimoEmbrujo;

        public CancellationTokenSource PlacementTimerCts { get; set; }
        public CancellationTokenSource TurnTimerCts { get; set; }

        /// <summary>
        /// A sequence the clients are owed but that has not been opened yet: it opens right
        /// before the next frame of the fight goes out, and never opens at all when no frame
        /// follows. The attitude sequences hang on this, because whether an attitude will
        /// announce anything is only known once its effects have run, and the real server
        /// never sends an empty jto/jwi pair -- not one in 264 captures.
        /// </summary>
        public Func<Task> SequenceToOpen { get; set; }

        /// <summary>The end-of-fight numbers of each person, by character id.</summary>
        private readonly Dictionary<long, FightStatistics> _statistics = new Dictionary<long, FightStatistics>();

        /// <summary>This person's numbers so far, started at zero the first time they are asked for.</summary>
        public FightStatistics StatisticsOf(long characterId)
        {
            if (!_statistics.TryGetValue(characterId, out var stats))
            {
                stats = new FightStatistics();
                _statistics[characterId] = stats;
            }
            return stats;
        }

        /// <summary>
        /// Where the blows being dealt right now come from. A glyph going off sets it to
        /// Glyph for as long as it resolves; everything else is Direct.
        /// </summary>
        public DamageSource CurrentDamageSource { get; set; } = DamageSource.Direct;

        /// <summary>
        /// While a turn start or a turn end fires what it holds: "DTB" or "DTE", the trigger the
        /// poison blows dealt meanwhile set off. Null the rest of the time. D1a-26.
        /// </summary>
        public string MomentoDelVeneno { get; set; }

        /// <summary>
        /// While the triggers of a poison blow fire: its "DTB" or "DTE". A row that lists it and
        /// also "D" goes off once, on this one. D1a-26.
        /// </summary>
        public string GolpeDeTurno { get; set; }

        /// <summary>
        /// Who dealt the blow whose triggers are firing right now, for as long as they fire;
        /// null the rest of the time. It is what the target mask letter "O" points at: the
        /// push of Remisión, "repele a sus atacantes", goes to whoever hit the bearer in melee,
        /// who is nowhere near the aimed cell of the spell that pushes.
        /// </summary>
        public Fighter TriggeringAttacker { get; set; }

        public FightInstance(long fightId, long mapId, long arenaMapId = 0)
        {
            FightId = fightId;
            RoleplayMapId = mapId;
            ArenaMapId = arenaMapId != 0 ? arenaMapId : mapId;
            MapId = ArenaMapId;
        }

        public void CancelPlacementTimer()
        {
            try
            {
                PlacementTimerCts?.Cancel();
                PlacementTimerCts?.Dispose();
            }
            catch { }
            finally
            {
                PlacementTimerCts = null;
            }
        }

        public void CancelTurnTimer()
        {
            try
            {
                TurnTimerCts?.Cancel();
                TurnTimerCts?.Dispose();
            }
            catch { }
            finally
            {
                TurnTimerCts = null;
            }
        }

        /// <summary>Ocho por bando: por debajo de esto no hay sitio para colocar dos equipos.</summary>
        public const int PlacesForBothTeams = 16;

        /// <summary>
        /// Las casillas de colocación tal cual, cuando el mapa ya las trae.
        /// </summary>
        /// <remarks>
        /// Las arenas de koliseo las marcan en el propio cliente, bando por bando, así que ahí no
        /// hay nada que repartir: <see cref="GeneratePlacementCells"/> parte una lista de casillas
        /// pisables por la mitad porque en un arena corriente no hay otra cosa.
        /// </remarks>
        public void SetPlacementCells(IEnumerable<int> blue, IEnumerable<int> red)
        {
            BluePlacementCells.Clear();
            RedPlacementCells.Clear();
            BluePlacementCells.AddRange(blue);
            RedPlacementCells.AddRange(red);
        }

        public void GeneratePlacementCells(List<int> walkableCells)
        {
            BluePlacementCells.Clear();
            RedPlacementCells.Clear();

            // Menos de dieciseis no da para dos equipos de ocho, y partirlas por la mitad daria
            // uno o dos huecos por bando: con una sola casilla roja los cinco monstruos se
            // colocan encima unos de otros, y golpear esa casilla hiere a uno y a los demas no.
            // El listón era "cero", que es justo el caso que no pasaba: en el arena 188752387
            // llegaban DOS, y dos no es cero.
            if (walkableCells == null || walkableCells.Count < PlacesForBothTeams)
            {
                BluePlacementCells.AddRange(new[] { 286, 298, 326, 271, 285, 299, 312, 313 });
                RedPlacementCells.AddRange(new[] { 411, 424, 439, 397, 410, 426, 438, 453 });
                return;
            }

            var defaultBlue = new[] { 286, 298, 326, 271, 285, 299, 312, 313 };
            var defaultRed = new[] { 411, 424, 439, 397, 410, 426, 438, 453 };

            if (defaultBlue.All(c => walkableCells.Contains(c)) && defaultRed.All(c => walkableCells.Contains(c)))
            {
                BluePlacementCells.AddRange(defaultBlue);
                RedPlacementCells.AddRange(defaultRed);
                return;
            }

            var sorted = walkableCells.OrderBy(c => c).ToList();
            var team0Candidates = sorted.Take(sorted.Count / 2).ToList();
            var team1Candidates = sorted.Skip(sorted.Count / 2).ToList();

            BluePlacementCells.AddRange(team0Candidates.Take(8));
            RedPlacementCells.AddRange(team1Candidates.Take(8));
        }

        public void AddPlayer(Fighter player)
        {
            player.TeamId = 0;
            if (BluePlacementCells.Count > 0)
                player.CellId = BluePlacementCells[Azul.Count % BluePlacementCells.Count];
            Azul.Add(player);
            UpdateTurnOrder();
        }

        /// <summary>
        /// Mete a un JUGADOR en el equipo contrario. Es lo que hace de un combate un duelo.
        /// </summary>
        /// <remarks>
        /// <see cref="AddPlayer"/> fuerza el equipo cero, porque hasta ahora el unico combate que
        /// existia era uno contra monstruos y todos los jugadores iban del mismo lado. En un
        /// desafio hay una persona a cada lado, y la casilla sale del lado rojo por lo mismo: dos
        /// jugadores en las casillas azules empezarian pegados.
        /// </remarks>
        public void AddOpponent(Fighter player)
        {
            player.TeamId = 1;
            if (RedPlacementCells.Count > 0)
                player.CellId = RedPlacementCells[Rojo.Count % RedPlacementCells.Count];
            Rojo.Add(player);
            UpdateTurnOrder();
        }

        public void AddMonster(Fighter monster)
        {
            monster.TeamId = 1;
            if (RedPlacementCells.Count > 0)
                monster.CellId = RedPlacementCells[Rojo.Count % RedPlacementCells.Count];
            Rojo.Add(monster);
            UpdateTurnOrder();
        }

        /// <summary>
        /// El siguiente identificador libre para un invocado.
        ///
        /// Los combatientes que no son jugadores llevan número negativo y se reparten de uno en
        /// uno: en las capturas del Ocra los pious son -1 y -2 y la primera baliza sale con el -3,
        /// la segunda con el -4, y así. Se mira lo que ya hay para no pisar a nadie.
        /// </summary>
        public long SiguienteIdDeInvocado()
        {
            long menor = 0;
            foreach (var f in Azul) if (f.Id < menor) menor = f.Id;
            foreach (var f in Rojo) if (f.Id < menor) menor = f.Id;
            return menor - 1;
        }

        /// <summary>
        /// Mete un invocado en el combate, en el bando del que lo invoca, y rehace el orden de
        /// turnos para que le toque jugar.
        /// </summary>
        /// <summary>
        /// A monster that comes into the fight once it has started -- a wave of the Fin du rêve.
        /// Not a summon: nobody summoned it, it pays like any monster, and it plays its own turn.
        /// </summary>
        public void Join(Fighter fighter)
        {
            fighter.TeamId = 1;
            Rojo.Add(fighter);
            RebuildTurnOrderKeepingCurrent();
        }

        /// <summary>
        /// An ally that comes in once the fight has started, on the players' side (a quest's reinforcements,
        /// D1a-35b). Not a summon either: nobody controls it, and the server plays its turn.
        /// </summary>
        public void JoinAlly(Fighter fighter)
        {
            fighter.TeamId = 0;
            Azul.Add(fighter);
            RebuildTurnOrderKeepingCurrent();
        }

        public void Invocar(Fighter invocado, Fighter dueno)
        {
            invocado.Invocador = dueno.Id;
            invocado.TeamId = dueno.TeamId;
            (dueno.TeamId == 0 ? Azul : Rojo).Add(invocado);

            // El que está jugando ahora mismo sigue jugando: se rehace la lista pero se conserva
            // a quién le toca, que si no el turno se le va al de al lado en mitad de una acción.
            ConservarElTurnoAtendido(() =>
            {
                var jugando = CurrentFighter;
                TurnOrder = BuildAlternatingTurnOrder();
                if (jugando != null && TurnOrder.Contains(jugando))
                {
                    CurrentTurnIndex = TurnOrder.IndexOf(jugando);
                }
                else if (CurrentTurnIndex >= TurnOrder.Count)
                {
                    CurrentTurnIndex = TurnOrder.Count > 0 ? TurnOrder.Count - 1 : 0;
                }
            });
        }

        /// <summary>
        /// Takes a fighter off the board for good -- an illusion that is gone. Not a death: no
        /// list keeps him, the carousel never had him, and the turn order is rebuilt around
        /// whoever is playing.
        /// </summary>
        public void Quitar(Fighter fighter)
        {
            if (fighter == null) return;
            fighter.CurrentHP = 0;
            Azul.Remove(fighter);
            Rojo.Remove(fighter);
            RebuildTurnOrderKeepingCurrent();
        }

        /// <summary>
        /// One fighter in another's place, in his own camp and at his own rank: a player built again as the
        /// fight starts, with what he wears by then (D1b-120).
        /// </summary>
        public void Reemplazar(Fighter antes, Fighter ahora)
        {
            foreach (var bando in new[] { Azul, Rojo })
            {
                int donde = bando.IndexOf(antes);
                if (donde < 0) continue;
                bando[donde] = ahora;
                return;
            }
        }

        public void UpdateTurnOrder()
        {
            // D1b-236 : en plein combat (un monstre ajouté par une invocation ennemie), l'ordre refait laisse de côté les
            // morts et raccourcit : garder celui qui joue, comme quand quelqu'un sort.
            if (State == FightState.Ongoing)
            {
                RebuildTurnOrderKeepingCurrent();
                return;
            }
            TurnOrder = BuildAlternatingTurnOrder();
            if (CurrentTurnIndex >= TurnOrder.Count) CurrentTurnIndex = 0;
        }

        /// <summary>
        /// Rehace la lista de turnos conservando a quién le toca ahora mismo.
        /// </summary>
        /// <remarks>
        /// Lo que hace falta cuando alguien SALE de la lista a media ronda. Agrupar filtra por
        /// IsAlive, así que rehacerla lo quita y todos los de detrás se corren un hueco; sin
        /// repuntar CurrentTurnIndex, el turno se le iría al de al lado en mitad de una acción.
        ///
        /// Es lo mismo que ya hacía <see cref="Invocar"/> para el caso contrario, cuando alguien
        /// ENTRA. Sacado aquí para que las dos direcciones no puedan separarse.
        /// </remarks>
        public void RebuildTurnOrderKeepingCurrent() => ConservarElTurnoAtendido(() =>
        {
            var jugando = CurrentFighter;
            TurnOrder = BuildAlternatingTurnOrder();

            if (jugando != null && TurnOrder.Contains(jugando))
            {
                CurrentTurnIndex = TurnOrder.IndexOf(jugando);
            }
            else if (CurrentTurnIndex >= TurnOrder.Count)
            {
                CurrentTurnIndex = TurnOrder.Count > 0 ? TurnOrder.Count - 1 : 0;
            }
        });

        /// <summary>
        /// Un bando en orden de juego: los de siempre por iniciativa, y detrás de cada uno los que
        /// haya invocado, en el orden en que los sacó.
        ///
        /// Los invocados que no juegan turno se quedan fuera de la lista, pero siguen estando en
        /// el combate: se les puede pegar y cuentan para el tablero.
        /// </summary>
        private static List<List<Fighter>> Agrupar(List<Fighter> bando)
        {
            var salida = new List<List<Fighter>>();
            var hijos = bando.Where(f => f.EsInvocado).ToLookup(f => f.Invocador);
            var vistos = new HashSet<long>();

            void Añadir(Fighter quien, List<Fighter> grupo)
            {
                if (!vistos.Add(quien.Id)) return;
                if (quien.IsAlive && (!quien.EsInvocado || quien.JuegaTurno)) grupo.Add(quien);
                foreach (var hijo in hijos[quien.Id]) Añadir(hijo, grupo);
            }

            foreach (var quien in bando.Where(f => !f.EsInvocado)
                                       .OrderByDescending(f => f.Initiative))
            {
                var grupo = new List<Fighter>();
                Añadir(quien, grupo);
                if (grupo.Count > 0) salida.Add(grupo);
            }
            return salida;
        }

        /// <summary>Alguien se declara listo. Devuelve si con eso ya lo están todos.</summary>
        /// <remarks>
        /// Miraba sólo el azul, en las dos mitades. En un desafío eso significaba que el combate
        /// arrancaba en cuanto pulsaba listo el RETADOR, sin esperar al otro —su bando estaba
        /// entero listo porque era él solo— y que el «listo» del retado no se apuntaba en ninguna
        /// parte. Es lo que se veía como «uno ya está peleando y el otro sigue en colocación».
        ///
        /// Un monstruo no pulsa nada, así que para contar sólo cuentan las personas; si en un
        /// bando no hay ninguna —el caso de siempre contra monstruos— ese bando está listo.
        /// </remarks>
        /// <summary>
        /// Takes the ready flag back. The real server does it for whoever reconnects during the
        /// placement: the capture shows him pressing ready again before the fight starts.
        /// </summary>
        public void ForgetReady(long fighterId)
        {
            var f = Buscar(fighterId);
            if (f != null) f.IsReady = false;
        }

        /// <summary>
        /// Combats à plusieurs (étape D1b-51) : chaque joueur est servi sous le verrou de SA
        /// session, donc deux « prêt » (ou un « prêt » et la fin du plazo) peuvent arriver en même
        /// temps sur le même combat. Sans ce verrou, les deux voyaient « tous prêts » et le combat
        /// partait deux fois (deux tours de départ, deux jxh). Seul l'appel qui fait passer le
        /// combat de la colocación au combat répond « oui ».
        /// </summary>
        private readonly object _candadoDelListo = new object();

        public bool SetFighterReady(long fighterId)
        {
            lock (_candadoDelListo)
            {
                var f = Buscar(fighterId);
                if (f != null) f.IsReady = true;

                if (State != FightState.Placement) return false;
                if (Todos.All(p => p.IsMonster || p.EsInvocado || p.IsReady))
                {
                    CancelPlacementTimer();
                    StartFight();
                    return true;
                }
                return false;
            }
        }

        /// <summary>Se recoloca durante la fase de colocación, cada uno en las casillas de su lado.</summary>
        public void ChangePlacementCell(long fighterId, int newCellId)
        {
            if (State != FightState.Placement) return;

            int suyo = EquipoDe(fighterId);
            if (suyo < 0) return;

            var f = Buscar(fighterId);
            if (f != null && CasillasDe(suyo).Contains(newCellId))
            {
                f.CellId = newCellId;
            }
        }

        /// <summary>Si ya se le ha dicho al cliente que deje de regenerar vida.</summary>
        /// <remarks>
        /// La pareja lqg + lqt se manda una sola vez por combate, que es como sale en la captura.
        /// Iba sólo en la rama de «todos listos», así que un combate que arrancara porque se acabó
        /// el tiempo de colocación —el caso normal contra monstruos si nadie pulsa— se quedaba sin
        /// ella, y el cliente seguía rellenando la barra de vida de uno en uno dentro de la pelea.
        /// </remarks>
        public bool RegeneracionApagada { get; set; }

        /// <summary>Lo que hay puesto en el suelo de esta arena: glifos, trampas y runas.</summary>
        /// <remarks>
        /// Vive en el combate y no en un registro global a propósito: dos combates a la vez en la
        /// misma arena de instancia tendrían glifos distintos, y un registro por mapa los
        /// mezclaría.
        /// </remarks>
        public List<Glifo> Glifos { get; } = new List<Glifo>();

        /// <summary>
        /// Who a bomb wall has already caught during the turn in progress.
        /// </summary>
        /// <remarks>
        /// The wall only catches a DISPLACED fighter once a turn, and this is the list that
        /// remembers it. From the class sheet: "Si esta entidad ya ha sufrido los efectos del muro
        /// durante su turno y vuelven a mandarla a el, su desplazamiento no se detendra ni sufrira
        /// los danos. No obstante, caminar en el muro no se ve afectado por este limite."
        ///
        /// MEASURED, and it is what tells the two apart. Of the eight displacements in the
        /// captures that land on a wall cell, five are on fighters that are not the Rogue bombs;
        /// four of those five set the wall off, and the one that does not -- frame 8281, -1 pulled
        /// from 231 to 216 -- is the only one whose fighter had ALREADY been caught in that same
        /// turn, at frame 8250. Nothing else separates it from the other four.
        ///
        /// Cleared at every turn start, whoever the turn belongs to.
        /// </remarks>
        public HashSet<long> WallHitThisTurn { get; } = new HashSet<long>();

        /// <summary>
        /// An effect of the cast in progress asked for the caster's turn to end (1031, "Hace
        /// pasar de turno"). Raised by the effect loop, consumed by the cast once its sequence
        /// has closed.
        /// </summary>
        public bool EndTurnRequested { get; set; }

        /// <summary>
        /// How deep the triggers set off by other triggers go right now. A hit fires "D", "D"
        /// casts a spell that hits, and that hit fires "D" again: past a few levels it is a loop
        /// in the data, not a mechanic, and it stops there.
        /// </summary>
        public int TriggerDepth { get; set; }

        /// <summary>
        /// The telefrags of the spell being resolved: who swapped cells with whom through a
        /// teleport, both ways. The client's own sheet on the Xelor says it -- "se generan cuando
        /// dos entidades intercambian posiciones debido a los efectos de teletransportación de un
        /// hechizo" -- and the masks' T names them for the rows that follow in the same spell.
        /// </summary>
        public Dictionary<long, long> Telefrags { get; set; } = new Dictionary<long, long>();

        /// <summary>
        /// The dead, in the order they fell: "Invoca al último aliado muerto" (780, 1034) brings
        /// back the last of the caster's side.
        /// </summary>
        public List<Fighter> Muertos { get; } = new List<Fighter>();

        /// <summary>The "EC" counts that have come true, per fighter, so each goes off once until it is false again.</summary>
        public HashSet<(long, string)> RecuentosCumplidos { get; } = new HashSet<(long, string)>();

        /// <summary>
        /// The damage of the blow that set the triggers off, while they go off: "% de los daños
        /// iniciales sufridos" (1123-1128) and "Cura #1% de los daños sufridos" read it.
        /// </summary>
        public int DanoDelDisparo { get; set; }

        /// <summary>
        /// The element of that blow: a share of it splashed (1223, "% des dommages finaux subis") is of the
        /// same one. Neutral with no blow behind it (D1b-120).
        /// </summary>
        public int ElementoDelDisparo { get; set; }

        /// <summary>
        /// The fighter whose blow was already shared out before it landed, because it was going to
        /// kill him (1061, D1a-66): the "D" that follows that blow must not share it a second time.
        /// 0 when none.
        /// </summary>
        public long GolpeYaRepartido { get; set; }

        /// <summary>
        /// The cast being resolved, all its runs of rows: whose, of which spell and the life it took. "Cura
        /// #1% de los daños ocasionados" (2973) reads it when no trigger's blow is behind it (D1b-120).
        /// </summary>
        public (long Lanzador, int Hechizo, int Dano) DanoDeLaTirada { get; set; }

        /// <summary>
        /// The dodges already rolled in that cast, by who strikes and who is struck -- the interceptor, when
        /// one takes the blow. Null outside a cast. D1b-120.
        /// </summary>
        public Dictionary<(long Atacante, long Blanco), bool> EsquivasDeLaTirada { get; private set; }

        /// <summary>One reflection roll for each applicable buff and recipient in a cast.</summary>
        public Dictionary<(long Lanceur, int Sort, int Grade, long Cible, int Embrujo), bool> RenvoisDeLaTirada { get; private set; }

        /// <summary>
        /// Opens a cast for as long as the returned value lives. One inside another -- a glyph set off in the
        /// middle of a spell -- counts for itself, and the outer one finds its own again when it closes.
        /// </summary>
        public IDisposable EmpezarLaTirada(long lanzador, int hechizo)
        {
            var abierta = new TiradaAbierta(this);
            DanoDeLaTirada = (lanzador, hechizo, 0);
            EsquivasDeLaTirada = new Dictionary<(long, long), bool>();
            RenvoisDeLaTirada = new();
            return abierta;
        }

        private sealed class TiradaAbierta(FightInstance combate) : IDisposable
        {
            private readonly (long, int, int) _dano = combate.DanoDeLaTirada;
            private readonly Dictionary<(long, long), bool> _esquivas = combate.EsquivasDeLaTirada;
            private readonly Dictionary<(long, int, int, long, int), bool> _renvois = combate.RenvoisDeLaTirada;

            public void Dispose()
            {
                combate.DanoDeLaTirada = _dano;
                combate.EsquivasDeLaTirada = _esquivas;
                combate.RenvoisDeLaTirada = _renvois;
            }
        }

        /// <summary>The spell whose rows are picking their targets: a 1044 keeps it off its bearer.</summary>
        public int HechizoEnResolucion { get; private set; }

        /// <summary>Names the spell being resolved until the scope ends, and gives the one before back.</summary>
        public IDisposable ResolviendoElHechizo(int hechizo)
        {
            int antes = HechizoEnResolucion;
            HechizoEnResolucion = hechizo;
            return new FinDeLaResolucion(this, antes);
        }

        private sealed class FinDeLaResolucion : IDisposable
        {
            private readonly FightInstance _combate;
            private readonly int _antes;
            public FinDeLaResolucion(FightInstance combate, int antes) { _combate = combate; _antes = antes; }
            public void Dispose() => _combate.HechizoEnResolucion = _antes;
        }

        /// <summary>
        /// While above zero, a cast's triggered rows are not armed on anybody: an attitude fires
        /// its own rows itself, and a player's passives keep the hooks their captures measured.
        /// </summary>
        public int SinArmar { get; set; }

        /// <summary>
        /// The fighters a teleport of the spell being resolved could not land -- the mirror cell
        /// off the board or not walkable. The masks' W names them: Conde Kontatrás's clock kills a
        /// whole side when his mirror cell does not exist, as the guide says.
        /// </summary>
        public HashSet<long> TeleportsFallidos { get; set; } = new HashSet<long>();

        private int _siguienteGlifo;

        public List<Portail> Portails { get; } = new();

        public int NumeroDeMarque() => ++_siguienteGlifo;

        /// <summary>Pone algo en el suelo y le da su identificador.</summary>
        public Glifo Poner(Glifo glifo)
        {
            glifo.Id = NumeroDeMarque();
            Glifos.Add(glifo);
            return glifo;
        }

        /// <summary>Lo que se dispara con alguien pisando esa casilla.</summary>
        public List<Glifo> LosQuePisa(int casilla)
        {
            var salen = new List<Glifo>();
            foreach (var g in Glifos)
            {
                if (g.SeDisparaAlPisar && g.Cubre(casilla)) salen.Add(g);
            }
            return salen;
        }

        /// <summary>What goes off with somebody ending his turn there.</summary>
        public List<Glifo> LosQueAcaban(int casilla)
        {
            var salen = new List<Glifo>();
            foreach (var g in Glifos)
            {
                if (g.SeDisparaAlAcabarElTurno && g.Cubre(casilla)) salen.Add(g);
            }
            return salen;
        }

        /// <summary>Lo que se dispara con alguien empezando su turno ahí.</summary>
        public List<Glifo> LosQueEmpiezan(int casilla)
        {
            var salen = new List<Glifo>();
            foreach (var g in Glifos)
            {
                if (g.SeDisparaAlEmpezarElTurno && g.Cubre(casilla)) salen.Add(g);
            }
            return salen;
        }

        /// <summary>Quita los que se han gastado o cumplido. Devuelve cuántos se ha llevado.</summary>
        public List<Glifo> BarrerLosGlifos()
        {
            var caidos = new List<Glifo>();
            // Only the spent ones here. A glyph's time is its caster's: it falls at the start of
            // his turn once its round has come, the way the rows he puts do -- see
            // QuitarLosGlifosCaducados. Falling at whoever's turn came first, the time glyph of a
            // boss who plays last was gone before any player started a turn in it.
            foreach (var g in Glifos)
            {
                if (g.Gastado) caidos.Add(g);
            }

            foreach (var muerto in caidos) Glifos.Remove(muerto);
            return caidos;
        }

        /// <summary>
        /// The glyphs whose time is up at this turn start, taken off: the ones whose round has come
        /// and whose time runs on this fighter's turns (<paramref name="suTiempoCorre"/>), and the
        /// ones whose caster is gone, which do not outlive him.
        /// </summary>
        public List<Glifo> QuitarLosGlifosCaducados(Func<Glifo, bool> suTiempoCorre, Func<Glifo, bool> sinDueno)
        {
            var caidos = new List<Glifo>();
            foreach (var g in Glifos)
            {
                bool cumplido = g.CaducaEnRonda > 0 && RoundNumber >= g.CaducaEnRonda && suTiempoCorre(g);
                if (cumplido || sinDueno(g)) caidos.Add(g);
            }
            foreach (var muerto in caidos) Glifos.Remove(muerto);
            return caidos;
        }

        /// <summary>Niveau cumulé des monstres du groupe initial, avant l'arrivée des vagues.</summary>
        public int? NiveauGroupeAuDepart { get; private set; }

        public void StartFight()
        {
            CancelPlacementTimer();
            NiveauGroupeAuDepart ??= Rojo.Where(m => m.IsMonster && !m.EsInvocado && !m.EsIlusion && m.MonsterId > 0).Sum(m => m.Level);
            State = FightState.Ongoing;
            StartedAt = DateTime.UtcNow;
            if (TurnOrder.Count == 0)
            {
                TurnOrder = BuildAlternatingTurnOrder();
            }
            CurrentTurnIndex = 0;

            if (CurrentFighter != null)
            {
                CurrentFighter.StartTurn(RoundNumber);
            }
        }

        public List<Fighter> BuildAlternatingTurnOrder()
        {
            // Los invocados NO se ordenan por iniciativa: van pegados a quien los puso, y sólo los
            // que tengan algo que hacer al empezar su turno. Es lo que se ve en las capturas, con
            // la Baliza de Supervivencia jugando siempre justo detrás de su Ocra.
            // Se intercalan GRUPOS, no combatientes sueltos: cada grupo es uno de los de siempre
            // con sus invocados detrás. Intercalando de uno en uno, la baliza se separaba de su
            // Ocra y jugaba después del monstruo, cuando en la captura va inmediatamente detrás.
            var team0Sorted = Agrupar(Azul);
            var team1Sorted = Agrupar(Rojo);

            var result = new List<Fighter>();
            int maxCount = Math.Max(team0Sorted.Count, team1Sorted.Count);

            int team0BestInit = team0Sorted.FirstOrDefault()?[0].Initiative ?? 0;
            int team1BestInit = team1Sorted.FirstOrDefault()?[0].Initiative ?? 0;
            bool team0First = team0BestInit >= team1BestInit;

            for (int i = 0; i < maxCount; i++)
            {
                if (team0First)
                {
                    if (i < team0Sorted.Count) result.AddRange(team0Sorted[i]);
                    if (i < team1Sorted.Count) result.AddRange(team1Sorted[i]);
                }
                else
                {
                    if (i < team1Sorted.Count) result.AddRange(team1Sorted[i]);
                    if (i < team0Sorted.Count) result.AddRange(team0Sorted[i]);
                }
            }
            return result;
        }

        /// <summary>
        /// La ronda en la que va ESTE combate.
        ///
        /// Vivía como un entero estático del manejador, uno para todo el servidor, así que dos
        /// jugadores peleando a la vez compartían el contador: al pasar de ronda uno, el otro veía
        /// caducar sus embrujos. Cada combate lleva el suyo.
        /// </summary>
        public int RoundNumber { get; private set; } = 1;

        /// <summary>
        /// El número de acción, que es lo que el cliente acusa al cerrar cada secuencia. También
        /// era único para todo el servidor, y el cliente de un jugador acusaba números que había
        /// gastado el combate de otro.
        /// </summary>
        private int _ultimaAccion;
        public int SiguienteAccion() => System.Threading.Interlocked.Increment(ref _ultimaAccion);

        // ─── Los retos ──────────────────────────────────────────────────────────
        //
        // Van aquí y no en un campo estático del manejador por lo mismo que la ronda: dos
        // jugadores peleando a la vez tendrían los mismos retos, y el que eligiera uno se lo
        // cambiaría al otro.

        /// <summary>Cuántos hay que elegir. Uno en un combate normal, dos en mazmorra.</summary>
        public int ChallengesToPick { get; set; } = 1;

        /// <summary>Los dos que están sobre la mesa ahora mismo. Vacío si no se ha pedido la lista.</summary>
        public List<int> ChallengesOffered { get; } = new List<int>();

        /// <summary>Cuál de los dos tiene marcado el jugador, aunque todavía no lo haya validado.</summary>
        public int ChallengeMarked { get; set; }

        /// <summary>Los que ya están fijados, con el bonus de experiencia y de botín con el que se fijaron.</summary>
        public List<(int Id, int Xp, int Butin)> ChallengesFixed { get; } = new List<(int, int, int)>();

        /// <summary>
        /// El número de la propuesta sobre la mesa. Cada pareja nueva lo sube, y así el plazo de 15
        /// segundos de una pareja ya resuelta no toca a la siguiente.
        /// </summary>
        public int ChallengeProposal { get; set; }

        /// <summary>¿Quedan retos por elegir?</summary>
        public bool ChallengesPending => ChallengesFixed.Count < ChallengesToPick;

        // ─── Lo que hace falta para VIGILARLOS ──────────────────────────────────

        /// <summary>
        /// El final de ESTE combate está esperando a que el cliente acuse una secuencia. Cero
        /// cuando no hay ninguno esperando.
        ///
        /// Vivía como un estático del manejador, uno para todo el servidor, y era la avería más
        /// cara que había: con dos combates a la vez, el acuse de uno cerraba el del otro. Y
        /// cerrarlo no es cosmético — reparte la experiencia, los kamas y el botín sobre la sesión
        /// de quien mandó el acuse, y lo escribe en la base. O sea que un jugador cobraba el
        /// combate de otro, y al dueño no le llegaba nunca su pantalla de fin.
        /// </summary>
        public int FinPendiente { get; set; }

        /// <summary>Los que ya se han roto. Se avisa una vez y no se vuelve a mirar.</summary>
        public HashSet<int> ChallengesBroken { get; } = new HashSet<int>();

        /// <summary>
        /// The challenges a spell has made fail -- 2877, ACTION_FIGHT_INVALIDATE_CHALLENGE, whose
        /// value is the challenge. The engine has no stream to tell the client, so it leaves them
        /// here and the challenge watcher breaks them at the next turn end (D1a-17).
        /// </summary>
        public HashSet<int> ChallengesInvalidated { get; } = new HashSet<int>();

        /// <summary>Dónde y con cuántos PM empezó su turno el que lo tiene ahora.</summary>
        public int TurnStartCell { get; set; }
        /// <remarks>
        /// Nadie lo lee desde D1a-60 (el Zombi cuenta lo andado por el bus) y nadie lo escribe desde
        /// D1a-62. Se queda porque la foto de los combates anotados lo lleva (PhotoCombat, por reflexión):
        /// quitarlo haría que un combate viejo no se pudiera volver a poner.
        /// </remarks>
        public int TurnStartMp { get; set; }

        /// <summary>El que tiene el turno se ha dejado algo en un placaje este turno, para el Nómada.</summary>
        public bool TackledThisTurn { get; set; }

        /// <summary>A quién hay que rematar antes de pegarle a otro (reto 31).</summary>
        public long ChallengeFocus { get; set; }

        /// <summary>
        /// Ya se han juzgado los retos, y lo que valen. El final llega una vez por persona, y el
        /// bonus es de cada vencedor: el segundo cobra lo mismo que el primero (S10.54).
        /// </summary>
        public bool ChallengesJudged { get; set; }
        public int ChallengeBonusXp { get; set; }
        public int ChallengeBonusButin { get; set; }

        /// <summary>El nivel del último enemigo que cayó, para el orden de muertes.</summary>
        public int LastKilledLevel { get; set; } = -1;

        /// <summary>Los hechizos ya usados en TODO el combate, para el Ahorrador.</summary>
        public HashSet<int> SpellsEverUsed { get; } = new HashSet<int>();

        /// <summary>Quiénes han rematado a alguien, para el Reparto.</summary>
        public HashSet<long> Killers { get; } = new HashSet<long>();

        /// <summary>El elemento con el que se pegó la primera vez, para el Elemental. Cero, ninguno.</summary>
        public int DamageElement { get; set; }

        /// <summary>Enemigos a los que se ha pegado y siguen vivos, para el Blitzkrieg.</summary>
        public HashSet<long> Wounded { get; } = new HashSet<long>();

        /// <summary>
        /// A quién señala cada reto: reto → luchador. Hay retos que exigen matar a uno concreto
        /// el primero, o el último, o concentrarle los ataques, y ese «uno concreto» lo elige el
        /// servidor y se lo dice al cliente para que le ponga la marca encima.
        /// </summary>
        public Dictionary<int, long> ChallengeTargets { get; } = new Dictionary<int, long>();

        /// <summary>Quién atacó primero a cada enemigo, para el Duelo.</summary>
        public Dictionary<long, long> FirstAttacker { get; } = new Dictionary<long, long>();

        /// <summary>En qué ronda cayó cada enemigo, para el Dum.</summary>
        public Dictionary<long, int> KilledOnRound { get; } = new Dictionary<long, int>();

        /// <summary>Dónde ha rematado a alguien el que juega, para el Conquistador.</summary>
        public HashSet<int> KillCells { get; } = new HashSet<int>();

        /// <summary>De dónde salió cada jugador al entrar en combate, para devolverlo ahí.</summary>
        public Dictionary<long, (long Mapa, int Casilla)> DeDondeVenian { get; }
            = new Dictionary<long, (long, int)>();
        public bool StartsNewRound { get; private set; } = false;

        public Fighter NextTurn() => NextTurn(null, -1);

        /// <summary>Si le titulaire est sorti de l'ordre pendant son tour, repart de sa place dans l'ordre précédent.</summary>
        public Fighter NextTurn(IReadOnlyList<Fighter>? ordreAvant, int placeAvant)
        {
            CancelTurnTimer();
            StartsNewRound = false;
            lock (_candadoDelTurno) _pasesDeTurno++;

            // Aquí es donde cambia el turno de verdad, así que aquí se vacían los contadores. Antes
            // se vaciaban en ResetTurnCastCounters, que sólo llama HandleTurnReadyAck, que no llama
            // nadie: eran la única prueba escrita de una intención que no se cumplía.
            CastsThisTurn.Clear();
            CastsPerTargetThisTurn.Clear();
            CheckFightEnd();
            if (State == FightState.Ended || TurnOrder.Count == 0) return null;

            if (ordreAvant != null)
            {
                int prochain = -1;
                for (int i = placeAvant + 1; i < ordreAvant.Count && prochain < 0; i++)
                    if (ordreAvant[i].IsAlive) prochain = TurnOrder.IndexOf(ordreAvant[i]);
                CurrentTurnIndex = prochain >= 0 ? prochain - 1 : TurnOrder.Count - 1;
            }

            int attempts = 0;
            do
            {
                CurrentTurnIndex++;
                if (CurrentTurnIndex >= TurnOrder.Count)
                {
                    CurrentTurnIndex = 0;
                    RoundNumber++;
                    StartsNewRound = true;

                    // Los escudos que ya cumplieron se caen aquí, con el cambio de ronda. Si no
                    // se caducan, un escudo de dos rondas se queda puesto hasta el final del
                    // combate y no se nota: sólo se ve en que el jugador aguanta de más.
                    foreach (var quien in Azul) quien?.CaducarElEscudo(RoundNumber);
                    foreach (var quien in Rojo) quien?.CaducarElEscudo(RoundNumber);
                }
                attempts++;
            } while (!CurrentFighter.IsAlive && attempts < TurnOrder.Count);

            if (!CurrentFighter.IsAlive)
            {
                CheckFightEnd();
                return null;
            }

            CurrentFighter.StartTurn(RoundNumber);
            return CurrentFighter;
        }

        public bool RebuildTurnOrderOnFighterDeath()
        {
            var oldOrder = TurnOrder.ToList();
            ConservarElTurnoAtendido(() =>
            {
                var currentFighter = CurrentFighter;
                TurnOrder = BuildAlternatingTurnOrder();
                if (currentFighter != null && TurnOrder.Contains(currentFighter))
                {
                    CurrentTurnIndex = TurnOrder.IndexOf(currentFighter);
                }
                else if (TurnOrder.Count > 0)
                {
                    CurrentTurnIndex = CurrentTurnIndex % TurnOrder.Count;
                }
            });

            return !oldOrder.SequenceEqual(TurnOrder);
        }

        public void CheckFightEnd()
        {
            // One rule with the end screen (CheckFightOverAsync): this one left the summons out and that
            // one counted them, so with only summons standing the turns stopped and the end never came
            // (D1b-120, Pyramide d'Ombre). A summon falls with whoever it comes from, however far up:
            // what still stands here is what a dying one left in its place, and it has to be fought.
            bool team0Alive = SigueVivo(Azules);
            bool team1Alive = SigueVivo(Rojos);

            if (!team1Alive)
            {
                CancelPlacementTimer();
                CancelTurnTimer();
                State = FightState.Ended;
                WinnerTeamId = 0; // Players won!
            }
            else if (!team0Alive)
            {
                CancelPlacementTimer();
                CancelTurnTimer();
                State = FightState.Ended;
                WinnerTeamId = 1; // Monsters won!
            }
        }
    }
}
