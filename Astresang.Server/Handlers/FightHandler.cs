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
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using static Astresang.Server.Network.NetworkEnvelope;
using static Astresang.Protocol.NetworkMessage;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    // FightHandler es una clase parcial (etapa D1a-05). Aquí queda el motor: entrada, colocación,
    // turnos, hechizos y efectos. Fuera, cada una en su fichero:
    //   FightRewards.cs        el final del combate y lo que se cobra
    //   FightWaves.cs          las oleadas
    //   Managers/MonsterAi.cs  el turno de los monstruos
    //   FightEvents.cs         el bus de sucesos del combate (una clase aparte, no una parte)
    public static partial class FightHandler
    {
        private static ConcurrentDictionary<long, FightInstance> _activeFights = new ConcurrentDictionary<long, FightInstance>();
        private static long _nextFightId = 1000;

        /// <summary>Cuantos combates hay abiertos ahora mismo. Lo pinta la ventana del servidor.</summary>
        public static int CombatesEnCurso => _activeFights.Count;

        /// <summary>Turn duration in tenths of a second, exactly as it travels in jut.f1 and jyf.f2.</summary>
        public const int TurnDurationDeciseconds = 300;
        /// <summary>The same duration in milliseconds, for the server-side timer.</summary>
        private const int TurnDurationMs = TurnDurationDeciseconds * 100;

        public static void RegisterHandlers()
        {
            Program.LogDebug("[Combat] Gestionnaires de combat enregistrés pour jxx, jyk, jyz, jza, jwb, hoy.");
        }

        /// <summary>
        /// Called by MapChangeHandler when the player's movement path terminates on a mob's cell.
        /// Builds the FightInstance from real mob data and sends placement bursts 1 and 2.
        /// </summary>
        public static async Task InitiateFightFromMobCollision(NetworkStream stream, MobSpawnManager.MobGroup mobGroup, long mapId, long mobContextId = 0)
        {
            // Si a este jugador le quedaba un combate colgado de antes, se le quita el suyo y sólo
            // el suyo. Aquí había un _activeFights.Clear(): empezar una pelea borraba las de TODOS
            // los demás jugadores del servidor. El final normal de un combate ya lo quita solo
            // (TryRemove más abajo, al mandar el resultado), así que esto es sólo la red por si
            // alguno se quedó suelto.
            long yo = GameState.CharacterId;
            if (!ExpeditionPermet(yo, mapId)) return;
            foreach (var par in _activeFights)
            {
                bool esSuyo = par.Value.EstaDentro(yo);
                if (esSuyo) _activeFights.TryRemove(par.Key, out _);
            }

            GameState.IsInFight = true;
            GameState.CurrentFightMobId = mobGroup.MobId;

            long fightId = System.Threading.Interlocked.Increment(ref _nextFightId);
            long arenaMapId = MapManager.ResolveArenaMapId(mapId);
            var fight = new FightInstance(fightId, mapId, arenaMapId);

            // En un kanojedo se pelea con el libro del entrenamiento: sin retos, sin botín y sin
            // que el puch desaparezca al ganar. Lo decide el mapa -donde está el puch maestro- y
            // no el monstruo, porque el saco al que se le pega y el que el maestro compone son
            // los mismos bichos y da igual por dónde se entre.
            if (Managers.Kanojedo.IsDojo(mapId)) fight.Reglas = FightRules.Entrenamiento;

            // El id contextual del grupo ES su MobId, el mismo que viaja en el jss y en el jpv y el
            // mismo que el cliente devuelve al clicarlo. El parámetro mobContextId sobra desde que
            // los dos paquetes reparten el mismo número; se queda por las llamadas de fuera.
            fight.DefenderLeaderId = mobGroup.MobId;

            // LAS CASILLAS DE COLOCACION SALEN DE GetFightWalkable, no del filtro de siembra.
            //
            // GetInnerWalkableCells es un filtro de SUPERFICIE: se queda solo con las casillas
            // cuyas doce vecinas en radio 2 son todas andables y que estan lejos del borde, que es
            // lo que hace falta para plantar un grupo de monstruos en un mapa de rol y no lo que
            // hace falta para colocar dos equipos en un arena. En el arena 188752387 pasan 2 de
            // sus 77 casillas, y su unica red de seguridad -"si no queda ninguna, usalas todas"-
            // no salta porque 2 no es cero. De ahi salen 1 casilla azul y 1 roja, y los cinco
            // monstruos acaban apilados en la misma.
            //
            // Incarnam funcionaba por casualidad: alli el filtro deja 0 de 65, la red salta y se
            // usan las 65.
            //
            // Medido sobre los 15.360 mapas: con el filtro de siembra, 7.388 se quedan por debajo
            // de 8 casillas rojas y 987 se quedan en UNA. Con GetFightWalkable, 15.354 tienen las
            // 8. Es ademas el conjunto en el que ya confia el resto del combate -moverse y la
            // linea de vision preguntan a este mismo-.
            //
            // La copia con ToList no es cosmetica: GetFightWalkable devuelve el HashSet vivo de
            // MapManager, y GeneratePlacementCells recibiria los datos del mapa para siempre.
            fight.GeneratePlacementCells(PlacementGround(arenaMapId));

            // Las cuatro elementales COMPLETAS: lo que el jugador se ha puesto de puntos más lo que
            // le dé el equipo. Se calculan aquí arriba porque la iniciativa las necesita enteras.
            var playerFighter = BuildPlayerFighter(fight);
            playerFighter.CellId = fight.BluePlacementCells.FirstOrDefault();
            fight.AddPlayer(playerFighter);

            // Los del grupo que están en el mismo mapa entran con él (étape D1b-07), ANTES de los
            // monstruos: el tamaño de una sala de mazmorra y de una oleada sale de cuántos son.
            var companeros = MeterAlGrupo(fight, mapId, mobGroup.MobId);
            // Les épées sur la carte, pour qui voudra rejoindre (D1b-241) : cases et quête notées ici,
            // avant que les vagues ne prennent le combat prévu.
            Ajouts.CombatsGroupe.RejoindreCombat.Noter(fight, GameState.CellId, mobGroup.CellId,
                Managers.Vagues.VoirLePrevu(yo)?.Quete);

            // Build Monster Fighters from real MobGroup data.
            // Fighter IDs for monsters MUST be sequential negative numbers per fight (-1, -2, -3...)
            long monsterSeqId = -1;
            int redIdx = 0;
            // All of an ordinary group; of a dungeon room's, the first clamp(players, 4, 8).
            int players = fight.Azul.Count(f => !f.IsMonster);
            // A wave dungeon's room starts with its first wave (D1a-31).
            foreach (var member in FirstDungeonWave(fight, players) ?? MobSpawnManager.MembersFor(mobGroup, players))
            {
                long monFighterId = monsterSeqId--;
                int monCellId = (fight.RedPlacementCells.Count > redIdx)
                    ? fight.RedPlacementCells[redIdx++]
                    : fight.RedPlacementCells.FirstOrDefault();

                fight.AddMonster(BuildMonsterFighter(member, monFighterId, monCellId));
            }

            // Les compagnons équipés, du côté de leur maître, après les monstres pour prendre l'id libre suivant (D1b-289).
            Ajouts.Compagnons.Compagnons.FaireEntrer(fight, Ajouts.Compagnons.Compagnons.Porte,
                                                         c => PonerAlCompagnon(fight, c));

            // A quest's wave fight: the life of its monsters, and its allies (D1a-35b).
            AlEmpezarLasVagues(fight);

            // On a dream's last room this is the Fin du rêve: its first wave at its level.
            DreamHandler.OnFightCreated(fight);

            _activeFights[fightId] = fight;
            Program.LogDebug($"[Combat] Combat #{fightId} créé sur la carte {mapId} :");
            Program.LogDebug($"  Équipe 0 (joueurs) : {fight.Azul.Count} combattants (ID du chef : {fight.ChallengerLeaderId})");
            Program.LogDebug($"  Équipe 1 (monstres) : {fight.Rojo.Count} combattants (ID de contexte : {fight.DefenderLeaderId})");
            foreach (var m in fight.Rojo)
            {
                Program.LogDebug($"    - Monstre ID {m.MonsterId} (combattant ID {m.Id}, niveau {m.Level}, PV {m.MaxHP}, BoneId {m.LookBoneId})");
            }

            // Al mapa de combate, y la preparación NO se manda aquí.
            //
            // En la captura el servidor hace primero un cambio de mapa entero —kub, jru, lqu, hjk,
            // lva— y se queda esperando; el cliente contesta con ijm y kmv, y sólo entonces llegan
            // las jxg, el kba y los demás. Mandándolo antes, el cliente todavía está en el mapa de
            // superficie, no tiene contexto de combate y se lo come sin decir nada: en el registro
            // se ve la preparación saliendo y en pantalla no pasa nada.
            // Donde esta de pie en el mapa de rol, ANTES de que la linea de abajo lo mande al
            // arena. Se guardaba despues, y para entonces GameState.CellId ya era la casilla del
            // arena: al acabar el combate se le devolvia a una casilla que en el mapa de rol
            // muchas veces NO EXISTE -en el taller de Incarnam, la 189 sobre un mapa cuyas 42
            // casillas van de la 244 a la 414- y el cliente no lo dibujaba en ningun sitio.
            int casillaDeRol = GameState.CellId;

            GameState.MapId = fight.MapId;
            GameState.CellId = fight.Azul.Count > 0 ? fight.Azul[0].CellId : GameState.CellId;
            fight.ForgetPreparation(GameState.CharacterId);

            // De dónde se salió, para poder volver. El mapa de combate es de instancia y no vale
            // como sitio donde dejar al personaje.
            // NOT announced to the roleplay map, and that is a decision rather than an omission.
            //
            // The review asked for AnunciarMudanzaAsync at both fight boundaries, on the grounds
            // that changing MapId without telling the old map leaves a ghost behind. True for zaaps
            // and doors. Here it is very likely wrong: in Dofus the fighters stay drawn on the map
            // they are fighting on, as a group other players can walk up to and join, so sending
            // "this actor left" would erase from everybody's screen the one thing they need to see
            // to join in.
            //
            // Not fixed either way, because the captures cannot settle it: every combat capture is
            // one client's own stream, and what a BYSTANDER receives when somebody beside them
            // starts a fight is not in any of them. Guessing at a broadcast and shipping it would
            // be worse than the ghost. What would settle it: two clients on one map, one starts a
            // fight, capture the other one.
            var suyo = Network.SessionContext.State;
            suyo.FightId = fight.FightId;
            suyo.RoleplayMapId = fight.RoleplayMapId;
            suyo.RoleplayCellId = casillaDeRol;
            fight.DeDondeVenian[suyo.CharacterId] = (fight.RoleplayMapId, casillaDeRol);

            // Sin guardar el personaje: el mapa de combate es un mapa de instancia y dejarlo escrito
            // en la ficha lo devolvería ahí al volver a entrar, a un sitio del que no se sale.
            //
            // Con eso no basta, ojo: cualquier otra cosa que guarde el personaje mientras dura el
            // combate —comprar, cobrar kamas, subir características— lo escribe igual, y como el
            // final de combate todavía no está hecho, el personaje se queda atrapado en la arena.
            // Por eso <see cref="LeaveFight"/> lo devuelve, y lo llama la salida al menú.
            await SendFightEntryAsync(stream, fight);

            // Y la entrada de cada compañero, por su socket y desde su contexto, como en el koliseo.
            await EntradaDelGrupoAsync(fight, companeros);
            await Ajouts.CombatsGroupe.RejoindreCombat.MontrerAsync(fight);

            // Cuando se acaba la cuenta atrás de la colocación se empieza igual. El cliente la lleva
            // por su cuenta —el servidor real no manda ni un temporizador entre las casillas y el
            // botón de listo— así que aquí sólo hace falta el plazo.
            //
            // Esto tenía tres agujeros y los tres eran del mismo tipo: escribía en el socket sin
            // el candado, así que su ráfaga podía entrelazarse con la de quien estuviera
            // atendiendo al cliente y partir una trama por la mitad; se plantaba 45 segundos sin
            // manera de pararlo, de modo que sobrevivía a la desconexión y acababa escribiendo en
            // un socket cerrado; y no recogía nada, así que ese fallo se perdía sin rastro.
            //
            // El sitio donde apuntar el temporizador ya estaba —FightInstance.PlacementTimerCts—
            // y CancelPlacementTimer() se llama desde cuatro sitios, pero NADIE lo asignaba nunca:
            // se cancelaba un null. Ésa era la mitad que faltaba.
            StartPlacementCountdown(stream, fight, fight.Reglas.RelojDeColocacion * 100);
        }

        /// <summary>Arranca el plazo de colocación de un combate.</summary>
        /// <remarks>
        /// Estaba escrita a pelo dentro de <see cref="InitiateFightFromMobCollision"/> con los
        /// cuarenta y cinco segundos metidos en la línea. El koliseo tiene los suyos —sesenta, que
        /// es el 592 del kaa de la captura— y un desafío no tiene ninguno, así que el plazo pasa a
        /// ser un parámetro y el que no quiera reloj sencillamente no llama.
        /// </remarks>
        private static void StartPlacementCountdown(NetworkStream stream, FightInstance fight,
                                                    int timeoutMs)
        {
            long currentFightId = fight.FightId;
            var cuentaAtras = new System.Threading.CancellationTokenSource();
            fight.CancelPlacementTimer();
            fight.PlacementTimerCts = cuentaAtras;
            Ajouts.Combat.RepriseDuCombat.NoterLePlacement(fight, timeoutMs, DateTime.UtcNow);

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(timeoutMs, cuentaAtras.Token);
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }

                // El mismo candado que usan el reloj de turno y lo que llega del cliente. Sin él,
                // pulsar «listo» justo al vencer el plazo arrancaba el combate dos veces.
                var turno = MiTurno();
                await turno.WaitAsync();
                try
                {
                    // Por su número y no por quien puso el reloj: a varios, ése puede haberse ido
                    // de la colocación y el combate seguir con los demás (étape D1b-07).
                    var f = CombatePorId(currentFightId);
                    if (f == null || f.FightId != currentFightId) return;
                    if (f.State != Astresang.World.Fights.FightState.Placement) return;

                    // Y desde la sesión de uno que sigue dentro: lo que viene lee GameState.
                    var dentro = f.EstaDentro(GameState.CharacterId) ? null : QuienLlevaElCombate(f, FightInstance.Azules);
                    using var _ = dentro != null ? SessionContext.Push(dentro) : null;

                    Program.LogDebug($"[Combat] Fin du temps de placement du combat #{currentFightId}.");
                    // TODOS listos, no sólo quien puso el reloj (étape D1b-07): el plazo es uno
                    // por combate (fight.PlacementTimerCts), así que a varios el «listo» del
                    // vencimiento dejaba a los demás sin marcar y el combate sin empezar.
                    await VencerLaColocacionAsync(f);
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Combat] Le compte à rebours du placement a planté : {ex.Message}");
                }
                finally
                {
                    turno.Release();
                }
            });
        }


        /// <summary>
        /// El plazo para elegir un reto (15 segundos, cahier 6.5): si vence con la misma pareja sobre
        /// la mesa, elige el servidor. Con el mismo candado y la misma comprobación que el plazo de
        /// colocación, y sin nada que cancelar: un plazo pasado no encuentra su propuesta y se va.
        /// </summary>
        internal static void StartChallengeCountdown(NetworkStream stream, FightInstance fight,
                                                     int propuesta, int segundos)
        {
            long currentFightId = fight.FightId;

            _ = Task.Run(async () =>
            {
                await Task.Delay(segundos * 1000);

                var turno = MiTurno();
                await turno.WaitAsync();
                try
                {
                    var f = GetCurrentFight();
                    if (f == null || f.FightId != currentFightId) return;
                    if (f.State != Astresang.World.Fights.FightState.Placement) return;

                    await ChallengeHandler.ProposalExpiredAsync(stream, f, propuesta);
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Défis] Le délai de choix a planté : {ex.Message}");
                }
                finally
                {
                    turno.Release();
                }
            });
        }

        /// <summary>De dónde salió el jugador al entrar en combate, para devolverlo ahí.</summary>

        /// <summary>
        /// Saca al personaje del combate y lo devuelve al mapa de superficie.
        ///
        /// Hace falta porque el final de combate todavía no está hecho: sin esto, quien entra en
        /// una pelea se queda guardado en el mapa de arena, que es de instancia, y al volver a
        /// entrar al juego aparece en un sitio del que no se sale.
        /// </summary>
        public static void LeaveFight()
        {
            // Solo lo SUYO. Antes borraba el final pendiente y paraba el reloj de todo el
            // servidor, asi que cualquiera que volviera a la pantalla de personajes le dejaba a
            // otro el combate colgado y sin reloj.
            var mio = GetCurrentFight();
            if (mio != null)
            {
                mio.FinPendiente = 0;
                mio.CancelTurnTimer();

                // Y la cuenta atrás de la colocación, que si no sigue viva 45 segundos y acaba
                // escribiendo en un socket que ya no está.
                mio.CancelPlacementTimer();
            }

            var suyo = Network.SessionContext.State;
            if (suyo.RoleplayMapId == 0) return;

            suyo.IsInFight = false;
            suyo.FightId = 0;
            BackToRoleplayMap();

            // SÓLO el combate de este jugador. Aquí había un _activeFights.Clear(), que se llevaba
            // por delante los combates de todos los demás: al acabar uno el suyo, al resto se le
            // evaporaba la pelea a media pantalla.
            long quien = suyo.CharacterId;
            foreach (var par in _activeFights)
            {
                bool esSuyo = par.Value.EstaDentro(quien);
                if (esSuyo) _activeFights.TryRemove(par.Key, out _);
            }

            Program.LogDebug("[Combat] Hors du combat ; le personnage revient sur la carte de surface.");
        }

        /// <summary>
        /// Puts the character back on the map he left to fight, and saves him there. Nothing
        /// happens when he did not leave one.
        /// </summary>
        /// <remarks>
        /// Split out of <see cref="LeaveFight"/> because the socket teardown needs this half and
        /// not the other: a client closed in the middle of a fight -- killed, crashed, the cable
        /// -- was saved ON THE ARENA, since only the kqq of "back to the character list" went
        /// through LeaveFight. The next login then loaded the tactical map with the fight's music
        /// and the roleplay monsters spawned on it, and a zaap was the only way out. The fight
        /// itself is left alone here: in a challenge the other player is still in it.
        /// </remarks>
        public static void BackToRoleplayMap()
        {
            var suyo = Network.SessionContext.State;
            suyo.FightRejoinPending = false; // combat fini avant que le jeu ait demandé son plateau (D1b-128)
            if (suyo.RoleplayMapId == 0) return;

            suyo.MapId = suyo.RoleplayMapId;
            // Y siempre sobre una casilla que EXISTA en el mapa al que vuelve, igual que hacen
            // los otros cuatro teletransportes de este emulador -el zaap, la puerta, el .teleport
            // y el merkasako-, que todos pasan por aqui. La linea de arriba ya guarda la casilla
            // buena, asi que esto normalmente no cambia nada; existe por las fichas que ya estan
            // guardadas con una casilla de arena de antes de este arreglo, que si no entrarian al
            // mundo invisibles hasta dar un paso.
            if (Ajouts.Combat.AreneDAmes.Salles.ContainsKey(suyo.MapId))
            {
                // L'entrée en arène a enregistré la case occupée dans la salle, même en case 0.
                suyo.CellId = suyo.RoleplayCellId;
            }
            else if (suyo.RoleplayCellId != 0)
            {
                suyo.CellId = MapManager.GetNearestWalkableCell(suyo.MapId, suyo.RoleplayCellId);
            }

            DatabaseManager.SaveCurrentCharacter();

            suyo.RoleplayMapId = 0;
            suyo.RoleplayCellId = 0;
        }

        /// <summary>
        /// El combate que está esperando a que el cliente pida los actores del mapa, o null.
        ///
        /// Sirve para que el jrh de un combate conteste con la preparación en vez de con el jss
        /// normal del mapa.
        /// </summary>
        public static FightInstance? PendingPreparation()
        {
            var fight = GetCurrentFight();
            if (fight == null) return null;

            // Por combatiente: en un desafio hay dos clientes pidiendo lo suyo y que uno ya tenga
            // la preparacion no dice nada del otro.
            if (fight.HasPrepared(Network.SessionContext.State.CharacterId)) return null;

            return fight.State == Astresang.World.Fights.FightState.Placement ? fight : null;
        }

        /// <summary>
        /// La preparación del combate, tal y como la manda el servidor real.
        ///
        ///   jxg   una por combatiente
        ///   kba   las casillas azules y las rojas
        ///   jzu   quién va en cada equipo
        ///   jwq   vacío
        ///   jrk   el mapa donde se pelea
        ///
        /// Está medido de las quince capturas de combate; las formas y su comprobación byte a byte
        /// contra la captura viven en <see cref="Network.FightProtocol"/>.
        ///
        /// Durante la colocación el bando enemigo viaja entero como -1: el servidor real no reparte
        /// identificadores a los monstruos hasta que el combate empieza de verdad. Aquí se hace
        /// igual aunque por dentro ya existan, porque es lo que el cliente espera ver.
        /// </summary>
        /// <summary>
        /// Monta el combate de un desafio aceptado: un jugador a cada lado.
        /// </summary>
        /// <remarks>
        /// La diferencia con un combate contra monstruos no es el numero de participantes, es que
        /// hay DOS SESIONES. Cada personaje tiene sus caracteristicas, su equipo y su socket, y
        /// todo eso se lee de GameState, que es de la conexion que se esta atendiendo. Por eso
        /// cada mitad se construye dentro de SessionContext.Push del suyo: leer las del otro desde
        /// aqui daria dos veces las mismas, que es un combate contra un espejo.
        ///
        /// El de la izquierda va al equipo azul y el retado al rojo, que es lo unico que hace de
        /// esto un duelo y no dos aliados sin nadie enfrente.
        ///
        /// La fase de preparacion no se toca: el motor ya arranca por «todos listos» y no por
        /// temporizador, asi que un duelo empieza cuando los dos pulsan el boton.
        /// </remarks>
        public static Task<bool> InitiateDuelAsync(GameSession challenger, GameSession target,
                                                   long mapId, int duelId = 0)
            => InitiatePvpAsync(new List<GameSession> { challenger },
                                new List<GameSession> { target }, mapId, duelId);

        /// <summary>
        /// Monta un combate de PERSONAS contra personas: uno contra uno o tres contra tres.
        /// </summary>
        /// <remarks>
        /// Un desafio es el caso de uno contra uno y el koliseo es el mismo combate con mas gente
        /// a cada lado, asi que es una sola funcion. Lo que la hace distinta de la de monstruos no
        /// es el numero: es que hay VARIAS SESIONES, cada una con sus caracteristicas, su equipo y
        /// su socket. Todo eso se lee de GameState, que es de la conexion que se esta atendiendo,
        /// asi que cada luchador se construye dentro de SessionContext.Push del suyo. Leerlos
        /// todos desde aqui daria el mismo personaje repetido.
        /// </remarks>
        public static async Task<bool> InitiatePvpAsync(IReadOnlyList<GameSession> blue,
                                                        IReadOnlyList<GameSession> red,
                                                        long mapId, int pvpId = 0,
                                                        bool koliseo = false,
                                                        FightRules? reglas = null)
        {
            if (blue.Count == 0 || red.Count == 0) return false;
            foreach (var sesion in blue) if (sesion.State.CharacterId == 0) return false;
            foreach (var sesion in red) if (sesion.State.CharacterId == 0) return false;

            var challenger = blue[0];
            var target = red[0];

            // El combate se identifica con el id del DESAFIO, que es lo que hace la captura: el
            // 494 del hqc reaparece en el kam, en los dos kae y en el ilh.
            long fightId = pvpId != 0
                ? pvpId
                : System.Threading.Interlocked.Increment(ref _nextFightId);
            // El koliseo tiene sus propias arenas y no se pelea en la que le tocaria al mapa de
            // rol. Se elige una al azar de las que tengan sitio para este tamano de equipo: las de
            // duelo son pequenas -37 de 85 con una sola casilla por bando- y meter ahi un tres
            // contra tres no cabe. Sin el fichero de arenas, al de siempre.
            var arenaKoliseo = koliseo ? Managers.KoliseoMaps.PickFor(blue.Count) : null;
            long arenaMapId = arenaKoliseo?.MapId ?? MapManager.ResolveArenaMapId(mapId);

            var fight = new FightInstance(fightId, mapId, arenaMapId)
            {
                // D1b-276 : une agression d'alignement passe ses propres règles (Ajouts.Alignements.Agression).
                Reglas = reglas ?? (koliseo ? FightRules.Koliseo : FightRules.Desafio),
            };

            if (arenaKoliseo != null)
            {
                // Las de koliseo traen las suyas de verdad, marcadas en el propio cliente y
                // comprobadas contra el kba del servidor real. Nada de partir una lista por la
                // mitad.
                fight.SetPlacementCells(arenaKoliseo.Blue, arenaKoliseo.Red);
                Program.LogDebug($"[Kolizéum] Arène {arenaKoliseo.MapId} « {arenaKoliseo.Name} », " +
                                 $"{arenaKoliseo.Capacity} par camp.");
            }
            else
            {
                // Las mismas casillas que un combate corriente, y por la misma razon: el filtro de
                // siembra deja dos de las setenta y siete de un arena y los dos acabarian encima.
                var enCombate = MapManager.GetFightWalkable(arenaMapId);
                fight.GeneratePlacementCells(enCombate != null && enCombate.Count > 0
                    ? new List<int>(enCombate)
                    : MobSpawnManager.GetInnerWalkableCells(arenaMapId));
            }

            // Contra quien se pelea, que es lo que nombra el kmu de la entrada. En un desafio es
            // una persona y no un grupo de bichos.
            fight.DefenderLeaderId = target.State.CharacterId;

            var todos = new List<(GameSession Sesion, bool Azul)>();
            foreach (var sesion in blue) todos.Add((sesion, true));
            foreach (var sesion in red) todos.Add((sesion, false));

            foreach (var (sesion, retador) in todos)
            {
                using (SessionContext.Push(sesion))
                {
                    // Si a alguno le quedaba un combate colgado, se le quita el suyo y solo el suyo.
                    long yo = GameState.CharacterId;
                    foreach (var par in _activeFights)
                    {
                        if (par.Value.EstaDentro(yo))
                        {
                            _activeFights.TryRemove(par.Key, out _);
                        }
                    }

                    // Dónde está de pie en el mapa de rol, ANTES de mandarlo al arena. Es a donde
                    // se le devuelve al acabar, y tiene que leerse ahora: dos líneas más abajo
                    // GameState.CellId ya es la casilla del arena, y devolver a alguien a una
                    // casilla del arena lo deja en un sitio que en el mapa de rol no existe.
                    //
                    // Y EL MAPA TAMBIÉN ES EL SUYO. En un desafío los dos están en el mismo, así
                    // que daba igual leerlo del combate; en un koliseo no se conocen de nada y cada
                    // uno viene del suyo. Con el del combate, el rival volvía al mapa del primero
                    // del equipo azul: uno estaba en Frigost, el otro en Astrub, y los dos
                    // acababan en Frigost.
                    int casillaDeRol = GameState.CellId;
                    long mapaDeRol = GameState.MapId;

                    var luchador = BuildPlayerFighter(fight);
                    if (retador) fight.AddPlayer(luchador);
                    else fight.AddOpponent(luchador);

                    // Todo esto lo hacía el camino de los monstruos y aquí faltaba entero, y sin
                    // ello la sesión se queda creyendo que sigue en el mapa de rol mientras el
                    // cliente ya está en el arena: los demás manejadores le contestan con el mapa
                    // de antes, y al acabar el combate no hay a dónde devolverlo.
                    //
                    // La casilla es LA SUYA, no la del primero del equipo azul: el camino de los
                    // monstruos podía coger Azul[0] porque el equipo azul era una sola persona.
                    GameState.MapId = fight.MapId;
                    GameState.CellId = luchador.CellId;

                    var suyo = SessionContext.State;
                    suyo.FightId = fight.FightId;
                    suyo.RoleplayMapId = mapaDeRol;
                    suyo.RoleplayCellId = casillaDeRol;
                    fight.DeDondeVenian[suyo.CharacterId] = (mapaDeRol, casillaDeRol);

                    GameState.IsInFight = true;
                    GameState.CurrentFightMobId = 0;
                }
            }

            // D1b-290 : jamais de compagnon en JcJ ni au Kolizéum (refus noté au journal).
            Ajouts.Compagnons.Compagnons.RefuserDansLeCombat(fight, Ajouts.Compagnons.Compagnons.Porte);

            _activeFights[fightId] = fight;

            // Y la entrada, a cada uno por su socket y desde su contexto: el primer frame nombra a
            // quien se va del mapa, asi que mandarlos los dos desde aqui sacaria dos veces al mismo.
            foreach (var (sesion, _) in todos)
            {
                using (SessionContext.Push(sesion))
                {
                    await SendFightEntryAsync(sesion.Stream, fight);
                }
            }

            // Y el reloj, sólo en el koliseo: allí la captura manda el f5 del kaa y aquí tiene que
            // vencer lo mismo que el cliente enseña. Cada uno el suyo, porque cada uno tiene su
            // socket y su combate en curso.
            // D1b-276 : toute règle à compte à rebours (kolizéum, agression) ; le défi n'en a pas.
            if (fight.Reglas.RelojDeColocacion > 0)
            {
                foreach (var (sesion, _) in todos)
                {
                    using (SessionContext.Push(sesion))
                    {
                        StartPlacementCountdown(sesion.Stream, fight,
                            fight.Reglas.RelojDeColocacion * 100);
                    }
                }
            }

            Console.WriteLine($"[{(koliseo ? "Kolizéum" : "PvP")}] Combat #{fightId} ({fight.Reglas.Nombre}) sur la carte " +
                              $"{arenaMapId} : {blue.Count} contre {red.Count}.");
            return true;
        }

        /// <summary>
        /// El ataque a un recaudador (étape D1b-19): los atacantes en el azul; en el rojo el
        /// recaudador, que es un monstruo (la plantilla 3859 del cliente, «Recaudador») y lo juega la
        /// IA, y los de su gremio que han venido a defenderlo. Es el combate a varias personas del
        /// koliseo con un monstruo más en el rojo: cada uno se construye desde su sesión, recibe la
        /// entrada por su socket y vuelve al acabar a SU mapa (un defensor puede venir de lejos).
        /// </summary>
        /// <param name="recaudador">Construye al recaudador para este combate (su casilla la pone el combate).</param>
        /// <param name="idSurCarte">El id del recaudador en el mapa de rol, que es lo que nombra el kmu.</param>
        public static async Task<FightInstance?> InitiateTaxCollectorFightAsync(IReadOnlyList<GameSession> atacantes,
                                                                               IReadOnlyList<GameSession> defensores,
                                                                               Func<FightInstance, Fighter> recaudador,
                                                                               long mapId, long idSurCarte)
        {
            if (atacantes.Count == 0) return null;
            foreach (var sesion in atacantes.Concat(defensores))
                if (sesion.State.CharacterId == 0 || sesion.Stream == null) return null;

            long fightId = System.Threading.Interlocked.Increment(ref _nextFightId);
            long arenaMapId = MapManager.ResolveArenaMapId(mapId);
            var fight = new FightInstance(fightId, mapId, arenaMapId) { Reglas = FightRules.Percepteur };
            fight.GeneratePlacementCells(PlacementGround(arenaMapId));
            fight.DefenderLeaderId = idSurCarte;

            // El recaudador el primero de su bando: la primera casilla roja es la suya.
            fight.AddMonster(recaudador(fight));

            var todos = new List<(GameSession Sesion, bool Azul)>();
            foreach (var sesion in atacantes) todos.Add((sesion, true));
            foreach (var sesion in defensores) todos.Add((sesion, false));

            foreach (var (sesion, atacante) in todos)
            {
                using (SessionContext.Push(sesion))
                {
                    long yo = GameState.CharacterId;
                    foreach (var par in _activeFights)
                        if (par.Value.EstaDentro(yo)) _activeFights.TryRemove(par.Key, out _);

                    int casillaDeRol = GameState.CellId;
                    long mapaDeRol = GameState.MapId;

                    var luchador = BuildPlayerFighter(fight);
                    if (atacante) fight.AddPlayer(luchador);
                    else fight.AddOpponent(luchador);

                    GameState.MapId = fight.MapId;
                    GameState.CellId = luchador.CellId;

                    var suyo = SessionContext.State;
                    suyo.FightId = fight.FightId;
                    suyo.RoleplayMapId = mapaDeRol;
                    suyo.RoleplayCellId = casillaDeRol;
                    fight.DeDondeVenian[suyo.CharacterId] = (mapaDeRol, casillaDeRol);
                    fight.ForgetPreparation(suyo.CharacterId);

                    GameState.IsInFight = true;
                    GameState.CurrentFightMobId = 0;
                }
            }

            // D1b-290 : pas de compagnon dans l'attaque d'un percepteur (refus noté au journal).
            Ajouts.Compagnons.Compagnons.RefuserDansLeCombat(fight, Ajouts.Compagnons.Compagnons.Porte);

            _activeFights[fightId] = fight;

            foreach (var (sesion, _) in todos)
            {
                using (SessionContext.Push(sesion))
                {
                    await SendFightEntryAsync(sesion.Stream, fight);
                }
            }

            // Un solo reloj por combate (D1b-07): a su término todos quedan listos.
            using (SessionContext.Push(atacantes[0]))
            {
                StartPlacementCountdown(atacantes[0].Stream, fight, fight.Reglas.RelojDeColocacion * 100);
            }

            Console.WriteLine($"[Percepteurs] Combat #{fightId} sur la carte {arenaMapId} : {atacantes.Count} " +
                              $"attaquant(s) contre le percepteur et {defensores.Count} défenseur(s).");
            return fight;
        }

        // ═══════════════════════════════════════════════════════════════════════
        //  Percepteurs : pilote et défense pendant le placement (étape D1b-74)
        // ═══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Qui pilote ce monstre (id du personnage), ou 0 : l'IA le joue. Posé par le module des
        /// percepteurs (le premier défenseur vivant et connecté pilote le percepteur, comme à
        /// l'officiel) ; rien d'autre ne s'en sert.
        /// </summary>
        public static Func<FightInstance, Fighter, long>? PiloteDeMonstre { get; set; }

        /// <summary>Ce joueur pilote-t-il ce combattant (en plus de lui-même et de ses invocations) ?</summary>
        internal static bool EsPilotePar(FightInstance fight, Fighter quien, long characterId)
        {
            if (quien == null || !quien.IsMonster || quien.EsInvocado || characterId == 0) return false;
            if (quien.EsCompagnon) return quien.MaitreCompagnon == characterId;   // D1b-289 : son maître le joue
            try { return PiloteDeMonstre?.Invoke(fight, quien) == characterId; }
            catch { return false; }
        }

        /// <summary>
        /// Est-ce à ce joueur de jouer maintenant (étape D1b-114) ? Vrai si le combat est en cours et
        /// que le combattant dont c'est le tour est lui, une invocation qu'il joue (ou un monstre dont
        /// il a pris le contrôle), ou un monstre qu'il pilote (percepteur). C'est la seule porte des
        /// gestes de tour reçus du client : passer (jxy), marcher (jrw, tacle et fuite compris), lancer
        /// un sort ou frapper avec l'arme (jwh, jwn), se déplacer par jzy en plein combat.
        /// </summary>
        internal static bool JoueCeTour(FightInstance? fight, long characterId)
        {
            if (fight == null || characterId == 0
                || fight.State != Astresang.World.Fights.FightState.Ongoing) return false;
            var actuel = fight.CurrentFighter;
            return actuel != null
                && (actuel.ControlledBy(characterId) || EsPilotePar(fight, actuel, characterId));
        }

        /// <summary>
        /// Le « fin de tour » (jxy) envoyé par le client (étape D1b-114). Il ne finit que le tour de
        /// celui qui l'envoie : avant, il finissait celui de <c>fight.CurrentFighter</c>, quel qu'il
        /// soit, et un client modifié coupait le tour d'un monstre ou de l'adversaire (JcJ). Un jxy
        /// arrivé en retard, après que l'horloge a déjà passé le tour, ne coupe plus non plus celui du
        /// suivant. Rend vrai si le tour est passé.
        /// </summary>
        internal static async Task<bool> PasserLeTourDemandeAsync(NetworkStream stream, FightInstance? fight, long characterId)
        {
            if (!JoueCeTour(fight, characterId))
            {
                if (fight != null)
                    Program.LogDebug($"[Combat] Fin de tour refusée : {characterId} l'envoie pendant le tour de " +
                                     $"{fight.CurrentFighter?.Id.ToString() ?? "personne"}.");
                return false;
            }
            await PassTurnAsync(stream);
            return true;
        }

        /// <summary>
        /// Au début du tour d'un monstre piloté : sa barre de sorts (jxc, jyy, comme pour le Pantin
        /// de Dramak, D1a-38, vu à l'écran) au pilote, qui reçoit ensuite le « à toi ». Null si
        /// personne ne le pilote (l'IA le joue).
        /// </summary>
        private static async Task<GameSession?> DonnerLaMainAuPiloteAsync(FightInstance fight, Fighter monstre)
        {
            if (!monstre.IsMonster || monstre.EsInvocado || SansControleDuJoueur) return null;
            long id;
            if (monstre.EsCompagnon) id = monstre.MaitreCompagnon;   // D1b-289 : le compagnon, par son maître
            else
            {
                try { id = PiloteDeMonstre?.Invoke(fight, monstre) ?? 0; }
                catch { id = 0; }
            }
            if (id == 0) return null;
            var session = SessionRegistry.FindByCharacter(id);
            if (monstre.EsCompagnon) Ajouts.Compagnons.Compagnons.TourCommence(fight, monstre, session?.Stream != null);
            if (session?.Stream == null) return null;
            await session.SendAsync(ConnectionProtocol.Push(Op.Jxc,
                Network.FightProtocol.BuildCooldowns(monstre.Id, RecargasDe(monstre))));
            await session.SendAsync(ConnectionProtocol.Push(Op.Jyy,
                Network.FightProtocol.BuildSummonSpellBar(monstre.Id, id, SortsDuPilote(monstre))));
            if (!monstre.EsCompagnon)
                Console.WriteLine($"[Percepteurs] Combat #{fight.FightId} : {id} pilote {monstre.Id} (monstre {monstre.MonsterId}).");
            return session;
        }

        /// <summary>Les sorts du monstre piloté, à leur grade (ceux d'invocation s'il en a, sinon les siens).</summary>
        internal static IReadOnlyList<(int Spell, int Grade)> SortsDuPilote(Fighter monstre)
            => monstre.HechizosDeInvocado.Count > 0
                ? monstre.HechizosDeInvocado
                : monstre.SpellIds.Distinct().Select(sp => (sp, monstre.SpellGrades.TryGetValue(sp, out int g) && g > 0 ? g : 1)).ToList();

        /// <summary>
        /// Entrer dans un combat pendant son placement, d'un côté donné (défendre un percepteur
        /// attaqué : D1b-74). Même construction que l'entrée d'un membre du groupe (D1b-07) ; ceux
        /// qui y sont déjà reçoivent la liste, les places et l'allure du nouveau, comme quand un
        /// joueur quitte le placement. Faux si le combat n'est plus en placement ou s'il est déjà dedans.
        /// </summary>
        public static async Task<bool> RejoindreLePlacementAsync(GameSession sesion, FightInstance fight, bool azul)
        {
            if (sesion?.Stream == null || fight == null || fight.State != FightState.Placement) return false;
            if (fight.EstaDentro(sesion.CharacterId) || FightOf(sesion.CharacterId) != null) return false;

            Fighter luchador;
            Fighter? compagnon = null;
            using (SessionContext.Push(sesion))
            {
                int casillaDeRol = GameState.CellId;
                long mapaDeRol = GameState.MapId;

                luchador = BuildPlayerFighter(fight);
                PonerEnSuCampo(fight, luchador, azul);
                // D1b-290 : son compagnon équipé entre avec lui (camp bleu, combat qui les admet).
                if (azul)
                    compagnon = Ajouts.Compagnons.Compagnons.FaireEntrerUn(fight, luchador,
                        Ajouts.Compagnons.Compagnons.Porte, c => PonerAlCompagnon(fight, c));

                GameState.MapId = fight.MapId;
                GameState.CellId = luchador.CellId;
                var suyo = SessionContext.State;
                suyo.FightId = fight.FightId;
                suyo.RoleplayMapId = mapaDeRol;
                suyo.RoleplayCellId = casillaDeRol;
                fight.DeDondeVenian[suyo.CharacterId] = (mapaDeRol, casillaDeRol);
                fight.ForgetPreparation(suyo.CharacterId);
                GameState.IsInFight = true;
                GameState.CurrentFightMobId = 0;
            }

            // Aux autres d'abord : la liste, les places, et l'allure du nouveau.
            var spots = new List<(int, int, long)>();
            foreach (var otro in fight.Todos) spots.Add((otro.CellId, FacingOf(fight, otro), otro.Id));
            byte[] apparence = BuildPlayerAppearance(fight, luchador);
            byte[]? apparenceCompagnon = compagnon != null ? BuildMonsterAppearance(fight, compagnon) : null;
            await ACadaUnoAsync(fight, async otro =>
            {
                if (otro.CharacterId == sesion.CharacterId) return;
                await otro.SendAsync(ConnectionProtocol.Push(Op.Jzu, Network.FightProtocol.BuildTeams(CarouselOrder(fight))));
                await otro.SendAsync(ConnectionProtocol.Push(Op.Kmk, Network.FightProtocol.BuildFightersPlaced(spots)));
                await otro.SendAsync(ConnectionProtocol.Push(Op.Jxg, apparence));
                if (apparenceCompagnon != null) await otro.SendAsync(ConnectionProtocol.Push(Op.Jxg, apparenceCompagnon));
            });

            // Puis à lui : l'entrée ; son jeu demande ensuite le tableau comme tout le monde.
            using (SessionContext.Push(sesion))
            {
                await SendFightEntryAsync(sesion.Stream, fight);
            }
            await AvisarAlCombateAsync(fight, "rejoint", luchador.Name);
            Console.WriteLine($"[Percepteurs] {sesion.CharacterId} entre dans le placement du combat #{fight.FightId} " +
                              $"({(azul ? "bleu" : "rouge")}).");
            return true;
        }

        /// <summary>
        /// D1b-289/290 : pose un compagnon sur le plateau, du côté de son maître (aspect, place, tacle, conduite).
        /// </summary>
        private static void PonerAlCompagnon(FightInstance fight, Fighter c)
        {
            string aspecto = Ajouts.Compagnons.Compagnons.Aspect(c.CompagnonId);
            c.LookBoneId = HuesoDelAspecto(aspecto);
            c.AspectoPropio = Network.FightProtocol.WithScale(
                Network.Pb.New().Var(2, 3).Var(3, c.LookBoneId).Build(),
                Ajouts.Compagnons.Compagnons.Echelle(aspecto));
            PonerEnSuCampo(fight, c, azul: true);
            PonerElPlacajeDelBicho(c);
            c.Conducta = Managers.SpellCriteria.SpellOfLevel(Ajouts.Compagnons.Compagnons.SortDeDepart(c.CompagnonId));
        }

        /// <summary>
        /// Met un joueur dans son camp, sur une case de placement de ce camp encore libre (celle que
        /// donne le compte du camp peut être prise : quelqu'un s'y est placé). Code sans réseau, testé.
        /// </summary>
        internal static void PonerEnSuCampo(FightInstance fight, Fighter luchador, bool azul)
        {
            if (azul) fight.AddPlayer(luchador);
            else fight.AddOpponent(luchador);
            bool prise = fight.Todos.Any(o => o.Id != luchador.Id && o.CellId == luchador.CellId);
            if (!prise) return;
            var libre = (azul ? fight.BluePlacementCells : fight.RedPlacementCells)
                .Where(c => !fight.Todos.Any(o => o.Id != luchador.Id && o.CellId == c))
                .Cast<int?>().FirstOrDefault();
            if (libre != null) luchador.CellId = libre.Value;
        }

        /// <summary>
        /// Como se anuncia a una PERSONA en la preparacion, sea de que lado sea.
        /// </summary>
        /// <remarks>
        /// El bucle del equipo cero leia la ficha del jugador que esta mirando, lo cual funciona
        /// cuando el unico jugador del combate es el. Con dos personas hay que leer la ficha de
        /// CADA UNA: el aspecto y el nombre salen de su fila, no de la de quien mira.
        /// </remarks>
        private static byte[] BuildPlayerAppearance(FightInstance fight, Fighter fighter)
        {
            var ficha = DatabaseManager.GetCharacterById(fighter.Id);
            byte[] look = ficha != null
                ? Managers.BreedLookTable.BuildLook(ficha.Breed, ficha.Sex, ficha.HeadId, null, ficha.Id)
                : Array.Empty<byte>();

            return Network.FightProtocol.BuildFighter(
                fighter.CellId, FacingOf(fight, fighter), fighter.Id, PlacementSheetOf(fighter), look,
                Network.FightProtocol.PlayerIdentity(ficha?.Breed ?? 0, fighter.Name,
                                                     ficha?.Sex ?? 0, fighter.Level),
                isMonster: false);
        }

        /// <summary>
        /// El jxg de colocación de un bicho (o de un compañero, D1b-289, que lleva su identidad de compañero en f8).
        /// </summary>
        private static byte[] BuildMonsterAppearance(FightInstance fight, Fighter fighter)
            => Network.FightProtocol.BuildFighter(
                fighter.CellId, FacingOf(fight, fighter), fighter.Id, PlacementSheetOf(fighter), MonsterLook(fighter),
                IdentidadDeMonstruo(fighter), isMonster: true, camp: fighter.TeamId, companion: fighter.EsCompagnon);

        /// <summary>La identidad de un bicho (ljq) o la de un compañero (ljr, D1b-289).</summary>
        private static Network.Pb IdentidadDeMonstruo(Fighter fighter)
        {
            if (!fighter.EsCompagnon)
                return Network.FightProtocol.MonsterIdentity(fighter.GradeIndex + 1, fighter.MonsterId, fighter.Level);
            string maitre = DatabaseManager.GetCharacterById(fighter.MaitreCompagnon)?.Name ?? "";
            return Network.FightProtocol.CompanionIdentity(fighter.MaitreCompagnon, maitre, fighter.CompagnonId, fighter.Level);
        }

        /// <summary>La ficha completa de un combatiente para el jxb, sea persona o bicho.</summary>
        /// <remarks>
        /// El gemelo de <see cref="BuildPlayerAppearance"/> para el arranque del combate: aquel
        /// hace el jxg de la colocación y éste el bloque del jxb, que es el mismo contenido con la
        /// ficha llena. Los dos leen la ficha DEL COMBATIENTE y no la de quien mira, que era el
        /// fallo.
        /// </remarks>
        private static Network.Pb BloqueDe(FightInstance fight, Fighter fighter)
        {
            if (fighter.IsMonster)
            {
                return Network.FightProtocol.FighterBlock(
                    fighter.CellId, FacingOf(fight, fighter), fighter.Id, FullSheetOf(fighter),
                    MonsterLook(fighter), IdentidadDeMonstruo(fighter),
                    isMonster: true, camp: fighter.TeamId, companion: fighter.EsCompagnon);
            }

            var ficha = DatabaseManager.GetCharacterById(fighter.Id);
            byte[] look = ficha != null
                ? Managers.BreedLookTable.BuildLook(ficha.Breed, ficha.Sex, ficha.HeadId, null, ficha.Id)
                : Array.Empty<byte>();

            return Network.FightProtocol.FighterBlock(
                fighter.CellId, FacingOf(fight, fighter), fighter.Id, FullSheetOf(fighter), look,
                Network.FightProtocol.PlayerIdentity(ficha?.Breed ?? 0, fighter.Name,
                                                    ficha?.Sex ?? 0, fighter.Level),
                isMonster: false);
        }

        /// <summary>
        /// El luchador de QUIEN esta hablando ahora mismo, leido de su propia sesion.
        /// </summary>
        /// <remarks>
        /// Estaba dentro de InitiateFightFromMobCollision porque solo habia un jugador por combate.
        /// En un desafio hay dos, cada uno con sus caracteristicas y su equipo, y la unica manera
        /// de leer las del otro es construir el suyo DENTRO de su contexto de sesion: todo esto
        /// sale de GameState, que es de la conexion que esta atendiendose.
        ///
        /// La casilla no se pone aqui. La decide quien lo mete en un equipo, que es lo que sabe si
        /// va al lado azul o al rojo.
        /// </remarks>
        public static Fighter BuildPlayerFighter(FightInstance fight)
        {
            int fuerza = GameState.TotalStrength + StatsHandler.GetEquipBonus(10);
            int inteligencia = GameState.TotalIntelligence + StatsHandler.GetEquipBonus(15);
            int suerte = GameState.TotalChance + StatsHandler.GetEquipBonus(13);
            int agilidad = GameState.TotalAgility + StatsHandler.GetEquipBonus(14);

            // Build Player Fighter from GameState (Fighter ID = player CharacterId)
            var playerFighter = new Fighter
            {
                Id = GameState.CharacterId,
                Name = GameState.CharacterName,
                TeamId = 0,
                                Level = GameState.CharacterLevel > 0 ? GameState.CharacterLevel : 40,
                // Same source as the jxx we send to the client. There used to be a custom formula
                // here that only looked at BASE vitality: the server believed the character had
                // 305 HP while the client displayed 514, because equipped items (the Emerald
                // Dofus gives +200) were only added on one side. The result: the character died
                // "in the background" after 8 turns with a full health bar on screen.
                MaxHP = StatsHandler.GetPlayerMaxHp(),
                // Y por lo mismo, los puntos: base más equipo, del mismo sitio del que sale la
                // ficha que el jugador ve. Estaban a 6 y a 3 escritos aquí, así que un personaje
                // con +4 PA y +2 PM de equipo veía 10 y 5 en pantalla y luego peleaba con 6 y 3.
                MaxAP = StatsHandler.GetPlayerMaxAp(),
                MaxMP = StatsHandler.GetPlayerMaxMp(),
                // La misma iniciativa que enseña la ficha, y del mismo sitio.
                //
                // Sumaba sólo los puntos INVERTIDOS y el bonus de la característica 44, así que las
                // elementales que da el equipo no entraban. Y son casi todas: en el personaje de
                // pruebas el equipo pone +730 de fuerza y +760 de agilidad, y ninguno de los dos
                // contaba. Enfrente, un monstruo SÍ suma sus cinco características de la base, así
                // que Pioch el Arenil sacaba más iniciativa que un nivel 200 y jugaba primero.
                // Medido en el registro: combate #1002, nueve combatientes, «primero -8», que es
                // justo el último del carrusel.
                //
                // El comentario que había aquí decía exactamente esto —que ignorar los objetos
                // hacía que el pío jugara primero— y arreglaba sólo la mitad: metió el bonus de
                // iniciativa y se dejó las cuatro elementales.
                Initiative = StatsHandler.GetPlayerInitiative(),
                Strength = fuerza,
                Intelligence = inteligencia,
                Chance = suerte,
                Agility = agilidad,
                // Power from the gear (characteristic 25). It feeds straight into damage.
                Power = StatsHandler.GetEquipBonus(25),
                // Critical hit from the gear (characteristic 18): the Turquoise Dofus gives +10.
                CriticalBonus = StatsHandler.GetEquipBonus(18),
                // Los daños que se suman al final, sin multiplicar: los generales, los críticos y
                // los de cada elemento.
                FlatDamage = StatsHandler.GetEquipBonus(16),
                CriticalDamage = StatsHandler.GetEquipBonus(86),
                EarthDamage = StatsHandler.GetEquipBonus(88),
                FireDamage = StatsHandler.GetEquipBonus(89),
                WaterDamage = StatsHandler.GetEquipBonus(90),
                AirDamage = StatsHandler.GetEquipBonus(91),
                NeutralDamage = StatsHandler.GetEquipBonus(92),
                // Las resistencias porcentuales por elemento (características 33 a 37). Faltaban:
                // estos cinco campos del Fighter sólo los tocaba el código de los monstruos y el
                // de los invocados, así que en el jugador se quedaban a cero y el panel de combate
                // enseñaba 0% en todo. Y no era sólo cosmético: el mismo cero llegaba al cálculo
                // de daño, de modo que el personaje encajaba los golpes sin resistencia ninguna.
                // D1b-236 : plus la résistance du staff (.carac resistance, session seulement, zéro d'habitude).
                EarthResPct = StatsHandler.GetEquipBonus(33) + SessionContext.State.ResistanceStaff,
                FireResPct = StatsHandler.GetEquipBonus(34) + SessionContext.State.ResistanceStaff,
                WaterResPct = StatsHandler.GetEquipBonus(35) + SessionContext.State.ResistanceStaff,
                AirResPct = StatsHandler.GetEquipBonus(36) + SessionContext.State.ResistanceStaff,
                NeutralResPct = StatsHandler.GetEquipBonus(37) + SessionContext.State.ResistanceStaff,
                // Empuje (84 en el equipo, que el cliente pinta en la 85) y alcance (19).
                PushDamage = StatsHandler.GetEquipBonus(84),
                Vitality = GameState.TotalVitality + StatsHandler.GetEquipBonus(11),
                Range = StatsHandler.GetEquipBonus(19),
                LookBoneId = 744,
                IsMonster = false
            };
            playerFighter.CurrentHP = Managers.VieJoueur.EntrerEnCombat(fight, playerFighter.MaxHP);
            playerFighter.CurrentAP = playerFighter.MaxAP;
            playerFighter.CurrentMP = playerFighter.MaxMP;
            RellenarLaFicha(playerFighter);

            // In a dream's room, the dream's bonuses: they are the dream's and they apply to its
            // fights, not to the character outside them.
            var dream = Managers.Dreams.De(GameState.CharacterId);
            if (dream != null && dream.SalaActual?.MapaDeLaSala == fight.RoleplayMapId)
            {
                var applied = Managers.Dreams.ApplyTo(playerFighter, dream);
                if (applied.Count > 0)
                    Program.LogDebug($"[Songes] Bonus du combat : {string.Join(", ", applied)}.");
            }

            // Le mode essai du staff (D1a-83) : beaucoup de PV, presque pas de dégâts ; rien hors de ce mode.
            Ajouts.Staff.ModeEssai.Appliquer(playerFighter);

            // Las actitudes que le dan sus objetos: los seis dofus y los trofeos regalan cada uno
            // un "hechizo" por su efecto 1175, y ésos son los que hacen cosas al empezar el turno o
            // al recibir un golpe. De ahí sale, sin escribir nada suyo, el punto de acción del
            // Dofus Ocre.
            playerFighter.Buffs.Vaciar();

            // And the class's own, in the order the real server casts them before the first
            // turn: the initial spells of his choices, the items' attitudes, the class passive
            // last. See ClassPassives for what is measured and what is read off the names.
            var propios = Managers.ClassPassives.ForFight(
                GameState.Breed,
                Managers.FightSpellLayout.Current(GameState.Breed, GameState.CharacterLevel,
                                                  SessionContext.Current.AccountId).Spells);
            int pasivo = Managers.ClassPassives.PassiveOf(GameState.Breed);
            foreach (var (hechizo, grado) in propios)
            {
                if (hechizo != pasivo) playerFighter.Buffs.PonerActitud(hechizo, grado);
            }
            foreach (int hechizo in Managers.SpellEffects.ActitudesDelEquipo(GameState.CharacterId))
            {
                playerFighter.Buffs.PonerActitud(hechizo);
            }
            // At the grade his level opens (D1b-247): the Pandawa's passive grows with the level.
            if (pasivo != 0)
                playerFighter.Buffs.PonerActitud(pasivo, Managers.ClassPassives.PassiveGrade(pasivo, GameState.CharacterLevel));

            if (playerFighter.Buffs.Actitudes.Count > 0)
            {
                Program.LogDebug($"[Combat] Attitudes de l'équipe : " +
                                 string.Join(", ", playerFighter.Buffs.Actitudes));
            }

            return playerFighter;
        }

        /// <summary>
        /// La entrada al combate de UN jugador: sale del mapa de rol y carga el de la arena.
        /// </summary>
        /// <remarks>
        /// Estaba dentro de InitiateFightFromMobCollision, escrita para el unico que peleaba. En un
        /// desafio pelean dos, cada uno en su socket y con su estado, asi que hay que poder
        /// mandarla dos veces -- y mandarla desde el contexto de cada uno, porque el primer frame
        /// nombra a QUIEN se va del mapa.
        ///
        /// El orden no es de adorno. El kmp con f1 a uno va ANTES de mandar cargar el mapa: es lo
        /// que hace que el cliente pida el combate con un ijm en vez de pedir un mapa corriente
        /// con un jrh. Sin el carga el tablero y se queda en modo mapa normal.
        /// </remarks>
        public static async Task SendFightEntryAsync(NetworkStream stream, FightInstance fight)
        {
            await WriteFrameAsync(stream, ConnectionProtocol.BuildActorLeft(GameState.CharacterId));

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kmu,
                Network.FightProtocol.BuildFightAgainst(fight.DefenderLeaderId)));
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kml));
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kmp,
                Network.FightProtocol.BuildFightMapComing()));

            await WriteFrameAsync(stream, ConnectionProtocol.BuildLoadMap(fight.MapId));
            await WriteFrameAsync(stream, ConnectionProtocol.BuildMapClock());

            // Regeneration ends. The real server puts the kuq right here, between the lqu and
            // the lva of the tactical map, 83 times out of 97, and it is what stops the counter
            // the world entry started: without it this client kept adding one point every half
            // second to its own bar all through the fight, which no 97 could hold down for
            // long. Life is the fighter's, or the sheet's when the fight has not built him yet.
            await WriteFrameAsync(stream, ConnectionProtocol.BuildRegenerationEnded(
                LifeAtFightEntry(fight),
                ConnectionProtocol.RegenerationTicksSince(Network.SessionContext.State.RegenerationStartedUtc,
                                                          DateTime.UtcNow),
                MaxLifeAtFightEntry(fight)));

            await WriteFrameAsync(stream, ConnectionProtocol.BuildMapDiscovered(fight.MapId));

            Program.LogDebug($"[Combat] Combat #{fight.FightId} sur la carte {fight.MapId}. " +
                             "En attente de la demande des acteurs par le client.");
        }

        /// <summary>The life the kuq reports for whoever is entering: his fighter's, else full.</summary>
        private static int LifeAtFightEntry(FightInstance fight)
            => fight.Buscar(GameState.CharacterId)?.CurrentHP ?? StatsHandler.GetPlayerMaxHp();

        private static int MaxLifeAtFightEntry(FightInstance fight)
            => fight.Buscar(GameState.CharacterId)?.MaxHP ?? StatsHandler.GetPlayerMaxHp();

        private static Task EnviarLugarDelCombateAsync(NetworkStream stream, FightInstance fight)
        {
            var lieu = MapManager.GetMapInfo(fight.MapId);
            if (lieu?.SubAreaId is not > 0) lieu = MapManager.GetMapInfo(fight.RoleplayMapId);
            return WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jrk,
                Network.FightProtocol.BuildFightMap(fight.MapId, lieu?.SubAreaId ?? 0,
                                                    lieu?.PosX ?? 0, lieu?.PosY ?? 0)));
        }

        public static async Task SendPreparationAsync(NetworkStream stream, FightInstance fight)
        {
            fight.MarkPrepared(GameState.CharacterId);

            // Antes que nada, dónde está cada uno. En la captura salen ocho kmk seguidos —uno por
            // combatiente— nada más cargar el mapa y ANTES de que se anuncie el combate. Son los
            // que ponen a la gente sobre el tablero; sin ellos el cliente tiene un combate con
            // combatientes que no están en ninguna casilla.
            foreach (var fighter in fight.Azul)
            {
                await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kmk,
                    Network.FightProtocol.BuildFighterPlaced(fighter.CellId, FacingOf(fight, fighter), fighter.Id)));
            }
            foreach (var fighter in fight.Rojo)
            {
                await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kmk,
                    Network.FightProtocol.BuildFighterPlaced(fighter.CellId, FacingOf(fight, fighter), fighter.Id)));
            }

            // Cuántos retos se eligen en este combate. Va aquí, detrás de los kmk y delante del
            // primer jxg, que es donde lo pone el servidor real; y va DOS VECES, con el mismo
            // número, porque el original lo repite detrás de las casillas. El kwk vacío sólo
            // acompaña al primero.
            // Los retos son cosa de pelear contra monstruos: dan un extra sobre su botín. En un
            // desafío entre jugadores no hay botín que multiplicar, y la captura no trae ni uno.
            if (fight.Reglas.HayRetos) await ChallengeHandler.SendCountAsync(stream, fight, primeraVez: true);

            // Lo primero, decirle que AQUÍ HAY UN COMBATE. Sin el kam el cliente no tiene ningún
            // combate al que agarrar lo que viene detrás, y se le ve reventar en su propio registro
            // al llegarle el jwq, recorriendo una lista de combatientes que no existe. Con el mapa
            // táctico ya cargado y nada dibujado encima, que es justo lo que pasaba.
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Ijq,
                Network.FightProtocol.BuildMapReady()));

            // Un desafío se anuncia distinto, y esto está medido en «enviar desafio y el otro
            // acepta»: su kam llega «f3=retado f5=id f6=retador», SIN tipo y sin lista de
            // monstruos, porque enfrente no hay ninguno.
            var monsters = fight.Reglas.EnfrenteHayMonstruos
                ? fight.Rojo.Where(f => f.IsMonster).Select(f => (long)f.MonsterId).ToList()
                : new List<long>();
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kam,
                Network.FightProtocol.BuildFightAnnounced(
                    fight.Reglas.TipoDelKam,
                    fight.DefenderLeaderId, monsters,
                    fight.FightId, GameState.CharacterId)));

            // Y su kaa son seis bytes sin cuenta atrás. En un desafío no hay reloj de colocación:
            // no es que se esconda, es que el servidor real no manda ninguno -- el combate empieza
            // cuando los dos pulsan listo y no cuando se acaba un tiempo.
            // El koliseo sí tiene reloj: su kaa de la captura trae el f5=592. El desafío no.
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kaa,
                fight.Reglas.KaaConCuentaAtras
                    ? Network.FightProtocol.BuildFightSummary(fight.Reglas.TipoDelKam,
                          Network.SessionContext.State.FightRejoinPending
                              ? Ajouts.Combat.RepriseDuCombat.DixiemesDePlacement(fight, fight.Reglas.RelojDeColocacion, DateTime.UtcNow)
                              : fight.Reglas.RelojDeColocacion)
                    : Network.FightProtocol.BuildDuelSummary()));

            // Cada uno con SU aspecto, leído de su propia ficha.
            //
            // Aquí había otro fallo del mismo tipo que el de la preparación compartida, y sólo se
            // ve con dos personas del mismo lado o mirando desde el otro: el aspecto se construía
            // con «character», que es la ficha de QUIEN RECIBE las tramas, y se le ponía a todos
            // los del equipo azul. Contra monstruos daba igual —en el azul sólo estaba quien
            // miraba— pero en un desafío, desde el cliente del retado, al retador se le pintaba con
            // la raza, el sexo y la cabeza del retado. En un koliseo de tres contra tres serían los
            // tres compañeros clonados.
            foreach (var fighter in fight.Azul)
            {
                await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxg,
                    fighter.IsMonster
                        ? BuildMonsterAppearance(fight, fighter)
                        : BuildPlayerAppearance(fight, fighter)));
            }

            foreach (var fighter in fight.Rojo)
            {
                // Enfrente puede haber una persona. Anunciarla como bicho es lo que hacia que el
                // cliente pintase al rival con un «???» y sin barra de nada: le llegaba una
                // identidad de monstruo con el id cero, que no existe en su tabla.
                if (!fighter.IsMonster)
                {
                    await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxg,
                        BuildPlayerAppearance(fight, fighter)));
                    continue;
                }

                // Con su propio identificador negativo, no todos con el mismo: contra cuatro
                // poutchs el servidor real reparte -1, -2, -3 y -4.
                await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxg,
                    BuildMonsterAppearance(fight, fighter)));
            }

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kba,
                Network.FightProtocol.BuildPlacementCells(
                    fight.BluePlacementCells.ConvertAll(c => (long)c),
                    fight.RedPlacementCells.ConvertAll(c => (long)c))));

            // Y otra vez cuántos retos, con el mismo número. No es un descuido de la captura: el
            // servidor real lo manda dos veces, aquí y antes del kaa, en las siete capturas donde
            // hay retos.
            if (fight.Reglas.HayRetos) await ChallengeHandler.SendCountAsync(stream, fight);

            // Detrás de las casillas, que es donde los pone la captura: quién está metido en el
            // combate y las cuatro opciones.
            // A los dos lados cuando enfrente hay gente. En la captura del desafio llegan DOS kae,
            // uno por jugador, y sin el suyo el rival se queda con las interfaces en blanco: el
            // boton de listo sale vacio porque el cliente no sabe que ese combatiente es alguien
            // que tiene que pulsarlo.
            // D1b-246 : le kae est le camp (FightTeamUpdateEvent) et son f3 en est le CHEF, pas « un
            // combattant » : un par camp où il y a une personne, avec le chef du camp, celui de qui
            // reçoit en dernier (le client prend le dernier comme chef du combat, et n'allume les
            // verrous du placement que chez lui). Seul ou en duel, c'est la même chose qu'avant.
            foreach (long chefDuCamp in Ajouts.CombatsGroupe.RejoindreCombat.ChefsDesCamps(fight, GameState.CharacterId))
            {
                await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kae,
                    Network.FightProtocol.BuildFighterInFight(chefDuCamp, fight.FightId)));
            }

            // Les verrous avec leur état (D1b-246) : qui entre par l'épée voit le combat tel que le chef l'a réglé.
            foreach (int option in Network.FightProtocol.FightOptions)
            {
                await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kau,
                    Ajouts.CombatsGroupe.RejoindreCombat.OptionMaj(fight.FightId, option,
                        Ajouts.CombatsGroupe.RejoindreCombat.EtatOption(fight.FightId, option))));
            }
            _ = Ajouts.CombatsGroupe.RejoindreCombat.RappelerLeChefAsync(SessionContext.Current, fight);

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jzu,
                Network.FightProtocol.BuildTeams(CarouselOrder(fight))));

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jwq,
                Network.FightProtocol.BuildPlacementDone()));

            await EnviarLugarDelCombateAsync(stream, fight);

            // Qui a rouvert son jeu pendant le placement : sans jxu, aucune interface (D1b-128).
            if (Network.SessionContext.State.FightRejoinPending)
            {
                Network.SessionContext.State.FightRejoinPending = false;
                await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxu,
                    Ajouts.Combat.RepriseDuCombat.Construire(fight, GameState.CharacterId)));
            }

            // La lista de retos NO va aquí. El cliente manda sus ajustes del panel (kwo) nada más
            // recibir el jrk, y en las doce apariciones reales la lista llega SIEMPRE detrás de
            // ese kwo —incluidas las dos que el servidor manda sin que nadie las pida—. Se dispara
            // desde ChallengeHandler.SettingsAsync.

            Program.LogDebug($"[Combat] Préparation du combat #{fight.FightId} : " +
                             $"{fight.Azul.Count} contre {fight.Rojo.Count}, " +
                             $"{fight.BluePlacementCells.Count} cases bleues et " +
                             $"{fight.RedPlacementCells.Count} rouges.");
        }

        /// <summary>
        /// Hacia dónde mira uno: al enemigo que tenga enfrente.
        ///
        /// En la captura el jugador sale con orientación 5 y el poutch con 1, que es justo mirarse
        /// el uno al otro en las casillas que ocupaban; no son constantes. Se calcula del centro del
        /// bando contrario, así que cambia según el cuadrante en el que a uno le toque colocarse.
        ///
        /// La retícula está en diagonal —cada fila baja media casilla y las filas impares van
        /// desplazadas— así que primero se pasa la casilla a coordenadas de rombo y luego se mira
        /// el signo de la diferencia.
        ///
        /// La tabla que había estaba GIRADA DOS PASOS y por eso el personaje se quedaba mirando
        /// a un lado en vez de al bicho. La buena sale de dos sitios que coinciden:
        ///
        ///   - De la geometría. En el rombo, x = (fila - fila%2)/2 + columna e
        ///     y = (fila + fila%2)/2 - columna. Bajar y con la fila quieta es subir la columna, o
        ///     sea ir a la DERECHA de la pantalla; subir x con la columna quieta es bajar de fila,
        ///     o sea ir hacia ABAJO. Y WorldMoveHandler.FacingFor dice que derecha es 0, abajo 2,
        ///     izquierda 4 y arriba 6. Luego -y = 0, +x = 2, +y = 4, -x = 6.
        ///
        ///   - De las capturas. El jugador sale mirando 5 desde la 285 y desde la 271 con el
        ///     poutch en la 270, y 3 desde la 284 con los cuatro poutchs abajo a la derecha. Los
        ///     tres salen con esta tabla y ninguno con la de antes.
        /// </summary>
        private static int FacingFrom(int cell, IEnumerable<Fighter> enemies)
        {
            int count = 0, sumX = 0, sumY = 0;
            foreach (var enemy in enemies)
            {
                var (ex, ey) = Diamond(enemy.CellId);
                sumX += ex; sumY += ey; count++;
            }
            if (count == 0) return MonsterFacing;

            var (x, y) = Diamond(cell);
            int dx = (sumX / count) - x;
            int dy = (sumY / count) - y;

            // Las ocho direcciones, por el signo de cada eje.
            if (dx > 0 && dy == 0) return 2;   // abajo
            if (dx > 0 && dy > 0) return 3;    // abajo y a la izquierda
            if (dx == 0 && dy > 0) return 4;   // izquierda
            if (dx < 0 && dy > 0) return 5;    // arriba y a la izquierda
            if (dx < 0 && dy == 0) return 6;   // arriba
            if (dx < 0 && dy < 0) return 7;    // arriba y a la derecha
            if (dx == 0 && dy < 0) return 0;   // derecha
            if (dx > 0 && dy < 0) return 1;    // abajo y a la derecha
            return MonsterFacing;
        }

        /// <summary>La casilla en coordenadas de rombo, que es como está puesto el tablero.</summary>
        private static (int X, int Y) Diamond(int cell)
        {
            int row = cell / 14;
            int col = cell % 14;
            int x = (row - (row % 2)) / 2 + col;
            int y = (row + (row % 2)) / 2 - col;
            return (x, y);
        }

        /// <summary>Mirando al bando contrario, que es lo que hace el servidor real.</summary>
        private static int FacingOf(FightInstance fight, Fighter fighter)
            => FacingFrom(fighter.CellId, fighter.TeamId == 0 ? fight.Rojo : fight.Azul);

        /// <summary>Cuando no hay a quién mirar, la que llevan los monstruos en la captura.</summary>
        private const int MonsterFacing = 1;

        /// <summary>
        /// La ficha que viaja durante la colocación.
        ///
        /// En la captura casi todas las características van con el hueco puesto y sin número
        /// dentro: los valores de verdad no llegan hasta que el combate empieza. Aquí se manda lo
        /// mismo, con los puntos de acción y de movimiento, que son los únicos que el cliente pinta
        /// en esta fase.
        /// </summary>
        private static List<(int Characteristic, long Base, long Gear)> PlacementSheetOf(Fighter fighter)
            => FullSheetOf(fighter);

        /// <summary>
        /// La ficha de un combatiente, para que la guardia de regresión pueda compararla con la
        /// del servidor real. No la usa el juego.
        /// </summary>
        public static List<(int Characteristic, long Base, long Gear)> FichaParaLaGuardia(Fighter fighter)
            => FullSheetOf(fighter);

        /// <summary>"Daños sufridos x#1%", el multiplicador que pone Represalias.</summary>
        private const int DanoSufridoPorCiento = 1163;

        /// <summary>Multiplier on the final damage dealt. Its base is 100.</summary>
        private const int DanoFinalInfligidoCaracteristica = 107;

        // Las características que entran en la fórmula de daño, con los números del catálogo.
        private const int PotenciaCaracteristica = 25;
        private const int CriticoCaracteristica = 18;
        private const int DanoFijoCaracteristica = 16;
        private const int DanoCriticoCaracteristica = 86;

        /// <summary>
        /// El TOTAL de una característica: lo que ya trae el combatiente —base, pergaminos y
        /// equipo, que se calcularon al montarlo— más lo que le hayan puesto los hechizos mientras
        /// dura el combate.
        ///
        /// Los embrujos se caen solos al llegar su ronda, así que el bono se retira sin hacer nada
        /// más, y como viven en el combatiente del combate y no en el personaje, al salir a
        /// roleplay no queda nada pegado.
        /// </summary>
        /// <summary>
        /// Lo que vale una caracteristica AHORA MISMO, embrujos incluidos, para mandarla suelta.
        ///
        /// Los puntos van por su cuenta -son los que le quedan de jugar este turno- y el resto
        /// sale de lo que tiene la ficha mas lo que le hayan puesto encima, que es exactamente la
        /// misma cuenta que hace la ficha completa del principio del combate.
        /// </summary>
        /// <summary>Una característica lista para meterla en un jxw, con sus tres huecos.</summary>
        private static (int Characteristic, long Base, long Gear, long Buff) Refresco(
            Fighter ficha, int caracteristica, int ronda, bool enSuTurno = true)
        {
            var (suBase, suEquipo, suEmbrujo) = HuecosDeFicha(ficha, caracteristica, ronda, enSuTurno);
            return (caracteristica, suBase, suEquipo, suEmbrujo);
        }

        private static (long Base, long Equipo, long Embrujo) HuecosDeFicha(Fighter ficha,
                                                                            int caracteristica,
                                                                            int ronda,
                                                                            bool enSuTurno = true)
        {
            // Los puntos son lo que le queda de jugar este turno, y van en su molde propio. And
            // outside his turn, what his next one starts with: after a removal on a monster
            // that is not playing, the real server's sheet reads its maximum less the removal
            // ("f5{f1=23 f2{f2=2}}" for three MP and one lost), not what it had left.
            if (caracteristica == ActionPointsCharacteristic)
                return (enSuTurno ? ficha.CurrentAP : Math.Max(0, ficha.MaxAP + ficha.Buffs.De(ActionPointsCharacteristic, ronda)), 0, 0);
            if (caracteristica == MovementPointsCharacteristic)
                return (enSuTurno ? ficha.CurrentMP : Math.Max(0, ficha.MaxMP + ficha.Buffs.De(MovementPointsCharacteristic, ronda)), 0, 0);

            // The shield is the points the fighter holds, in the base hole: "f5{f1=96 f2{f2=350}}"
            // in the Patada capture, and 700 after the second Patada.
            if (caracteristica == Managers.EffectEngine.ShieldCharacteristic) return (ficha.PuntosDeEscudo, 0, 0);

            // AQUÍ ESTABA EL AGUJERO DE LA PREVISUALIZACIÓN.
            //
            // Esto era una lista escrita A MANO —primero dos casos, luego trece— en paralelo a la
            // ficha completa que se manda al empezar el combate. Y el problema nunca fue cuáles
            // faltaban, sino que fuese una lista aparte: la ficha llena tiene cincuenta y tres
            // entradas y la copia siempre se quedaba corta. Lo que no estuviera en ella caía en
            // ficha.Otra(), que devuelve cero, y como el jxw manda el valor ABSOLUTO, el cero
            // pisaba en el cliente el número bueno que ya le había llegado.
            //
            // Lo que costaba, medido sobre nuestro propio registro de tráfico: el multiplicador de
            // daño 107 sale a 100 en la ficha inicial, y cincuenta y seis milisegundos después un
            // jxw lo pisaba con 10 —el efecto 1171 le suma diez y aquí la base salía cero—. El
            // cliente estima el golpe MULTIPLICANDO por él, así que la previsualización salía
            // dividida por diez. Y lo mismo con los otros diez multiplicadores y con los daños por
            // elemento 88 a 92, que la última tanda tampoco cubría.
            //
            // Ahora el valor se busca en LA MISMA ficha que se mandó, así que las dos no pueden
            // volver a separarse: lo que se añada allí queda cubierto aquí sin tocar nada.
            long baseDelPersonaje = 0, delEquipo = 0;
            foreach (var (cual, suBase, suEquipo) in FullSheetOf(ficha, conTraza: false))
            {
                if (cual != caracteristica) continue;
                baseDelPersonaje = suBase;
                delEquipo = suEquipo;
                break;
            }
            return (baseDelPersonaje, delEquipo, ficha.Buffs.De(caracteristica, ronda));
        }

        private static int ConBonos(Fighter quien, int caracteristica, int loQueYaTiene, int ronda)
        {
            if (caracteristica <= 0) return loQueYaTiene;
            return loQueYaTiene + quien.Buffs.De(caracteristica, ronda);
        }

        /// <summary>
        /// Le % de résistance de la cible dans cet élément, avec ce que les sorts y ajoutent le temps
        /// du combat : 210 à 219 sur l'élément (33 à 37), 1076 et 1077 sur tous les éléments (101).
        /// Ces lignes s'affichaient au panneau sans rien changer aux coups (étape D1a-39 : le Comte
        /// Razof, qui perd 20 % par invocation, restait à 1 point de dégâts).
        /// </summary>
        internal static int ResistanceDeLaCible(Fighter cible, Astresang.World.Fights.ElementType elemento, int ronda)
        {
            int delElemento = elemento switch
            {
                Astresang.World.Fights.ElementType.Earth => 33,
                Astresang.World.Fights.ElementType.Fire => 34,
                Astresang.World.Fights.ElementType.Water => 35,
                Astresang.World.Fights.ElementType.Air => 36,
                Astresang.World.Fights.ElementType.Neutral => 37,
                _ => 0,
            };
            return cible.GetResPctForElement(elemento)
                   + (delElemento != 0 ? cible.Buffs.De(delElemento, ronda) : 0)
                   + cible.Buffs.De(ResistanceAToutCaracteristica, ronda);
        }

        /// <summary>« % de résistance » à tous les éléments : effets 1076 et 1077.</summary>
        private const int ResistanceAToutCaracteristica = 101;

        /// <summary>La característica que alimenta cada elemento en la fórmula de daño.</summary>
        private static int CaracteristicaDelElemento(Astresang.World.Fights.ElementType elemento)
            => elemento switch
            {
                Astresang.World.Fights.ElementType.Earth => 10,       // fuerza
                Astresang.World.Fights.ElementType.Fire => 15,        // inteligencia
                Astresang.World.Fights.ElementType.Water => 13,       // suerte
                Astresang.World.Fights.ElementType.Air => 14,         // agilidad
                _ => 10,                                                // el neutral va con fuerza
            };

        /// <summary>
        /// La tirada del crítico: un número del cero al noventa y nueve contra el porcentaje.
        /// </summary>
        /// <summary>
        /// Un numero de 0 a 100 con decimales, para las probabilidades de botin.
        ///
        /// Los porcentajes de caida llevan decimales de verdad —la bolsa de limones del jefe piwi
        /// rojo cae al 3 %— asi que redondear a entero cambiaria lo que cae.
        ///
        /// Del Random de siempre y no del dado del combate: el botín se tira cuando el combate ya se
        /// ha acabado, y rejugar un combate llega hasta quién gana (étape D1a-16).
        /// </summary>
        private static double TirarPorcentaje()
        {
            lock (_dado) return _dado.NextDouble() * 100.0;
        }

        private static bool TirarCritico(int porciento)
        {
            if (porciento <= 0) return false;
            if (porciento >= 100) return true;
            return ElDado().Entre(0, 100) < porciento;
        }

        /// <summary>
        /// Le critique d'un lancer de sort. Étape D1a-87 : le personnage d'un staff en mode essai, réglage
        /// essai.critique_force ouvert (<see cref="Astresang.Staff.ModeEssai.CritiqueForce"/>), sort toujours en
        /// critique ; le dé est tiré quand même, la suite du hasard du combat ne change pas.
        /// </summary>
        internal static bool SaleCritico(Fighter caster, int spell, int porciento)
        {
            bool critico = TirarCritico(porciento);
            if (critico || !Ajouts.Staff.ModeEssai.CritiqueForce(caster)) return critico;
            Program.LogDebug($"[Staff] Mode essai : coup critique forcé pour le sort {spell} de {caster.Name} ({caster.Id}).");
            return true;
        }

        /// <summary>
        /// El azar del combate de esta sesión. Lo pide también el motor de efectos, que no siempre
        /// tiene el combate a mano. Sin combate (una prueba, por ejemplo), el dado suelto.
        /// </summary>
        internal static Astresang.World.Fights.DadoDeCombate ElDado()
            => GetCurrentFight()?.Dado ?? Astresang.World.Fights.DadoDeCombate.Suelto;

        /// <summary>
        /// The bones out of a monster's look, read the way the map reads them (ConnectionProtocol.BonesOf):
        /// the digits right after the first brace. A look with variants -- «{9351$1;0;0;WE=228|WE=252},{9370$2;…}»,
        /// the 39 monsters of the Breuil du Vénérable and its kin -- was split on '|' and «9351$1;0;0;WE=228»
        /// is no number: the monster went to the fight with the bones 1 (D1b-96). 1 when there is none.
        /// </summary>
        internal static int HuesoDelAspecto(string? look)
        {
            if (string.IsNullOrEmpty(look)) return 1;
            int start = look.IndexOf('{');
            if (start < 0) return 1;
            int end = start + 1;
            while (end < look.Length && char.IsDigit(look[end])) end++;
            return int.TryParse(look.AsSpan(start + 1, end - start - 1), out int bones) && bones > 0 ? bones : 1;
        }

        /// <summary>
        /// A monster as it fights: its grade's life, points, characteristics, resistances and
        /// dodges, standing on a cell. What a fight puts on the board -- and what a dream's
        /// bestiary shows before the fight, from this same method so the two never disagree.
        /// </summary>
        internal static Fighter BuildMonsterFighter(MobSpawnManager.MobMember member, long monFighterId, int monCellId)
        {
            int boneId = HuesoDelAspecto(member.Monster?.Look);

            int monLevel = member.Level > 0 ? member.Level : 1;
            int monsterId = member.Monster?.Id ?? 0;
            int gradeIdx = member.GradeIndex;

            var dbStats = DatabaseManager.GetMonsterGradeStats(monsterId, gradeIdx);

            var monsterFighter = new Fighter
            {
                Id = monFighterId,
                Name = $"Monster_{monsterId}",
                TeamId = 1,
                CellId = monCellId,
                IsMonster = true,
                MonsterId = monsterId,
                GradeIndex = gradeIdx,
                Level = dbStats?.Level ?? monLevel,
                MaxHP = dbStats?.LifePoints ?? (40 + (monLevel * 8)),
                MaxAP = dbStats?.ActionPoints ?? 6,
                MaxMP = dbStats?.MovementPoints ?? 3,
                Initiative = dbStats != null ? (dbStats.Agility + dbStats.Strength + dbStats.Intelligence + dbStats.Chance + dbStats.Wisdom) : (50 + monLevel),
                Strength = dbStats?.Strength ?? (5 + monLevel),
                Intelligence = dbStats?.Intelligence ?? (5 + monLevel / 2),
                Chance = dbStats?.Chance ?? (5 + monLevel / 2),
                Agility = dbStats?.Agility ?? (5 + monLevel / 2),
                NeutralResPct = dbStats?.NeutralResistance ?? Math.Min(50, monLevel / 3),
                EarthResPct = dbStats?.EarthResistance ?? Math.Min(50, monLevel / 4),
                FireResPct = dbStats?.FireResistance ?? Math.Min(50, monLevel / 4),
                WaterResPct = dbStats?.WaterResistance ?? Math.Min(50, monLevel / 4),
                AirResPct = dbStats?.AirResistance ?? Math.Min(50, monLevel / 4),
                LookBoneId = boneId,
                SpellIds = dbStats?.SpellIds ?? new List<int>(),
                SpellGrades = dbStats?.SpellGrades ?? new Dictionary<int, int>(),
                // gradeXp from the monster template: the experience it awards on death, the
                // same figure the client shows when hovering over the group. Where the client says 0
                // (the celestial monsters of Incarnam…), XpDesMonstres fills it in (D1b-261e, DV.193).
                XpReward = dbStats == null ? 0 : Ajouts.Combat.XpDesMonstres.Pour(monsterId, gradeIdx, dbStats.GradeXp)
            };
            monsterFighter.CurrentHP = monsterFighter.MaxHP;
            monsterFighter.Otras[Fighter.CaracteristicaDeErosion] = Fighter.ErosionBase;
            monsterFighter.CurrentAP = monsterFighter.MaxAP;
            monsterFighter.CurrentMP = monsterFighter.MaxMP;

            // What it dodges and what it removes: the grade's own dodge plus a tenth of its
            // wisdom for the one, a tenth of its wisdom for the other.
            int sabiduriaDelBicho = dbStats?.Wisdom ?? 0;
            monsterFighter.Otras[Managers.EffectEngine.EsquivaPA] = (dbStats?.PaDodge ?? 0) + sabiduriaDelBicho / 10;
            monsterFighter.Otras[Managers.EffectEngine.EsquivaPM] = (dbStats?.PmDodge ?? 0) + sabiduriaDelBicho / 10;
            monsterFighter.Otras[Managers.EffectEngine.RetiraPA] = sabiduriaDelBicho / 10;
            monsterFighter.Otras[Managers.EffectEngine.RetiraPM] = sabiduriaDelBicho / 10;
            PonerElPlacajeDelBicho(monsterFighter);

            // The spells that are born waiting: their grade's InitialCooldown, as a player's are.
            // 75 bosses' spells could be cast on the first turn that the game holds back.
            foreach (int hechizo in monsterFighter.SpellIds)
            {
                int suGrado = monsterFighter.SpellGrades.TryGetValue(hechizo, out int gg) ? gg : 1;
                int espera = LimitesDeGrado(hechizo, suGrado).EsperaInicial;
                if (espera > 0) monsterFighter.Recarga[hechizo] = espera;
            }

            // Its behaviour: the grade's startingSpellId, a SpellLevels.Id, held as an attitude the
            // way a summon holds its own spell -- cast when the fight starts, fired at every turn
            // start and turn end, every hit. It is where a boss keeps what makes him one: Conde
            // Kontatrás's Carrillón makes him invulnerable, drops the glyph that kills whoever
            // stands in line and alternates his odd and even turns. 157 of the 209 bosses have
            // one; none of them was ever cast.
            monsterFighter.Conducta = Managers.SpellCriteria.SpellOfLevel(dbStats?.StartingSpellLevelId ?? 0);

            return monsterFighter;
        }

        /// <summary>
        /// The cells a fight on this arena is placed from: the fight-walkable ones, or the inner
        /// walkable ones of the map when it has none.
        /// </summary>
        private static List<int> PlacementGround(long arenaMapId)
        {
            var enCombate = MapManager.GetFightWalkable(arenaMapId);
            return enCombate != null && enCombate.Count > 0
                ? new List<int>(enCombate)
                : MobSpawnManager.GetInnerWalkableCells(arenaMapId);
        }

        /// <summary>
        /// Where the monsters of a fight on this map will stand, in the order of the group: the
        /// red placement cells, computed the way a fight computes them.
        /// </summary>
        public static IReadOnlyList<int> DefenderPlacement(long mapId) => Placement(mapId).Defenders;

        /// <summary>Both teams' placement cells for a fight on this map, the way a fight computes them.</summary>
        public static (List<int> Attackers, List<int> Defenders) Placement(long mapId)
        {
            long arenaMapId = MapManager.ResolveArenaMapId(mapId);
            var fight = new FightInstance(0, mapId, arenaMapId);
            fight.GeneratePlacementCells(PlacementGround(arenaMapId));
            return (fight.BluePlacementCells.ToList(), fight.RedPlacementCells.ToList());
        }

        /// <summary>Los mismos números que usa datos/characteristics.json.</summary>
        private const int ActionPointsCharacteristic = 1;
        private const int VitalityCharacteristicId = 11;
        private const int MovementPointsCharacteristic = 23;

        /// <summary>El alcance a secas, la que suma a TODOS los hechizos.</summary>
        private const int AlcanceCaracteristica = 19;
        private const int LifeCharacteristic = 0;

        /// <summary>
        /// La ficha con los valores de verdad, que es la que va en el jxb.
        ///
        /// La de la colocación lleva treinta y seis características y ésta cincuenta y tres: se le
        /// añaden las elementales, los daños, el crítico, el alcance, la potencia y las
        /// resistencias, y se le quita la iniciativa, que sólo viaja durante la colocación.
        ///
        /// Aquí van las que el cliente pinta en el panel y en el carrusel. Las que no se sepan se
        /// mandan a cero, que es como viajan las de un monstruo que de verdad las tiene a cero.
        /// </summary>
        /// <summary>
        /// El resto de la ficha del personaje: lo que no interviene en ninguna cuenta del servidor
        /// pero el cliente pinta, y que iba TODO a cero.
        ///
        /// Dos de éstas se notan jugando: la huida y el placaje. Con 170 de agilidad hay que tener
        /// 17 de huida, que es de sobra para que un pío no te placa; mandando cero, el cliente
        /// creía que estabas placado y avisaba de que perderías puntos al moverte.
        ///
        /// Las bases son las de siempre —huida y placaje salen de la agilidad, las esquivas de la
        /// sabiduría, a razón de una décima parte— y lo del equipo lo pone GetEquipBonus, que desde
        /// que suma por característica y con signo ya sabe de todas éstas: la 752 suma huida y la
        /// 754 la resta, la 160 suma esquiva de PA y la 162 la resta, y así.
        /// </summary>
        private static void RellenarLaFicha(Fighter quien)
        {
            void Poner(int caracteristica, int baseDelPersonaje)
                => quien.Otras[caracteristica] = baseDelPersonaje + StatsHandler.GetEquipBonus(caracteristica);

            const int PorCadaDiez = 10;
            int agilidad = quien.Agility;
            int sabiduria = GameState.TotalWisdom + StatsHandler.GetEquipBonus(12);

            Poner(78, agilidad / PorCadaDiez);    // huida
            Poner(79, agilidad / PorCadaDiez);    // placaje
            Poner(27, sabiduria / PorCadaDiez);   // esquiva de puntos de acción
            Poner(28, sabiduria / PorCadaDiez);   // esquiva de puntos de movimiento
            Poner(82, sabiduria / PorCadaDiez);   // retira PA: a tenth of wisdom, plus the gear's 410/411
            Poner(83, sabiduria / PorCadaDiez);   // retira PM: idem, 412/413
            Poner(12, GameState.TotalWisdom);     // sabiduría
            Poner(49, 0);                         // flat heals
            Poner(26, 0);                         // invocaciones
            Poner(50, 0);                         // reenvío
            // TEN, NOT ZERO. The sheet sent to the client already said (75, base 10) -- see
            // FullSheetOf -- while the server kept its own copy at zero: the client showed 10%
            // erosion and the server never eroded anybody, and every damage block on a player
            // went out without its f5. The one byte that told our hits apart from the real ones.
            Poner(75, Fighter.ErosionBase);       // erosión
            Poner(101, 0);                        // % de resistencia a los daños
            Poner(102, 0);
            Poner(95, 0); Poner(96, 0); Poner(97, 0);
            // Resistencias porcentuales, una por elemento.
            foreach (int cual in new[] { 54, 55, 56, 57, 58 }) Poner(cual, 0);
            // Empuje: la 84 es el DAÑO que se hace empujando y la 85 la RESISTENCIA a que te
            // empujen. Estaban cambiadas: el daño de empuje se mandaba en el hueco de la
            // resistencia, y por eso la ficha enseñaba 130 en la columna de resistencia.
            Poner(84, 0);
            Poner(85, 0);
        }

        /// <summary>
        /// Los once multiplicadores de daño, que el servidor real manda SIEMPRE a cien.
        ///
        /// Son la razón de que no se viera la previsualización de daños. El cliente estima el golpe
        /// multiplicando por ellos, y lo que no llega vale cero: cualquier cuenta multiplicada por
        /// cero partido cien da cero, y un cero no se pinta. En la ficha real del jugador van las
        /// once, todas con base cien, y en la del monstruo también.
        /// </summary>
        private static readonly int[] Multiplicadores =
            { 107, 150, 120, 121, 122, 123, 124, 125, 141, 142, 143 };

        /// <summary>
        /// La ficha del combatiente, en el orden del jxb real y con sus cincuenta y tres
        /// características.
        ///
        /// Mandaba veintiuna. Las que faltaban no eran adorno: además de los once multiplicadores,
        /// faltaban la 85 —el empuje fijo, que es justo lo que alimenta la previsualización de
        /// DESPLAZAMIENTO de los hechizos que empujan— y el alcance. Y una estaba mal: los daños
        /// críticos iban en la 86, que no aparece en ninguna de las cincuenta y tres entradas de la
        /// captura; la buena es la 87.
        ///
        /// Se manda la misma en la colocación y en el combate. El servidor real también: en el jxg
        /// de la colocación el jugador lleva sus valores puestos y sólo el monstruo va con los
        /// huecos vacíos.
        /// </summary>
        /// <param name="conTraza">
        /// El renglón [FICHA] del registro. Va apagado cuando quien pregunta es ValorDeFicha, que
        /// llama a esto una vez por cada característica que mueve un embrujo: con la traza puesta
        /// llenaba el registro de copias de la misma ficha varias veces por turno.
        /// </param>
        private static List<(int Characteristic, long Base, long Gear)> FullSheetOf(Fighter fighter,
                                                                                   bool conTraza = true)
        {
            var summonCharacteristic = SummonCharacteristicFor(fighter);
            var ficha = new List<(int, long, long)>
            {
                (ActionPointsCharacteristic, fighter.MaxAP, 0),
                (MovementPointsCharacteristic, fighter.MaxMP, 0),
                // Las cinco resistencias en tanto por ciento, EN EL HUECO DE LA DERECHA.
                //
                // Iban en el de la izquierda —el de los puntos invertidos— y el servidor real las
                // manda en el del equipo: medido sobre el jxb de «combate contra 4 poutchs», donde
                // las cinco salen como f7 y ninguna como f2. Puestas en el hueco que no es, el
                // cliente lee cero donde hay algo.
                (37, 0, fighter.NeutralResPct),
                (33, 0, fighter.EarthResPct),
                (35, 0, fighter.WaterResPct),
                (36, 0, fighter.AirResPct),
                (34, 0, fighter.FireResPct),
                (58, 0, fighter.Otra(58)), (54, 0, fighter.Otra(54)), (56, 0, fighter.Otra(56)),
                (57, 0, fighter.Otra(57)), (55, 0, fighter.Otra(55)),
                // El empuje y los daños críticos, que son de las que el cliente necesita para
                // estimar. La 84 es el daño de empuje y la 85 la resistencia a él; y los críticos
                // van en la 87, no en la 86, que no aparece en ninguna entrada de la captura.
                (85, 0, fighter.Otra(85)),
                (87, 0, fighter.CriticalDamage),
                (101, 0, fighter.Otra(101)),
                (27, 0, fighter.Otra(27)), (28, 0, fighter.Otra(28)), (93, 3, 0),
                (79, 0, fighter.Otra(79)), (78, 0, fighter.Otra(78)),

                // La vida ENTERA, también la del jugador.
                //
                // Estuvo un rato mandándose sólo la que da el nivel, porque con la ficha a medias
                // —veintiuna características— el cliente mezclaba lo nuestro con lo que él sabía de
                // los objetos y la barra salía al doble. Con la ficha completa ya no mezcla: se
                // queda con la nuestra, y mandarle sólo la del nivel dejaba al personaje con 1.050
                // de vida en mitad del combate.
                (LifeCharacteristic, fighter.MaxHP, 0),

                (10, 0, fighter.Strength),
                // La vitalidad se queda a cero A PROPÓSITO, aunque el servidor real la mande.
                // Medido dos veces: este cliente la SUMA a la vida máxima además de la que va en
                // la característica 0, y el personaje entraba en combate con 7.856 de vida donde
                // tiene 4.453 —justo sus 3.403 de vitalidad de más—. Volver a ponerla exige
                // averiguar antes qué espera exactamente en la 0.
                (11, 0, 0),
                (13, 0, fighter.Chance),
                (14, 0, fighter.Agility),
                (15, 0, fighter.Intelligence),
                (16, 0, fighter.FlatDamage),
                (18, 0, fighter.CriticalBonus),
                (19, 0, fighter.Range),
                (25, 0, fighter.Power),
                (CaracteristicaDeInvocaciones, summonCharacteristic.Base,
                 summonCharacteristic.Gear),
                (50, 0, fighter.Otra(50)), (75, Fighter.ErosionBase, fighter.Otra(75) - Fighter.ErosionBase),
                // Aquí iba la 84, el daño de empuje. El servidor real NO LA MANDA: su ficha
                // tiene 53 entradas y la 84 no está en ninguna, mientras que la 85 —la
                // resistencia al empuje— sí. Y la metíamos justo en la posición 33, que es donde
                // empiezan los daños elementales (88 a 92), así que era una entrada que el
                // cliente no espera, colocada justo delante de las cinco que alimentan la
                // previsualización de daño.
                (88, 0, fighter.EarthDamage),
                (89, 0, fighter.FireDamage),
                (90, 0, fighter.WaterDamage),
                (91, 0, fighter.AirDamage),
                (92, 0, fighter.NeutralDamage),
                (95, 0, fighter.Otra(95)), (96, 0, fighter.Otra(96)),

                // La 97 es la vida que le falta, y es la UNICA forma que tiene el cliente de saber
                // la del personaje que maneja: la de los demas la descuenta el solo de los golpes.
                // Iba clavada a cero, asi que la barra del jugador se quedaba llena toda la pelea.
                // Aqui va tambien para que un reenganche a un combate en marcha pinte la vida buena.
                (Network.FightProtocol.TemporaryLifeMalus,
                 fighter.CurrentHP - fighter.MaxHP, -fighter.VidaErosionada),
                (102, 0, fighter.Otra(102)),
            };

            foreach (int cual in Multiplicadores) ficha.Add((cual, 100, 0));

            // TRAZA de la ficha: es LO QUE VE EL CLIENTE para calcular su previsualización de
            // daño. Si ahí salen la potencia, los daños y los elementales con sus números buenos
            // y la previsualización sigue enseñando sólo el daño base, entonces el que no está
            // haciendo la cuenta es el cliente, y hay que mirar qué más espera.
            //
            // Sólo la del personaje que maneja el jugador: la de los monstruos llenaría el
            // registro y no es la que se está midiendo.
            if (conTraza && !fighter.IsMonster)
            {
                var interesan = new[] { 10, 11, 13, 14, 15, 16, 18, 19, 25, 84, 88, 89, 90, 91, 92 };
                var pintado = new List<string>();
                foreach (var (cual, baseV, extra) in ficha)
                {
                    if (Array.IndexOf(interesan, cual) < 0) continue;
                    pintado.Add($"{cual}={baseV}+{extra}");
                }
                Program.LogDebug($"[FICHE] {fighter.Id} : " + string.Join(" ", pintado));
            }

            return ficha;
        }

        /// <summary>El aspecto de un monstruo: el mismo bloque que lleva en el mapa.</summary>
        private static byte[] MonsterLook(Fighter fighter)
            => fighter.AspectoPropio ?? Network.Pb.New()
                .Var(2, 3)
                .VarIfNotZero(3, fighter.LookBoneId)
                .Build();

        /// <summary>El aspecto normal que el combatiente llevaba al entrar en esta pelea.</summary>
        private static byte[] NormalFightLook(Fighter fighter)
        {
            if (fighter.IsMonster) return MonsterLook(fighter);

            var character = DatabaseManager.GetCharacterById(fighter.Id);
            return character != null
                ? Managers.BreedLookTable.BuildLook(character.Breed, character.Sex,
                                                     character.HeadId, null, character.Id)
                : Array.Empty<byte>();
        }

        /// <summary>
        /// Anuncia una transformación por la acción de combate 149. La apariencia cero devuelve
        /// el aspecto normal; las demás conservan colores, pieles, escala y mascotas y sustituyen
        /// sólo los huesos de la raíz.
        /// </summary>
        private static async Task AnnounceAppearanceAsync(NetworkStream stream, Fighter fighter,
                                                          int appearance)
        {
            byte[] look = NormalFightLook(fighter);
            if (look.Length == 0) return;

            if (appearance != 0)
            {
                int bones = Managers.Cosmetics.AppearanceBones(appearance);
                if (bones <= 0)
                {
                    Program.LogDebug($"[Combat] L'apparence {appearance} n'a pas d'os " +
                                     "compatibles ; l'aspect ne change pas.");
                    return;
                }
                look = Network.FightProtocol.WithRootBones(look, bones);
            }

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildLookChanged(fighter.Id, look)));
            Program.LogDebug($"[Combat] Aspect de {fighter.Id} : " +
                             (appearance == 0 ? "normal" : $"apparence {appearance}"));
        }

        public static byte[] BuildIgsPacket(FightInstance fight)
        {
            return BuildGameNodePacket("type.ankama.com/igs", Array.Empty<byte>());
        }

        /// <summary>
        /// Responds to map load request (kkr / jqf) from the client during fight setup.
        /// Sends BURST 3 containing igs, jya, jyj, jxx, jyi, jyf, jyk, jxe, jwo, jox.
        /// </summary>
        public static async Task HandleFightMapLoad(NetworkStream stream)
        {
            var fight = GetCurrentFight();
            if (fight == null) return;

            // Apuntar y comprobar de una vez: si ya estaba, es que a ESTE cliente ya se le mandó
            // -- por aquí o por SendPreparationAsync -- y lo que toca es el reenvío corto.
            if (!fight.MarkPrepared(GameState.CharacterId))
            {
                // Re-send burst 3 on subsequent map load requests (jqf/kkr)
                await ResendFightMapBurst3(stream, fight);
                return;
            }
            Program.LogDebug("[Combat] Réponse à la demande de carte de combat (kkr) avec le BURST 3...");

            // =========================================================================
            // BURST 3 (Fired by the client's kkr)
            // Sequence: igs, jya, jyj, jxx (all), jyi, jyf, jykjxe, jwo, jox
            // =========================================================================
            // 1. igs (GameFightComplementaryInformationsDataMessage with subarea & placement positions)
            await WriteFrameAsync(stream, BuildIgsPacket(fight));

            // 1b. jyg (GameFightJoinMessage - switches soundtrack to combat music and hides roleplay entities)
            var jygMsg = new ProtoMessage();
            jygMsg.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = 0 });
            jygMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = 1 });
            jygMsg.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = 0 });
            jygMsg.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 0, VarIntValue = 450 });
            jygMsg.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 0, VarIntValue = 4 });
            await WriteFrameAsync(stream, BuildGameNodePacket(Op.Uri(Op.Jyg), jygMsg.ToByteArray()));

            // 2. jya (FightStarting)
            await SendFightStarting(stream, fight);

            // 3. jyj (GameFightOptionStateUpdateMessage)
            var jyjMsg = new ProtoMessage();
            jyjMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = 1 });
            jyjMsg.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 0, VarIntValue = 4 });
            jyjMsg.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 0, VarIntValue = 443 });
            jyjMsg.Fields.Add(new ProtoField { FieldNumber = 6, WireType = 0, VarIntValue = 1 });
            await WriteFrameAsync(stream, BuildGameNodePacket(Op.Uri(Op.Jyj), jyjMsg.ToByteArray()));

            // 4. jxx (GameFightShowFighterMessage) for each fighter
            foreach (var f in fight.Todos)
            {
                await SendFighterShow(stream, f);
            }

            // 5. jyi (GameFightPlacementPossiblePositionsMessage)
            await SendPlacementPositionsList(stream, fight);

            // 6. jyf (placement options update - single packet)
            var jyfPackets = BuildPlacementPossiblePositionsPackets(fight);
            if (jyfPackets.Count > 0)
            {
                await WriteFrameAsync(stream, jyfPackets[0]);
            }

            // 7. jyk options (0, 1, 2, 3)
            int[] optionTypes = new int[] { 2, 1, 3, 0 };
            foreach (int opt in optionTypes)
            {
                var jykMsg = new ProtoMessage();
                jykMsg.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = opt });
                jykMsg.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 0, VarIntValue = 300 });
                await WriteFrameAsync(stream, BuildGameNodePacket("type.ankama.com/jyk", jykMsg.ToByteArray()));
            }

            // 8. jxe (GameFightTurnListMessage)
            await SendTurnList(stream, fight);

            // 9. jwo (GameFightTurnStartPlayingMessage header - empty 3-letter opcode)
            await WriteFrameAsync(stream, BuildGameNodePacket("type.ankama.com/jwo", Array.Empty<byte>()));

            // 10. jox (GameFightTurnStartMessage for placement phase - f1=450, f2.f1=-3, f2.f2=-2)
            await SendPlacementTurnStart(stream, fight);
            Program.LogDebug("[Combat] BURST 3 envoyé. Client en phase de placement (45 s).");
        }

        private static async Task ResendFightMapBurst3(NetworkStream stream, FightInstance fight)
        {
            await WriteFrameAsync(stream, BuildGameNodePacket("type.ankama.com/igs", Array.Empty<byte>()));
            foreach (var f in fight.Todos)
            {
                await SendFighterShow(stream, f);
            }
            await SendPlacementPositionsList(stream, fight);
        }

        public static byte[] BuildTurnListBytes(FightInstance fight)
        {
            var jxeMsg = new ProtoMessage();
            var fighters = (fight.TurnOrder.Count > 0) 
                ? fight.TurnOrder 
                : fight.Todos.OrderByDescending(f => f.Initiative).ToList();

            foreach (var fighter in fighters)
            {
                var fSubInner = new ProtoMessage();
                fSubInner.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = fighter.Id });

                var fSubOuter = new ProtoMessage();
                fSubOuter.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = fSubInner.ToByteArray() });

                jxeMsg.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 2, BytesValue = fSubOuter.ToByteArray() });
            }

            return BuildGameNodePacket("type.ankama.com/jxe", jxeMsg.ToByteArray());
        }

        public static async Task SendTurnList(NetworkStream stream, FightInstance fight)
        {
            byte[] jxePacket = BuildTurnListBytes(fight);
            await WriteFrameAsync(stream, jxePacket);
            Program.LogDebug($"[Combat] jxe (GameFightTurnListMessage) envoyé avec {fight.TurnOrder.Count} combattants dans l'ordre du tour.");
        }

        public static async Task SendPlacementTurnStart(NetworkStream stream, FightInstance fight)
        {
            var joxSub = new ProtoMessage();
            joxSub.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = -3 });
            joxSub.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = -2 });

            var joxMsg = new ProtoMessage();
            joxMsg.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = 450 }); // 45s Placement Phase Timer
            joxMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = joxSub.ToByteArray() });
            if (fight != null)
            {
                joxMsg.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = fight.MapId });
            }

            byte[] joxPacket = BuildGameNodePacket("type.ankama.com/jox", joxMsg.ToByteArray());
            await WriteFrameAsync(stream, joxPacket);
            Program.LogDebug($"[Combat] jox envoyé (compte à rebours du placement, 45 s) pour la carte {fight?.MapId}.");
        }

        public static byte[] BuildPlacementPositionsListBytes(FightInstance fight)
        {
            var jyiMsg = new ProtoMessage();

            using var msRed = new MemoryStream();
            var codedRed = new CodedOutputStream(msRed);
            foreach (var c in fight.RedPlacementCells)
            {
                codedRed.WriteUInt32((uint)c);
            }
            codedRed.Flush();

            using var msBlue = new MemoryStream();
            var codedBlue = new CodedOutputStream(msBlue);
            foreach (var c in fight.BluePlacementCells)
            {
                codedBlue.WriteUInt32((uint)c);
            }
            codedBlue.Flush();

            var innerSub = new ProtoMessage();
            innerSub.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = msRed.ToArray() });
            innerSub.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = msBlue.ToArray() });

            jyiMsg.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = innerSub.ToByteArray() });

            return BuildGameNodePacket("type.ankama.com/jyi", jyiMsg.ToByteArray());
        }

        public static async Task SendPlacementPositionsList(NetworkStream stream, FightInstance fight)
        {
            byte[] jyiPacket = BuildPlacementPositionsListBytes(fight);
            await WriteFrameAsync(stream, jyiPacket);
            Program.LogDebug("[Combat] jyi dynamique envoyé (GameFightPlacementPossiblePositionsMessage).");
        }

        public static async Task HandleFightMessageAsync(NetworkStream stream, byte[] payload, string payloadStr)
        {
            // El mismo candado que usa el reloj del turno: mientras se atiende lo que manda el
            // cliente, el reloj no puede meter su ráfaga por el medio, y al revés. Es de esta
            // sesión, así que un cliente atascado sólo se atasca a sí mismo.
            var turno = MiTurno();
            await turno.WaitAsync();
            try
            {
                await AtenderAlClienteAsync(stream, payload, payloadStr);
            }
            finally
            {
                turno.Release();
            }
        }

        private static async Task AtenderAlClienteAsync(NetworkStream stream, byte[] payload, string payloadStr)
        {
            Program.LogDebug($"\n[PAQUET DE COMBAT REÇU] Longueur : {payload.Length} octets");
            try
            {
                var parsed = ProtoMessage.Parse(payload);
                Program.LogDebug(parsed.DumpFieldsToString("  "));
            }
            catch
            {
                string hex = BitConverter.ToString(payload).Replace("-", " ");
                if (hex.Length > 80) hex = hex.Substring(0, 80) + "...";
                Program.LogDebug($"  Hex : {hex}");
            }

            // Sólo estos tres los manda el cliente de la 3.6.10.10 durante la preparación, y están
            // medidos. Lo de antes escuchaba jyz, jza, jub, jwe y jxw: el primero con las letras
            // transpuestas y los otros o inexistentes en esta versión o mensajes que manda el
            // SERVIDOR, no el cliente. El resto del combate irá entrando aquí conforme se descifre.
            // Red de seguridad del final en espera: si llega cualquier otra cosa antes que el acuse,
            // se enseña ya. Así un cliente que no acuse no deja el combate colgado para siempre, y
            // no hace falta un temporizador escribiendo en el socket por su cuenta, que se
            // entrelazaría con lo que escribe este mismo hilo.
            var fight = GetCurrentFight();

            if (fight != null && fight.FinPendiente != 0 && !payloadStr.Contains(Op.Uri(Op.Jti)))
            {
                fight.FinPendiente = 0;
                Program.LogDebug("[Combat] La fin attendait la confirmation et autre chose est arrivé ; on l'affiche.");
                await EndFightAsync(fight);
            }

            if (payloadStr.Contains(Op.Uri(Op.Jzy)))
            {
                if (fight != null && fight.State == Astresang.World.Fights.FightState.Ongoing)
                {
                    await HandleCombatMoveRequest(stream, payload);
                }
                else
                {
                    await HandlePlacementCellChangeRequest(stream, payload);
                }
            }
            else if (payloadStr.Contains(Op.Uri(Op.Kaq)))
            {
                if (Network.FightProtocol.ReadReady(payload)) await HandleTurnReady(stream, payload);
            }
            else if (payloadStr.Contains("type.ankama.com/jwz"))
            {
                // "Enterado del jxh": hasta que no llega esto, el turno no empieza.
                await ConfirmAsync(stream);
            }
            else if (payloadStr.Contains("type.ankama.com/jxy"))
            {
                // Pasar turno. Va vacío. Sólo el suyo (D1b-114).
                await PasserLeTourDemandeAsync(stream, fight, GameState.CharacterId);
            }
            else if (payloadStr.Contains(Op.Uri(Op.Jrw)))
            {
                // Andar. Es el mismo mensaje que fuera del combate; aquí gasta PM.
                await WalkAsync(stream, payload);
            }
            else if (payloadStr.Contains(Op.Uri(Op.Jwh)) || payloadStr.Contains(Op.Uri(Op.Jwn)))
            {
                // Lanzar un hechizo, o pegar con el arma si no trae hechizo. Los dos mensajes
                // entran por aquí: el jwh apunta por casilla y el jwn desde el carrusel, por
                // identificador de combatiente, y CastAsync sabe leer los dos.
                //
                // El jwn estaba en la puerta de fuera -GameNodeProxy- pero NO aqui, asi que
                // llegaba al combate y no lo recogia ninguna rama: se caia por el final del
                // if/else sin traza ninguna. Son DOS cadenas de enrutado, no una.
                await CastAsync(stream, payload);
            }
            else if (payloadStr.Contains(Op.Uri(Op.Jti)))
            {
                // El acuse de cada secuencia cerrada. No lleva respuesta, pero es lo que destraba
                // la pantalla de fin de combate cuando el último golpe la dejó esperando.
                await AcuseAsync(stream, payload);
            }
            else if (payloadStr.Contains(Op.Uri(Op.Kme)))
            {
                await AbandonAsync(stream);
            }
            else if (payloadStr.Contains(Op.Uri(Ajouts.CombatsGroupe.RejoindreCombat.OpBasculer)))
            {
                // Un verrou du chef pendant le placement (FightOptionToggleRequest, D1b-241).
                await Ajouts.CombatsGroupe.RejoindreCombat.BasculerAsync(SessionContext.Actual, fight, payload);
            }
            else if (payloadStr.Contains(Op.Uri(Op.Hoy)))
            {
                await HandleFightOptionToggleRequest(stream, payload);
            }
            // Los retos. Cuatro de los cinco no llevan respuesta: el servidor real se queda
            // callado ante el kwv y el kwi, y sólo contesta al kwr con la lista y al kwj con el
            // reto fijado. Ver Handlers.ChallengeHandler.
            else if (payloadStr.Contains(Op.Uri(Op.Kwr)))
            {
                if (fight != null) await ChallengeHandler.OpenAsync(stream, fight);
            }
            else if (payloadStr.Contains(Op.Uri(Op.Kwj)))
            {
                if (fight != null) await ChallengeHandler.ValidateAsync(stream, fight, payload);
            }
            else if (payloadStr.Contains(Op.Uri(Op.Kwv)))
            {
                // Marcar un candidato. OJO: el primero que llega no es un clic del jugador, sino
                // la preselección que hace el cliente él solo dos milisegundos después de recibir
                // la lista. Por eso marcar NO fija nada: hace falta el kwj.
                if (fight != null) ChallengeHandler.Mark(fight, payload);
            }
            else if (payloadStr.Contains(Op.Uri(Op.Kwo)))
            {
                await ChallengeHandler.SettingsAsync(stream, fight, payload);
            }
            else if (payloadStr.Contains(Op.Uri(Op.Kwi)) || payloadStr.Contains(Op.Uri(Op.Kxb)))
            {
                // Pasar el ratón por un reto y el otro ajuste del panel. No llevan respuesta en
                // ninguna de las 305 capturas; se recogen para que no salgan por el registro como
                // paquetes sin atender.
            }
        }

        /// <summary>
        /// El cliente ataca a un grupo de monstruos (hqa).
        ///
        ///   f1: el id contextual del grupo, el mismo negativo con el que viaja en el jss
        ///
        /// El servidor contesta un jsq vacío y arranca la preparación.
        /// </summary>
        public static async Task AttackAsync(NetworkStream stream, byte[] payload)
        {
            long groupId = Network.FightProtocol.ReadFightRequest(payload);
            if (groupId == 0) return;

            long here = GameState.MapId;
            var group = MobSpawnManager.GetMobsForMap(here).Find(g => g.MobId == groupId);
            if (group == null)
            {
                Program.LogDebug($"[Combat] Le client attaque le {groupId} de la carte {here}, " +
                                 "qui n'est pas un groupe ici.");
                return;
            }
            if (!ExpeditionPermet(GameState.CharacterId, here)) return;

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jsq,
                Network.FightProtocol.BuildFightAccepted()));

            await InitiateFightFromMobCollision(stream, group, here, groupId);
        }

        private static async Task HandleFightOptionToggleRequest(NetworkStream stream, byte[] payload)
        {
            long mobContextId = 0;
            try
            {
                var msg = ProtoMessage.Parse(payload);
                if (msg.Fields.Count > 0 && msg.Fields[0].WireType == 2)
                {
                    var inner = ProtoMessage.Parse(msg.Fields[0].BytesValue);
                    if (inner.Fields.Count > 1 && inner.Fields[1].WireType == 2)
                    {
                        var inner2 = ProtoMessage.Parse(inner.Fields[1].BytesValue);
                        if (inner2.Fields.Count > 1 && inner2.Fields[1].WireType == 2)
                        {
                            var inner3 = ProtoMessage.Parse(inner2.Fields[1].BytesValue);
                            if (inner3.Fields.Count > 0 && inner3.Fields[0].WireType == 0)
                            {
                                mobContextId = inner3.Fields[0].VarIntValue;
                            }
                        }
                    }
                }
            }
            catch { }
            Program.LogDebug($"[Combat] Le client demande une interaction de combat (hoy) pour le contexte de monstre {mobContextId}.");

            var fight = GetCurrentFight();
            if (fight == null)
            {
                // El grupo que ha clicado el jugador, y sólo ése.
                //
                // Antes, si la búsqueda por id fallaba, se caía en un mobs.FirstOrDefault() y el
                // jugador acababa peleando contra un grupo cualquiera del mapa: el primero de la
                // lista. Y el que desaparecía del mapa al ganar era ese primero, no el que él había
                // clicado. Con los ids ya cuadrados entre el jss y el jpv la búsqueda no debería
                // fallar nunca; si falla, lo que hay que hacer es decirlo, no atacar a otro.
                var mobs = MobSpawnManager.GetMobsForMap(GameState.MapId);
                var mobGroup = mobContextId != 0
                    ? (mobs.FirstOrDefault(m => m.MobId == mobContextId)
                       ?? MobSpawnManager.GetMobGroupById(mobContextId))
                    : null;
                // Relecture D1b-197 (H3) : le repli global ne prend jamais un groupe posé dans une
                // salle d'expédition ailleurs que sur la carte du joueur.
                if (mobGroup != null && !mobs.Contains(mobGroup)
                    && MobSpawnManager.CarteDuGroupe(mobGroup.MobId) is long ailleurs
                    && Ajouts.Expeditions.CatalogueExpeditions.Actuel.DeLaSalle(ailleurs) != null)
                    mobGroup = null;

                if (mobGroup != null)
                {
                    await InitiateFightFromMobCollision(stream, mobGroup, GameState.MapId, mobContextId);
                    return;
                }

                Program.LogDebug($"[Combat] Le client demande à combattre le {mobContextId} de la carte " +
                                 $"{GameState.MapId}, qui n'est pas un groupe ici. Rien n'est fait.");
            }
            else
            {
                // Re-sync combat context packets if requested
                await WriteFrameAsync(stream, BuildGameNodePacket("type.ankama.com/joq", Array.Empty<byte>()));
                await WriteFrameAsync(stream, BuildJpfPacket(fight.DefenderLeaderId));
                
                var johMsg = new ProtoMessage();
                johMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = GameState.MapId });
                await WriteFrameAsync(stream, BuildGameNodePacket(Op.Uri(Op.Joh), johMsg.ToByteArray()));

                foreach (var p in BuildPlacementPossiblePositionsPackets(fight))
                {
                    await WriteFrameAsync(stream, p);
                }
                foreach (var f in fight.Todos)
                {
                    await SendFighterShow(stream, f);
                }
                await SendFightStarting(stream, fight);
            }
        }

        /// <summary>
        /// El combate en el que está EL JUGADOR DE ESTA CONEXIÓN.
        ///
        /// Devolvía <c>_activeFights.Values.FirstOrDefault()</c>, o sea el primer combate abierto
        /// en todo el servidor. Con un solo jugador daba igual; con dos, los dos manejaban el
        /// mismo combate: el segundo en entrar movía las fichas del primero.
        ///
        /// Ahora se busca por el personaje de la sesión. Si el jugador no está en ninguno, no hay
        /// combate, que es lo correcto y antes tampoco pasaba.
        /// </summary>
        private static FightInstance? GetCurrentFight()
            => FightOf(Network.SessionContext.State.CharacterId);

        /// <summary>
        /// The session of the player who plays this fighter, when it is a summon of his and he
        /// is connected; null for a player himself, for a monster, and for a summon whose owner
        /// is a monster or is away. The away case is what makes a summon fall back to passing
        /// its turn on its own.
        /// </summary>
        private static GameSession? Dueno(FightInstance fight, Fighter fighter)
        {
            // D1b-289 : un compagnon est à son maître (son tour a l'horloge d'un tour joué à la main).
            if (fighter != null && fighter.EsCompagnon) return SessionRegistry.FindByCharacter(fighter.MaitreCompagnon);
            if (fighter == null || !fighter.EsInvocado) return null;
            var owner = fight.Buscar(fighter.Invocador);
            if (owner == null || owner.IsMonster) return null;
            return SessionRegistry.FindByCharacter(owner.Id);
        }

        /// <summary>
        /// Whose end-of-fight numbers a fighter's deeds go to: his own when he is a person,
        /// his summoner's when he is that person's summon, nobody's for a monster.
        /// </summary>
        private static Astresang.World.Fights.FightStatistics StatisticsBehind(FightInstance fight,
                                                                                Fighter fighter)
        {
            if (fighter == null) return null;
            if (!fighter.IsMonster && !fighter.EsInvocado) return fight.StatisticsOf(fighter.Id);
            if (!fighter.EsInvocado) return null;
            var owner = fight.Buscar(fighter.Invocador);
            return owner != null && !owner.IsMonster ? fight.StatisticsOf(owner.Id) : null;
        }

        /// <summary>
        /// What goes off when a fighter dies, fired while he is still standing: his attitudes
        /// under X and the spells hooked on him with an X trigger. Called by whoever is about
        /// to take his last point of life, BEFORE taking it -- the Tymobot's passive casts
        /// 20683 under X and the capture has that cast before the 103, and Polvo's "explode if
        /// destroyed" needs a bomb that can still cast its explosion. The explosion's own 141
        /// comes back through here for the same bomb, which is what the flag is for: the
        /// second time round nothing fires, the blow is simply taken.
        /// </summary>
        /// <returns>Whether he is still alive once everything of his has gone off.</returns>
        private static async Task<bool> AlMorirAsync(NetworkStream stream, FightInstance fight, Fighter quien,
                                                     Fighter asesino = null)
        {
            if (quien == null || !quien.IsAlive) return false;
            if (quien.Muriendo) return true;
            quien.Muriendo = true;
            quien.AntesDeMorir = (fight.UltimoEmbrujo, new HashSet<Astresang.World.Fights.Buffs.ActiveSpell>(
                TodosLosCombatientes(fight).Where(f => f != null)
                    .SelectMany(f => f.Buffs.ActiveSpells).Where(e => e.Lanzador == quien.Id)));
            quien.SuyosAlMorir = LosQueCaenCon(fight, quien).Select(f => f.Id).ToHashSet();
            var antes = fight.TriggeringAttacker;
            fight.TriggeringAttacker = asesino ?? antes;
            try
            {
                await ActitudesAsync(stream, fight, quien, Managers.EffectEngine.AlMorir);
                await EngancheAsync(stream, fight, quien, Managers.EffectEngine.AlMorir);
            }
            finally
            {
                fight.TriggeringAttacker = antes;
                if (quien.IsAlive) quien.Muriendo = false;
            }
            return quien.IsAlive;
        }

        /// <summary>A blow landed: written down for whoever dealt it and for whoever took it.</summary>
        private static void AnotarElGolpe(FightInstance fight, Fighter author, Fighter victim, int amount,
                                          bool fromTurnTrigger = false, bool push = false)
        {
            if (amount <= 0) return;

            if (victim != null && !victim.IsMonster && !victim.EsInvocado)
                fight.StatisticsOf(victim.Id).DamageTaken += amount;

            var dealt = StatisticsBehind(fight, author);
            if (dealt == null) return;
            // Hurting your own side counts for nobody.
            if (victim != null && victim.TeamId == author.TeamId) return;

            if (author.EsInvocado) dealt.SummonDamage += amount;
            else if (push) dealt.PushDamage += amount;
            else if (fromTurnTrigger) dealt.TriggerDamage += amount;
            else if (fight.CurrentDamageSource == Astresang.World.Fights.DamageSource.Glyph) dealt.GlyphDamage += amount;
            else dealt.DirectDamage += amount;
        }

        /// <summary>A heal landed: given by one, received by the other.</summary>
        private static void AnotarLaCura(FightInstance fight, Fighter author, Fighter target, int amount)
        {
            if (amount <= 0) return;
            var given = StatisticsBehind(fight, author);
            if (given != null) given.HealsGiven += amount;
            if (target != null && !target.IsMonster && !target.EsInvocado)
                fight.StatisticsOf(target.Id).HealsReceived += amount;
        }

        /// <summary>The enemies of this person's side that have fallen, summons not counted.</summary>
        private static int EnemigosCaidos(FightInstance fight, long characterId)
        {
            var yo = fight.Buscar(characterId);
            if (yo == null) return 0;
            return fight.Bando(yo.TeamId == FightInstance.Azules ? FightInstance.Rojos : FightInstance.Azules)
                        .Count(f => f != null && !f.IsAlive && !f.EsInvocado && !f.EsIlusion);
        }

        /// <summary>The cast limits of whoever is casting: a summon's own grade, a player's by level.</summary>
        private static LimitesDelHechizo LimitesDelQueLanza(Fighter caster, int spell)
        {
            if (caster.EsInvocado || caster.EsCompagnon)
            {
                foreach (var (suyo, grado) in caster.HechizosDeInvocado)
                {
                    if (suyo == spell) return LimitesDeGrado(spell, grado);
                }
            }
            // Étape D1b-235 (DV.210) : un sort du duel de Marissa se lance à son grade imposé (30851 a trois
            // grades ouverts au niveau 1, et la lecture au niveau prendrait le 3, l'effet déclenché).
            else if (!caster.IsMonster && caster.Id == GameState.CharacterId
                     && Ajouts.Commun.EpreuveMaitriseInvocations.GradeImpose(spell) is int impose)
            {
                return LimitesDeGrado(spell, impose);
            }
            return LimitesDe(spell, caster.Level);
        }

        /// <summary>
        /// What the rows on a fighter change in one of his spells, read when it is cast: 285 to 291
        /// and 287. No limit stays no limit: +1 cast on a spell without a cap is still without one.
        /// A spell that costs something never comes down to nothing. D1a-25.
        /// </summary>
        internal readonly struct ModificadoresDelHechizo
        {
            private readonly int _menosCoste, _porTurno, _porObjetivo;
            private readonly int? _minimoFijado, _maximoFijado;
            private readonly bool _libre, _ocupada, _sinOcupada;

            public int Relance { get; }
            public int Critico { get; }
            public bool SinVista { get; }
            public bool SinLinea { get; }
            public bool PorteeModifiable { get; }
            public bool CibleVisibleRequise { get; }

            public ModificadoresDelHechizo(Fighter quien, int hechizo, int ronda)
            {
                int Suma(Astresang.World.Fights.SpellAspect que) => quien.Buffs.DelHechizo(hechizo, que, ronda);
                int DelEfecto(int efecto) => quien.Buffs.DelEfecto(efecto, hechizo, ronda);
                // 285 takes off the cost, 296 puts on it (ACTION_DEBOOST_SPELL_AP_COST, D1b-120).
                _menosCoste = Suma(Astresang.World.Fights.SpellAspect.CostePa)
                            - DelEfecto(Astresang.World.Combat.EffectSupport.SpellApCostPlus);
                _maximoFijado = quien.Buffs.FijadoPor(Astresang.World.Combat.EffectSupport.SpellMaxRangeSet, hechizo, ronda);
                _minimoFijado = quien.Buffs.FijadoPor(Astresang.World.Combat.EffectSupport.SpellMinRangeSet, hechizo, ronda);
                _libre = DelEfecto(Astresang.World.Combat.EffectSupport.FreeCellOn) > 0;
                _ocupada = DelEfecto(Astresang.World.Combat.EffectSupport.OccupiedCellOn) > 0;
                _sinOcupada = DelEfecto(Astresang.World.Combat.EffectSupport.OccupiedCellOff) > 0;
                _porTurno = Suma(Astresang.World.Fights.SpellAspect.PorTurno);
                _porObjetivo = Suma(Astresang.World.Fights.SpellAspect.PorObjetivo);
                Relance = Suma(Astresang.World.Fights.SpellAspect.Relance);
                Critico = Suma(Astresang.World.Fights.SpellAspect.Critico);
                SinVista = Suma(Astresang.World.Fights.SpellAspect.SinVista) > 0;
                SinLinea = Suma(Astresang.World.Fights.SpellAspect.SinLinea) > 0;
                PorteeModifiable = Suma(Astresang.World.Fights.SpellAspect.AlcanceModificable) > 0;
                CibleVisibleRequise = Suma(Astresang.World.Fights.SpellAspect.ObjetivoVisible) > 0;
            }

            public int Coste(int coste) => coste > 0 ? Math.Max(1, coste - _menosCoste) : coste;
            public int PorTurno(int tope) => tope > 0 ? tope + _porTurno : tope;
            /// <summary>The range as 2906 and 2905 set it, when they do (D1b-120).</summary>
            public int Minimo(int calculado) => _minimoFijado ?? calculado;
            public int Maximo(int calculado) => _maximoFijado ?? calculado;
            /// <summary>What the cell has to be, with 299, 314 and 297 (D1b-120).</summary>
            public bool CasillaLibre(bool delHechizo) => delHechizo || _libre;
            public bool CasillaOcupada(bool delHechizo) => _ocupada || (delHechizo && !_sinOcupada);
            public int PorObjetivo(int tope) => tope > 0 ? tope + _porObjetivo : tope;
        }

        /// <summary>The fight this character is in, or null. Anybody may ask, not only his session.</summary>
        public static FightInstance? FightOf(long characterId)
        {
            if (characterId == 0) return null;

            foreach (var combate in _activeFights.Values)
            {
                // Quien se fue de un combate a varios ya no está en él (D1b-07).
                if (combate.EstaDentro(characterId)) return combate;
            }
            return null;
        }

        // ─── Coming back into a fight ───────────────────────────────────────────
        //
        // A client closed in the middle of a fight -- the game killed, the cable, a crash -- leaves
        // its fighter in the fight and the fight running (NetworkMessage drops what is written to
        // the dead socket). The real server offers the way back at the next login, and these are
        // the pieces, measured in the two reconnection captures:
        //
        //   kvi  kvd   the character list and an EMPTY kvd behind it: "do not stop here"
        //   kwb        the client's answer, also empty: "go on then"
        //   kva ...    the world entry as always, blocks 1 and 2 untouched
        //   kml kmp(1) jru(arena) lqu lqn(184 name) lva hms itg lru      block 3, fight flavour
        //   ijm kmv    the client asks for the board, as at any fight entry
        //   ...        during the placement: the preparation again, from scratch
        //              during the fight: ResumeForOneAsync below
        //
        // What is NOT measured is a way of saying no: the "decir que no" of the second capture
        // leaves no trace on the wire and the fight simply continues, so there is none here.

        /// <summary>
        /// The fight a character of this account would be put straight back into: running, not
        /// over, and the character still alive in it. Null when the login is an ordinary one.
        /// </summary>
        public static FightInstance? FightToRejoin(long characterId)
        {
            var fight = FightOf(characterId);
            if (fight == null || fight.State == Astresang.World.Fights.FightState.Ended) return null;
            var mine = fight.Buscar(characterId);
            return mine != null && mine.IsAlive ? fight : null;
        }

        /// <summary>
        /// Puts the freshly selected session into its fight: the map is the arena, and the place
        /// he left is what the database just loaded, since the teardown saved him there.
        /// </summary>
        public static void RejoinState(FightInstance fight)
        {
            var suyo = Network.SessionContext.State;

            // Where he came from is the FIGHT's memory, not the database's: whatever saved the
            // character while he was fighting saved him on the arena, and the first rejoin sent
            // him back to the arena at the end of the fight, monsters spawning around him.
            if (fight.DeDondeVenian.TryGetValue(suyo.CharacterId, out var origen))
            {
                suyo.RoleplayMapId = origen.Mapa;
                suyo.RoleplayCellId = origen.Casilla;
            }
            else
            {
                suyo.RoleplayMapId = fight.RoleplayMapId;
                suyo.RoleplayCellId = suyo.MapId == fight.RoleplayMapId ? suyo.CellId : 0;
            }
            suyo.MapId = fight.MapId;
            suyo.IsInFight = true;
            suyo.FightId = fight.FightId;
            suyo.CurrentFightMobId = fight.DefenderLeaderId;
            suyo.FightRejoinPending = true;

            // During the placement the preparation goes out again from scratch, and so does the
            // ready button: the capture shows him pressing it a second time.
            if (fight.State == Astresang.World.Fights.FightState.Placement)
            {
                fight.ForgetPreparation(suyo.CharacterId);
                fight.ForgetReady(suyo.CharacterId);
            }

            Program.LogDebug($"[Combat] {suyo.CharacterName} revient dans le combat #{fight.FightId} " +
                             $"({Ajouts.Commun.MotsDuJournal.Mot(Ajouts.Commun.MotsDuJournal.EtatCombat, fight.State)}), carte {fight.MapId}.");
        }

        /// <summary>
        /// A player turns a fight down from the character screen: his fighter falls, whoever is
        /// still in the fight sees him fall the way a surrender is seen, and his session is put
        /// back where he left the map. A fight with nobody left to watch it is dropped.
        /// </summary>
        /// <remarks>
        /// Not measured on the wire -- the second reconnection capture's "decir que no" leaves
        /// no trace and the fight simply goes on -- so this is the surrender sequence of
        /// AbandonAsync sent to the OTHERS, from outside the fight. Nothing is written to the
        /// one leaving: he is at the character screen.
        /// </remarks>
        public static async Task AbandonFromOutsideAsync(FightInstance fight, long characterId)
        {
            var suyo = Network.SessionContext.State;
            if (fight.DeDondeVenian.TryGetValue(characterId, out var origen))
            {
                suyo.MapId = origen.Mapa;
                suyo.CellId = origen.Casilla;
            }
            else if (suyo.MapId == fight.MapId && fight.RoleplayMapId != fight.MapId)
            {
                suyo.MapId = fight.RoleplayMapId;
                suyo.CellId = MapManager.GetNearestWalkableCell(fight.RoleplayMapId, TeleportHandler.MapCentre);
            }
            suyo.IsInFight = false;
            suyo.FightId = 0;
            suyo.RoleplayMapId = 0;
            suyo.RoleplayCellId = 0;

            // Renunciar es perder: el mismo retorno y los mismos PV que una derrota (étape D1a-20).
            var quitter = fight.Buscar(characterId);
            if (quitter != null && fight.Reglas.ReparteBotin)
            {
                Managers.VieJoueur.ApresDefaite(quitter.MaxHP + quitter.VidaErosionada);
                suyo.RegenerationStartedUtc = DateTime.UtcNow;
                var retorno = Managers.RetourDefaite.Pour(fight);
                if (retorno.Carte != 0)
                {
                    suyo.MapId = retorno.Carte;
                    suyo.CellId = retorno.Case;
                }
            }
            DatabaseManager.SaveCurrentCharacter();

            if (quitter == null) return;

            if (fight.State == Astresang.World.Fights.FightState.Ongoing && quitter.IsAlive)
                FightEvents.AvisarAbandonaDesdeFuera(fight, quitter);

            var others = Publico(fight).Where(sesion => sesion.State.CharacterId != characterId).ToList();
            if (fight.State == Astresang.World.Fights.FightState.Ongoing && quitter.IsAlive)
            {
                if (fight.CurrentFighter == quitter) PararElReloj(fight);
                var author = (fight.CurrentFighter ?? quitter).Id;
                var caenConEl = LosQueCaenCon(fight, quitter);
                quitter.CurrentHP = 0;
                foreach (var caido in caenConEl) caido.CurrentHP = 0;
                if (caenConEl.Count > 0) fight.RebuildTurnOrderOnFighterDeath();
                foreach (var otro in others)
                {
                    await otro.SendAsync(ConnectionProtocol.Push(Op.Jto,
                        Network.FightProtocol.BuildSequenceStart(author, Network.FightProtocol.SurrenderSequence)));
                    await otro.SendAsync(ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildDeath(quitter.Id, quitter.Id)));
                    foreach (var caido in caenConEl)
                        await otro.SendAsync(ConnectionProtocol.Push(Op.Jwe,
                            Network.FightProtocol.BuildDeath(quitter.Id, caido.Id)));
                    await otro.SendAsync(ConnectionProtocol.Push(Op.Jzu,
                        Network.FightProtocol.BuildTeams(CarouselOrder(fight))));
                    await otro.SendAsync(ConnectionProtocol.Push(Op.Jwi,
                        Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), author,
                                                               Network.FightProtocol.SurrenderSequence)));
                }
            }
            else
            {
                quitter.CurrentHP = 0;
            }

            Program.LogDebug($"[Combat] {characterId} abandonne le combat #{fight.FightId} depuis " +
                             $"l'écran des personnages ; il reste {others.Count} personne(s) dedans.");

            if (others.Count == 0)
            {
                fight.CancelTurnTimer();
                fight.CancelPlacementTimer();
                _activeFights.TryRemove(fight.FightId, out _);
                return;
            }

            // The others' fight goes on, or ends if he was the last of his side.
            var primero = others[0];
            using (SessionContext.Push(primero))
            {
                await CheckFightOverAsync(primero.Stream, fight);
            }
        }

        /// <summary>
        /// The running fight this session still owes the board of, once its client has asked for
        /// it with ijm/kmv. Null for a placement (that goes through PendingPreparation) and for
        /// everybody else.
        /// </summary>
        public static FightInstance? PendingResume()
        {
            var suyo = Network.SessionContext.State;
            if (!suyo.FightRejoinPending) return null;
            // Un espectador del staff pide el tablero igual que quien vuelve, con su ijm/kmv, y
            // recibe el mismo: el combate que va a mirar no es «el suyo» (étape D1a-15).
            var fight = FightStaff.CombateQueVaAMirar(Network.SessionContext.Current) ?? GetCurrentFight();
            if (fight == null || fight.State != Astresang.World.Fights.FightState.Ongoing) return null;
            return fight;
        }

        /// <summary>
        /// The board of a fight already running, for somebody who just came back into it.
        /// </summary>
        /// <remarks>
        /// The order is the one of the capture at 30.8 s, frame for frame:
        ///
        ///   ijq kam kaa jxg(each) jyy kmk(everybody) [jxu] jxb jzc [kwu] jxz kau jzu jwq jrk
        ///
        /// with the jzc carrying what is left of the turn in progress (f6), the jwq carrying
        /// every live buff, and the kmk everybody where they stand NOW. The jxu is what gives the
        /// returning client its interface back (Astresang/Combat/RepriseDuCombat.cs, D1b-128); its
        /// buffs travel in the jwq, and the trigger counts (jtn) are not kept per fighter here.
        ///
        /// Then one of two things, which is where the two reconnections of the second capture
        /// differ:
        ///
        ///   the turn is in progress (30.8 s)    nothing more; the client gets no jxh and sends no
        ///                                       jwz, its clock just runs down
        ///   a turn is waiting to be confirmed   jxh, so that the client answers jwz and the turn
        ///   (61.1 s)                            opens through ConfirmAsync as any other
        ///
        /// A fight whose only player was away parks in the second state, because nobody was
        /// there to confirm; a challenge is in the first, because the other player kept it going.
        /// </remarks>
        public static async Task ResumeForOneAsync(NetworkStream stream, FightInstance fight)
        {
            long me = GameState.CharacterId;
            Network.SessionContext.State.FightRejoinPending = false;

            // Un espectador del staff (étape D1a-15) recibe el mismo tablero, sin lo que es de
            // quien juega: su barra de hechizos, sus recargas y el «confirma tu turno».
            var mirada = FightStaff.MiradaDe(Network.SessionContext.Current);
            bool mira = mirada != null;

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Ijq,
                Network.FightProtocol.BuildMapReady()));

            var monsters = fight.Reglas.EnfrenteHayMonstruos
                ? fight.Rojo.Where(f => f.IsMonster).Select(f => (long)f.MonsterId).ToList()
                : new List<long>();
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kam,
                Network.FightProtocol.BuildFightAnnounced(
                    fight.Reglas.TipoDelKam, fight.DefenderLeaderId, monsters, fight.FightId,
                    mira ? mirada!.Mirado.CharacterId : me)));
            // The kaa of a fight in progress: f1 = 1 and no countdown. Without the flag the
            // client came back into the placement phase -- the READY button where the pass
            // button goes -- and pressing it started the fight over. Measured: "0801180120013004"
            // in both resumes of the capture against "1801200128bc033004" in its placement.
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kaa,
                Network.FightProtocol.BuildFightInProgressSummary(
                    fight.Reglas.KaaConCuentaAtras ? fight.Reglas.TipoDelKam : 0)));

            // Everybody, where he stands now. The dead are listed too: the capture's jxg of a
            // fight in progress carry every fighter, and the jxb behind them says who is alive.
            foreach (var fighter in TodosLosCombatientes(fight))
            {
                await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxg,
                    fighter.IsMonster
                        ? BuildMonsterAppearance(fight, fighter)
                        : BuildPlayerAppearance(fight, fighter)));
            }

            if (!mira)
            {
                var character = DatabaseManager.GetCharacterById(me);
                var spellLayout = Managers.FightSpellLayout.Current(character?.Breed ?? 0,
                                                                     GameState.CharacterLevel,
                                                                     SessionContext.Current.AccountId);
                await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jyy,
                    Network.FightProtocol.BuildSpellBar(me, spellLayout.Spells, spellLayout.Bar)));
            }

            var spots = new List<(int Cell, int Orientation, long Fighter)>();
            foreach (var fighter in TodosLosCombatientes(fight))
            {
                if (fighter.IsAlive) spots.Add((fighter.CellId, FacingOf(fight, fighter), fighter.Id));
            }
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kmk,
                Network.FightProtocol.BuildFightersPlaced(spots)));
            if (!mira)
            {
                await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxu,
                    Ajouts.Combat.RepriseDuCombat.Construire(fight, me)));
            }

            var everyone = new List<Network.Pb>();
            var listados = new HashSet<long>();
            foreach (var fighter in fight.TurnOrder)
            {
                if (fighter == null || !listados.Add(fighter.Id)) continue;
                everyone.Add(BloqueDe(fight, fighter));
            }
            foreach (var fighter in TodosLosCombatientes(fight))
            {
                if (fighter == null || !listados.Add(fighter.Id)) continue;
                everyone.Add(BloqueDe(fight, fighter));
            }
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxb,
                Network.FightProtocol.BuildAllFighters(everyone)));

            // The turn the fight is on. The last one announced, with what is left of it; and if
            // none was announced yet -- the fight had just started when he left -- the one that
            // is about to be.
            var announced = fight.LastAnnouncedTurn;
            if (announced.Announced)
            {
                await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jzc,
                    Network.FightProtocol.BuildTurnResumed(announced.FighterId, announced.Deciseconds,
                                                           announced.RemainingDeciseconds(DateTime.UtcNow),
                                                           announced.Round)));
            }

            if (fight.Reglas.HayRetos) await ChallengeHandler.SendFinalListAsync(stream, fight);

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxz,
                Network.FightProtocol.BuildRound(fight.RoundNumber)));
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kau,
                Network.FightProtocol.BuildFightOption(0, fight.FightId)));
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jzu,
                Network.FightProtocol.BuildTeams(CarouselOrder(fight))));
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jwq,
                Network.FightProtocol.BuildBuffSync(LiveBuffFrames(fight))));
            await EnviarLugarDelCombateAsync(stream, fight);

            if (mira)
            {
                // Desde aquí le llega lo mismo que a quien mira por encima del hombro.
                FightStaff.EmpezarAMirar(mirada!);
                Program.LogDebug($"[Staff] {GameState.CharacterName} regarde le combat #{fight.FightId} " +
                                 $"depuis {mirada!.Mirado.State.CharacterName}.");
                return;
            }

            // His own cooldowns, which the fight-start burst would have given him.
            var yoMismo = fight.Buscar(me);
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxc,
                Network.FightProtocol.BuildCooldowns(me, RecargasDe(yoMismo))));

            if (fight.TurnAwaitingConfirmation)
            {
                var next = fight.CurrentFighter;
                if (next != null)
                {
                    await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxh,
                        Network.FightProtocol.BuildConfirmTurn(next.Id)));
                }
            }

            Program.LogDebug($"[Combat] {GameState.CharacterName} retrouve le plateau du " +
                             $"combat #{fight.FightId} : ronde {fight.RoundNumber}, " +
                             $"tour de {fight.CurrentFighter?.Id}" +
                             (fight.TurnAwaitingConfirmation ? ", en attente de son jwz." : "."));
        }

        /// <summary>
        /// Every live buff in the fight as the payload its jxm carried, rebuilt from what the
        /// buff kept. Dice and dispellability are not kept, so those two fields stay out; the
        /// client draws the panel from the rest.
        /// </summary>
        private static IEnumerable<byte[]> LiveBuffFrames(FightInstance fight)
        {
            foreach (var quien in TodosLosCombatientes(fight))
            {
                if (quien == null || !quien.IsAlive) continue;
                foreach (var buff in quien.Buffs.Puestos)
                {
                    if (!buff.Vivo(fight.RoundNumber)) continue;
                    var (categoria, boost) = DatabaseManager.EffectFamily(buff.EffectId);
                    yield return Network.FightProtocol.BuildBuff(
                        quien.Id, buff.Quien, buff.Numero, buff.EffectId, buff.EffectUid,
                        buff.Cuanto, 0, 0, buff.HechizoOrigen, buff.Disparador, buff.CaducaEnRonda,
                        0, Network.FightProtocol.FamiliaDelEmbrujo(buff.EffectId, categoria, boost),
                        buff.NivelOrigen, buff.Critico);
                }
            }
        }

        private static async Task HandlePlacementCellChangeRequest(NetworkStream stream, byte[] payload)
        {
            var fight = GetCurrentFight();
            if (fight == null) return;

            // El cliente manda jzy, no jyz: las tres letras estaban transpuestas en el código de
            // antes, así que la rama nunca llegaba a entrar.
            var (_, newCell) = Network.FightProtocol.ReadPlacementMove(payload);
            if (newCell == 0) return;

            // En el equipo que sea. Se buscaba solo en el azul, asi que en un desafio el retado no
            // podia recolocarse: su peticion se caia aqui sin decir nada.
            var player = fight.Buscar(GameState.CharacterId);
            if (player == null) return;

            // Y cada uno en las casillas de SU lado. Se comprobaba siempre contra las azules, que
            // contra monstruos es lo mismo porque en el azul solo hay una persona.
            bool esAzul = fight.Azul.Contains(player);
            var suyas = esAzul ? fight.BluePlacementCells : fight.RedPlacementCells;
            if (!suyas.Contains(newCell))
            {
                Program.LogDebug($"[Combat] La case {newCell} n'est pas une des " +
                                 $"{(esAzul ? "bleues" : "rouges")} ; pas de placement ici.");
                return;
            }

            int oldCell = player.CellId;
            if (oldCell == newCell) return;

            fight.ChangePlacementCell(GameState.CharacterId, newCell);

            // El kmk dice DÓNDE ESTÁ CADA UNO; no es "esta casilla se libera". Se manda la posición
            // de todos, que es lo que hace el servidor real.
            //
            // Aquí me equivoqué feo la primera vez. En la captura, al recolocarse el jugador salía
            // un kmk con dos entradas y una llevaba -1, así que lo leí como "la casilla que se deja
            // va con nadie". Pero -1 NO es nadie: es el identificador del PRIMER MONSTRUO. Aquel
            // combate tenía un solo monstruo y estaba justo en esa casilla, así que las dos lecturas
            // encajaban con los mismos bytes. Mandado como "nadie", el cliente entendía que el
            // monstruo -1 se mudaba a la casilla que el jugador acababa de dejar, y se veía un pío
            // persiguiéndole por el tablero.
            var spots = new List<(int, int, long)>();
            foreach (var other in fight.Azul) spots.Add((other.CellId, FacingOf(fight, other), other.Id));
            foreach (var other in fight.Rojo) spots.Add((other.CellId, FacingOf(fight, other), other.Id));

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Kmk,
                Network.FightProtocol.BuildFightersPlaced(spots)));

            Program.LogDebug($"[Combat] Le joueur se place sur la case {newCell} (venant de la {oldCell}).");
        }

        // NOTE: HandleCombatMovementRequest used to live here, an old version of combat movement
        // that echoed the client's compressed path back without expanding it and tacked on a kkz
        // that forced the position. That is what caused the teleporting. It was removed so it can
        // no longer compete with HandleCombatMoveRequest (the two names differed by a single
        // letter and the routing kept picking the wrong one).

        private static async Task HandleTurnReady(NetworkStream stream, byte[] payload)
        {
            var fight = GetCurrentFight();
            if (fight == null) return;
            if (fight.State != Astresang.World.Fights.FightState.Placement)
            {
                Program.LogDebug("[Combat] Un « prêt » (kaq) alors que le combat a commencé ; ignoré.");
                return;
            }

            Program.LogDebug("[Combat] Le joueur se déclare prêt (kaq).");
            bool allReady = fight.SetFighterReady(GameState.CharacterId);

            // No lqg + lqt here any more. See ApagarLaRegeneracionAsync for what that pair
            // turned out to be and why sending it at fight start was the regeneration itself.

            // Enterado, que es lo único que contesta el servidor real al listo.
            //
            // A TODOS, no sólo a quien lo pulsó. El kah es lo que pinta las dos espadas cruzadas
            // sobre el retrato, y como se mandaba únicamente por el socket de quien se declaraba
            // listo, el otro no se enteraba nunca: en su pantalla el rival seguía sin marcar.
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Kah,
                Network.FightProtocol.BuildReadyAck(GameState.CharacterId)));

            if (allReady) await StartFightAsync(fight);
        }

        /// <summary>
        /// Arranca el combate de verdad, con la tanda que manda el servidor real detrás del listo:
        ///
        ///   kai   se acabó la colocación
        ///   jyy   la barra de hechizos
        ///   jxz   en qué ronda vamos
        ///   jxc   los tiempos de relanzamiento
        ///   jto   abre
        ///   jxb   TODOS los combatientes con la ficha llena
        ///   jwi   cierra
        ///   jxh   "confírmame", y el cliente contesta jwz
        ///
        /// El kai es el corte entre las dos fases: delante va la colocación y detrás el combate.
        /// </summary>
        private static async Task StartFightAsync(FightInstance fight)
        {
            // Every way into the fight passes here: the last one ready, the time run out, somebody leaving.
            RefaireLesJoueurs(fight);

            // Lo del combate, una sola vez.
            fight.StartFight();
            fight.CancelPlacementTimer();


            // Y la racha entera a cada uno desde su propio contexto. Se manda completa y por
            // separado, en vez de repartir «esto a todos y esto al que sea», porque el orden que
            // trae la captura -- kai, jyy, jxz, jxc, jto, jxb, jwi, jxh -- mezcla tramas del
            // combate con tramas de quien mira, y partirlo dejaria a un cliente recibiendo el jxb
            // fuera de su propia secuencia.
            await ACadaUnoAsync(fight, sesion => ArrancarParaUnoAsync(sesion.Stream, fight));

            // Los pasivos y el jxh, UNA vez y con todos ya servidos (étape D1a-16). Iban dentro de
            // la racha de cada uno, y en un desafío eso eran dos cosas mal: los pasivos de los dos
            // se lanzaban dos veces, y el primero en recibir su jxh podía contestar con su jwz, y
            // abrir el turno, antes de que el otro hubiera recibido su kai.
            var quien = Publico(fight).FirstOrDefault();
            // D1b-235 lot 17 : un « .gagner » du staff pendant la colocación arranca el combate sin los
            // pasivos: el comportamiento de un jefe (5378 del 3970, 7266 del 4684) fulminaba al jugador
            // en la cascada de arranque y el combate se perdía antes de que el staff lo ganara.
            bool sinPasivos = ArrancaElStaff.Remove(fight.FightId);
            if (quien != null && !sinPasivos)
            {
                using (SessionContext.Push(quien))
                {
                    await CascadaDePasivosAsync(quien.Stream, fight);
                }
            }

            // Un dado nuevo justo antes de la foto que saca el diario: lo de antes (los pasivos, los
            // retos) ya va dentro de la foto, y de aquí en adelante todo sale de esta semilla. Y antes
            // del jxh: en cuanto sale, un cliente puede abrir el turno.
            fight.Dado = Astresang.World.Fights.DadoDeCombate.Nuevo();
            FightEvents.AvisarEmpieza(fight);

            if (quien != null)
            {
                using (SessionContext.Push(quien))
                {
                    await AskToConfirmAsync(quien.Stream, fight);
                }
            }
        }

        /// <summary>
        /// Each player built again from what he wears as the fight starts (D1b-120). Equipment may change
        /// during the preparation and is only refused once the fight is on: fought with the fighter of the
        /// creation, he had one equipment's characteristics, life and spells and was paid the prospecting of
        /// another. His cell, his camp and his readiness stay; the order of turns follows his initiative.
        /// </summary>
        private static void RefaireLesJoueurs(FightInstance fight)
        {
            bool refaits = false;
            foreach (var sesion in Publico(fight))
            {
                using (SessionContext.Push(sesion))
                {
                    var antes = fight.Buscar(GameState.CharacterId);
                    if (antes == null || antes.IsMonster || antes.EsInvocado) continue;
                    var ahora = BuildPlayerFighter(fight);
                    ahora.TeamId = antes.TeamId;
                    ahora.CellId = antes.CellId;
                    ahora.IsReady = antes.IsReady;
                    ahora.LookBoneId = antes.LookBoneId;
                    fight.Reemplazar(antes, ahora);
                    refaits = true;
                    if (antes.MaxHP != ahora.MaxHP || antes.Initiative != ahora.Initiative)
                        Program.LogDebug($"[Combat] {ahora.Id} refait au départ du combat : {antes.MaxHP} -> {ahora.MaxHP} PV max, " +
                                         $"initiative {antes.Initiative} -> {ahora.Initiative} (équipement de la préparation).");
                }
            }
            if (refaits) fight.UpdateTurnOrder();
        }

        /// <summary>
        /// The lqg + lqt pair. NOT SENT ANY MORE, and kept only so that nobody puts it back.
        /// </summary>
        /// <remarks>
        /// This used to go out at every fight start as "the switch that stops the client from
        /// regenerating life". Measured across the 400 captures it is the opposite of a fight
        /// switch: 203 lqg, every one followed by its lqt, and only THREE anywhere near the
        /// messages that open a fight. Where they actually cluster is behind look changes -- lxc,
        /// lwz, the emotes -- and behind world events; once, mid-fight, behind the turn start of
        /// a summon. That is the footprint of a regeneration being RE-EVALUATED: an empty "regen
        /// ends" followed by an empty "regen begins at the default rate", which is what a server
        /// does when you sit down or stand up.
        ///
        /// So sending the pair at fight start was starting the roleplay regeneration inside the
        /// fight. And that was the whole self-life mystery: the damage DID land on the client's
        /// own bar -- the erosion off the maximum proved it was reading the hit -- and then the
        /// bar climbed back one point at a time towards the WORLD maximum, which is why it read
        /// "2400/2386", above a maximum the erosion had already lowered. The real server sends
        /// nothing at fight start; its client stops regenerating on its own.
        ///
        /// What the pair means is still an inference; that it does not belong at fight start is
        /// measured.
        /// </remarks>
        private static Task ApagarLaRegeneracionAsync(FightInstance fight) => Task.CompletedTask;

        /// <summary>La racha de arranque, tal y como la ve UNA de las personas del combate.</summary>
        private static async Task ArrancarParaUnoAsync(NetworkStream stream, FightInstance fight)
        {
            var character = DatabaseManager.GetCharacterById(GameState.CharacterId);
            long me = GameState.CharacterId;
            ActivityJournal.Current.Write("fight.started", SessionContext.Current.AccountId, me,
                new
                {
                    fightId = fight.FightId,
                    mapId = fight.MapId,
                    roleplayMapId = fight.RoleplayMapId,
                    monsters = fight.Rojo.Count,
                });

            // Los retos que quedaran sin validar los cierra el servidor aquí, ANTES del kai: si el
            // jugador se declaró listo con uno marcado y sin validar, ése cuenta, y si ni eso, el
            // servidor rellena. Detrás van los que impone el sitio. Medido en la anomalía.
            // Los retos son cosa de pelear contra monstruos: dan un extra sobre su botin. En un
            // desafio entre jugadores no hay botin que multiplicar, y en la fase de colocacion no
            // se ofrecio ninguno -- rellenarlos aqui es de donde salia el reto que aparecia solo
            // al empezar el combate.
            if (fight.Reglas.HayRetos) await ChallengeHandler.FillAsync(stream, fight);

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kai,
                Network.FightProtocol.BuildFightBegins()));

            // Y la lista definitiva, que va entre el kai y el jyy.
            if (fight.Reglas.HayRetos) await ChallengeHandler.SendFinalListAsync(stream, fight);

            // Los hechizos con los que se pelea son los MISMOS que el personaje tiene fuera del
            // combate, y con la misma tripa: el hms de siempre lleva f1 { f1: grado, f3: hechizo,
            // f4: 1 } y el jyy lo repite en su f6. Antes se leía de la barra de accesos directos,
            // que puede estar a medio llenar, y por eso el cliente enseñaba todos los hechizos
            // durante la colocación —los suyos, de antes— y se quedaba en blanco al empezar el
            // turno, cuando por fin le llegaba nuestra lista corta.
            var spellLayout = Managers.FightSpellLayout.Current(character?.Breed ?? 0,
                                                                 GameState.CharacterLevel,
                                                                 SessionContext.Current.AccountId);
            var spells = spellLayout.Spells;
            var bar = spellLayout.Bar;

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jyy,
                Network.FightProtocol.BuildSpellBar(me, spells, bar)));

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxz,
                Network.FightProtocol.BuildRound(FirstRound)));

            // Los retos que senalan a un enemigo lo hacen aqui, detras del jyy, que es donde salen
            // los tres kwm de las capturas.
            if (fight.Reglas.HayRetos) await ChallengeWatcher.FightStartedAsync(stream, fight);

            // Los hechizos que NACEN con espera: el InitialCooldown de su grado. En la captura de
            // Paso de Cacería el primer jxc del combate lleva {370:1, 373:1, 32469:1}, y en la
            // base esos tres son exactamente los que tienen InitialCooldown a uno.
            // En el equipo que sea, por lo mismo: en un desafio quien mira puede estar en el rojo y
            // se quedaba sin sus esperas iniciales.
            var yoMismo = fight.Buscar(me);
            if (yoMismo != null)
            {
                foreach (var (hechizo, _) in spells)
                {
                    int espera = LimitesDe(hechizo, GameState.CharacterLevel).EsperaInicial;
                    if (espera > 0) yoMismo.Recarga[hechizo] = espera;
                }
            }

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxc,
                Network.FightProtocol.BuildCooldowns(me, RecargasDe(yoMismo))));

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(me, Network.FightProtocol.OpeningSequence)));

            // Las fichas completas de todos. Aquí es donde llegan la vida, el nivel y las
            // resistencias que en la colocación viajaban vacías.
            // Cada uno con SU cara y SU identidad, y bicho sólo el que de verdad lo sea.
            //
            // Aquí estaban las dos mitades de lo que se veía al empezar un desafío. El equipo azul
            // se construía con «character» -- la ficha de quien recibe -- para TODOS sus miembros,
            // así que al compañero se le pintaba con la cara de uno mismo. Y el equipo rojo se
            // anunciaba entero como monstruo, con identidad de monstruo e id cero: eso es lo que
            // convertía a la persona de enfrente en una interrogación en cuanto arrancaba el
            // combate, después de haberse visto bien durante la colocación.
            // In PLAY ORDER, the same order as the jzu: the real fight-start jxb lists the first
            // player first, and the client indexes its carousel against that.
            var everyone = new List<Network.Pb>();
            var listados = new HashSet<long>();
            foreach (var fighter in fight.TurnOrder)
            {
                if (fighter == null || !listados.Add(fighter.Id)) continue;
                everyone.Add(BloqueDe(fight, fighter));
            }
            foreach (var fighter in TodosLosCombatientes(fight))
            {
                if (fighter == null || !listados.Add(fighter.Id)) continue;
                everyone.Add(BloqueDe(fight, fighter));
            }

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxb,
                Network.FightProtocol.BuildAllFighters(everyone)));

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), me,
                                                       Network.FightProtocol.OpeningSequence)));

            Program.LogDebug($"[Combat] Début du combat #{fight.FightId} : " +
                             $"{everyone.Count} combattants, premier {fight.CurrentFighter?.Id}.");
        }

        private const int FirstRound = 1;


        /// <summary>
        /// "Confírmame" (jxh). El servidor lo manda antes de cada turno y se queda esperando el jwz
        /// del cliente; hasta que no llega, el turno no empieza.
        /// </summary>
        /// <param name="deQuien">
        /// Whose id it carries: the fighter whose turn has just ENDED, not the one about to
        /// play. Measured over 77 captures: 1,409 of the 1,471 jxh name the fighter of the jyt
        /// before them, and the rest are the first of a fight -- where there is nobody ending
        /// and it names the first to play -- or the last, with no turn behind. The client
        /// answers with the jti of the closing sequences and then the jwz.
        /// </param>
        private static async Task AskToConfirmAsync(NetworkStream stream, FightInstance fight,
                                                    long deQuien = 0)
        {
            var next = fight.CurrentFighter;
            if (next == null) return;

            // La pregunta va a los dos, para que los dos clientes sepan que empieza un turno. De
            // las dos respuestas, sólo la primera hace el trabajo: ver ConfirmAsync.
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jxh,
                Network.FightProtocol.BuildConfirmTurn(deQuien != 0 ? deQuien : next.Id)));

            VigilarLaConfirmacion(stream, fight);
        }

        /// <summary>
        /// If no client answers the jxh in time, the server opens the turn itself (D1b-111).
        /// </summary>
        /// <remarks>
        /// The client only sends its jwz once everything before it has played on screen; one that gets
        /// stuck on the way never sends it. Then nothing moved again: the turn timer had been stopped by
        /// the pass, no other was running, and the fight stayed frozen until a staff .annuler -- the
        /// Mémoire d'Orukam, round 3, three times in a row (D1a-82). The real server does not wait for a
        /// slow player forever. Same fight, same turn, still waiting after the delay: confirmed here,
        /// through the same lock as the client's messages and the turn timer.
        /// </remarks>
        private static void VigilarLaConfirmacion(NetworkStream stream, FightInstance fight)
        {
            int segundos = Ajouts.Combat.AttenteDuTour.DelaiSecondes;
            var quien = fight.CurrentFighter;
            if (segundos <= 0 || quien == null) return;

            long deQueCombate = fight.FightId;
            int ronda = fight.RoundNumber;
            int puesto = fight.CurrentTurnIndex;
            long deQuien = quien.Id;

            _ = Task.Run(async () =>
            {
                await Task.Delay(segundos * 1000);
                if (!SigueEsperando(fight, deQueCombate, ronda, puesto, deQuien)) return;

                var turno = MiTurno();
                await turno.WaitAsync();
                try
                {
                    var ahora = GetCurrentFight();
                    if (ahora != fight || !SigueEsperando(fight, deQueCombate, ronda, puesto, deQuien)) return;
                    Program.LogDebug($"[Combat] Combat #{deQueCombate} : le jeu n'a pas confirmé le tour de {deQuien} " +
                                     $"(ronde {ronda}) en {segundos} s ; le serveur l'ouvre lui-même.");
                    await ConfirmAsync(stream);
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Combat] L'attente de la confirmation du tour a planté : {ex.Message}");
                }
                finally
                {
                    turno.Release();
                }
            });
        }

        /// <summary>The same fight, the same turn, and still nobody has confirmed it.</summary>
        internal static bool SigueEsperando(FightInstance fight, long combate, int ronda, int puesto, long quien)
            => fight.FightId == combate
               && fight.State == Astresang.World.Fights.FightState.Ongoing
               && fight.RoundNumber == ronda && fight.CurrentTurnIndex == puesto
               && fight.CurrentFighter?.Id == quien
               && fight.TurnAwaitingConfirmation;

        /// <summary>
        /// El cliente ha confirmado (jwz). Ahora sí se le da el turno al que toca.
        /// </summary>
        /// <summary>
        /// El reloj del turno del jugador, y el candado que evita que escriba encima de nadie.
        ///
        /// El turno no se acababa NUNCA: el cliente pinta la cuenta atrás que le dice el jzc, llega
        /// a cero y sigue restando en negativo, porque del lado del servidor no había quien le
        /// quitara el turno. Temporizador sí había —StartTurnTimer—, pero colgaba de un manejador
        /// que no llama nadie, del combate de la 3.6.4.3, y encima mandaba opcodes que en esta
        /// versión no existen.
        ///
        /// El plazo es el MISMO que viaja en el jzc, no una constante aparte: había una de 300
        /// décimas conviviendo con las 400 que se mandan de verdad, y habría cortado el turno diez
        /// segundos antes de lo que el cliente enseña.
        ///
        /// Lo delicado es que esto escribe en el socket desde otro hilo. NetworkMessage parte cada
        /// trama en DOS escrituras —primero la longitud, luego el cuerpo— y sin candado, así que dos
        /// escritores no se entrelazan mensaje con mensaje, sino la longitud de uno con el cuerpo de
        /// otro, y el cliente pierde la sincronía del flujo para siempre. Por eso el reloj y todo lo
        /// que llega del cliente pasan por el mismo candado: mientras uno escribe su ráfaga, el
        /// otro espera.
        /// </summary>
        /// <summary>
        /// El turno de la sesión que esté atendiendo ahora mismo.
        ///
        /// Se PIDE una vez y se guarda en una variable en cada sitio que lo usa, nunca se llama
        /// dos veces. Si se llamara para pedirlo y otra vez para soltarlo, el segundo podría
        /// resolverse a otra sesión —el contexto es un AsyncLocal— y se soltaría un candado que
        /// no se tiene mientras el propio se queda cerrado para siempre.
        /// </summary>
        private static System.Threading.SemaphoreSlim MiTurno()
            => Network.SessionContext.Current.UnoCadaVez;

        /// <summary>
        /// Parar el reloj de turno de UN combate.
        ///
        /// Era un CancellationTokenSource estático, uno para todo el servidor, así que el segundo
        /// jugador que empezara turno le cancelaba el reloj al primero: sólo el último tenía corte
        /// de turno y a los demás, si se iban del teclado, el combate no les avanzaba nunca. La
        /// pieza correcta ya existía sin usar —FightInstance.TurnTimerCts— y sólo la tocaba código
        /// muerto de la versión anterior.
        /// </summary>
        private static void PararElReloj(FightInstance? fight) => fight?.CancelTurnTimer();

        private static void ArrancarElReloj(NetworkStream stream, FightInstance fight,
                                            Fighter quien, int decimas)
        {
            PararElReloj(fight);

            // Al monstruo no se le pone reloj: juega solo y cede el turno él mismo. A summon a
            // player is playing gets one, like the player: 150 tenths in the captures.
            if ((quien.IsMonster && Dueno(fight, quien) == null) || decimas <= 0) return;

            var reloj = new System.Threading.CancellationTokenSource();
            fight.TurnTimerCts = reloj;

            long deQuien = quien.Id;
            long deQueCombate = fight.FightId;
            int ronda = fight.RoundNumber;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(decimas * 100, reloj.Token);
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }

                var turno = MiTurno();
                await turno.WaitAsync();
                try
                {
                    // Puede haber cambiado todo mientras esperaba: que el combate se acabara, que
                    // el turno ya sea de otro, o que estemos en otra ronda.
                    var ahora = GetCurrentFight();
                    if (ahora == null || ahora.FightId != deQueCombate) return;
                    if (ahora.State != Astresang.World.Fights.FightState.Ongoing) return;
                    if (ahora.CurrentFighter?.Id != deQuien || fight.RoundNumber != ronda) return;

                    Program.LogDebug($"[Combat] Temps écoulé pour {deQuien} ; son tour passe.");
                    await PassTurnAsync(stream);
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Combat] L'horloge du tour a planté : {ex.Message}");
                }
                finally
                {
                    turno.Release();
                }
            });
        }

        public static async Task ConfirmAsync(NetworkStream stream)
        {
            var fight = GetCurrentFight();
            if (fight == null || fight.State != Astresang.World.Fights.FightState.Ongoing) return;

            var fighter = fight.CurrentFighter;
            if (fighter == null) return;

            // En un desafio contestan los dos clientes y el trabajo de abrir el turno es uno solo.
            // Al segundo jwz se le deja marchar sin hacer nada: si no, los invocados vencidos se
            // deshacen dos veces y los puntos se devuelven dos veces.
            if (!fight.AtenderElTurnoUnaVez(fight.RoundNumber, fight.CurrentTurnIndex)) return;

            FightEvents.AvisarEmpiezaTurno(fight, fighter);

            int duration = fighter.EsInvocado
                ? Network.FightProtocol.SummonTurnDeciseconds
                : fighter.IsMonster && !fighter.EsCompagnon   // D1b-289 : le compagnon a le temps d'un joueur (supposé)
                    ? Network.FightProtocol.MonsterTurnDeciseconds
                    : Network.FightProtocol.PlayerTurnDeciseconds;
            var (duracionSuya, gastadas) = DuracionDelTurno(fighter, fight.RoundNumber, duration);
            if (duracionSuya != duration)
            {
                Program.LogDebug($"[Combat] Le tour de {fighter.Id} dure {duracionSuya} dixièmes de seconde au lieu de " +
                                 $"{duration} : effets de durée de tour.");
                duration = duracionSuya;
            }
            foreach (var gastada in gastadas)
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jya,
                    Network.FightProtocol.BuildBuffGone(fighter.Id, gastada.Numero)));
            }

            // A turn of his, or of a summon he drives, for the per-turn averages of the end.
            if (!fighter.IsMonster || Dueno(fight, fighter) != null)
            {
                var suyas = StatisticsBehind(fight, fighter);
                if (suyas != null) suyas.TurnsPlayed++;
            }

            // A los dos. Es lo que enciende el reloj del turno, y como salia solo por el socket de
            // quien confirmaba, el otro se quedaba con el combate empezado y sin cuenta atras.
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jzc,
                Network.FightProtocol.BuildTurnStart(fighter.Id, duration,
                                                     fight.CurrentTurnIndex, fight.RoundNumber)));
            fight.LastAnnouncedTurn = new FightInstance.AnnouncedTurn(
                fighter.Id, fight.CurrentTurnIndex, fight.RoundNumber, duration, DateTime.UtcNow);

            // A summon whose time is up dies here too, at its owner's turn of that round -- in
            // the capture the beacon comes out in round 28 and her death arrives at the start
            // of the player's turn in the 30 -- through the waiting row of the 141 her own
            // spell hung on her, in ApplyDuePendingAsync below. It used to be a hand-measured
            // table and a bare jwe 103 outside any sequence, which the 3.6.10.10 client does
            // not apply: the beacon died on the server and stayed on the screen, and her cell
            // could not be aimed at.

            // A new turn: what everybody has taken in the last one no longer counts for a 2020.
            foreach (var cualquiera in fight.Azul.Concat(fight.Rojo)) cualquiera.DanoRecibidoEnElTurno = 0;

            // Delayed one-shot heals, before the ordinary expiry sweep can remove their temporary
            // panel entry.
            //
            // "At the start of their round" would be the tidy sentence and it is not what happens:
            // this runs from ConfirmAsync, which fires at the start of EVERY fighter's turn, and
            // the heal activates on the first of those where round >= EmpiezaEnRonda. So it lands
            // on whichever turn happens to open the round -- which can be an enemy's. It matches
            // how the rest of the delayed effects here already behave, and there is no capture of
            // a delayed heal to say whether Ankama does the same.
            await ApplyDelayedHealingAsync(stream, fight);

            // And the rest of what was waiting for this turn of its caster's: kills, markers, points.
            await ApplyDuePendingAsync(stream, fight);
            if (fight.State != Astresang.World.Fights.FightState.Ongoing) return;

            // Se caen los embrujos cumplidos antes de devolver los puntos, para que lo que se
            // devuelva sea lo que de verdad toca esta ronda. Y de cada uno hay que avisar con su
            // jya, que es como el cliente los quita del panel: por su número, uno a uno.
            // TODOS los embrujos, no sólo los del que juega: los que el jugador le puso a un pío
            // se caen igual, y hasta ahora sólo se barría al que le empezaba el turno.
            //
            // But only the rows whose CASTER is the one starting his turn: that is when the real
            // server drops them, not at the first turn of the round. It matters whenever the
            // caster is not first in the order: a "-2 PA" put on a monster that plays before
            // its caster fell at the monster's turn start, before it could cost him a thing.
            // The rows of a summon fall at the summon's turn; those of one that never plays
            // -- a bomb -- at its owner's; and those of a caster no longer in the fight, at
            // anybody's, as before. Measured on the rounds a monster opens: thirteen rows of
            // the player fall at his own turn against one at the monster's, and fifty-seven
            // rows of summons at the summon's.
            var caducados = new List<(Fighter Quien, Astresang.World.Fights.Buff Caido)>();
            foreach (var quien in TodosLosCombatientes(fight))
            {
                foreach (var caido in quien.Buffs.Barrer(fight.RoundNumber, embrujo => LeTocaCaer(fight, fighter, embrujo)
                             && !Managers.Parcours.EtatTenu(quien.MonsterId, embrujo.Estado)))
                {
                    caducados.Add((quien, caido));
                }
            }

            if (caducados.Count > 0)
            {
                // Y envueltos en su secuencia. Los avisos iban sueltos, a pelo, y el cliente de
                // la 3.6.10.10 sólo aplica lo que le llega dentro de un jto abierto —es lo que
                // acusa luego con su jti—, así que se los estaba comiendo: el embrujo se caía en
                // el servidor y se quedaba pintado para siempre en el panel. Medido sobre las
                // capturas: 5.091 de los 5.098 jya reales van dentro de una secuencia; de los
                // nuestros, ninguno.
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                    Network.FightProtocol.BuildSequenceStart(fighter.Id,
                                                             Network.FightProtocol.ActionSequence)));

                foreach (var (quien, caido) in caducados)
                {
                    // Si el embrujo tocaba el ALCANCE de un hechizo, primero se le retira el
                    // modificador. El hnk es eso: la retirada. No es la declaración que acompaña
                    // al hnd, que es como se implementó primero y por lo que dar alcance no servía
                    // de nada —se ponía y se quitaba en la misma ráfaga—. Medido con reloj sobre
                    // «ocra-disparos lejanos»: al lanzar van 68 hnd y CERO hnk; al caducar van 68
                    // hnk y CERO hnd. Y en «ocra-tiro de repliegue» los 60 hnk viven solos, justo
                    // delante de los 61 jya.
                    if (caido.HechizoAfectado != 0 &&
                        (caido.Sobre == Astresang.World.Fights.SpellAspect.AlcanceMinimo ||
                         caido.Sobre == Astresang.World.Fights.SpellAspect.AlcanceMaximo))
                    {
                        int modificador = caido.Sobre == Astresang.World.Fights.SpellAspect.AlcanceMinimo
                            ? Network.FightProtocol.SpellMinRange
                            : Network.FightProtocol.SpellMaxRange;
                        await ATodosAsync(fight, ConnectionProtocol.Push(Op.Hnk,
                            Network.FightProtocol.BuildSpellModifierDeclared(
                                quien.Id, modificador, caido.HechizoAfectado)));
                    }

                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jya,
                        Network.FightProtocol.BuildBuffGone(quien.Id, caido.Numero)));

                    if (caido.Apariencia != 0)
                    {
                        await AnnounceAppearanceAsync(stream, quien,
                            quien.Buffs.AparienciaEn(fight.RoundNumber));
                    }

                    // A vitality row moved the maximum when it went on; it moves back. Life lent to a row
                    // (1048 with a duration, Pinsecte) comes back by the same door, which refreshes it here.
                    if (Managers.VidaDeLosEmbrujos.Devolver(quien, new[] { caido }, out int prestadaDevuelta) > 0
                        && Managers.VidaDeLosEmbrujos.GuardaVidaPrestada(caido))
                    {
                        await DentroDeUnaSecuenciaAsync(fight, quien, () => AnunciarLaVidaDevueltaAsync(fight, quien, prestadaDevuelta));
                        await RefrescarLaVidaAsync(stream, fight, quien, quien);
                    }

                    // A shield row gone means the points are gone: the fighter drops them by the
                    // round, and the sheet says so.
                    if (caido.EffectId == Managers.EffectEngine.ShieldPanelEffect)
                    {
                        quien.CaducarElEscudo(fight.RoundNumber);
                        await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                            Network.FightProtocol.BuildSequenceStart(quien.Id, Network.FightProtocol.SheetSequence)));
                        await FichaATodosAsync(fight, quien.Id,
                            Refresco(quien, Managers.EffectEngine.ShieldCharacteristic, fight.RoundNumber));
                        await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                            Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), quien.Id,
                                                                   Network.FightProtocol.SheetSequence)));
                    }

                    // Y AQUÍ ESTABA EL AGUJERO: se borraba la fila del panel y no se devolvía la
                    // característica.
                    //
                    // El motor caduca el embrujo bien —Buffs.Barrer lo saca y ValorDeFicha ya
                    // devuelve el número bueno— pero ese número no salía por el cable, así que el
                    // cliente se quedaba con el último que recibió: +250 de potencia y -3 de
                    // alcance clavados, con el panel de embrujos vacío. Y sobrevivía a los
                    // combates, porque nadie se lo corregía nunca.
                    //
                    // El servidor real manda la ficha detrás de CADA jya. Medido en
                    // «ocra-tiros potentes», tramas #205 a #222, con este mismo hechizo:
                    //     jya 289 -> jxw característica 19 (alcance) de vuelta a cero
                    //     jya 290 -> jxw característica 25 (potencia)
                    //     jya 291 -> jxw característica 84 (daño de empuje)
                    //     jya 292 -> jxw característica 18 (% de crítico)
                    // El patrón se repite en 787 fichas restauradas de las carpetas Ocra y Combate.
                    //
                    // Los PA y los PM no van por aquí: ésos se devuelven como puntos, que es lo
                    // que hace GivePointsBackAsync justo debajo.
                    if (caido.Caracteristica != 0 &&
                        caido.Caracteristica != ActionPointsCharacteristic &&
                        caido.Caracteristica != MovementPointsCharacteristic)
                    {
                        await FichaATodosAsync(fight, quien.Id,
                            Refresco(quien, caido.Caracteristica, fight.RoundNumber));
                    }
                }

                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                    Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), fighter.Id,
                                                           Network.FightProtocol.ActionSequence)));

                Program.LogDebug($"[Combat] {caducados.Count} envoûtement(s) prennent fin : " +
                                 string.Join(", ", caducados.ConvertAll(c => $"{c.Caido.Numero} de {c.Quien.Id}")));

                // A state that fell with its row sets off what waits on it going (EOFF<n>), as
                // when a spell takes it away: Protozorror, Tal Kasha and their kind turn on it.
                var yaSalto = new HashSet<(long, int)>();
                foreach (var (quien, caido) in caducados)
                {
                    // A 952 that ran out, and the state it held off is effective again. D1a-26.
                    if (caido.Estado != 0 && caido.EffectId == Astresang.World.Combat.EffectSupport.DisableState
                        && quien.Buffs.TieneEstado(caido.Estado))
                    {
                        await DispararAsync(stream, fight, quien, Managers.EffectEngine.AlActivarseElEstado(caido.Estado));
                        continue;
                    }
                    if (caido.Estado == 0 || caido.EffectId != Astresang.World.Combat.EffectSupport.AddState) continue;
                    if (quien.Buffs.TieneEstado(caido.Estado) || !yaSalto.Add((quien.Id, caido.Estado))) continue;
                    await DispararAsync(stream, fight, quien, Managers.EffectEngine.AlQuitarseElEstado(caido.Estado));
                }
            }

            // Étape D1b-233o : an invisibility (150) that ran out shows him again.
            await AnunciarLaInvisibilidadAsync(fight);

            fighter.StartTurn(fight.RoundNumber);

            // Where this turn starts, for effect 1099; and no "end the turn" left over from
            // somebody else's -- a monster's 1031 used to end the next player's turn at his
            // first cast.
            fighter.CasillaAlEmpezarTurno = fighter.CellId;
            if (fighter.CasillaAlEmpezarCombate < 0) fighter.CasillaAlEmpezarCombate = fighter.CellId;
            fight.EndTurnRequested = false;

            // And the wall can stop anybody again: the once-only limit is PER TURN, and in the
            // capture it is seen resetting at every jzc.
            fight.WallHitThisTurn.Clear();

            // Lo que hubiera puesto en el suelo bajo sus pies. Va antes de devolverle los puntos
            // porque un glifo que quita PA o PM tiene que morder sobre los del turno que empieza,
            // no sobre los del anterior.
            // Without firing the newborn ones: whoever is starting the turn eats them anyway on
            // the line below, and with the 307 that belongs to them instead of the 306.
            await ReconciliarLosMurosAsync(stream, fight, fireOnBirth: false);
            await QuitarLosGlifosCaducadosAsync(fight, fighter);
            if (fight.Portails.Count > 0)
                await DentroDeUnaSecuenciaAsync(fight, fighter, () => ActualiserLesPortailsAsync(fight, fighter));
            await DispararLosGlifosAsync(stream, fight, fighter, alPisar: false);

            // AND IF IT KILLED HIM, THE TURN STILL HAS TO MOVE ON. This returned bare, and a
            // bare return from here leaves the fight dead in the water: nobody starts the clock,
            // nobody sends "your turn", and for a monster MonsterTurnAsync never runs either, so
            // there is nothing left that could ever end the turn. Measured in the log --
            // "-2 empieza el turno en el glifo 12 [...] 78 de dano [...] -2 se queda sin vida" and
            // then not one more line for a minute, until the player gave up and quit.
            //
            // Same trap as the beacon two hundred lines below: the way out of a turn is
            // PassTurnAsync, and it has to be taken explicitly.
            if (!fighter.IsAlive)
            {
                Program.LogDebug($"[Combat] {fighter.Id} meurt au début de son tour ; " +
                                 $"son tour passe.");
                if (!await CheckFightOverAsync(stream, fight)) await PassTurnAsync(stream);
                return;
            }

            await GivePointsBackAsync(stream, fight, fighter);

            // The sheets for expired buffs, and then the ones that give AP/MP back, can leave the
            // client holding an old characteristic 97 -- and the server has given no life back at
            // all. Closing the handover with the authoritative value keeps the bar pinned to
            // CurrentHP.
            await RefrescarLaVidaAsync(stream, fight, fighter, fighter);

            // De donde sale y con cuantos PM: es lo que hace falta para juzgar al acabar los retos
            // de posicion y el de gastar exactamente un PM. Va DESPUES de devolver los puntos.
            ChallengeWatcher.TurnStarted(fight, fighter);
            await ChallengeWatcher.EnemyTurnStartedAsync(stream, fight, fighter);
            await ChallengeWatcher.AllyTurnStartedAsync(stream, fight, fighter);

            // His copies, if any, go before anything else of his turn: jto 6, the switch back
            // to visible, one 1029 each, jwi -- right behind the jzc in the capture.
            await DesvanecerLasIlusionesAsync(stream, fight, fighter);

            // Y ahora las actitudes de "principio de turno": aquí es donde el Dofus Ocre mira si le
            // han pegado desde su turno anterior.
            await ActitudesAsync(stream, fight, fighter, Managers.EffectEngine.AlEmpezarElTurno);
            await EngancheAsync(stream, fight, fighter, Managers.EffectEngine.AlEmpezarElTurno);
            fighter.LeHanPegado = false;

            // Killed by what he holds at turn start, a poison: the same trap as the glyph above,
            // his turn opened on a corpse and the fight went on until the clock ran out. D1a-26.
            if (!fighter.IsAlive)
            {
                Program.LogDebug($"[Combat] {fighter.Id} meurt de ses effets au début de son tour ; son tour passe.");
                if (!await CheckFightOverAsync(stream, fight)) await PassTurnAsync(stream);
                return;
            }

            // The two combos the Tymador hands his bombs each turn are no longer dealt here:
            // they are what his class passive does at turn start -- 20488, "La Astucia del
            // Tymador": 20683 for the state that doubles his walls, then 20577 whose two 792
            // climb the ladder on every bomb of his -- and the passive is an attitude of his
            // like any other since ClassPassives. Dealt here on top, every bomb climbed four.

            // El "ya puedes jugar" sólo va si el que juega es de los que maneja este cliente. En el
            // turno de un monstruo ese paso no existe.
            //
            // A summon's turn is its owner's to play: the jyj goes to his socket and to nobody
            // else. Measured on the Osamodas capture, where every jzc of an animal is followed
            // by a jyj and then by the owner's jrw and jwh.
            // A summon with nothing to play -- a beacon -- has no owner to hand the turn to:
            // no jyj, and the turn goes on below.
            await PrendreLeControleAsync(fight, fighter);
            var owner = fighter.PlaysOnItsOwn ? null : Dueno(fight, fighter);
            // Un monstre piloté par un joueur (le percepteur, par son premier défenseur : D1b-74) :
            // sa barre de sorts et le « à toi » vont au pilote, comme pour une invocation à lui.
            var pilote = await DonnerLaMainAuPiloteAsync(fight, fighter);
            if (pilote != null) owner = pilote;
            if (!fighter.IsMonster)
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jyj,
                    Network.FightProtocol.BuildYourTurn()));
            }
            else if (owner != null)
            {
                await owner.SendAsync(ConnectionProtocol.Push(Op.Jyj,
                    Network.FightProtocol.BuildYourTurn()));
            }

            Program.LogDebug($"[Combat] Tour de {fighter.Id} ({(fighter.IsMonster ? "monstre" : "joueur")}), " +
                             $"{duration} dixièmes de seconde, place {fight.CurrentTurnIndex}.");

            // Y el reloj, con la MISMA duración que se le acaba de decir al cliente.
            ArrancarElReloj(stream, fight, fighter, duration);

            // El monstruo juega solo: no hay nadie que pulse por él. And a summon with nothing
            // to play hands the turn on at once: what its own spell does at turn start has gone
            // out above, and the monsters' wits find no step and no spell -- the beacon's
            // capture, jzc, its cast, jyt, jxh, a quarter of a second. A summon that CAN act is
            // its owner's to play by hand, always; an AI for it would be an option the player
            // switches on, and nothing of that is measured.
            // "Turno cancelado" (140): a live row of it and this turn is lost, handed on at once.
            if (fighter.Buffs.Puestos.Any(b => b.EffectId == Managers.EffectEngine.TurnoCancelado
                                               && b.Vivo(fight.RoundNumber) && !b.Pendiente))
            {
                Program.LogDebug($"[Combat] {fighter.Id} perd son tour : tour annulé.");
                await PassTurnAsync(stream);
                return;
            }

            // A monster's summon plays itself, as its summoner does: nobody's client plays it.
            // Handed on at once before, whatever it could do.
            bool deUnMonstruo = fighter.EsInvocado && fight.Buscar(fighter.Invocador) is { IsMonster: true };
            if (pilote == null && fighter.IsMonster && (!fighter.EsInvocado || fighter.PlaysOnItsOwn || deUnMonstruo))
            {
                await MonsterTurnAsync(stream, fight, fighter);
            }
            else if ((fighter.EsInvocado || pilote != null) && owner != null)
            {
                // Played by its owner, from his client: the clock is running and his jrw, jwh
                // and jxy come in as for himself. Nothing to do here until they do.
            }
            else if (fighter.EsInvocado)
            {
                // Y una baliza cede el turno EN EL ACTO: lo suyo ya lo ha hecho su hechizo en las
                // actitudes de principio de turno y no tiene nada más que jugar.
                //
                // Aquí se colgaba el combate. Esto llamaba a EndTurnAsync, que es la generación
                // VIEJA de paquetes —jwk, jwu, juu— y el cliente de la 3.6.10.10 no la entiende:
                // el turno de la baliza no acababa nunca, el jugador tampoco podía pasarlo y no
                // quedaba más que abandonar la pelea. El paso de turno bueno es PassTurnAsync, el
                // mismo que usan los monstruos.
                await PassTurnAsync(stream);
            }
        }

        /// <summary>
        /// Announces delayed heals activated by the effect engine and removes their temporary buff
        /// entry from the client. The engine has already capped and applied HP before this method
        /// writes any packet.
        /// </summary>
        private static async Task ApplyDelayedHealingAsync(NetworkStream stream, FightInstance fight)
        {
            var due = Managers.EffectEngine.ActivateDelayedHealing(fight, fight.RoundNumber);
            if (due.Count == 0) return;

            long sequenceOwner = fight.CurrentFighter?.Id ?? 0;
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(
                    sequenceOwner, Network.FightProtocol.ActionSequence)));

            foreach (var result in due)
            {
                var caster = fight.Buscar(result.CasterId);
                long sourceId = caster?.Id ?? result.CasterId;

                if (result.Healed > 0)
                {
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildHeal(sourceId, result.Healed, result.Target.Id)));
                    AnotarLaCura(fight, caster, result.Target, result.Healed);
                    if (caster != null)
                    {
                        await ChallengeWatcher.HealedAsync(stream, fight, caster, result.Target);
                    }
                    await RefrescarLaVidaAsync(stream, fight, result.Target, caster);
                }

                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jya,
                    Network.FightProtocol.BuildBuffGone(result.Target.Id, result.Buff.Numero)));
                Program.LogDebug($"[Combat] Soin différé de {sourceId} sur {result.Target.Id} : " +
                                 $"{result.Healed} PV à la ronde {fight.RoundNumber}.");
            }

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(
                    fight.SiguienteAccion(), sequenceOwner, Network.FightProtocol.ActionSequence)));
        }

        /// <summary>
        /// The waiting rows whose round has come, at the first turn of that round: the kill of a
        /// beacon goes out as a death, the script marker as its jwe, a +1 MP as a live row that
        /// names the waiting one, and then every waiting row falls with its jya. The order and
        /// the frames are those of the Baliza de Supervivencia and Paso de Cacería captures.
        /// </summary>
        private static async Task ApplyDuePendingAsync(NetworkStream stream, FightInstance fight)
        {
            // At the turn of whoever put it, as the sweep of the expired rows does, not at the round's first
            // turn: the Lévitrof's mark killed before the marked one had a turn to hit it (D1b-120).
            var empieza = fight.CurrentFighter;
            var due = Managers.EffectEngine.ActivateDuePending(fight, fight.RoundNumber,
                empieza == null ? null : esperando => LeTocaCaer(fight, empieza, esperando));
            if (due.Count == 0) return;

            long sequenceOwner = fight.CurrentFighter?.Id ?? 0;
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(sequenceOwner, Network.FightProtocol.ActionSequence)));

            foreach (var result in due)
            {
                var caster = fight.Buscar(result.CasterId) ?? result.Target;
                var waiting = result.Waiting;

                if (result.Kills)
                {
                    if (!result.Target.IsAlive) continue;
                    Program.LogDebug($"[Combat] Échéance : {caster.Id} foudroie {result.Target.Id} " +
                                     $"avec le sort {waiting.HechizoOrigen} à la ronde {fight.RoundNumber}.");
                    await UnGolpeAsync(stream, fight, caster, waiting.HechizoOrigen,
                                       new Managers.SpellEffect { EffectId = waiting.EffectId, EffectUid = waiting.EffectUid },
                                       0, result.Target, 0, 0, false, 0, fulmina: true);
                }
                else if (result.Replaces)
                {
                    // The delayed 405 (D1b-233, lot l): kill, then the creature of the die, at the grade of
                    // its side, on the cell the dead one leaves, as the immediate 405 does in AplicarEfectos.
                    if (!result.Target.IsAlive) continue;
                    int dondeEstaba = result.Target.CellId;
                    Program.LogDebug($"[Combat] Échéance : {caster.Id} remplace {result.Target.Id} par {waiting.Dado} " +
                                     $"avec le sort {waiting.HechizoOrigen} à la ronde {fight.RoundNumber}.");
                    await UnGolpeAsync(stream, fight, caster, waiting.HechizoOrigen,
                                       new Managers.SpellEffect { EffectId = waiting.EffectId, EffectUid = waiting.EffectUid },
                                       0, result.Target, 0, 0, false, 0, fulmina: true);
                    if (waiting.Dado > 0)
                    {
                        var reemplazo = await InvocarAsync(stream, fight, caster, waiting.Dado, Math.Max(1, waiting.Cara),
                                                           dondeEstaba, waiting.EffectId);
                        await AplicarLoDelInvocadoAsync(stream, fight, caster, waiting.HechizoOrigen, waiting.NivelOrigen, reemplazo);
                    }
                }
                else if (result.Quitados != null)
                {
                    foreach (var quitado in result.Quitados)
                    {
                        await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jya,
                            Network.FightProtocol.BuildBuffGone(result.Target.Id, quitado.Numero)));
                    }
                    // Whichever way a vitality row falls, the life it moved goes back (D1a-59).
                    if (Managers.VidaDeLosEmbrujos.Devolver(result.Target, result.Quitados, out int devueltaAlQuitar) > 0)
                    {
                        await AnunciarLaVidaDevueltaAsync(fight, result.Target, devueltaAlQuitar);
                        await RefrescarLaVidaAsync(stream, fight, result.Target, caster);
                    }
                    if (waiting.EffectId == Astresang.World.Combat.EffectSupport.RemoveRankEffects)
                        await TrasQuitarElRangoAsync(stream, fight, result.Target, result.Quitados);
                }
                else if (result.Casts)
                {
                    if (!result.Target.IsAlive) continue;
                    Program.LogDebug($"[Combat] Échéance : {caster.Id} lance {waiting.Dado} " +
                                     $"(grade {Math.Max(1, waiting.Cara)}) sur {result.Target.Id}, du sort " +
                                     $"{waiting.HechizoOrigen}, à la ronde {fight.RoundNumber}.");
                    if (Managers.PlayerSpells.Contains(waiting.Dado))
                    {
                        await AplicarEfectosAsync(stream, fight, caster, waiting.Dado, Math.Max(1, waiting.Cara),
                                                  result.Target, Managers.EffectEngine.AlLanzar, result.Target.CellId);
                    }
                    else
                    {
                        await LanzarPorOrdenAsync(stream, fight, caster, waiting.Dado, Math.Max(1, waiting.Cara),
                                                  result.Target, result.Target.CellId, Managers.EffectEngine.AlLanzar,
                                                  Managers.EffectEngine.EfectosSorteados(waiting.Dado, Math.Max(1, waiting.Cara), false));
                    }
                }
                else if (result.Marks)
                {
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildScriptMarker(caster.Id, waiting.NivelOrigen, result.Target.CellId,
                                                                waiting.HechizoOrigen, waiting.Valor)));
                }
                else if (result.Live != null)
                {
                    var (categoria, boost) = DatabaseManager.EffectFamily(waiting.EffectId);
                    int familia = Network.FightProtocol.FamiliaDelEmbrujo(waiting.EffectId, categoria, boost);
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jxm,
                        Network.FightProtocol.BuildBuff(
                            result.Target.Id, caster.Id, result.Live.Numero, waiting.EffectId, waiting.EffectUid,
                            waiting.Valor, waiting.Dado, waiting.Cara, waiting.HechizoOrigen,
                            Managers.EffectEngine.Esperando, result.Live.CaducaEnRonda, waiting.Dispellable,
                            familia, waiting.NivelOrigen, critico: waiting.Critico, padre: waiting.Numero)));
                    Program.LogDebug($"[Combat] Échéance de l'envoûtement {waiting.Numero} sur {result.Target.Id} : " +
                                     $"effet {waiting.EffectId}" +
                                     (waiting.Caracteristica != 0 ? $", caractéristique {waiting.Caracteristica} {waiting.Cuanto:+#;-#;0}" : "") +
                                     $" comme le {result.Live.Numero}, jusqu'à la ronde {result.Live.CaducaEnRonda}.");
                }
            }

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), sequenceOwner,
                                                       Network.FightProtocol.ActionSequence)));

            // And the waiting rows fall, in their own sequence, whether what they waited for
            // happened or not: the beacon's 141 falls after her death in the capture.
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(sequenceOwner, Network.FightProtocol.TurnStartSequence)));
            foreach (var result in due)
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jya,
                    Network.FightProtocol.BuildBuffGone(result.Target.Id, result.Waiting.Numero)));
            }
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), sequenceOwner,
                                                       Network.FightProtocol.TurnStartSequence)));
        }

        /// <summary>
        /// Whether an expired row falls at THIS turn start: at its caster's, at its owner's when
        /// the caster is a summon that never plays, and at anybody's when the caster is gone
        /// or nobody in particular. See the sweep in ConfirmAsync for the measurement.
        /// </summary>
        private static bool LeTocaCaer(FightInstance fight, Fighter quienEmpieza, Astresang.World.Fights.Buff embrujo)
        {
            if (embrujo.Quien == 0 || embrujo.Quien == quienEmpieza.Id) return true;
            // Up to the first of its line who plays; with nobody left up there, at anybody's (D1b-120).
            var vistos = new HashSet<long>();
            var suTurno = fight.Buscar(embrujo.Quien);
            while (suTurno != null && suTurno.IsAlive && vistos.Add(suTurno.Id))
            {
                if (!suTurno.EsInvocado || suTurno.JuegaTurno) return suTurno.Id == quienEmpieza.Id;
                suTurno = fight.Buscar(suTurno.Invocador);
            }
            return true;
        }

        /// <summary>
        /// Los puntos de vuelta al empezar el turno.
        ///
        /// Sin esto, el que gastaba sus puntos se quedaba a cero para siempre: el servidor sí se
        /// los devolvía por dentro (Fighter.StartTurn) pero no se lo decía a nadie, y el cliente
        /// seguía pintando lo último que le llegó.
        ///
        /// Va envuelto como en la captura: un jto del 7 con las dos fichas dentro, primero los
        /// puntos de movimiento y luego los de acción, cada una en su jto/jwi del 3.
        ///
        /// Lo que NO se copia de la captura es el contenido. Allí las dos fichas van con el hueco
        /// vacío, porque ese servidor manda en ese bloque el MODIFICADOR del turno y vaciarlo
        /// equivale a "ya no le falta nada". Este emulador codifica otra cosa: mete el valor
        /// ABSOLUTO (ver BuildFighterSheet, que con cero escribe un f2 vacío y con número lo mete
        /// en f5). Copiando el hueco vacío tal cual, el cliente entendía cero y el turno empezaba
        /// con 0 PA y 0 PM. Así que aquí van los máximos, que es lo que esta codificación quiere
        /// decir.
        /// </summary>
        private static async Task GivePointsBackAsync(NetworkStream stream, FightInstance fight, Fighter fighter)
        {
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(fighter.Id,
                                                         Network.FightProtocol.TurnSequence)));

            foreach (var (characteristic, value) in new[]
                     {
                         (MovementPointsCharacteristic, (long)fighter.CurrentMP),
                         (ActionPointsCharacteristic, (long)fighter.CurrentAP),
                     })
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                    Network.FightProtocol.BuildSequenceStart(fighter.Id,
                                                             Network.FightProtocol.SheetSequence)));
                await FichaATodosAsync(fight, fighter.Id, (characteristic, value, 0L, 0L));
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                    Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), fighter.Id,
                                                           Network.FightProtocol.SheetSequence)));
            }

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), fighter.Id,
                                                       Network.FightProtocol.TurnSequence)));
        }

        /// <summary>
        /// Andar durante el combate (jrw).
        ///
        ///   servidor jto   abre la secuencia de andar
        ///            jsj   el camino entero, la orientación final y quién se mueve
        ///            jwe   f14 129, con los pasos gastados en negativo
        ///            jxw   la ficha con los puntos de movimiento que quedan
        ///            jwi   cierra, y el cliente lo acusa con un jti
        ///
        /// El cliente manda sólo las esquinas del camino; el jsj devuelve la ristra completa de
        /// casillas, que es lo que el cliente anima.
        /// </summary>
        public static async Task WalkAsync(NetworkStream stream, byte[] payload)
        {
            var fight = GetCurrentFight();
            if (fight == null || fight.State != Astresang.World.Fights.FightState.Ongoing) return;

            var walker = fight.CurrentFighter;
            if (walker == null || !JoueCeTour(fight, GameState.CharacterId)) return;

            var (_, corners, facing) = Network.FightProtocol.ReadMove(payload);
            if (corners.Count < 2) return;
            if (!Securite.Controles.Triches.Juger("Marche en combat",
                    Securite.Controles.ControleMarche.DepartEnCombat(walker.CellId, (int)corners[0]))) return;

            int destination = corners[corners.Count - 1];

            // En combate manda la lista de casillas de la ARENA, no la de paseo: el anillo de
            // fuera de un mapa de combate no se pisa aunque en el mapa normal sí se pise.
            var pisables = MapManager.GetFightWalkable(fight.MapId);
            if (pisables != null && !pisables.Contains(destination)) return;
            if (pisables == null && !MapManager.IsCellWalkable(fight.MapId, destination)) return;

            // Quién está por medio, para no atravesarlo ni acabar encima.
            var ocupadas = new HashSet<int>();
            foreach (var otro in fight.Azul) if (otro.IsAlive && otro != walker) ocupadas.Add(otro.CellId);
            foreach (var otro in fight.Rojo) if (otro.IsAlive && otro != walker) ocupadas.Add(otro.CellId);
            if (ocupadas.Contains(destination)) return;

            // El camino ENTERO, casilla a casilla.
            //
            // Aquí estaba lo de los puntos de movimiento infinitos. El cliente no manda el camino:
            // manda sólo los VÉRTICES, uno por cada cambio de dirección. Andar diez casillas en
            // línea recta son dos vértices, y aquí se cobraba «vértices menos uno», o sea UN punto
            // por diez casillas. Cruzarse el mapa costaba lo que costara girar.
            var enteras = new List<int>();
            for (int i = 0; i < corners.Count; i++) enteras.Add((int)corners[i]);
            var camino = Astresang.World.Maps.MapGeometry.ExpandPath(enteras, pisables, ocupadas);
            if (camino.Count < 2) return;

            int steps = camino.Count - 1;
            if (steps > walker.CurrentMP) return;
            steps = Portails.TronquerMarche(fight, walker, camino);

            int tour = fight.TurnSequence;
            var ordreAvant = fight.TurnOrder;
            int placeAvant = fight.CurrentTurnIndex;

            async Task MortEnMarchantAsync()
            {
                if (fight.State != FightState.Ongoing || fight.TurnSequence != tour) return;
                await PassTurnAsync(stream, fight, walker, ordreAvant, placeAvant);
            }

            // Leaving an enemy's side costs first, and may cut the walk short. D1a-26.
            if (walker.IsAlive)
            {
                camino = await PasarElPlacajeAsync(stream, fight, walker, camino);
                if (!walker.IsAlive)
                {
                    await MortEnMarchantAsync();
                    return;
                }
                if (camino.Count < 2) return;
                steps = camino.Count - 1;
            }

            var path = new List<long>();
            foreach (int celda in camino) path.Add(celda);

            walker.CurrentMP -= steps;
            // Por MoverA y no tocando CellId a pelo: así queda apuntado de dónde venía, que es
            // lo que necesita el efecto 1100 para deshacer el movimiento.
            walker.MoverA(camino[camino.Count - 1]);
            FightEvents.AvisarCamina(fight, walker, camino);
            destination = walker.CellId;
            CarriedFollows(fight, walker);

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(walker.Id,
                                                         Network.FightProtocol.WalkSequence)));

            await ATodosAsync(fight,
                ConnectionProtocol.BuildActorMoved(walker.Id, path, facing));

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildAction(walker.Id, Network.FightProtocol.Walked,
                                                  Network.FightProtocol.Spent(walker.Id, steps),
                                                  Network.FightProtocol.PointsDetail)));
            var pasos = StatisticsBehind(fight, walker);
            if (pasos != null) pasos.MovementPointsSpent += steps;

            await FichaATodosAsync(fight, walker.Id,
                (MovementPointsCharacteristic, (long)walker.CurrentMP, 0L, 0L));
            bool aTraverse = await SortieDeMarcheParPortailAsync(fight, walker);

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), walker.Id,
                                                       Network.FightProtocol.WalkSequence)));

            Program.LogDebug($"[Combat] Marche jusqu'à la case {destination} : {steps} pas, " +
                             $"il lui reste {walker.CurrentMP} PM.");
            if (aTraverse) await DispararLePassageAsync(stream, fight, walker);

            // Y lo que reaccione a andar, UNA VEZ POR CASILLA. El Centinela se come uno de alcance
            // y un dos por ciento de daños a distancia en cada paso, no en cada movimiento: andar
            // tres casillas de golpe cuesta tres, no uno.
            for (int paso = 0; paso < steps; paso++)
            {
                await EngancheAsync(stream, fight, walker, Managers.EffectEngine.AlAndar);
            }

            // Y lo que hubiera puesto en el suelo donde ha ido a parar. Va DESPUÉS de andar y de
            // los enganches: primero llega, y ya en su casilla nueva le salta lo que hubiera.
            //
            // The wall goes on its own because it charges PER CELL, not per move: the whole path
            // is walked again and every cell of it that belongs to a wall is charged.
            await WalkThroughTheWallsAsync(stream, fight, walker, camino);
            if (!walker.IsAlive)
            {
                // Walking into your own wall can now kill you, so this is a real way for a fight
                // to end, and it was ending nowhere: the check only ran after a cast, after a
                // monster turn and on quitting.
                await MortEnMarchantAsync();
                return;
            }

            await ReconciliarLosMurosAsync(stream, fight);
            await DispararLosGlifosAsync(stream, fight, walker, alPisar: true, skipWalls: true);
            if (!walker.IsAlive) await MortEnMarchantAsync();
        }

        /// <summary>
        /// Dispara lo que hay puesto en el suelo bajo un combatiente.
        /// </summary>
        /// <remarks>
        /// Un solo camino para las cuatro familias —glifo de aura, glifo de inicio de turno,
        /// trampa y runa—, porque lo único que las distingue es el momento, y el momento es este
        /// parámetro. Lo que hacen es siempre lo mismo: lanzar el hechizo que llevan dentro, con
        /// su grado, a nombre de quien lo puso.
        ///
        /// La trampa se gasta al dispararse; el glifo se queda hasta que caduque. Y se barre al
        /// final, no dentro del recorrido, porque disparar un glifo puede mover al que lo pisó y
        /// dejarlo encima de otro.
        /// </remarks>
        /// <summary>
        /// The glyphs whose time is up at this turn start go, each with its jwe 310: the ones of
        /// the fighter starting it once their round has come -- or of the summon of his that never
        /// plays -- and those of a caster who is gone. Not the bomb walls, which are the bombs'
        /// business (ReconciliarLosMurosAsync).
        /// </summary>
        private static async Task QuitarLosGlifosCaducadosAsync(FightInstance fight, Fighter quienEmpieza)
        {
            bool EsSuTiempo(Astresang.World.Fights.Glifo g)
            {
                if (g.Dueno == quienEmpieza.Id) return true;
                var dueno = fight.Buscar(g.Dueno);
                return dueno != null && dueno.EsInvocado && !dueno.JuegaTurno && dueno.Invocador == quienEmpieza.Id;
            }
            bool SinDueno(Astresang.World.Fights.Glifo g)
                => !Managers.BombWalls.IsWall(g) && fight.Buscar(g.Dueno) is not { IsAlive: true };

            var caidos = fight.QuitarLosGlifosCaducados(g => !Managers.BombWalls.IsWall(g) && EsSuTiempo(g), SinDueno);
            foreach (var caido in caidos)
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildGlyphGone(caido.Dueno, caido.Id)));
                Program.LogDebug($"[Combat] Fin du glyphe {caido.Id} de {caido.Dueno} au début du tour de {quienEmpieza.Id}.");
            }
        }

        /// <summary>The aura glyph effect: given while one stands in it.</summary>
        private const int GlifoDeAura = 1091;

        /// <summary>Whether a glyph is a monster's aura, whose gifts go with the one who leaves it.</summary>
        private static bool EsAuraDeMonstruo(Astresang.World.Fights.Glifo glifo)
            => glifo.Tipo == GlifoDeAura && !Managers.PlayerSpells.Contains(glifo.HechizoQueLoPuso);

        /// <summary>
        /// What a monster's aura gave a fighter goes when he is no longer on it: the rows of the
        /// aura's spell, and the states they held -- with their EOFF.
        /// </summary>
        private static async Task SalirDeLasAurasAsync(NetworkStream stream, FightInstance fight, Fighter quien)
        {
            foreach (var aura in fight.Glifos.Where(g => EsAuraDeMonstruo(g) && g.Dentro.Contains(quien.Id)
                                                         && !g.Cubre(quien.CellId)).ToList())
            {
                aura.Dentro.Remove(quien.Id);
                var quitados = quien.Buffs.QuitarDelHechizo(aura.Hechizo);
                foreach (var quitado in quitados)
                {
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jya,
                        Network.FightProtocol.BuildBuffGone(quien.Id, quitado.Numero)));
                }
                if (Managers.VidaDeLosEmbrujos.Devolver(quien, quitados, out int devueltaAlCaer) > 0)
                {
                    await AnunciarLaVidaDevueltaAsync(fight, quien, devueltaAlCaer);
                    await RefrescarLaVidaAsync(stream, fight, quien, quien);
                }
                foreach (int estado in quitados.Where(q => q.Estado != 0 && q.EffectId == Astresang.World.Combat.EffectSupport.AddState)
                                               .Select(q => q.Estado).Distinct())
                {
                    if (!quien.Buffs.TieneEstado(estado))
                        await DispararAsync(stream, fight, quien, Managers.EffectEngine.AlQuitarseElEstado(estado));
                }
                Program.LogDebug($"[Combat] {quien.Id} sort de l'aura {aura.Id} : {quitados.Count} envoûtement(s) retiré(s).");
            }
        }

        private static async Task DispararLosGlifosAsync(NetworkStream stream, FightInstance fight,
                                                         Fighter quien, bool alPisar,
                                                         bool byDisplacement = false,
                                                         bool skipWalls = false)
        {
            if (quien == null || !quien.IsAlive || fight.Glifos.Count == 0) return;

            // A monster's aura gives while one stands in it: whoever has walked, been pushed or
            // been thrown out of it loses what it gave -- the Globiluz's light on Sombra's
            // Silueta, Tanukui's geoglyph on himself.
            if (alPisar) await SalirDeLasAurasAsync(stream, fight, quien);

            var saltan = alPisar ? fight.LosQuePisa(quien.CellId) : fight.LosQueEmpiezan(quien.CellId);
            if (saltan.Count == 0) return;

            foreach (var glifo in saltan)
            {
                // The walls have already charged cell by cell along the path, which is how they
                // charge. Firing them again here would charge the last cell twice.
                if (skipWalls && Managers.BombWalls.IsWall(glifo)) continue;
                // Gone off meanwhile, under somebody the one before it moved (D1b-120).
                if (glifo.SeGastaAlDispararse && glifo.Gastado) continue;
                if (!GlyphCatches(fight, glifo, quien, byDisplacement)) continue;

                // Pushed by a glyph into a glyph that pushes him back: the same screw as ConElOrigenAsync.
                var hondo = HondoDeLaCadena.GetOrCreateValue(fight);
                if (hondo.Value >= TopeDeCadena)
                {
                    Program.LogDebug($"[Combat] Chaîne de {hondo.Value} déclenchements : coupée au glyphe {glifo.Id}.");
                    break;
                }
                hondo.Value++;
                try
                {
                    await FireOneGlyphAsync(stream, fight, glifo, quien, alPisar);
                }
                finally
                {
                    hondo.Value--;
                }
                if (!quien.IsAlive) break;
            }

            var caidos = fight.BarrerLosGlifos();
            foreach (var caido in caidos)
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildGlyphGone(caido.Dueno, caido.Id)));
            }
            if (caidos.Count > 0)
            {
                Program.LogDebug($"[Combat] {caidos.Count} glyphe(s) emporté(s).");
            }
        }

        /// <summary>
        /// Whether this glyph goes off under this fighter.
        /// </summary>
        /// <remarks>
        /// The general rule is that your own does not catch you: it is what keeps a Feca from
        /// burning himself on his own glyph walking over it, and what makes dropping one under an
        /// enemy worth doing instead of being suicide.
        ///
        /// A BOMB WALL DOES NOT WORK LIKE THAT. Whose it is means nothing there -- the class sheet
        /// calls the victim "una entidad", and Kabum exists precisely to shield "al lanzador y a
        /// sus aliados" from it -- so the wall keeps its own three rules, which live next to the
        /// walls themselves in <see cref="Managers.BombWalls.Catches"/>.
        /// </remarks>
        public static bool GlyphCatches(FightInstance fight, Astresang.World.Fights.Glifo glifo,
                                        Fighter quien, bool byDisplacement)
        {
            if (Managers.BombWalls.IsWall(glifo))
                return Managers.BombWalls.Catches(fight, glifo, quien, byDisplacement);

            // Its owner too, when its mask reaches his side or him -- "a", "c", "C": Cil's glyphs are
            // written for him to stand on. The bomb walls, with no mask, never catch the Rogue.
            if (glifo.Dueno != quien.Id) return true;
            foreach (var trozo in (glifo.Mascara ?? "").Split(','))
            {
                string t = trozo.Trim();
                if (t == "a" || t == "c" || t == "C") return true;
            }
            return false;
        }

        /// <summary>
        /// Fires ONE glyph on ONE fighter: tells the client, hits, and applies the rest.
        /// </summary>
        /// <remarks>
        /// Down the same road as any other cast, AND THERE ARE TWO OF THEM. Only
        /// AplicarEfectosAsync used to be called here, and that half does not hit: the damage of a
        /// root cast is applied by HurtAsync, and the effect engine does not even produce an
        /// outcome for it -- measured on the Muro de Fuego, six damage-99 effects and ZERO
        /// outcomes. So a glyph that should hurt did nothing at all, neither the bomb wall nor a
        /// trap nor the Feca glyph.
        ///
        /// AND LET IT SHOW, which is not announcing the cast: the real server does not announce
        /// it. The four wall spells appear 143 times in the Rogue captures and all 143 sit inside
        /// a jwe f14 = 401; not one inside an f14 = 300. What it sends is "this fighter was caught
        /// by that glyph" -- 306 on entering, 307 on starting the turn on it -- and the blow right
        /// behind, both inside a sequence opened IN THE NAME OF WHOEVER STEPPED ON IT. Without
        /// that notice the client got the damage on its own and drew none of it.
        /// </remarks>
        /// <summary>
        /// Whether a glyph going off opens its own sequence in the name of whoever stands on it: yes at a
        /// turn start or a step, no when a spell activates it (2023, 1026), unless the setting says otherwise.
        /// </summary>
        internal static bool GlifoConSecuenciaPropia(bool activado)
            => !(activado && Ajouts.Combat.AttenteDuTour.ActivationSansSequence);

        private static async Task FireOneGlyphAsync(NetworkStream stream, FightInstance fight,
                                                    Astresang.World.Fights.Glifo glifo,
                                                    Fighter quien, bool alPisar, int celda = -1,
                                                    bool activado = false)
        {
            var dueno = fight.Buscar(glifo.Dueno) ?? quien;

            // Set off by a spell (2023, 1026) rather than by a turn start or a step: no sequence of its
            // own in the name of whoever stands on it. That sequence is the turn-start one; opened in the
            // middle of another cast -- the Roi Imagami's 18516 at the player's own turn start, his
            // glyph sequence inside his own action sequence -- the client never acknowledged that turn
            // and the fight froze (Mémoire d'Orukam, D1b-111).
            bool conSecuencia = GlifoConSecuenciaPropia(activado);
            if (celda < 0) celda = quien.CellId;
            // Spent as it goes off, before what it does: a trap that killed stayed armed, and one that pushed
            // somebody back onto itself went off again under him (D1b-120).
            if (glifo.SeGastaAlDispararse) glifo.Gastado = true;

            // What the sheet calls "haber sufrido los efectos del muro durante su turno": it is
            // written down here, and only a displacement ever reads it.
            if (Managers.BombWalls.IsWall(glifo)) fight.WallHitThisTurn.Add(quien.Id);
            AvisarQueSalta(fight, dueno, glifo, celda, quien.Id);

            Program.LogDebug($"[Combat] {quien.Id} {(alPisar ? "marche sur" : "commence son tour sur")} " +
                             $"le glyphe {glifo.Id} de {glifo.Dueno} : lance le sort " +
                             $"{glifo.Hechizo} grade {glifo.Grado}.");

            if (conSecuencia)
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                    Network.FightProtocol.BuildSequenceStart(quien.Id,
                                                             Network.FightProtocol.GlyphSequence)));

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildGlyphTriggered(dueno.Id, glifo.Id, celda,
                                                          quien.Id, walkedIn: alPisar)));

            // Whatever it does counts as glyph damage on its owner's end screen.
            var antes = fight.CurrentDamageSource;
            fight.CurrentDamageSource = Astresang.World.Fights.DamageSource.Glyph;
            // A trap (spent when stepped on) hits as "DT", a glyph as "DG" (D1a-59).
            bool trampaAntes = Managers.DisparadoresDelGolpe.MarcarTrampa(fight, glifo.SeGastaAlDispararse);
            try
            {
                var tirada = Managers.EffectEngine.EfectosSorteados(glifo.Hechizo, glifo.Grado, false);
                using var lancer = fight.EmpezarLaTirada(dueno.Id, glifo.Hechizo);
                await HurtAsync(stream, fight, dueno, glifo.Hechizo, glifo.Grado, quien,
                                celdaApuntada: celda, tirada: tirada);

                if (!quien.IsAlive) return;

                // L'invocation éventuelle est un effet du même glyphe. Son jwe doit
                // encore trouver la séquence ouverte quand le client le reçoit.
                await AplicarEfectosAsync(stream, fight, dueno, glifo.Hechizo, glifo.Grado,
                                          quien, Managers.EffectEngine.AlLanzar,
                                          celdaApuntada: celda, tirada: tirada);
            }
            finally
            {
                fight.CurrentDamageSource = antes;
                Managers.DisparadoresDelGolpe.MarcarTrampa(fight, trampaAntes);
                if (conSecuencia)
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                        Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), quien.Id,
                                                                Network.FightProtocol.GlyphSequence)));
            }

            if (EsAuraDeMonstruo(glifo) && quien.IsAlive) glifo.Dentro.Add(quien.Id);
        }

        /// <summary>The one place the engine says a glyph or a trap goes off, however it was set off.</summary>
        private static void AvisarQueSalta(FightInstance fight, Fighter dueno, Astresang.World.Fights.Glifo glifo,
                                           int celda, long sobre)
            => FightEvents.AvisarLanzaGlifo(fight, dueno, new Lanzamiento(glifo.Hechizo, glifo.Grado, celda, sobre, false, 0, "piege"));

        /// <summary>
        /// A trap set off by a spell (1025): once, cast from its centre on whoever its spell's own zone and
        /// masks name, occupied or not, and spent (D1b-120).
        /// </summary>
        private static async Task FireActivatedTrapAsync(NetworkStream stream, FightInstance fight,
                                                         Astresang.World.Fights.Glifo piege)
        {
            piege.Gastado = true;
            var dueno = fight.Buscar(piege.Dueno);
            if (dueno == null) return;
            int centro = piege.Centro >= 0 ? piege.Centro : piege.Casillas.FirstOrDefault();
            var encima = TodosLosCombatientes(fight)
                .Where(f => f != null && f.IsAlive && !f.EstaCargado && piege.Cubre(f.CellId)).ToList();
            var enElCentro = encima.FirstOrDefault(f => f.CellId == centro);
            var anunciado = enElCentro ?? encima.FirstOrDefault();

            AvisarQueSalta(fight, dueno, piege, centro, anunciado?.Id ?? 0);
            Program.LogDebug($"[Combat] Piège {piege.Id} de {dueno.Id} activé : lance le sort {piege.Hechizo} " +
                             $"grade {piege.Grado} sur {centro}, {encima.Count} combattant(s) dessus.");

            bool conSecuencia = GlifoConSecuenciaPropia(activado: true);
            if (conSecuencia)
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                    Network.FightProtocol.BuildSequenceStart(dueno.Id, Network.FightProtocol.GlyphSequence)));
            // The trigger's frame names who set it off: with nobody on it there is none, as for an empty rune.
            if (anunciado != null)
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildGlyphTriggered(dueno.Id, piege.Id, centro, anunciado.Id, walkedIn: false)));

            var antes = fight.CurrentDamageSource;
            fight.CurrentDamageSource = Astresang.World.Fights.DamageSource.Glyph;
            bool trampaAntes = Managers.DisparadoresDelGolpe.MarcarTrampa(fight, true);
            try
            {
                var tirada = Managers.EffectEngine.EfectosSorteados(piege.Hechizo, piege.Grado, false);
                using var lancer = fight.EmpezarLaTirada(dueno.Id, piege.Hechizo);
                await HurtAsync(stream, fight, dueno, piege.Hechizo, piege.Grado, enElCentro,
                                celdaApuntada: centro, tirada: tirada);
                await AplicarEfectosAsync(stream, fight, dueno, piege.Hechizo, piege.Grado, enElCentro,
                                          Managers.EffectEngine.AlLanzar, celdaApuntada: centro, tirada: tirada);
            }
            finally
            {
                fight.CurrentDamageSource = antes;
                Managers.DisparadoresDelGolpe.MarcarTrampa(fight, trampaAntes);
            }
            if (conSecuencia)
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                    Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), dueno.Id, Network.FightProtocol.GlyphSequence)));
        }

        /// <summary>
        /// A monster's rune activated with nobody on it still casts its spell on its cell, and is
        /// spent (étape D1a-40).
        /// </summary>
        /// <remarks>
        /// Kabahal lays one rune on one of five fixed cells and activates it at once: the rune's
        /// spell (19805) summons the Arm on that cell. The activation only fired on whoever stood
        /// on a rune, so with the cell empty no Arm ever came, and Kabahal -- whom only his Arms
        /// can hurt -- could not be beaten. Players' runes keep the old rule.
        /// </remarks>
        private static async Task FireEmptyMonsterRuneAsync(NetworkStream stream, FightInstance fight,
                                                            Astresang.World.Fights.Glifo glifo, int activa)
        {
            if (activa != Managers.EffectEngine.ActivaLasRunas || glifo.Tipo != 2022 || glifo.Gastado) return;
            var dueno = fight.Buscar(glifo.Dueno);
            if (dueno == null || !dueno.IsMonster || !dueno.IsAlive) return;
            int celda = glifo.Centro >= 0 ? glifo.Centro : glifo.Casillas.FirstOrDefault();
            glifo.Gastado = true;

            Program.LogDebug($"[Combat] Rune {glifo.Id} de {dueno.Id} activée sans personne dessus : lance {glifo.Hechizo} sur {celda}.");
            // Always set off by a spell: the same rule as a glyph activated on somebody (D1b-111). At the
            // Mémoire d'Orukam the empty runes of 18516 opened their glyph sequence inside the player's own
            // turn-start sequence, round 6, and the client stopped answering there too.
            bool conSecuencia = GlifoConSecuenciaPropia(activado: true);
            if (conSecuencia)
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                    Network.FightProtocol.BuildSequenceStart(dueno.Id, Network.FightProtocol.GlyphSequence)));
            var tirada = Managers.EffectEngine.EfectosSorteados(glifo.Hechizo, glifo.Grado, false);
            await AplicarEfectosAsync(stream, fight, dueno, glifo.Hechizo, glifo.Grado, null,
                                      Managers.EffectEngine.AlLanzar, celdaApuntada: celda, tirada: tirada);
            if (conSecuencia)
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                    Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), dueno.Id, Network.FightProtocol.GlyphSequence)));
        }

        /// <summary>
        /// What follows a rank taken off when its round comes, as when it is taken at once: the "EOFF" of the
        /// states it held, the look and the sheet. A phase that waits on that EOFF never turned (D1b-120).
        /// </summary>
        private static async Task TrasQuitarElRangoAsync(NetworkStream stream, FightInstance fight, Fighter quien,
                                                         IReadOnlyList<Astresang.World.Fights.Buff> quitados)
        {
            foreach (int caracteristica in quitados.Select(b => b.Caracteristica).Distinct())
            {
                if (caracteristica == 0 || caracteristica == ActionPointsCharacteristic
                    || caracteristica == MovementPointsCharacteristic) continue;
                await FichaATodosAsync(fight, quien.Id, Refresco(quien, caracteristica, fight.RoundNumber));
            }
            if (quitados.Any(b => b.Apariencia != 0))
                await AnnounceAppearanceAsync(stream, quien, quien.Buffs.AparienciaEn(fight.RoundNumber));
            foreach (var quitado in quitados)
            {
                if (quitado.Estado == 0) continue;
                if (quitado.EffectId == Astresang.World.Combat.EffectSupport.AddState
                    && !quien.Buffs.TieneEstado(quitado.Estado))
                    await DispararAsync(stream, fight, quien, Managers.EffectEngine.AlQuitarseElEstado(quitado.Estado));
                else if (quitado.EffectId == Astresang.World.Combat.EffectSupport.DisableState
                         && quien.Buffs.TieneEstado(quitado.Estado))
                    await DispararAsync(stream, fight, quien, Managers.EffectEngine.AlActivarseElEstado(quitado.Estado));
            }
        }

        /// <summary>
        /// One hit per MP spent inside a wall, cell by cell along the path just walked.
        /// </summary>
        /// <remarks>
        /// The class sheet is explicit, and it is the one limit walking does not share with being
        /// pushed: "No obstante, caminar en el muro no se ve afectado por este limite de una vez
        /// por turno, por lo que esto inflige danos POR CADA PM que esta entidad consuma en el
        /// muro." Walking three cells of a wall is three hits, not one.
        ///
        /// The rule is Ankama own text; THE SHAPE IS INFERENCE and worth saying so. In the class
        /// captures nobody ever walks through a bomb wall -- every one of the 246 wall triggers is
        /// either a 307 at turn start or a 306 from the wall being raised or from a displacement --
        /// so there is no measurement of what a multi-cell walk looks like on the wire. What goes
        /// out here is one 306 plus its blow per crossed cell, each naming the cell it crossed,
        /// which is the same shape as the single one that IS measured.
        /// </remarks>
        private static async Task WalkThroughTheWallsAsync(NetworkStream stream, FightInstance fight,
                                                           Fighter walker, IReadOnlyList<int> camino)
        {
            if (walker == null || camino == null || camino.Count < 2) return;

            // Every walk comes through here, a player's and a monster's: what waits on the bearer
            // using his MP goes off once a move. The Directeur Grunob's. D1a-18.
            await DispararAsync(stream, fight, walker, Managers.EffectEngine.AlGastarPM);

            for (int paso = 1; paso < camino.Count; paso++)
            {
                if (!walker.IsAlive) return;

                foreach (var muro in fight.Glifos
                             .Where(g => Managers.BombWalls.IsWall(g) && g.Cubre(camino[paso]))
                             .ToList())
                {
                    if (!GlyphCatches(fight, muro, walker, byDisplacement: false)) continue;

                    await FireOneGlyphAsync(stream, fight, muro, walker, alPisar: true,
                                            celda: camino[paso]);
                    if (!walker.IsAlive) return;
                }
            }
        }

        /// <summary>
        /// Los muros de bombas: lo que hay entre dos bombas alineadas del mismo tymador.
        /// </summary>
        /// <remarks>
        /// Va por el mismo camino que los glifos y en los mismos dos momentos —al pisar y al
        /// empezar el turno encima— porque es lo que la ficha de clase dice que es: «Se trata de
        /// un glifo en el suelo que no bloquea los desplazamientos ni las líneas de visión. Una
        /// entidad que se desplace en el muro o entre en él sufrirá daños, incluso si empieza su
        /// turno en el interior».
        ///
        /// Pero NO es un <c>Glifo</c> guardado: un muro es una función de dónde están las bombas,
        /// así que se calcula al vuelo. Una bomba que muere se lleva su muro sin que nadie tenga
        /// que acordarse de borrarlo, y una que empujen hasta la línea lo levanta en el acto.
        ///
        /// Lo lanza la bomba con MÁS combo de las que sostienen el muro. Eso es inferencia: la
        /// ficha dice que el muro se beneficia de la mitad del combo, pero no dice de cuál cuando
        /// las bombas van a distinto nivel.
        /// </remarks>
        private static async Task ReconciliarLosMurosAsync(NetworkStream stream, FightInstance fight,
                                                           bool fireOnBirth = true)
        {
            var justBorn = new List<Astresang.World.Fights.Glifo>();
            // Lo que TENDRÍA que haber en el suelo ahora mismo, casilla a casilla.
            var toca = new Dictionary<int, (Fighter Dueno, int Hechizo)>();
            foreach (var dueno in TodosLosCombatientes(fight).ToList())
            {
                if (dueno == null || !dueno.IsAlive || dueno.IsMonster || dueno.EsInvocado) continue;

                foreach (var muro in Managers.BombWalls.Of(TodosLosCombatientes(fight), dueno))
                {
                    if (!Managers.BombWalls.WallSpell.TryGetValue(muro.Template, out int hechizo))
                        continue;
                    foreach (int casilla in muro.Cells) toca[casilla] = (dueno, hechizo);
                }
            }

            // Lo que hay puesto de muros. Se reconocen por su hechizo: ningún glifo de otra cosa
            // lanza uno de los cuatro.
            var puestos = fight.Glifos
                .Where(g => Managers.BombWalls.WallSpell.Values.Contains(g.Hechizo))
                .ToList();

            foreach (var sobra in puestos.Where(g => !g.Casillas.Any(toca.ContainsKey)).ToList())
            {
                fight.Glifos.Remove(sobra);
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildGlyphGone(sobra.Dueno, sobra.Id)));
                Program.LogDebug($"[Mur] Fin du glyphe {sobra.Id} de {sobra.Dueno}.");
            }

            var yaCubiertas = puestos.Where(g => fight.Glifos.Contains(g))
                                     .SelectMany(g => g.Casillas)
                                     .ToHashSet();

            foreach (var (casilla, quien) in toca)
            {
                if (yaCubiertas.Contains(casilla)) continue;

                var glifo = fight.Poner(new Astresang.World.Fights.Glifo(
                    quien.Dueno.Id, new[] { casilla }, quien.Hechizo, MuroGrado,
                    Network.FightProtocol.GlyphRed, caducaEnRonda: 0, mascara: "",
                    cuando: Astresang.World.Fights.Disparo.AlPisarYAlEmpezar));

                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildGlyph(quien.Dueno.Id, glifo.Id, casilla,
                                                     quien.Hechizo, MuroGrado, size: MuroTamano,
                                                     colour: Network.FightProtocol.GlyphRed)));

                Program.LogDebug($"[Mur] Glyphe {glifo.Id} de {quien.Dueno.Id} sur la case " +
                                 $"{casilla} avec le sort {quien.Hechizo}.");
                justBorn.Add(glifo);
            }

            // AND WHOEVER WAS ALREADY STANDING THERE GETS HIT ON THE SPOT. "Una entidad que se
            // desplace en el muro O ENTRE EN EL sufrira danos", says the sheet, and having a wall
            // raised under your feet is entering it without moving. Measured in "glifo de bombas
            // sismobomba": frames 105 to 109 lay the five cells of the wall down and frame 110 is
            // a jwe f14 = 306 on -4, who was standing on one; 112 is its death. Same at 438-445.
            //
            // Nothing happened here: the wall got painted and sat waiting for somebody to walk.
            // That was the only one of the four cases that worked.
            if (!fireOnBirth) return;

            foreach (var born in justBorn)
            {
                if (!fight.Glifos.Contains(born)) continue;

                foreach (var standing in TodosLosCombatientes(fight).ToList())
                {
                    if (standing == null || !standing.IsAlive) continue;
                    if (!born.Cubre(standing.CellId)) continue;
                    if (!GlyphCatches(fight, born, standing, byDisplacement: false)) continue;

                    await FireOneGlyphAsync(stream, fight, born, standing, alPisar: true);
                }
            }
        }

        /// <summary>
        /// El grado con el que pega un muro. Los cuatro hechizos de muro tienen tres, y no hay
        /// captura que diga cuál usa el servidor real, así que va el más alto y queda dicho.
        /// </summary>
        private const int MuroGrado = 3;
        internal const int MuroTamano = 2;

        /// <summary>
        /// Lanzar un hechizo (jwh).
        ///
        /// El orden es el de la captura del poutch de nivel 50, y no es el que había:
        ///
        ///   servidor jto   abre
        ///            jwe   f14 300, qué se lanza y a dónde
        ///            jto   abre una secuencia del 3 sólo para la ficha
        ///            jxw   los puntos de acción que le quedan al que lanza
        ///            jwi   la cierra
        ///            jwe   f14 102, los puntos de acción gastados
        ///            jwe   f14 89..100 por cada uno que recibe daño
        ///            jwe   f14 103 por cada uno que se queda sin vida, AL FINAL
        ///            jwi   cierra
        ///
        /// Lo que NO va: una ficha (jxw) con la vida del que recibe el golpe. El servidor real no
        /// la manda —la vida la descuenta el cliente del propio golpe— y mandarla la aplicaba en
        /// el acto: el bicho caía muerto antes de que se viera ni el hechizo ni el daño.
        ///
        /// Si el jwh no trae hechizo es un golpe de arma, y entonces el tipo del primer jwe es 303.
        /// </summary>
        /// <summary>
        /// The cell a confused caster's spell goes to: the aimed one turned around him by what
        /// his confusion rows hold -- 770 "#1 grados" clockwise, 771 by quarter turns, 772 by
        /// eighths, and 773-775 the same the other way. Turned on the map's own axes and rounded
        /// to the nearest cell; the aimed cell itself when the turn falls off the board or he is
        /// not confused. The sense on screen is not measured. D1a-22.
        /// </summary>
        internal static int CasillaConfundida(Fighter caster, int celda, int ronda)
        {
            double grados = 0;
            foreach (var fila in caster.Buffs.Puestos)
            {
                if (fila.EffectId < 770 || fila.EffectId > 775 || !fila.Vivo(ronda) || fila.Cuanto == 0) continue;
                int paso = (fila.EffectId % 3) switch { 2 => 1, 0 => 90, _ => 45 };   // 770, 771, 772
                grados += (fila.EffectId <= 772 ? -1 : 1) * Math.Abs(fila.Cuanto) * paso;
            }
            grados %= 360;
            if (grados == 0) return celda;

            var (cx, cy) = Astresang.World.Maps.MapGeometry.CellToPoint(caster.CellId);
            var (ax, ay) = Astresang.World.Maps.MapGeometry.CellToPoint(celda);
            if (cx == int.MinValue || ax == int.MinValue) return celda;

            double rad = grados * Math.PI / 180;
            double dx = ax - cx, dy = ay - cy;
            int x = cx + (int)Math.Round(dx * Math.Cos(rad) - dy * Math.Sin(rad));
            int y = cy + (int)Math.Round(dx * Math.Sin(rad) + dy * Math.Cos(rad));
            int girada = Astresang.World.Maps.MapGeometry.PointToCell(x, y);
            return girada >= 0 ? girada : celda;
        }

        public static async Task CastAsync(NetworkStream stream, byte[] payload)
        {
            var fight = GetCurrentFight();
            if (fight == null || fight.State != Astresang.World.Fights.FightState.Ongoing) return;

            var caster = fight.CurrentFighter;
            if (caster == null || !JoueCeTour(fight, GameState.CharacterId)) return;

            var (cell, spell) = Network.FightProtocol.ReadCast(payload);

            // Si no viene por casilla, viene POR EL CARRUSEL: el cliente deja apuntar pulsando la
            // ficha de un combatiente en vez de su casilla del tablero, y entonces manda otro
            // mensaje con su identificador. Es la unica forma comoda de echarse un embrujo a uno
            // mismo, y el emulador ni siquiera lo escuchaba: se caia en el cajon de paquetes sin
            // atender. Se resuelve a casilla y sigue por el mismo camino que el otro.
            if (cell == 0 && ConnectionProtocol.ReadPayload(payload, Op.Jwh) == null)
            {
                var (senalado, hechizo) = Network.FightProtocol.ReadCastAtFighter(payload);
                if (senalado == 0) return;

                Fighter apuntado = null;
                foreach (var uno in TodosLosCombatientes(fight))
                {
                    if (uno.Id == senalado && uno.IsAlive) { apuntado = uno; break; }
                }
                if (apuntado == null)
                {
                    Program.LogDebug($"[Combat] Le carrousel vise {senalado}, qui n'est pas dans le combat.");
                    return;
                }
                cell = apuntado.CellId;
                spell = hechizo;
            }
            if (!MapGeometry.IsValid(cell)) return;
            if (!Securite.Controles.ControleSortsPortes.Accepte(caster, spell)) return;   // un sort qu'il porte (D1b-54)

            // A summon casts at the grade its template opens, which the level lookup cannot
            // give: monster spells have no player level and would all resolve to the top grade.
            var limites = LimitesDelQueLanza(caster, spell);
            int cost = limites.Cost, spellLevel = limites.LevelId, grade = limites.Grade;

            // Étape D1b-235 (DV.210) : dans le duel de Marisa, ni arme (seulement les 2 sorts de l'épreuve), ni sort
            // d'invocation dont la condition d'états n'est pas remplie (30854 du Pichon Bleu : « HS=2130 », il ne
            // tape que contrôlé par Maîtrise des Invocations). Le client grise déjà ces sorts ; le serveur les refuse.
            if (Ajouts.Commun.EpreuveMaitriseInvocations.SortsEnCombat() != null
                && Ajouts.Commun.EpreuveMaitriseInvocations.LancementRefuse(spell, caster.EsInvocado,
                       spell == 0 || Managers.SpellCriteria.Allows(caster, spell, grade)))
            {
                Console.WriteLine($"[Épreuve des invocations] Lancement refusé à {caster.Id} : sort {spell} (grade {grade}).");
                return;
            }

            // EL ALCANCE, que no se comprobaba en ninguna parte del camino vivo: se podía lanzar
            // cualquier cosa a cualquier distancia. Por eso los embrujos que dan alcance parecían
            // no hacer nada — no es que no se sumaran, es que no había límite que ampliar.
            //
            // Suman dos cosas: la característica 19, que es el alcance a secas, y los ajustes que
            // apuntan a ESTE hechizo en concreto, que es lo que hacen Disparos Lejanos.
            //
            // Si el hechizo no trae alcance máximo en la base, no se comprueba nada: un dato que
            // falta no debe impedir lanzar.
            var enEste = new ModificadoresDelHechizo(caster, spell, fight.RoundNumber);
            if (limites.AlcanceMaximo > 0 || enEste.Maximo(0) > 0)
            {
                int lejos = Securite.Controles.PorteeEnDiagonale.Distance(spellLevel, caster.CellId, cell);   // D1b-248

                int minimo = limites.AlcanceMinimo
                           + caster.Buffs.DelHechizo(spell, Astresang.World.Fights.SpellAspect.AlcanceMinimo,
                                                     fight.RoundNumber);
                // El alcance del EQUIPO faltaba. Aquí sólo se sumaba el que dan los embrujos
                // —Buffs.De(19)— así que un personaje con alcance en los objetos no lo veía por
                // ningún lado: la característica 19 se le manda al cliente en la ficha, y el
                // servidor la ignoraba al comprobar si el hechizo llega.
                //
                // El alcance mínimo NO lo toca: la 19 amplía hasta dónde llegas, no desde dónde.
                // Étape D1b-45 : un sort à « portée non modifiable » (bit 64 de SpellLevels.Flags,
                // rangeCanBeBoosted du client) ignore la portée du personnage, bonus comme retraits :
                // sans ça, un Iop ou un Sacrieur sous -6 PO (Tour de Solar) ne pouvait plus rien lancer.
                int maximo = AlcanceMaximoEfectivo(limites.AlcanceMaximo,
                           enEste.PorteeModifiable || PorteeModifiable(limites.LevelId),
                           caster.Range + caster.Buffs.De(AlcanceCaracteristica, fight.RoundNumber),
                           caster.Buffs.DelHechizo(spell, Astresang.World.Fights.SpellAspect.AlcanceMaximo,
                                                   fight.RoundNumber));

                // TRAZA del alcance: de dónde sale cada sumando. Con esto se ve de un vistazo si
                // lo que falla es el equipo, el embrujo genérico o el que apunta a este hechizo.
                Program.LogDebug($"[PORTÉE] sort {spell} à {lejos} cases. " +
                                 $"minimum {minimo} = base {limites.AlcanceMinimo} + envoûtement " +
                                 $"{caster.Buffs.DelHechizo(spell, Astresang.World.Fights.SpellAspect.AlcanceMinimo, fight.RoundNumber)}. " +
                                 $"maximum {maximo} = base {limites.AlcanceMaximo} + équipement {caster.Range} + " +
                                 $"caractéristique {caster.Buffs.De(AlcanceCaracteristica, fight.RoundNumber)} + envoûtement " +
                                 $"{caster.Buffs.DelHechizo(spell, Astresang.World.Fights.SpellAspect.AlcanceMaximo, fight.RoundNumber)}");

                minimo = enEste.Minimo(minimo);
                maximo = enEste.Maximo(maximo);
                if (lejos < minimo || lejos > maximo)
                {
                    Program.LogDebug($"[Combat] Le sort {spell} ne porte pas : {lejos} cases, " +
                                     $"et sa portée va de {minimo} à {maximo}.");
                    return;
                }
            }
            // Ligne de vue y «en línea», que el servidor tampoco miraba (étape D1a-43).
            if (!Securite.Controles.ControleSorts.Accepte(fight.ArenaMapId, caster.CellId, cell, spell, spellLevel,
                                                          enEste.SinVista, enEste.SinLinea)) return;
            cost = enEste.Coste(CosteAPagar(cost, spellLevel));
            if (cost > caster.CurrentAP) return;

            // Confused (770-775, the Comte Harebourg's), the aim turns around the caster.
            int apuntada = cell;
            int confundida = CasillaConfundida(caster, cell, fight.RoundNumber);
            if (confundida != cell)
            {
                Program.LogDebug($"[Combat] {caster.Id} est désorienté : vise {cell} et le sort {spell} va sur {confundida}.");
                cell = confundida;
            }

            var victim = VictimAt(fight, caster, cell);
            var effetsNormaux = spell == 0 ? Array.Empty<SpellEffect>() : SpellEffects.De(spell, grade);
            long drapeaux = fight.Portails.Count == 0 ? 0 : DrapeauxDeSort(spellLevel);
            var trajet = spell != 0 && (drapeaux & Portails.ProjectionInterdite) == 0
                && !effetsNormaux.Any(e => e.EffectId is EffectSupport.DisablePortal or EffectSupport.UsePortal or EffectSupport.RemovePortalsOnCell)
                ? Portails.Chercher(fight, caster, cell, verifierSortie: false) : null;
            if (trajet != null)
            {
                if (!Portails.SortieLibre(fight, trajet.Sortie)) return;
                cell = Portails.Projeter(caster.CellId, trajet);
                if (!Portails.EstPraticable(fight, cell)
                    || !Securite.Controles.ControleSorts.Accepte(fight.ArenaMapId, trajet.Sortie.Case, cell,
                        spell, spellLevel, enEste.SinVista, enEste.SinLinea)) return;
                victim = VictimAt(fight, caster, cell);
            }
            if ((drapeaux & Portails.CaseSansPortail) != 0 && fight.Portails.Any(p => p.Case == cell)) return;
            if (effetsNormaux.Any(e => e.EffectId == EffectSupport.PlacePortal
                                       && e.Disparadores().Contains(EffectEngine.AlLanzar)
                                       && !(e.TargetMask ?? "").Contains('*'))
                && Portails.PourquoiPasDePortail(fight, cell, sousCombattant: false) is { } pasDePortail)
            {
                // D1b-233 : dit pourquoi (Errance visée sous un combattant ne laissait aucune ligne).
                Program.LogDebug($"[Combat] Le sort {spell} pose un portail : la case {cell} {pasDePortail} ; pas de lancer.");
                return;
            }

            if (enEste.CibleVisibleRequise && !Managers.MonsterTactics.CibleVisible(caster, victim))
            {
                Program.LogDebug($"[Combat] Le sort {spell} exige une cible visible sur la case {cell}.");
                return;
            }

            // What the cell has to be. Imantación wants somebody on it ("ocupada"), Tymadura
            // wants it empty ("libre"); cast on the wrong kind of cell, the client would not
            // even have offered it, and the server must not do the work either.
            if (enEste.CasillaOcupada(limites.NeedTakenCell) && victim == null)
            {
                Program.LogDebug($"[Combat] Le sort {spell} veut une case occupée et la {cell} est vide.");
                return;
            }
            if (enEste.CasillaLibre(limites.NeedFreeCell) && victim != null)
            {
                Program.LogDebug($"[Combat] Le sort {spell} veut une case libre et sur la {cell} se trouve {victim.Id}.");
                return;
            }
            long aQuien = victim?.Id ?? 0;

            // Lo que impide relanzarlo. Nada de esto existía: se podía repetir cualquier hechizo
            // mientras quedaran puntos de acción, y hay 35 de los 44 del Ocra con tope por turno,
            // 13 con tope por objetivo y 9 con rondas de espera.
            if (caster.Recarga.TryGetValue(spell, out int leFalta) && leFalta > 0)
            {
                Program.LogDebug($"[Combat] Le sort {spell} a encore {leFalta} ronde(s) " +
                                 $"d'attente ; pas de lancer.");
                return;
            }

            caster.LanzadosEsteTurno.TryGetValue(spell, out int esteTurno);
            int topePorTurno = enEste.PorTurno(limites.PorTurno);
            if (topePorTurno > 0 && esteTurno >= topePorTurno)
            {
                Program.LogDebug($"[Combat] Le sort {spell} a déjà été lancé {esteTurno} " +
                                 $"fois ce tour, et le maximum est {topePorTurno}.");
                return;
            }

            // El tope por objetivo se cuenta contra el que está en la casilla apuntada. Los
            // hechizos de ZONA, que tocan a varios, cuentan aquí de menos: haría falta la lista de
            // afectados del motor, y eso todavía no está enganchado.
            caster.LanzadosPorObjetivo.TryGetValue((spell, aQuien), out int sobreEse);
            int topePorObjetivo = limites.PorObjetivo > 0 ? enEste.PorObjetivo(limites.PorObjetivo) + caster.ExtraCastsPerTarget : 0;
            if (aQuien != 0 && topePorObjetivo > 0 && sobreEse >= topePorObjetivo)
            {
                Program.LogDebug($"[Combat] Le sort {spell} a déjà été lancé {sobreEse} " +
                                 $"fois sur {aQuien}, et le maximum est {topePorObjetivo}.");
                return;
            }

            // ¿Sale crítico? Se tira una vez por lanzamiento, contra la suma de lo que aporta el
            // hechizo y lo que lleva el personaje. En la base, Flecha Helada tiene un diez de
            // crítico propio, y el Ocra lleva 47; el cliente pinta 57% en su tooltip, que es
            // exactamente la suma. Antes esto estaba clavado a "false" y no salía un crítico ni
            // por casualidad.
            // El critico del EQUIPO se perdia entero: se pasaba un cero como base, asi que solo
            // contaba el del hechizo y el de los embrujos. El registro lo decia en voz alta:
            // «20 % = 20 del hechizo + 0 del personaje», con un personaje que lleva 16 puesto. No
            // hay riesgo de contarlo dos veces: CriticalBonus es solo el equipo y Buffs.De(18)
            // solo los embrujos.
            int probabilidadCritico = limites.CriticoPropio + enEste.Critico +
                ConBonos(caster, CriticoCaracteristica, caster.CriticalBonus, fight.RoundNumber);
            bool critico = SaleCritico(caster, spell, probabilidadCritico);
            if (critico)
            {
                Program.LogDebug($"[Combat] CRITIQUE ! avec le sort {spell} " +
                                 $"({probabilidadCritico}% = {limites.CriticoPropio} du sort + " +
                                 $"{ConBonos(caster, CriticoCaracteristica, 0, fight.RoundNumber)} du personnage).");
            }

            // The capacity refusal and AP mutation stay in one tested operation. Previously the
            // capacity guard ran much later, when the effect was applied and AP was already gone.
            IReadOnlyList<SpellEffect> castEffects = spell == 0
                ? Array.Empty<SpellEffect>()
                : Managers.EffectEngine.EfectosDeLaTirada(spell, grade, critico);
            var (paid, tirada) = await TryPayCastCostAsync(
                    fight, caster, castEffects, cost,
                    packet => WriteFrameAsync(stream, packet), aimedCell: cell);
            if (!paid) return;

            FightEvents.AvisarLanza(fight, caster, new Lanzamiento(spell, grade, cell, aQuien, critico, cost)
            {
                Apuntada = apuntada != cell ? apuntada : null,
            });

            caster.LanzadosEsteTurno[spell] = esteTurno + 1;
            if (aQuien != 0) caster.LanzadosPorObjetivo[(spell, aQuien)] = sobreEse + 1;

            // El Versatil (no repetir accion) y los dos de rematar antes de cambiar de objetivo.
            await ChallengeWatcher.CastAsync(stream, fight, caster, spell, victim,
                                             esteTurno + 1);
            int intervalo = Math.Max(0, limites.Intervalo - caster.CooldownReduction - enEste.Relance);
            if (intervalo > 0) caster.Recarga[spell] = intervalo;

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(caster.Id,
                                                         Network.FightProtocol.ActionSequence)));

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildAction(
                    caster.Id,
                    spell == 0 ? Network.FightProtocol.WeaponCast : Network.FightProtocol.Cast,
                    Network.FightProtocol.CastAt(
                        caster.Id, aQuien, cell, spell, spellLevel, critico,
                        sobreEseObjetivo: limites.PorObjetivo > 0 ? sobreEse + 1 : 0,
                        esteTurno: limites.PorTurno > 0 ? esteTurno + 1 : 0,
                        intervalo: intervalo,
                        // Sólo cuando el golpe es del arma. Un hechizo lleva el f10 a cero, igual
                        // que el puñetazo: lo que el cliente mira para poner el nombre es esto.
                        arma: spell == 0 ? ArmaEquipada(caster) : 0,
                        portails: trajet?.Marques.Select(p => (long)p.Id)),
                    Network.FightProtocol.CastDetail)));

            // La ficha va en su propia secuencia, como en la captura, no suelta en medio.
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(caster.Id,
                                                         Network.FightProtocol.SheetSequence)));
            await FichaATodosAsync(fight, caster.Id,
                (ActionPointsCharacteristic, (long)caster.CurrentAP, 0L, 0L));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), caster.Id,
                                                       Network.FightProtocol.SheetSequence)));

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildAction(caster.Id,
                                                  Network.FightProtocol.SpentActionPoints,
                                                  Network.FightProtocol.Spent(caster.Id, cost),
                                                  Network.FightProtocol.PointsDetail)));
            var cuenta = StatisticsBehind(fight, caster);
            int daboAntes = cuenta?.OwnDamage ?? 0;
            if (cuenta != null) cuenta.ActionPointsSpent += cost;

            // ONE DRAW FOR THE WHOLE CAST: Bumerán Pérfido steals in one element and boosts
            // that element's characteristic, out of the same throw of the dice.
            using var lancer = fight.EmpezarLaTirada(caster.Id, spell);
            using (Portails.DansLaProjection(fight, caster, trajet))
            {
                await HurtAsync(stream, fight, caster, spell, grade, victim, cell, critico, tirada);
                await AplicarEfectosAsync(stream, fight, caster, spell, grade, victim,
                                          Managers.EffectEngine.AlLanzar, cell, critico, tirada);
            }
            if (critico) await DispararElCriticoAsync(stream, fight, caster, victim);   // CC (D1b-233s)
            if (trajet != null) await DispararAsync(stream, fight, caster, Portails.SortProjete);

            // The AP that bought damage, for the "per AP" of the end screen.
            if (cuenta != null && cuenta.OwnDamage > daboAntes) cuenta.ActionPointsOnDamage += cost;

            int cierre = fight.SiguienteAccion();
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(cierre, caster.Id,
                                                       Network.FightProtocol.ActionSequence)));

            Program.LogDebug($"[Combat] Lance le sort {spell} (grade {spellLevel}) sur la case " +
                             $"{cell} pour {cost} PA ; il lui reste {caster.CurrentAP}.");

            if (await CheckFightOverAsync(stream, fight, cierre)) return;

            // "Hace pasar de turno" (1031): the turn ends right behind the cast, as the jyt of
            // the Tymadura capture does, with the illusions already placed.
            if (fight.EndTurnRequested)
            {
                fight.EndTurnRequested = false;
                await PassTurnAsync(stream);
            }
        }

        /// <summary>
        /// Saca un invocado al tablero: una baliza del Ocra, un glifo, una trampa.
        ///
        /// No es un embrujo, es un COMBATIENTE. Se le reparte identificador negativo, se le monta
        /// la ficha desde la plantilla del bicho, se mete en el bando del que invoca y entra en el
        /// orden de turnos. Y su comportamiento no se escribe aquí: sale del
        /// <c>startingSpellId</c> de su grado, que es un hechizo lleno de enganches 792 —"al
        /// empezar mi turno lanza mi grado 2"—, la misma maquinaria que las actitudes de los
        /// dofus. Por eso la Baliza de Supervivencia se cura sola y la Táctica empuja sola sin
        /// que haya una línea escrita sobre ninguna de las dos.
        /// </summary>
        /// <summary>
        /// A summon's spells are born waiting too: their grade's InitialCooldown, as a monster's
        /// are at the start of the fight and a player's are (D1b-188). Without it a double of the
        /// Doublure (3748, Trône de la Cour Sombre) cast Doublage (4777, initial cooldown 3) on
        /// its very first turn, and its own double did the same: 87 doubles in one round.
        /// </summary>
        internal static void PonerLasEsperasDeSalida(Fighter invocado)
        {
            if (invocado?.HechizosDeInvocado == null) return;
            foreach (var (hechizo, grado) in invocado.HechizosDeInvocado)
            {
                int espera = LimitesDeGrado(hechizo, Math.Max(1, grado)).EsperaInicial;
                if (espera > 0) invocado.Recarga[hechizo] = espera;
            }
        }

        private static async Task<Fighter> InvocarAsync(NetworkStream stream, FightInstance fight,
                                               Fighter quienInvoca, int plantilla, int grado,
                                               int celdaApuntada,
                                               int efectoQueInvoca = Network.FightProtocol.Invoca,
                                               bool esDoble = false)
        {
            var receta = Managers.Summons.De(plantilla, grado);
            if (receta == null)
            {
                Program.LogDebug($"[Combat] Pas de modèle {plantilla} grade {grado} ; pas d'invocation.");
                return null;
            }

            // Bombs answer to their own cap and to nothing else: they cost no capacity, so the
            // check below would never stop them however many were already out.
            if (EsBomba(plantilla) &&
                ActiveBombCount(fight, quienInvoca) >= MaxBombsOnBoard)
            {
                Program.LogDebug($"[Combat] Le combattant {quienInvoca.Id} a déjà {MaxBombsOnBoard} " +
                                 $"bombe(s) sur le terrain ; modèle {plantilla} non invoqué.");
                return null;
            }

            // Keep a defensive check for delayed or chained summon effects. Immediate casts have
            // already crossed the preflight in CastAsync, before paying AP.
            int limit = SummonLimitFor(quienInvoca, fight.RoundNumber);
            int active = UsedSummonCapacity(fight, quienInvoca);
            if (limit > 0 && receta.SummonCost > 0 && active + receta.SummonCost > limit)
            {
                // Solo a quien invoca, y solo si es el jugador. Aqui se llega tambien desde el
                // turno del monstruo y desde una invocacion lanzando su propio hechizo, y por esos
                // caminos el aviso saldria igualmente por el socket del jugador: le diria que ha
                // llegado a un tope que no es el suyo.
                if (quienInvoca.Id == GameState.CharacterId)
                {
                    await SendSummonLimitWarningAsync(
                        packet => WriteFrameAsync(stream, packet), limit);
                }

                Program.LogDebug($"[Combat] Le combattant {quienInvoca.Id} contrôle déjà {active} " +
                                 $"invocation(s), limite {limit} atteinte ; modèle {plantilla} non invoqué.");
                return null;
            }

            int celda = CasillaLibreCerca(fight, celdaApuntada >= 0 ? celdaApuntada : quienInvoca.CellId);
            if (celda < 0)
            {
                Program.LogDebug($"[Combat] Pas de place libre pour invoquer le {plantilla}.");
                return null;
            }

            var invocado = new Fighter
            {
                Id = fight.SiguienteIdDeInvocado(),
                Name = $"invocado {plantilla}",
                CellId = celda,
                IsMonster = true,
                MonsterId = plantilla,
                GradeIndex = grado,
                Level = receta.Nivel,
                SummonCost = receta.SummonCost,
                Look = receta.Look,

                // AND THE BONE, which nothing was filling in. A summon carried its look STRING
                // and no bone number, so every packet built out of MonsterLook came out as
                // f3 { f2 = 3 } with nothing to draw -- which is exactly what a bomb growing
                // looked like on the wire: "1a06 1003 2a02be01", the scale on its own and no
                // f3 in sight. The real one is "1a08 1003 189a0c 2a0169": bone 1562, scale 105.
                //
                // The number is the one already resolved for the summon packet: what the look
                // string names between its braces, not what that number points at.
                LookBoneId = receta.PlantillaDelAspecto,
                HechizoPropio = esDoble ? 0 : receta.HechizoPropio,
                MaxAP = receta.PuntosDeAccion,
                CurrentAP = receta.PuntosDeAccion,
                MaxMP = receta.PuntosDeMovimiento,
                CurrentMP = receta.PuntosDeMovimiento,
                NeutralResPct = receta.ResistenciaNeutral,
                EarthResPct = receta.ResistenciaTierra,
                FireResPct = receta.ResistenciaFuego,
                WaterResPct = receta.ResistenciaAgua,
                AirResPct = receta.ResistenciaAire,
            };
            invocado.Otras[Fighter.CaracteristicaDeErosion] = Fighter.ErosionBase;
            // Its grade's characteristics and its bonus grown with the summoner's level (D1a-69).
            bool conBonus = !esDoble && Managers.Summons.ConBonus;
            if (!esDoble) Managers.Summons.Caracterizar(invocado, receta, quienInvoca, fight.RoundNumber, conBonus);
            PonerElPlacajeDelBicho(invocado);
            Managers.Summons.SumarElPlacaje(invocado, receta, quienInvoca, fight.RoundNumber, conBonus);
            invocado.MaxHP = esDoble ? quienInvoca.MaxHP
                : Managers.Summons.VidaDelInvocado(receta.Vida, quienInvoca.Level, receta.VidaFija);
            invocado.CurrentHP = invocado.MaxHP;

            // ¿Le toca turno? Sólo si su hechizo tiene algo que hacer al empezarlo. La Baliza de
            // Supervivencia lo tiene —se cura sola— y la Táctica no, que sólo reacciona a lo que
            // le pase alrededor; por eso en las capturas la primera juega y la segunda no aparece
            // ni una vez en el carrusel.
            // Whether it plays is the template's flag, not a guess from its spell: see
            // Summon.Juega. The old reading -- "only if its spell has something to do at turn
            // start" -- happened to fit the two beacons and nothing else: a Tymobot has nothing
            // to do at turn start and plays, controlled by its owner.
            invocado.JuegaTurno = receta.Juega;
            invocado.HechizosDeInvocado = receta.Hechizos;
            PonerLasEsperasDeSalida(invocado);

            // A summon lives in its summoner's season: the Zœufs' spells ask for it ("*E6245") and
            // nothing else gives it to them, so killing one exploded nothing. D1a-25.
            foreach (int saison in Managers.EffectEngine.SaisonesDeOsavora)
            {
                if (quienInvoca.Buffs.TieneEstado(saison)) invocado.Buffs.PonerEstado(saison);
            }

            fight.Invocar(invocado, quienInvoca);

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildSummon(
                    quienInvoca.Id, invocado.Id, celda, FacingOf(fight, invocado),
                    receta.PlantillaDelAspecto, plantilla, grado, FullSheetOf(invocado),
                    efectoQueInvoca)));

            // Y detrás, la lista de combatientes otra vez: es lo que da de alta al invocado en el
            // cliente y lo mete en el carrusel.
            await ReenviarLaListaAsync(fight);

            // And its spells to whoever plays it: an empty jxc and a jyy of its own, in the
            // owner's socket only. Measured on the Tymobot and on the Osamodas' animals: the
            // jyy carries the summon in f3 and the owner in f4, the spells at their grades,
            // and no melee entry. Without it the owner's client has nothing to cast with when
            // the summon's turn comes.
            if (invocado.JuegaTurno && receta.Hechizos.Count > 0)
            {
                await ACadaUnoAsync(fight, async sesion =>
                {
                    if (sesion.State.CharacterId != quienInvoca.Id) return;
                    await WriteFrameAsync(sesion.Stream, ConnectionProtocol.Push(Op.Jxc,
                        Network.FightProtocol.BuildCooldowns(invocado.Id, RecargasDe(invocado))));
                    await WriteFrameAsync(sesion.Stream, ConnectionProtocol.Push(Op.Jyy,
                        Network.FightProtocol.BuildSummonSpellBar(invocado.Id, quienInvoca.Id,
                                                                  receta.Hechizos)));
                });
            }

            Program.LogDebug($"[Combat] {quienInvoca.Id} invoque le modèle {plantilla} grade " +
                             $"{grado} comme {invocado.Id} sur la case {celda} avec " +
                             $"{invocado.MaxHP} de vie et le sort {receta.HechizoPropio}.");

            // Su hechizo pasa a ser su actitud, y se lanza en el acto para que queden puestos sus
            // enganches y su cuenta atrás.
            if (esDoble)
            {
                // Not his behaviour spell: the boss's own invulnerability and seasons are his alone.
            }
            else if (receta.HechizoPropio != 0 && EsDelBandoDeLosMonstruos(fight, quienInvoca))
            {
                // A monster's summon brings its spell as a monster does: cast, its rows armed.
                invocado.Conducta = (receta.HechizoPropio, receta.GradoDelHechizoPropio);
                await LanzarLaConductaAsync(stream, fight, invocado);
            }
            else if (receta.HechizoPropio != 0)
            {
                invocado.Buffs.Actitudes.Add(receta.HechizoPropio);
                invocado.Buffs.MarcarRondaDeActitud(receta.HechizoPropio, fight.RoundNumber);
                await AplicarEfectosAsync(stream, fight, invocado, receta.HechizoPropio,
                                          receta.GradoDelHechizoPropio,
                                          invocado, Managers.EffectEngine.AlLanzar, celda, armar: false);
            }

            // Y si es una bomba, nace en Combo I. Uno, no dos: medido en «tymador-explobomba
            // resiliente», donde las tres bombas reciben UN combo la ronda en que salen y DOS
            // cada ronda posterior. And that one comes out of its own spell: Encendimiento's
            // 1017 hands La Astucia del Tymador back to its summoner, whose 792 casts the
            // ladder on the bomb -- "20577 by the Rogue, 20497 by the bomb, state 2484" at the
            // birth of every bomb in the sismobomba capture, nothing more. Giving it another
            // one here on top, as was done before the chain resolved, had every bomb born at
            // II. The rung is only given by hand when the chain left the bomb without one.
            if (EsBomba(plantilla))
            {
                if (Managers.Combo.LevelOf(invocado) == 0)
                {
                    await UnComboAsync(stream, fight, quienInvoca, invocado);
                }
                Program.LogDebug($"[Combo] La bombe {invocado.Id} naît au niveau " +
                                 $"{Managers.Combo.LevelOf(invocado)}.");
            }

            // Y si con ella se ha levantado un muro, que se vea.
            await ReconciliarLosMurosAsync(stream, fight);

            // What waits on its summoner summoning: Nagate's Peso de las Aguas. D1a-18.
            await DispararAsync(stream, fight, quienInvoca, Managers.EffectEngine.AlInvocar);
            return invocado;
        }

        /// <summary>
        /// D1b-233 : the template the double of a player is announced with, Doble (3748). A person has no
        /// template of his own and the data have no monster for the Sram's double; the monster mould is
        /// what the client knows for a summon, and the one its death (103) was measured on.
        /// </summary>
        internal const int PlantillaDelDobleDelJugador = 3748;

        /// <summary>The bone of that template's look ("{2764}"), drawn only when the summoner's look is missing.</summary>
        internal const int HuesoDelDobleDelJugador = 2764;

        /// <summary>
        /// D1b-233 : the double of a player (180, the Sram's Double 12915 and Comploteur 12936). A summon
        /// that takes a slot (« WithSlot ») and carries its summoner's sheet -- life, AP, MP, characteristics,
        /// resistances -- and look. It has no spell of its own: what it does comes from the rows of the spell
        /// on it (« U » : 12966 for Double, 19724 for Comploteur), its 2027 giving it to its summoner to play.
        /// </summary>
        /// <remarks>
        /// How the real server sends a player's double is NOT measured: no capture of it on the disk. It
        /// goes out in the shape that is, the summon of a monster's double (D1b-120, jwe 181 then the jzu),
        /// with the template above for its identity and the summoner's look in the look block, and it goes
        /// as a summon goes (103). The 1097 of the Rogue's copies is not used: a fighter come as an illusion
        /// and gone as something else threw in the client's FightEntitiesService (D1b-28).
        /// </remarks>
        private static async Task<Fighter> InvocarElDobleDelJugadorAsync(NetworkStream stream, FightInstance fight,
                                                                          Fighter jugador, int celdaApuntada)
        {
            if (jugador == null || !jugador.IsAlive) return null;
            int limit = SummonLimitFor(jugador, fight.RoundNumber);
            if (limit > 0 && UsedSummonCapacity(fight, jugador) + 1 > limit)
            {
                if (jugador.Id == GameState.CharacterId)
                    await SendSummonLimitWarningAsync(packet => WriteFrameAsync(stream, packet), limit);
                Program.LogDebug($"[Combat] {jugador.Id} : limite d'invocations {limit} atteinte ; pas de double.");
                return null;
            }
            int celda = CasillaLibreCerca(fight, celdaApuntada >= 0 ? celdaApuntada : jugador.CellId);
            if (celda < 0)
            {
                Program.LogDebug($"[Combat] {jugador.Id} : pas de place libre pour son double.");
                return null;
            }

            var doble = CrearElDobleDelJugador(fight, jugador, celda, NormalFightLook(jugador));
            fight.Invocar(doble, jugador);

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildSummon(
                    jugador.Id, doble.Id, celda, FacingOf(fight, doble),
                    doble.LookBoneId, doble.MonsterId, doble.GradeIndex + 1, FullSheetOf(doble),
                    Network.FightProtocol.Invoca, doble.AspectoPropio)));
            await ReenviarLaListaAsync(fight);

            Console.WriteLine($"[Combat] {jugador.Id} invoque son double {doble.Id} sur la case {celda} " +
                              $"({doble.CurrentHP}/{doble.MaxHP} PV, {doble.MaxAP} PA, {doble.MaxMP} PM).");

            await DispararAsync(stream, fight, jugador, Managers.EffectEngine.AlInvocar);
            return doble;
        }

        /// <summary>The double itself, without the wire: tested (DoubleDuSramTests).</summary>
        internal static Fighter CrearElDobleDelJugador(FightInstance fight, Fighter jugador, int celda, byte[] aspecto)
        {
            var doble = new Fighter
            {
                Id = fight.SiguienteIdDeInvocado(),
                Name = jugador.Name,
                CellId = celda,
                IsMonster = true,
                MonsterId = PlantillaDelDobleDelJugador,
                GradeIndex = 0,
                Level = jugador.Level,
                SummonCost = 1,
                JuegaTurno = true,
                Look = jugador.Look,
                // Without his look (no sheet in the base), the template's own bone: never an empty block.
                LookBoneId = HuesoDelDobleDelJugador,
                AspectoPropio = aspecto != null && aspecto.Length > 0 ? aspecto : null,
                MaxAP = jugador.MaxAP,
                CurrentAP = jugador.MaxAP,
                MaxMP = jugador.MaxMP,
                CurrentMP = jugador.MaxMP,
                Initiative = jugador.Initiative,
                Strength = jugador.Strength,
                Intelligence = jugador.Intelligence,
                Chance = jugador.Chance,
                Agility = jugador.Agility,
                Vitality = jugador.Vitality,
                Power = jugador.Power,
                CriticalBonus = jugador.CriticalBonus,
                FlatDamage = jugador.FlatDamage,
                CriticalDamage = jugador.CriticalDamage,
                EarthDamage = jugador.EarthDamage,
                FireDamage = jugador.FireDamage,
                WaterDamage = jugador.WaterDamage,
                AirDamage = jugador.AirDamage,
                NeutralDamage = jugador.NeutralDamage,
                PushDamage = jugador.PushDamage,
                Range = jugador.Range,
                NeutralResPct = jugador.NeutralResPct,
                EarthResPct = jugador.EarthResPct,
                FireResPct = jugador.FireResPct,
                WaterResPct = jugador.WaterResPct,
                AirResPct = jugador.AirResPct,
            };
            foreach (var (caracteristica, valor) in jugador.Otras) doble.Otras[caracteristica] = valor;
            doble.Otras[Fighter.CaracteristicaDeErosion] = Fighter.ErosionBase;
            doble.MaxHP = Math.Max(1, jugador.MaxHP);
            doble.CurrentHP = Math.Clamp(jugador.CurrentHP, 1, doble.MaxHP);
            return doble;
        }

        /// <summary>
        /// La ligne du journal d'un sort lancé par un déclenchement (étape D1b-113), du même modèle que celle de
        /// <see cref="DispararAsync"/> (« Déclenchement de DV sur -1. ») : le déclencheur, celui qui le porte, le
        /// sort qui lance et celui qu'il lance. Lue par le bot testeur (fiches boss-0021, boss-82-0004).
        /// </summary>
        internal static string LineaDelDisparo(string disparador, long portador, int padre, int hijo, int grado, long sobre)
            => $"[Combat] Déclenchement de {disparador} sur {portador} : le sort {padre} lance le sort {hijo} " +
               $"(grade {grado}) sur {sobre}.";

        /// <summary>
        /// Whether a row sent to the panel as it is was really not understood: the script markers and the
        /// rows read elsewhere (150, the invisibility; 2027, the control) are, and said they were not --
        /// « L'effet 150 du sort 12913 ne sait pas encore s'appliquer » with the invisibility on (D1b-113).
        /// The same rule as the engine's list of actions not handled.
        /// </summary>
        internal static bool NoSabeAplicarse(int efecto)
            => !Managers.EffectEngine.EsMarcadorDeGuion(efecto) && !Managers.EffectEngine.EsFilaLeidaAparte(efecto);

        /// <summary>
        /// The jwe 300 of a spell set off by another. A summon's carries two f4 -- itself and
        /// its summoner -- and no f8, the shape of the bomb's ladder casts in "tymador-explobomba
        /// resiliente" (frames 262 and 264); a person's carries the ordinary cast block.
        /// </summary>
        private static async Task AnunciarElEncadenadoAsync(FightInstance fight, Fighter quien,
                                                            Fighter sobre, int hechizo, int grado)
        {
            var limites = LimitesDeGrado(hechizo, Math.Max(1, grado));
            if (limites.LevelId <= 0) return;

            byte[] trama = quien.EsInvocado
                ? Network.FightProtocol.BuildComboCast(quien.Id, quien.Invocador, quien.CellId,
                                                       hechizo, limites.LevelId)
                : Network.FightProtocol.BuildAction(
                    quien.Id, Network.FightProtocol.Cast,
                    Network.FightProtocol.CastAt(quien.Id, sobre.Id, sobre.CellId, hechizo,
                                                 limites.LevelId, critical: false),
                    Network.FightProtocol.CastDetail);
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe, trama));
        }

        /// <summary>
        /// One combo on one bomb: the cast, the rung, and the bomb growing.
        /// </summary>
        /// <remarks>
        /// The ladder alone was never enough. The server climbed it right -- the log says so, and
        /// our jxm for the rung is byte for byte the real one -- but on screen the bomb stayed on
        /// Combo I and stayed the same size, because the two things the client actually redraws
        /// off were missing:
        ///
        ///   1. THE BOMB CASTING ON ITSELF. Measured in "tymador-explobomba resiliente": one
        ///      jwe f14 = 300 naming 20497 per combo granted (frames 108, 247, 262, 423, 441...),
        ///      and, when the rung moves, a second one naming the grade of 20500 that pays for it
        ///      (250, 264, 425, 443...).
        ///   2. THE LOOK. A jwe f14 = 149 with a bigger scale, at the tail of the step (259, 283,
        ///      439, 462...). See <see cref="Managers.Combo.SizeOf"/> for where the number comes
        ///      from -- it is derived from the 1060 buffs, not a table.
        /// </remarks>
        private static async Task UnComboAsync(NetworkStream stream, FightInstance fight,
                                               Fighter dueno, Fighter bomba)
        {
            int antes = Managers.Combo.LevelOf(bomba);
            int tamanoAntes = Managers.Combo.SizeOf(bomba, fight.RoundNumber);

            var escalera = LimitesDeGrado(Managers.Combo.LadderSpell, 1);
            if (escalera.LevelId > 0)
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildComboCast(bomba.Id, dueno.Id, bomba.CellId,
                                                         Managers.Combo.LadderSpell,
                                                         escalera.LevelId)));
            }

            await AplicarEfectosAsync(stream, fight, bomba, Managers.Combo.LadderSpell, 1,
                                      bomba, Managers.EffectEngine.AlLanzar, bomba.CellId);

            // The 20500 behind the rung, and the look, go out from AplicarEfectosAsync itself
            // now: every chained cast is announced there, and every cast that moves a bomb's
            // size redraws it.
            _ = antes; _ = tamanoAntes;
        }

        /// <summary>
        /// Lo que sube el combo de cada bomba al empezar el turno de su tymador. Measured --
        /// "tymador-explobomba resiliente", three bombs over eight rounds, two each every round
        /// after the one they are born in -- and dealt by his class passive, whose 20577 carries
        /// exactly two ladder casts.
        /// </summary>
        internal const int CombosPorTurno = 2;

        /// <summary>
        /// Las esperas de uno, para el jxc. Se nombran TODAS las que alguna vez han estado
        /// puestas, incluso las que ya están a cero: es lo que hace el servidor real, cuyo jxc
        /// sigue listando los mismos hechizos ronda tras ronda con un cero al lado.
        /// </summary>
        private static IEnumerable<(int Spell, int Rounds)> RecargasDe(Fighter quien)
        {
            if (quien == null) yield break;
            foreach (var par in quien.Recarga) yield return (par.Key, par.Value);
        }

        /// <summary>
        /// Deja apuntado el hechizo sobre quien lo lleva, si le queda algo por hacer.
        ///
        /// "Algo por hacer" es tener efectos con un disparador distinto de "al lanzar". Se apunta
        /// hasta la ronda en la que caduca el embrujo que más dure de los que ha puesto, que es lo
        /// que decide hasta cuándo sigue vivo el hechizo.
        /// </summary>
        /// <remarks>
        /// The chained spells hook too, each at its own grade: Furor's cast leaves nothing of
        /// 13156 to fire later, it is 28604 at grade 3 -- reached through two 1160s -- that
        /// carries the "1160 under TE" of the decay, and the capture registers that row on the
        /// Yopuka (jxm 38, trigger TE, activation the round after). Read off the root spell
        /// alone, the decay never existed. A hook is put on whoever the spell left a row on, for
        /// as long as its longest row, from the round of the cast.
        /// </remarks>
        /// <param name="incluirElPropio">Whether the spell fired itself is hooked, or only what it chained.</param>
        /// <param name="critico">Whether the cast was critical: the hook fires with the critical lists.</param>
        /// <summary>
        /// Tells the fight's bus that a removal of AP, MP or range LANDED (D1a-62): a row on the
        /// bearer with a negative amount of one of those three. What is dodged makes no row and
        /// says nothing. The "do not take AP / MP / range" challenges (<c>Ta=</c>) listen.
        /// </summary>
        internal static void AvisarSiRetiraPuntos(FightInstance fight, Fighter quienLanza, int hechizo, Managers.Outcome c)
        {
            if (c?.Sobre == null || c.Efecto == null || c.Cuanto >= 0 || c.SoloParaElPanel) return;
            if (c.Caracteristica != ActionPointsCharacteristic && c.Caracteristica != MovementPointsCharacteristic
                && c.Caracteristica != Managers.EffectEngine.AlcanceDeLaFicha) return;
            var autor = c.Caster ?? quienLanza;
            FightEvents.AvisarRetiraPuntos(fight, new RetiroDePuntos(
                c.Sobre.Id, autor?.Id ?? 0, c.Efecto.EffectId, c.Caracteristica, -c.Cuanto,
                c.HechizoOrigen != 0 ? c.HechizoOrigen : hechizo));
        }

        /// <summary>
        /// The panel's icon of a poison armed at the cast (D1a-62, case effets-015 of D1a-58).
        /// </summary>
        /// <remarks>
        /// A poison is armed on its bearer as a hook and nothing went to the client before its
        /// first tick: the player saw the damage, never the poison on the effects panel. The jxm
        /// is the one this engine already sends for a hooked row (Furor's "1160 under TE"): the
        /// poison's own effect, its trigger (TB / TE) and the round it falls in, once per trigger.
        /// The engine keeps no row for it: the client lets it run out with its rounds.
        /// <c>combat.poison_au_panneau</c> turned off sends nothing, as before.
        /// </remarks>
        private static async Task AnunciarElVenenoArmadoAsync(FightInstance fight, Fighter quienLanza, Managers.Outcome c)
        {
            if (!c.FilaArmada || c.Sobre == null || c.Efecto == null) return;
            if (!Managers.EffectEngine.EsDeDano(c.Efecto.EffectId)) return;
            if (!Managers.VenenoEnElPanel.Activo) return;

            var disparadores = c.Efecto.Disparadores()
                .Where(d => string.Equals(d, Managers.EffectEngine.AlEmpezarElTurno, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(d, Managers.EffectEngine.AlAcabarElTurno, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (disparadores.Count == 0) return;

            int hasta = Managers.EffectEngine.CaducidadDeLaFila(c.Efecto, fight.RoundNumber, deConducta: false);
            var (categoria, boost) = DatabaseManager.EffectFamily(c.Efecto.EffectId);
            int familia = Network.FightProtocol.FamiliaDelEmbrujo(c.Efecto.EffectId, categoria, boost);
            var lanza = c.Caster ?? quienLanza;
            int numero = fight.SiguienteEmbrujo();
            foreach (var d in disparadores)
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jxm,
                    Network.FightProtocol.BuildBuff(
                        c.Sobre.Id, lanza.Id, numero, c.Efecto.EffectId, c.Efecto.EffectUid, c.Efecto.Value,
                        c.Efecto.DiceNum, c.Efecto.DiceSide, c.HechizoOrigen, d, hasta < 0 ? -1 : hasta,
                        c.Efecto.Dispellable, familia, c.NivelOrigen, c.Critico)));
            }
            Program.LogDebug($"[Combat] Poison {numero} sur {c.Sobre.Id} au panneau : effet {c.Efecto.EffectId} " +
                             $"du sort {c.HechizoOrigen}, {string.Join("|", disparadores)}, jusqu'à la ronde {hasta}.");
        }

        /// <summary>
        /// D1b-233 : les états qu'avaient les combattants au moment du 2023 et que le sort a retirés
        /// depuis (ses 951) sont prêtés le temps que ses runes partent. Runification pose 296 et 6969
        /// au lanceur, active ses runes, puis les retire : la rune ne partait qu'après, et ses lignes
        /// « *E296,*E6969 » ne trouvaient plus rien. Un état tenu par un envoûtement n'est pas touché.
        /// </summary>
        internal static List<(Fighter Quien, int Estado)> PrestarLosEstados(IReadOnlyDictionary<Fighter, int[]> estados)
        {
            var prestados = new List<(Fighter, int)>();
            if (estados == null) return prestados;
            foreach (var (quien, lista) in estados)
            {
                if (quien == null || !quien.IsAlive) continue;
                foreach (int estado in lista)
                {
                    if (estado == 0 || quien.Buffs.Estados.Contains(estado)
                        || quien.Buffs.Puestos.Any(b => b.Estado == estado)) continue;
                    quien.Buffs.PonerEstado(estado);
                    prestados.Add((quien, estado));
                }
            }
            return prestados;
        }

        /// <summary>D1b-233 : rend les états prêtés aux runes, sauf ceux qu'un envoûtement tient depuis.</summary>
        internal static void DevolverLosEstados(List<(Fighter Quien, int Estado)> prestados)
        {
            foreach (var (quien, estado) in prestados)
            {
                if (quien.Buffs.Puestos.Any(b => b.Estado == estado)) continue;
                quien.Buffs.QuitarEstado(estado);
            }
        }

        internal static void EngancharLoPendiente(List<Managers.Outcome> consecuencias,
                                                  int hechizo, int grado, long lanzador, int ronda,
                                                  bool incluirElPropio = true, bool critico = false,
                                                  bool conducta = false)
        {
            // A monster spell's rows armed by the engine, one hook per bearer, caster and spell,
            // holding just those rows.
            foreach (var grupo in consecuencias.Where(c => c.FilaArmada && c.Sobre != null)
                                               .GroupBy(c => (c.Sobre, c.HechizoOrigen, c.NivelOrigen, Quien: c.Caster?.Id ?? lanzador)))
            {
                // Étape D1a-67 : aussi ce que ses sous-sorts arment sur le monstre lui-même. Le
                // Supervizœuf arme par 1160 le sort 31079 (« EON6279 », durée 0) qui le rend
                // vulnérable au 4e Zœuf : armé pour une ronde seulement, il ne partait plus après la
                // ronde 2 et le boss restait invulnérable avec ses quatre états.
                bool deLaConducta = conducta && (grupo.Key.HechizoOrigen == hechizo || grupo.Key.Sobre.Id == lanzador);
                int hasta = ronda + 1;
                foreach (var c in grupo)
                {
                    // A heal reaction such as Mansot Royal's 2608 waits on each player. Its
                    // trigger duration says to keep listening throughout the fight.
                    bool reaccionaATodaCura = conducta && c.Efecto.DuracionDelDisparo >= Managers.SpellEffect.DisparoSinFin
                        && c.Efecto.Disparadores().Contains(Managers.EffectEngine.AlSerCurado, StringComparer.OrdinalIgnoreCase);
                    int suya = Managers.EffectEngine.CaducidadDeLaFila(c.Efecto, ronda, deConducta: deLaConducta || reaccionaATodaCura);
                    if (suya < 0) { hasta = -1; break; }
                    hasta = Math.Max(hasta, suya);
                }
                // How many casts of it live together on him: the level's maxStack (Picadura: 4), D1a-62.
                int tope = Managers.CumulDesEnganches.Tope(grupo.Select(c => c.Efecto));
                grupo.Key.Sobre.Buffs.ArmarFilas(grupo.Key.HechizoOrigen, grupo.Key.NivelOrigen, hasta, grupo.Key.Quien,
                                                 ronda, grupo.Select(c => ClaveDeFila(c.Efecto)), critico, tope);
            }

            // Every spell this cast ran that still has rows under a trigger, at its grade.
            var conAlgoPendiente = new Dictionary<int, int>();
            void Anotar(int cual, int enGrado)
            {
                if (cual == 0 || conAlgoPendiente.ContainsKey(cual)) return;
                // A monster spell's rows are armed one by one, above.
                if (!Managers.PlayerSpells.Contains(cual)) return;
                // The list this cast ran: a critical cast hooks what its critical rows wait on (D1b-115).
                foreach (var efecto in Managers.EffectEngine.EfectosDeLaTirada(cual, enGrado, critico))
                {
                    foreach (var d in efecto.Disparadores())
                    {
                        if (!string.Equals(d, Managers.EffectEngine.AlLanzar, StringComparison.OrdinalIgnoreCase))
                        {
                            conAlgoPendiente[cual] = enGrado;
                            return;
                        }
                    }
                }
            }
            if (incluirElPropio) Anotar(hechizo, grado);
            foreach (var c in consecuencias)
            {
                if (!incluirElPropio && (c.HechizoOrigen, c.NivelOrigen) == (hechizo, grado)) continue;
                Anotar(c.HechizoOrigen, c.NivelOrigen);
            }
            if (conAlgoPendiente.Count == 0) return;

            // A child that left nothing on anybody is hooked on its target, in its caster's name,
            // for as long as its waiting rows say.
            foreach (var marca in consecuencias)
            {
                if (!marca.EnganchePendiente || marca.Sobre == null) continue;
                if (!conAlgoPendiente.ContainsKey(marca.HechizoOrigen)) continue;
                bool yaTieneFilas = consecuencias.Any(c => c.Buff != null && c.Sobre == marca.Sobre
                                                        && c.HechizoOrigen == marca.HechizoOrigen);
                if (yaTieneFilas) continue;
                int hastaElEnganche = Managers.EffectEngine.CaducidadDelEnganche(marca.HechizoOrigen, marca.NivelOrigen, ronda, critico);
                // A player spell that left nothing at its cast lasts what its sheet shows (D1b-233).
                if (hastaElEnganche >= 0 && marca.DuracionDeLaFicha > 0)
                    hastaElEnganche = Math.Max(hastaElEnganche, ronda + marca.DuracionDeLaFicha);
                marca.Sobre.Buffs.Enganchar(marca.HechizoOrigen, marca.NivelOrigen, hastaElEnganche,
                    marca.Caster?.Id ?? lanzador, ronda, critico);
            }

            foreach (var (cual, enGrado) in conAlgoPendiente)
            {
                var hasta = new Dictionary<Fighter, int>();
                foreach (var c in consecuencias)
                {
                    // Only the bearers of THIS grade's rows (D1b-233): Double's 12966 puts its grade 2 (state
                    // 6052) on the Sram and its grade 1 on the double; hooked on the Sram as well, the grade-1
                    // turn-end 792 had the Sram cast 12964 on himself, and its 141 killed him.
                    if (c.Buff == null || c.Sobre == null || c.HechizoOrigen != cual || c.NivelOrigen != enGrado) continue;
                    int cuando = c.Buff.CaducaEnRonda;
                    if (!hasta.TryGetValue(c.Sobre, out int ya) || cuando < 0 || (ya >= 0 && cuando > ya))
                    {
                        hasta[c.Sobre] = cuando;
                    }
                }

                foreach (var (quien, cuando) in hasta)
                {
                    // Its caster is the one who cast it on THIS bearer, as the rows say.
                    long quienLoLanzo = lanzador;
                    foreach (var c in consecuencias)
                    {
                        if (c.HechizoOrigen == cual && c.NivelOrigen == enGrado && c.Sobre == quien && c.Caster != null) { quienLoLanzo = c.Caster.Id; break; }
                    }
                    // Rows that wait on their caster alone (mask « C ») are his, not every bearer's (D1b-233):
                    // Comploteur's 19724 puts state 6052 on the Sram, and its « 792 C under TE » went off at
                    // the Sram's turn end -- the double exploding on his turn, then again from the dead double.
                    if (quien.Id != quienLoLanzo && SoloEsperaAlLanzador(cual, enGrado, critico)) continue;
                    quien.Buffs.Enganchar(cual, enGrado, cuando, quienLoLanzo, ronda, critico);
                }
            }
        }

        /// <summary>
        /// Whether every row of this spell under a trigger other than the cast is aimed at its caster alone
        /// (mask « C »): the hook is then his only (D1b-233, Comploteur 19724).
        /// </summary>
        internal static bool SoloEsperaAlLanzador(int hechizo, int grado, bool critico)
        {
            bool alguna = false;
            foreach (var efecto in Managers.EffectEngine.EfectosDeLaTirada(hechizo, grado, critico))
            {
                if (!efecto.Disparadores().Any(d => !string.Equals(d, Managers.EffectEngine.AlLanzar, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!string.Equals((efecto.TargetMask ?? "").Trim(), "C", StringComparison.Ordinal)) return false;
                alguna = true;
            }
            return alguna;
        }

        /// <summary>The key an armed row is held by: its effect uid, or its place when it has none.</summary>
        private static int ClaveDeFila(Managers.SpellEffect fila)
            => fila.EffectUid != 0 ? fila.EffectUid : -1 - (fila.EffectId * 31 + fila.DiceNum);

        /// <summary>The rows of an armed hook that wait on this trigger.</summary>
        private static List<Managers.SpellEffect> FilasArmadas(Astresang.World.Fights.Buffs.ActiveSpell enganche,
                                                              string disparador)
        {
            var lista = Managers.EffectEngine.FilasDelEnganche(enganche);
            return lista.Where(f => enganche.Filas.Contains(ClaveDeFila(f))
                                 && f.Disparadores().Any(d => string.Equals(d, disparador, StringComparison.OrdinalIgnoreCase)))
                        .Select(Portails.SansConditionDeProjection)
                        .ToList();
        }

        /// <summary>
        /// A monster spell's rows done in the order they are written: the blows through HurtAsync and
        /// the rest through the engine, a run of each at a time. Arm spells like Kabaal's are
        /// "952 on his invulnerability, then the blow, then 406": dealt before the 952, the blow
        /// landed on an invulnerable boss and nothing could ever hurt him.
        /// </summary>
        private static async Task LanzarPorOrdenAsync(NetworkStream stream, FightInstance fight, Fighter caster,
                                                      int hechizo, int grado, Fighter objetivo, int celda,
                                                      string disparador, IReadOnlyList<Managers.SpellEffect> filas,
                                                      bool critico = false, int rondaDelEnganche = -1,
                                                      bool soloAlObjetivo = false, bool conducta = false)
        {
            bool EsGolpe(Managers.SpellEffect f)
                => Managers.EffectEngine.EsDeDano(f.EffectId)
                   && f.Disparadores().Any(d => string.Equals(d, disparador, StringComparison.OrdinalIgnoreCase));

            bool apuntaAlObjetivo = objetivo != null && objetivo != caster && objetivo.CellId == celda;
            // One cast, however many runs of blows and rows it is written in (D1b-120).
            using var lancer = fight.EmpezarLaTirada(caster.Id, hechizo);
            // Where everybody stood as the spell landed: its blows look for their targets there (D1b-120).
            var celdasAlLanzar = new Dictionary<Fighter, int>();
            foreach (var f in TodosLosCombatientes(fight))
                if (f != null) celdasAlLanzar[f] = f.CellId;

            int i = 0;
            while (i < filas.Count)
            {
                bool golpes = EsGolpe(filas[i]);
                var tanda = new List<Managers.SpellEffect>();
                while (i < filas.Count && EsGolpe(filas[i]) == golpes) tanda.Add(filas[i++]);
                int dondeVa = CasillaDeLaTanda(apuntaAlObjetivo, objetivo, celda, tanda);

                if (golpes)
                {
                    // The targets of a spell are the ones it found at the cast, in a zone as for a single
                    // one: Hell Mina's 21565 pushes its cross three cells away and then burns it -- judged
                    // where they had landed, the blow fell on nobody (D1b-120).
                    await HurtAsync(stream, fight, caster, hechizo, grado, objetivo, celda, critico, tirada: tanda,
                                    disparador: disparador, soloAlObjetivo: soloAlObjetivo, celdasAlLanzar: celdasAlLanzar);
                }
                else
                {
                    await AplicarEfectosAsync(stream, fight, caster, hechizo, grado, objetivo, disparador, dondeVa,
                                              critico, tirada: tanda, rondaDelEnganche: rondaDelEnganche,
                                              soloAlObjetivo: soloAlObjetivo, conducta: conducta);
                }
                if (!caster.IsAlive && !conducta) break;
            }
        }

        /// <summary>
        /// Where a run of a spell's rows goes. The targets of a spell are the ones it found at the cast:
        /// the one it pulled, pushed or swapped still takes what follows (the game's rule; dofus.com,
        /// "ordre application dégâts sorts déplacement"). Aiming at the cell he left, the blow of 240
        /// monster spells landed on nobody (D1a-29b). What is laid on the ground stays on the aimed cell.
        /// </summary>
        internal static int CasillaDeLaTanda(bool apuntaAlObjetivo, Fighter objetivo, int celda,
                                             IReadOnlyList<Managers.SpellEffect> tanda)
            => apuntaAlObjetivo && objetivo.IsAlive && !tanda.Any(f => AlSueloDeLaCasilla.Contains(f.EffectId))
                ? objetivo.CellId
                : celda;

        /// <summary>What a row lays on the aimed cell itself: summons, glyphs, traps, a revived ally.</summary>
        private static readonly HashSet<int> AlSueloDeLaCasilla = new HashSet<int>
        {
            181, 1008, 1011, 400, 401, 402, 1091, 1165, 2022, Astresang.World.Combat.EffectSupport.Illusions,
            EffectSupport.PlacePortal, EffectSupport.DisablePortal, EffectSupport.RemovePortalsOnCell,
            Astresang.World.Combat.EffectSupport.IllusionsAround, Astresang.World.Combat.EffectSupport.CasterDouble, 780, 1034, 147, 1101,
        };

        /// <summary>
        /// The armed rows going off right now, fight by fight: (bearer, spell, row). A row does not set
        /// itself off: spell 3617's blow under DM, armed on its target, was its own trigger, over and
        /// over until he died -- or, with enough life or on an invulnerable, until the stack overflowed
        /// and took the whole server with it (D1a-29b).
        /// </summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FightInstance, HashSet<(long, int, int)>>
            FilasQueEstanSaltando = new();

        /// <summary>
        /// The armed rows already gone off for the blow being resolved: (bearer, spell, row). One
        /// blow fires several kinds -- D, its element, DBA, DCAC, DI, DS, DV -- and a row that
        /// lists two of them ("D|DA|DBA|...|DS|DV", "DS|DCAC") went off once per kind, two to four
        /// times a blow. A row goes off once a blow (D1a-68). Nested blows have their own set.
        /// </summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FightInstance,
            System.Runtime.CompilerServices.StrongBox<HashSet<(long, int, int)>>> FilasDelGolpeEnCurso = new();

        private static HashSet<(long, int, int)> FilasDelGolpe(FightInstance fight)
            => FilasDelGolpeEnCurso.TryGetValue(fight, out var caja) ? caja.Value : null;

        /// <summary>Opens a blow's set of rows gone off; returns the one it hides, for <see cref="CerrarElGolpe"/>.</summary>
        private static HashSet<(long, int, int)> AbrirElGolpe(FightInstance fight)
        {
            var caja = FilasDelGolpeEnCurso.GetOrCreateValue(fight);
            var antes = caja.Value;
            caja.Value = new HashSet<(long, int, int)>();
            return antes;
        }

        private static void CerrarElGolpe(FightInstance fight, HashSet<(long, int, int)> antes)
            => FilasDelGolpeEnCurso.GetOrCreateValue(fight).Value = antes;

        /// <summary>
        /// A monster's behaviour spell, cast when the fight begins or when it comes in: a cast
        /// like any other on the wire, and its triggered rows armed for good on whoever they name.
        /// </summary>
        private static async Task LanzarLaConductaAsync(NetworkStream stream, FightInstance fight, Fighter quien)
        {
            var (hechizo, grado) = quien.Conducta;
            if (hechizo == 0 || !quien.IsAlive) return;
            int nivelId = LimitesDeGrado(hechizo, grado).LevelId;
            FightEvents.AvisarLanzaConducta(fight, quien, new Lanzamiento(hechizo, grado, quien.CellId, quien.Id, false, 0, "conduite"));

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(quien.Id, Network.FightProtocol.ActionSequence)));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildAction(
                    quien.Id, Network.FightProtocol.Cast,
                    Network.FightProtocol.CastAt(quien.Id, quien.Id, quien.CellId, hechizo, nivelId, critical: false),
                    Network.FightProtocol.CastDetail)));

            var filas = Managers.EffectEngine.EfectosSorteados(hechizo, grado, false);
            await LanzarPorOrdenAsync(stream, fight, quien, hechizo, grado, quien, quien.CellId,
                                      Managers.EffectEngine.AlLanzar, filas, conducta: true);

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), quien.Id,
                                                       Network.FightProtocol.ActionSequence)));
            Program.LogDebug($"[Combat] {quien.Id} lance son sort de comportement {hechizo} (grade {grado}).");
        }

        /// <summary>
        /// The rows of a summoning spell written for the one it brought out -- "U" in their mask --
        /// done on it now that it is on the board: Tal Kasha's revived get their mark, Kumijo's
        /// Kitsunebis their states.
        /// </summary>
        private static async Task AplicarLoDelInvocadoAsync(NetworkStream stream, FightInstance fight, Fighter caster,
                                                            int hechizo, int grado, Fighter invocado)
        {
            if (invocado == null || hechizo == 0 || !invocado.IsAlive) return;
            var filas = Managers.SpellEffects.De(hechizo, grado)
                .Where(f => (f.TargetMask ?? "").Split(',').Any(t => t.Trim() == "U")
                            && f.Disparadores().Any(d => string.Equals(d, Managers.EffectEngine.AlLanzar, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (filas.Count == 0) return;
            await LanzarPorOrdenAsync(stream, fight, caster, hechizo, grado, invocado, invocado.CellId,
                                      Managers.EffectEngine.AlLanzar, filas, soloAlObjetivo: true);
        }

        /// <summary>The Zombi state a fighter brought back carries: 74, which the dungeons' spells read.</summary>
        private const int EstadoZombi = 74;

        /// <summary>
        /// "Invoca al último aliado muerto" (780, 1034): the last of the caster's side to fall comes
        /// back as his summon, with the life the die says, on the aimed cell or the nearest free
        /// one, in the Zombi state -- which is what Tal Kasha's glyphs, Vórtex's corruption and
        /// Sylargh's zombie wait on (EON74). Then what the spell writes for him ("U").
        /// </summary>
        private static async Task ResucitarAsync(NetworkStream stream, FightInstance fight, Fighter quien,
                                                 int hechizo, int grado, int efecto, int porcentaje, int celda)
        {
            var muerto = fight.Muertos.LastOrDefault(m => !m.IsAlive && m.TeamId == quien.TeamId
                                                          && m.IsMonster && m != quien);
            if (muerto == null)
            {
                Program.LogDebug($"[Combat] {quien.Id} veut ressusciter quelqu'un mais aucun des siens n'est tombé.");
                return;
            }
            int donde = celda >= 0 && !Occupied(fight, celda) && PisableEnCombate(fight, celda)
                ? celda : CasillaLibreCerca(fight, celda >= 0 ? celda : quien.CellId);
            if (donde < 0) return;

            fight.Muertos.Remove(muerto);
            muerto.Buffs.Vaciar();
            muerto.Muriendo = false;
            muerto.AntesDeMorir = null;
            muerto.SuyosAlMorir = null;
            muerto.Invocador = quien.Id;
            muerto.CellId = donde;
            muerto.CurrentHP = Math.Max(1, muerto.MaxHP * porcentaje / 100);
            muerto.CurrentAP = muerto.MaxAP;
            muerto.CurrentMP = muerto.MaxMP;
            fight.RebuildTurnOrderKeepingCurrent();
            FightEvents.AvisarResucita(fight, muerto, quien);   // D1b-53 : los retos

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildSummon(
                    quien.Id, muerto.Id, donde, FacingOf(fight, muerto),
                    muerto.IsMonster ? AspectoDeLlegada(muerto) : muerto.MonsterId, muerto.MonsterId,
                    muerto.GradeIndex + 1, FullSheetOf(muerto), efecto)));
            await ReenviarLaListaAsync(fight);

            var zombi = muerto.Buffs.Poner(new Astresang.World.Fights.Buff
            {
                EffectId = Astresang.World.Combat.EffectSupport.AddState, Estado = EstadoZombi,
                HechizoOrigen = hechizo, NivelOrigen = grado, Quien = quien.Id, Disparador = Managers.EffectEngine.AlLanzar,
                CaducaEnRonda = -1, EmpiezaEnRonda = fight.RoundNumber,
            }, fight.SiguienteEmbrujo);
            muerto.Buffs.PonerEstado(EstadoZombi);
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jxm,
                Network.FightProtocol.BuildBuff(muerto.Id, quien.Id, zombi.Numero,
                    Astresang.World.Combat.EffectSupport.AddState, 0, EstadoZombi, 0, 0, hechizo,
                    Managers.EffectEngine.AlLanzar, -1, 0, 2, grado)));

            Program.LogDebug($"[Combat] {quien.Id} ressuscite {muerto.Id} (modèle {muerto.MonsterId}) sur la case " +
                             $"{donde} avec {muerto.CurrentHP}/{muerto.MaxHP}.");

            await DispararAsync(stream, fight, muerto, Managers.EffectEngine.AlPonerseElEstado(EstadoZombi));
            await AplicarLoDelInvocadoAsync(stream, fight, quien, hechizo, grado, muerto);
            await RevisarLosRecuentosAsync(stream, fight);
        }

        /// <summary>
        /// The triggers that carry a mask, on everybody who waits on one: "EK:&lt;mask&gt;" when the
        /// one who just died is what the mask names -- Tejossus's ally Xa, Cil's summon -- seen
        /// from the one waiting.
        /// </summary>
        private static async Task DispararLosDeUnaMuerteAsync(NetworkStream stream, FightInstance fight, Fighter muerto)
        {
            foreach (var quien in TodosLosCombatientes(fight).ToList())
            {
                if (quien == null || !quien.IsAlive) continue;
                foreach (var disparador in DisparadoresQueEspera(quien).Where(d => d.StartsWith("EK:")).ToList())
                {
                    if (!Managers.EffectEngine.CumpleLaMascara(quien, muerto, disparador.Substring(3))) continue;
                    var antes = fight.TriggeringAttacker;
                    fight.TriggeringAttacker = muerto;
                    await DispararAsync(stream, fight, quien, disparador);
                    fight.TriggeringAttacker = antes;
                }
            }
            await RevisarLosRecuentosAsync(stream, fight);
        }

        /// <summary>
        /// "EC:&lt;op&gt;&lt;n&gt;:&lt;mask&gt;": the count of fighters a mask names, compared -- "EC:=0:g" is
        /// "no allies left", Tejossus alone. Goes off when it comes true, once, and again only
        /// after it has been false.
        /// </summary>
        private static async Task RevisarLosRecuentosAsync(NetworkStream stream, FightInstance fight)
        {
            var todos = TodosLosCombatientes(fight).Where(f => f != null && f.IsAlive).ToList();
            foreach (var quien in todos)
            {
                foreach (var disparador in DisparadoresQueEspera(quien).Where(d => d.StartsWith("EC:")).ToList())
                {
                    var partes = disparador.Split(':', 3);
                    if (partes.Length < 3 || partes[1].Length < 2) continue;
                    char op = partes[1][0];
                    if (!int.TryParse(partes[1].Substring(1), out int n)) continue;
                    int cuantos = todos.Count(f => Managers.EffectEngine.CumpleLaMascara(quien, f, partes[2]));
                    bool cumple = op switch { '=' => cuantos == n, '>' => cuantos > n, '<' => cuantos < n, _ => false };
                    var clave = (quien.Id, disparador);
                    if (!cumple) { fight.RecuentosCumplidos.Remove(clave); continue; }
                    if (!fight.RecuentosCumplidos.Add(clave)) continue;
                    await DispararAsync(stream, fight, quien, disparador);
                }
            }
        }

        /// <summary>Every trigger a fighter's armed rows, hooks and attitudes wait on.</summary>
        private static IEnumerable<string> DisparadoresQueEspera(Fighter quien)
        {
            var vistos = new HashSet<string>();
            IEnumerable<Managers.SpellEffect> Filas(int hechizo, int grado) => Managers.SpellEffects.De(hechizo, grado);
            foreach (var enganche in quien.Buffs.ActiveSpells.ToList())
            {
                // A critical cast's rows are the critical list's, with their own uids (D1b-115):
                // read from the normal list, an armed critical row waited on nothing.
                foreach (var fila in Managers.EffectEngine.FilasDelEnganche(enganche))
                {
                    if (enganche.Filas != null && !enganche.Filas.Contains(ClaveDeFila(fila))) continue;
                    foreach (var d in fila.Disparadores()) if (vistos.Add(d)) yield return d;
                }
            }
            foreach (int actitud in quien.Buffs.Actitudes.ToList())
                foreach (var fila in Filas(actitud, quien.Buffs.GradoDeActitud(actitud)))
                    foreach (var d in fila.Disparadores()) if (vistos.Add(d)) yield return d;
        }

        /// <summary>Whether a fighter is on the monsters' side: a monster, or the summon of one.</summary>
        private static bool EsDelBandoDeLosMonstruos(FightInstance fight, Fighter quien)
        {
            var raiz = quien;
            for (int i = 0; i < 8 && raiz != null && raiz.EsInvocado; i++) raiz = fight.Buscar(raiz.Invocador);
            return raiz != null && raiz.IsMonster;
        }

        /// <summary>
        /// Dispara lo que un luchador tenga pendiente para este momento: los hechizos que lleva
        /// puestos y que reaccionan a lo que acaba de pasar.
        /// </summary>
        /// <remarks>
        /// Fired for every trigger the engine names -- turn start, turn end, when hit, on
        /// death, per step walked -- and not only for the steps, which is all it was wired to
        /// for a long while: a spell hooked with an X effect, Polvo's "explode if destroyed",
        /// never went off. The effects come from whoever cast the spell, with the bearer as
        /// the target, which is who the mask letters were written for.
        /// </remarks>
        internal static Task EngancheAsync(NetworkStream stream, FightInstance fight,
                                          Fighter quien, string disparador)
            => ConElOrigenAsync(fight, disparador, () => EngancheConSuOrigenAsync(stream, fight, quien, disparador));

        private static async Task EngancheConSuOrigenAsync(NetworkStream stream, FightInstance fight,
                                                           Fighter quien, string disparador)
        {
            if (quien == null) return;
            quien.Buffs.BarrerEnganches(fight.RoundNumber);

            // Inside ONE sequence of the bearer's, opened when the first frame goes out, the
            // way the attitudes do: the client applies nothing that arrives outside an open
            // jto. Furor's decay went out bare after the jyt -- jya, jwe 406, jxm -- and the
            // client kept Furor II on the panel for good. The real server wraps a turn
            // trigger's casts so: "jyt -6, jto{-6,3}, jwe 300 13155, ..., jya, jwi" in the
            // Sentencia capture.
            await DentroDeUnaSecuenciaAsync(fight, quien, async () =>
            {
                foreach (var enganche in new List<Astresang.World.Fights.Buffs.ActiveSpell>(quien.Buffs.ActiveSpells))
                {
                    // A spell he holds as an attitude fires as one, in ActitudesAsync; hooked as well,
                    // its rows went off twice -- a boss's behaviour spell, cast at the start, left a
                    // row on him and was hooked on top.
                    if (quien.Buffs.Actitudes.Contains(enganche.Hechizo)) continue;

                    if (enganche.Filas != null)
                    {
                        if (!enganche.Vivo(fight.RoundNumber)) continue;
                        var armadas = FilasArmadas(enganche, disparador);
                        armadas.RemoveAll(f => Managers.EffectEngine.YaSaltoConElGolpe(fight, f, disparador));
                        var saltando = FilasQueEstanSaltando.GetOrCreateValue(fight);
                        armadas.RemoveAll(f => saltando.Contains((quien.Id, enganche.Hechizo, ClaveDeFila(f))));
                        var delGolpe = FilasDelGolpe(fight);
                        if (delGolpe != null) armadas.RemoveAll(f => delGolpe.Contains((quien.Id, enganche.Hechizo, ClaveDeFila(f))));
                        if (armadas.Count == 0) continue;
                        var suLanzador = (enganche.Lanzador != 0 ? fight.Buscar(enganche.Lanzador) : null) ?? quien;
                        var estas = armadas.Select(f => (quien.Id, enganche.Hechizo, ClaveDeFila(f))).ToList();
                        foreach (var fila in estas) saltando.Add(fila);
                        if (delGolpe != null) foreach (var fila in estas) delGolpe.Add(fila);
                        try
                        {
                            await LanzarPorOrdenAsync(stream, fight, suLanzador, enganche.Hechizo, enganche.Grado, quien,
                                                      quien.CellId, disparador, armadas, enganche.Critico,
                                                      rondaDelEnganche: enganche.PuestoEnRonda, soloAlObjetivo: true);
                        }
                        finally
                        {
                            foreach (var fila in estas) saltando.Remove(fila);
                        }
                        continue;
                    }
                    var lanzador = (enganche.Lanzador != 0 ? fight.Buscar(enganche.Lanzador) : null) ?? quien;
                    await AplicarEfectosAsync(stream, fight, lanzador, enganche.Hechizo, enganche.Grado,
                                              quien, disparador, quien.CellId, critico: enganche.Critico,
                                              rondaDelEnganche: enganche.PuestoEnRonda);
                }
            });
        }

        /// <summary>
        /// Runs <paramref name="cuerpo"/> with a sequence of <paramref name="quien"/>'s owed to
        /// the clients: the jto goes out right before the first frame the body sends and the
        /// jwi after the body, and nothing at all when the body sends nothing. Nested: a
        /// sequence already owed opens first and closes last.
        /// </summary>
        private static async Task DentroDeUnaSecuenciaAsync(FightInstance fight, Fighter quien, Func<Task> cuerpo)
        {
            bool abierta = false;
            var debidaAntes = fight.SequenceToOpen;
            Func<Task> abrir = null;
            abrir = async () =>
            {
                if (abierta) return;
                abierta = true;
                if (debidaAntes != null) await debidaAntes();
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                    Network.FightProtocol.BuildSequenceStart(quien.Id, Network.FightProtocol.ActionSequence)));
            };
            fight.SequenceToOpen = abrir;

            await cuerpo();

            if (abierta)
            {
                if (fight.SequenceToOpen == abrir) fight.SequenceToOpen = null;
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                    Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), quien.Id,
                                                           Network.FightProtocol.ActionSequence)));
            }
            else if (fight.SequenceToOpen == abrir)
            {
                fight.SequenceToOpen = debidaAntes;
            }
        }

        /// <summary>Todos los que están en el combate, de los dos bandos.</summary>
        /// <summary>Todos los del combate. Vive en el propio combate desde que los bandos tienen nombre.</summary>
        private static IEnumerable<Fighter> TodosLosCombatientes(FightInstance fight) => fight.Todos;

        // ═══════════════════════════════════════════════════════════════════════
        //  A quién le llega lo del combate
        // ═══════════════════════════════════════════════════════════════════════
        //
        // El motor entero se escribió para UN jugador y un socket: cada método recibe el stream de
        // quien acaba de mandar algo y le contesta a él. Contra monstruos eso es correcto -- el
        // único humano del combate es quien está hablando --, pero en un desafío hay dos y todo lo
        // que pasa tiene que verse en las dos pantallas.
        //
        // Estos dos ayudantes son la pieza que faltaba. No convierten el motor entero: lo que hoy
        // usa el stream directamente sigue llegando a uno solo, y eso está dicho donde toca.

        /// <summary>Las sesiones de las personas que están en este combate y siguen conectadas.</summary>
        /// <remarks>
        /// Sólo personas: un monstruo o un invocado no tienen pantalla. Se buscan por su id de
        /// personaje, que para un jugador es el mismo que el del combatiente.
        /// </remarks>
        private static List<GameSession> Publico(FightInstance fight)
        {
            var quienes = new List<GameSession>();
            var vistos = new HashSet<long>();

            foreach (var luchador in TodosLosCombatientes(fight))
            {
                if (luchador.IsMonster || luchador.EsInvocado) continue;
                // Quien dejó un combate a varios ya está en el mapa: nada de este combate le toca (D1b-07).
                if (fight.Salidos.Contains(luchador.Id)) continue;
                if (!vistos.Add(luchador.Id)) continue;

                var sesion = SessionRegistry.FindByCharacter(luchador.Id);
                if (sesion != null) quienes.Add(sesion);
            }

            return quienes;
        }

        /// <summary>La misma trama a todos los del combate.</summary>
        private static async Task ATodosAsync(FightInstance fight, byte[] frame)
        {
            await AbrirLoDebidoAsync(fight);
            foreach (var sesion in Publico(fight))
            {
                try
                {
                    await sesion.SendAsync(frame);
                    if (sesion.Stream != null) FightStaff.Reflejar(sesion.Stream, frame);
                }
                catch (Exception ex)
                {
                    // Que a uno se le haya caído el socket no puede dejar al otro sin su trama.
                    Program.LogDebug($"[Combat] Impossible d'écrire à {sesion.Id} : {ex.Message}");
                }
            }
        }

        /// <summary>
        /// A frame for the people of ONE side: whoever is looking from the other side does
        /// not get it. What the Tymadura's visibility switch needs -- see the cast below.
        /// </summary>
        private static async Task ASuBandoAsync(FightInstance fight, int teamId, byte[] frame)
        {
            await AbrirLoDebidoAsync(fight);
            foreach (var sesion in Publico(fight))
            {
                var suyo = fight.Buscar(sesion.State.CharacterId);
                if (suyo == null || suyo.TeamId != teamId) continue;
                try
                {
                    await sesion.SendAsync(frame);
                    if (sesion.Stream != null) FightStaff.Reflejar(sesion.Stream, frame);
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Combat] Impossible d'écrire à {sesion.Id} : {ex.Message}");
                }
            }
        }

        /// <summary>
        /// The sequence owed to the clients, if any, opened now that a frame is about to go out.
        /// Cleared BEFORE it runs: the jto it sends comes back through here.
        /// </summary>
        private static async Task AbrirLoDebidoAsync(FightInstance fight)
        {
            var abrir = fight?.SequenceToOpen;
            if (abrir == null) return;
            fight.SequenceToOpen = null;
            await abrir();
        }

        /// <summary>
        /// Una ficha (jxw) a todos, con la marca de «esto es tuyo» puesta para cada uno.
        /// </summary>
        /// <remarks>
        /// El jxw lleva un campo que dice si el combatiente del que habla es el que maneja quien lo
        /// recibe, y el cliente lo usa para saber a qué barra aplicar el número. O sea que la trama
        /// NO es la misma para los dos: hay que construir una por persona.
        ///
        /// Se mandaba una sola con esa marca calculada contra la sesión que estuviera atendiéndose
        /// —la de quien hubiera mandado la trama que disparó todo esto—, así que el otro recibía
        /// sus propios puntos marcados como ajenos, o los del rival marcados como suyos. Es de
        /// donde salía el «una flecha helada deja a Dragon-Lord con 2 PA»: los puntos que se
        /// pintaban no eran los de quien miraba.
        /// </remarks>
        private static Task FichaATodosAsync(FightInstance fight, long fighterId,
            params (int Characteristic, long Base, long Gear, long Buff)[] cambios)
            => ACadaUnoAsync(fight, sesion => WriteFrameAsync(sesion.Stream,
                   ConnectionProtocol.Push(Op.Jxw,
                       Network.FightProtocol.BuildFighterSheet(
                           fighterId, cambios, fighterId == sesion.State.CharacterId))));

        /// <summary>A cada uno lo suyo, construido desde su propio contexto de sesión.</summary>
        /// <remarks>
        /// Hace falta para todo lo que sale de <see cref="GameState"/> —la barra de hechizos, las
        /// recargas, las características— porque eso es de quien mira y no del combate. Empujar su
        /// sesión es la única forma de leerlo: <c>GameState</c> lee la conexión que se esté
        /// atendiendo.
        /// </remarks>
        private static async Task ACadaUnoAsync(FightInstance fight, Func<GameSession, Task> loSuyo)
        {
            await AbrirLoDebidoAsync(fight);
            foreach (var sesion in Publico(fight))
            {
                try
                {
                    using (SessionContext.Push(sesion))
                    {
                        await loSuyo(sesion);
                    }
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Combat] Échec pour {sesion.Id} : {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Lo que el motor escribe al socket de una persona, y de paso a quien la mire (étape
        /// D1a-15).
        /// </summary>
        /// <remarks>
        /// Tapa el WriteFrameAsync de NetworkMessage para todas las partes del motor: un nombre
        /// de la propia clase gana al del <c>using static</c>. Así lo que se le pinta a uno -- su
        /// tablero, su final de combate -- le llega también al espectador del staff que lo mira
        /// (<see cref="FightStaff.Reflejar"/>), sin tocar ninguna de las 80 llamadas. Sin nadie
        /// mirando no hace nada más que escribir.
        /// </remarks>
        private static Task WriteFrameAsync(System.IO.Stream stream, byte[] payload)
        {
            FightStaff.Reflejar(stream, payload);
            return Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, payload);
        }

        private static Task WriteFrameAsync(System.IO.Stream stream, IMessage message)
            => WriteFrameAsync(stream, message.ToByteArray());

        /// <summary>
        /// Vuelve a mandar la lista de combatientes (jzu).
        ///
        /// El cliente lleva ahí SU registro de quién está en el combate, y el carrusel de turnos
        /// se indexa contra esa lista —el f7 del jzc es la posición dentro de ella—. El emulador
        /// la mandaba UNA vez, en la colocación, y nunca más; por eso una baliza invocada a mitad
        /// de combate no aparecía por ninguna parte aunque su paquete de invocación fuera
        /// correcto, y un muerto no salía nunca del carrusel.
        ///
        /// El servidor real la reenvía entera detrás de cada invocación y de cada muerte: medido
        /// sobre los 37 ficheros del Ocra, 18 jwe f14=181 más 46 jwe f14=103 son 64 sucesos, y en
        /// los 64 el paquete siguiente es un jzu. Ninguna excepción.
        /// </summary>
        private static Task ReenviarLaListaAsync(FightInstance fight)
            => ATodosAsync(fight, ConnectionProtocol.Push(Op.Jzu,
                Network.FightProtocol.BuildTeams(CarouselOrder(fight))));

        /// <summary>
        /// The jzu list IN PLAY ORDER, which is what the carousel is.
        /// </summary>
        /// <remarks>
        /// It went out as blue team then red team, and the turn order is by initiative, so in
        /// a duel where the red player was faster the list said "the Rogue, then the Ocra" while
        /// the first jzc named the Ocra with no f7 -- slot zero. The carousel is indexed against
        /// this list, so it lit the Rogue up while the Ocra was playing.
        ///
        /// Measured in both challenge captures: the jzu of the placement phase already lists the
        /// first player first (293213045026 then 302677754146, and the first jzc is for
        /// 293213045026), and the fight-start jxb keeps the same order.
        /// </remarks>
        private static List<long> CarouselOrder(FightInstance fight)
        {
            var ids = new List<long>();
            foreach (var f in fight.TurnOrder)
            {
                if (EntraEnElCarrusel(f) && !ids.Contains(f.Id)) ids.Add(f.Id);
            }
            // Anybody alive that the turn order has not caught up with yet goes at the end, so
            // that a list is never shorter than the fight.
            foreach (var f in fight.Azul) if (EntraEnElCarrusel(f) && !ids.Contains(f.Id)) ids.Add(f.Id);
            foreach (var f in fight.Rojo) if (EntraEnElCarrusel(f) && !ids.Contains(f.Id)) ids.Add(f.Id);
            return ids;
        }

        /// <summary>
        /// Whether this fighter belongs in the jzu list, which is the carousel.
        ///
        /// A SUMMON THAT NEVER PLAYS IS NOT IN IT. The carousel is indexed against jzu -- the f7
        /// of jzc is a position inside that list -- so listing something that never gets a turn
        /// leaves a portrait in the strip that nothing ever highlights. That is what put a bomb
        /// in the Rogue's carousel.
        ///
        /// Measured over the class captures: 52 summoned templates, 219 summons. Whether a summon
        /// appears in any jzu matches whether it ever receives a jzc, with no counterexample in
        /// either direction -- seven templates are listed without having played, all of them in
        /// fights that ended first, and NOT ONE plays without being listed. The three Rogue bombs
        /// are 66 summons, zero jzu, zero turns; the Ocra's Tactical Beacon 6 and 0; his Survival
        /// Beacon, which does heal itself every turn, 3 and 3.
        /// </summary>
        internal static bool EntraEnElCarrusel(Fighter f) => f.IsAlive && (!f.EsInvocado || f.JuegaTurno);

        /// <summary>Characteristic 26, displayed as summon capacity by the client.</summary>
        internal const int CaracteristicaDeInvocaciones = 26;

        /// <summary>Every player can control one summon before equipment and buffs.</summary>
        internal const int BasePlayerSummonLimit = 1;

        /// <summary>
        /// Splits the innate player point from equipment, in the same base/gear columns the rest
        /// of the combat sheet uses.
        /// </summary>
        /// <remarks>
        /// A monster reads ZERO here, and that is worth saying because the obvious reading is that
        /// it takes the value from its template. It does not: <c>Fighter.Otras</c> is written in
        /// exactly one place, <c>RellenarLaFicha</c>, and that runs for the player fighter and
        /// nobody else. So <see cref="SummonLimitFor"/> returns 0 for every monster and every
        /// summon, and the <c>limit &gt; 0</c> guard reads 0 as "no cap" -- which is the behaviour
        /// this server already had and which this change does not alter either way.
        ///
        /// Left as it is on purpose rather than quietly given a number: what a monster's real
        /// summon cap should be is not in any data this repository holds, and inventing one would
        /// change every fight against a summoner.
        /// </remarks>
        internal static (long Base, long Gear) SummonCharacteristicFor(Fighter fighter)
            => fighter.IsMonster
                ? (0, fighter.Otra(CaracteristicaDeInvocaciones))
                : (BasePlayerSummonLimit, fighter.Otra(CaracteristicaDeInvocaciones));

        /// <summary>
        /// Returns the simultaneous summon capacity. Player equipment is already stored in
        /// Otras[26] by RellenarLaFicha, so reading StatsHandler again would count it twice.
        /// </summary>
        internal static int SummonLimitFor(Fighter fighter, int round)
        {
            int innate = fighter.IsMonster ? 0 : BasePlayerSummonLimit;
            int equipmentOrTemplate = fighter.Otra(CaracteristicaDeInvocaciones);
            int buffs = fighter.Buffs.De(CaracteristicaDeInvocaciones, round);
            return Math.Max(0, innate + equipmentOrTemplate + buffs);
        }

        /// <summary>
        /// How much of this fighter's summon capacity is currently taken up.
        ///
        /// It ADDS UP the cost of each living summon instead of counting bodies, because a summon
        /// does not always cost one. The number is <c>MonsterTemplates.summonCost</c> and in
        /// world.db it is 1 for 4,640 templates, <b>0 for 485</b>, 2 for four and 3 for five.
        ///
        /// Counting bodies is what let a Rogue place a single bomb and no more: his three bombs
        /// cost zero each, so all three fit alongside a real summon, and the client says so —
        /// measured over the 22 Rogue captures, 62 bombs summoned and the board holds three at
        /// once in seven of them, never four.
        /// </summary>
        internal static int UsedSummonCapacity(FightInstance fight, Fighter owner)
        {
            int used = 0;
            foreach (var f in TodosLosCombatientes(fight))
            {
                if (f.EsInvocado && f.IsAlive && f.Invocador == owner.Id) used += f.SummonCost;
            }
            return used;
        }

        /// <summary>The bomb templates, as the Rogue's own spells name them.</summary>
        /// <remarks>
        /// Not a list somebody wrote: it is the target mask of every bomb spell in world.db.
        /// Explobomba, Bombas de agua, Sismobomba and Detonador all carry
        /// <c>a,P,F3112,F3113,F3114,F5161</c>, which is the game saying "these four are bombs".
        /// Tymobot (3120) shares their race 220 and is NOT here, and that is the point of taking
        /// the list from the masks rather than from the race: it plays turns like any summon.
        /// </remarks>
        internal static bool EsBomba(int plantilla) => Managers.Bombs.Is(plantilla);

        /// <summary>How many bombs this fighter already has on the board.</summary>
        internal static int ActiveBombCount(FightInstance fight, Fighter owner)
        {
            int bombs = 0;
            foreach (var f in TodosLosCombatientes(fight))
            {
                if (f.EsInvocado && f.IsAlive && f.Invocador == owner.Id &&
                    EsBomba(f.MonsterId)) bombs++;
            }
            return bombs;
        }

        /// <summary>
        /// The Rogue's bombs cap at three on the board at once.
        /// </summary>
        /// <remarks>
        /// MEASURED, not assumed: across the 22 Tymador captures the Rogue summons 62 bombs and
        /// the peak on the board is three, reached in seven separate fights and never exceeded.
        /// The number is not in world.db anywhere -- there is no bomb characteristic and the
        /// spells' MaxStack is zero -- so it lives here with its evidence rather than being
        /// derived from a field that does not exist.
        ///
        /// What the real server does with the FOURTH cast is NOT this: instead of refusing it, it
        /// detonates on the spot for the spell's area damage, the same as casting a bomb onto an
        /// occupied cell. That needs effect 1009 "Activa una bomba", which this engine does not
        /// implement yet, so for now the cast is refused before it costs anything.
        /// </remarks>
        internal const int MaxBombsOnBoard = 3;

        /// <summary>
        /// Pays a cast only after an immediate summon has passed its capacity check. Keeping the
        /// check and the AP mutation in this method makes their ordering structural and testable.
        /// </summary>
        /// <remarks>
        /// THE WHOLE CAST IS REFUSED, not just its summon half, and that is the part to argue with
        /// if this ever looks wrong. Measured in bases/world.db: of the spell levels carrying
        /// effect 181, 1,129 carry nothing else and <b>750 carry it alongside other effects</b> --
        /// among them the Ocra's Baliza Tactica, spell 32467, whose effects are
        /// [181, 6, 1103, 141, 138, 1160]. So at capacity this also refuses those five.
        ///
        /// That matches how the client behaves -- a summon spell greys out when you are at the
        /// cap, which is the whole spell and not part of it -- but no capture in this repository
        /// shows a cast attempted at capacity, so it is an inference and is named as one. What
        /// would settle it: a capture of a player at their summon cap casting a spell that both
        /// summons and does something else.
        /// </remarks>
        internal static async Task<(bool Paid, IReadOnlyList<SpellEffect> Effects)> TryPayCastCostAsync(
            FightInstance fight,
            Fighter caster,
            IReadOnlyList<SpellEffect> effects,
            int cost,
            Func<byte[], Task> sendAsync,
            int aimedCell = -1)
        {
            // What this cast is about to put on the board, and what it will cost in capacity.
            // A summon that costs nothing -- every bomb, every beacon -- is not what this check
            // is for and must not be refused by it.
            int incoming = 0;
            bool bombIncoming = false;
            var drawn = Managers.EffectEngine.EfectosSorteados(effects, fight.Dado.Siguiente);
            foreach (var effect in drawn)
            {
                // D1b-233 : a player's own double (180) takes one slot, checked before the AP go.
                if (effect.EffectId == Astresang.World.Combat.EffectSupport.CasterDoubleWithSlot && !caster.IsMonster)
                {
                    if (effect.Disparadores().Any(trigger => string.Equals(trigger, Managers.EffectEngine.AlLanzar,
                                                                           StringComparison.OrdinalIgnoreCase)))
                        incoming += 1;
                    continue;
                }
                if (!Managers.EffectEngine.EsInvocacion(effect.EffectId)) continue;
                if (effect.DiceNum <= 0) continue;
                if (!Managers.EffectEngine.SummonCanTargetCell(fight, effect, aimedCell)) continue;
                if (!effect.Disparadores().Any(trigger =>
                        string.Equals(trigger, Managers.EffectEngine.AlLanzar,
                                      StringComparison.OrdinalIgnoreCase))) continue;

                if (EsBomba(effect.DiceNum)) bombIncoming = true;
                var receta = Managers.Summons.De(effect.DiceNum, 1);
                incoming += receta?.SummonCost ?? 1;
            }

            // A fourth bomb is refused HERE and not later, so it does not cost the AP of a cast
            // that puts nothing on the board. This is not what the real server does -- there the
            // fourth detonates on the spot -- and it stays a refusal only until effect 1009
            // "Activa una bomba" exists. Silence that also eats 2 AP would be worse than either.
            if (bombIncoming && ActiveBombCount(fight, caster) >= MaxBombsOnBoard)
            {
                Program.LogDebug($"[Combat] Le combattant {caster.Id} a {MaxBombsOnBoard} bombes ; " +
                                 "lancer refusé avant paiement, en attendant l'effet 1009.");
                return (false, drawn);
            }

            if (incoming > 0)
            {
                int limit = SummonLimitFor(caster, fight.RoundNumber);
                int active = UsedSummonCapacity(fight, caster);
                if (limit > 0 && active + incoming > limit)
                {
                    // Sin filtrar por quien es: aqui solo se llega desde CastAsync, que es el
                    // lanzamiento del jugador. El filtro hace falta en InvocarAsync, que si se
                    // alcanza desde el turno del monstruo.
                    await SendSummonLimitWarningAsync(sendAsync, limit);

                    Program.LogDebug($"[Combat] Le combattant {caster.Id} ne peut pas lancer d'invocation : " +
                                     $"{active} invocation(s) active(s), limite {limit}.");
                    return (false, drawn);
                }
            }

            caster.CurrentAP -= cost;
            return (true, drawn);
        }

        private static Task SendSummonLimitWarningAsync(Func<byte[], Task> sendAsync, int limit)
        {
            byte[] packet = ConnectionProtocol.Push(Op.Lqn,
                ConnectionProtocol.BuildInfoMessage(
                    InfoMessages.Warning,
                    InfoMessages.SummonLimitReached,
                    limit.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            return sendAsync(packet);
        }

        /// <summary>
        /// Si un hechizo tiene algo que hacer al empezar el turno: un efecto con disparador "TB",
        /// o un enganche 792 cuyo grado encadenado lo tenga.
        /// </summary>
        private static bool TieneAlgoQueHacerAlEmpezar(int hechizo, int grado)
        {
            if (hechizo == 0) return false;
            foreach (var efecto in Managers.SpellEffects.De(hechizo, Math.Max(1, grado)))
            {
                foreach (var d in efecto.Disparadores())
                {
                    if (string.Equals(d, Managers.EffectEngine.AlEmpezarElTurno,
                                      StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// La casilla en la que cabe un invocado: la que se pide, y si está pillada, la vecina
        /// libre más cercana.
        /// </summary>
        private static int CasillaLibreCerca(FightInstance fight, int deseada)
        {
            if (!Occupied(fight, deseada) && MapGeometry.IsValid(deseada)) return deseada;
            foreach (int vecina in MapGeometry.GetNeighbors(deseada))
            {
                if (!Occupied(fight, vecina)) return vecina;
            }
            foreach (int vecina in MapGeometry.GetNeighbors(deseada))
            {
                foreach (int lejos in MapGeometry.GetNeighbors(vecina))
                {
                    if (!Occupied(fight, lejos)) return lejos;
                }
            }
            return -1;
        }

        /// <summary>A quién le toca el golpe: el enemigo vivo que esté en esa casilla, si lo hay.</summary>
        /// <summary>
        /// Decirle al cliente que a alguien le han quitado PA o PM, para que salga el numerito
        /// flotando encima igual que con la vida.
        ///
        /// Sólo cuando se QUITAN: si el efecto da puntos, el mensaje medido es otro y no está
        /// atado a un caso concreto, así que no se manda nada antes que mandar el que no es.
        /// </summary>
        /// <summary>
        /// Refrescarle al jugador la vida que le falta.
        ///
        /// Sólo a él: el cliente lleva la barra de todos los demás por su cuenta, descontando los
        /// golpes que ve pasar, y la suya la saca del tope más esta característica. En las 305
        /// capturas no hay ni un solo envío de la 97 para un monstruo ni para el jugador rival.
        ///
        /// Va envuelta en su jto/jwi, como cualquier ficha suelta.
        /// </summary>
        private static async Task RefrescarLaVidaAsync(NetworkStream stream, FightInstance fight,
                                                       Fighter quien, Fighter porQuien)
        {
            // Only a player carries the sheet; monsters and summons never get a 97.
            if (quien == null || quien.IsMonster || quien.EsInvocado) return;

            // AFTER EVERY CHANGE OF LIFE, WHOEVER CAUSED IT. This was gated to "only when he did
            // it to himself" for one night, on the strength of the real captures -- sixteen hits
            // and two 97 in a whole challenge -- and the night proved that THIS client does not
            // move its own bar without it: no regeneration, no 97, and a Rogue at 2400 of 2390
            // after 110 of damage, his own tooltip reading 100%. How the real client keeps its
            // own life with two 97 a fight is not measured; what moves this one is. The 24-08
            // note had it right: "sin esto le pegaban toda la pelea y su barra seguia llena".
            //
            // TO HIS OWN CLIENT, whoever is acting. The old guard compared against the character
            // of the CONNECTION being served, so in a duel the one being hit never got his sheet.
            // The measured rule stays: each client receives its own 97 and nobody else's.
            //
            // The parameter is kept for the log and for the day the real rule is understood.
            _ = porQuien;

            await ACadaUnoAsync(fight, async sesion =>
            {
                if (sesion.State.CharacterId != quien.Id) return;

                await WriteFrameAsync(sesion.Stream, ConnectionProtocol.Push(Op.Jto,
                    Network.FightProtocol.BuildSequenceStart(quien.Id,
                                                             Network.FightProtocol.SheetSequence)));
                await WriteFrameAsync(sesion.Stream, ConnectionProtocol.Push(Op.Jxw,
                    Network.FightProtocol.BuildLifeSheet(quien.Id,
                                                         quien.CurrentHP - (quien.MaxHP + quien.VidaErosionada),
                                                         0)));
                await WriteFrameAsync(sesion.Stream, ConnectionProtocol.Push(Op.Jwi,
                    Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), quien.Id,
                                                           Network.FightProtocol.SheetSequence)));
            });
        }

        /// <summary>
        /// Quien esta en la casilla apuntada, del bando que sea.
        ///
        /// Antes solo miraba al bando CONTRARIO, asi que apuntar a un aliado -o a uno mismo, que
        /// es como se echan los embrujos- no devolvia a nadie: el tope por objetivo no contaba y
        /// el bloque del objetivo no viajaba. A quien le toca el efecto lo decide luego la mascara
        /// del propio hechizo, que para eso esta.
        /// </summary>
        private static Fighter VictimAt(FightInstance fight, Fighter caster, int cell)
        {
            foreach (var uno in TodosLosCombatientes(fight))
            {
                if (uno.CellId == cell && uno.IsAlive && !uno.EstaCargado) return uno;
            }
            return null;
        }

        /// <summary>The moves that travel as a jwe 4: the plain teleport and the symmetric ones.</summary>
        private static bool EsTeletransporte(int efecto)
            => efecto is Astresang.World.Combat.EffectSupport.Teleport or 1099 or 1100 or 1104 or 1105 or 1106;

        /// <summary>
        /// The copies of a fighter go: the switch back to visible and one 1029 per copy, in a
        /// sequence of their own (jto 6 in the capture), and off the board. At his turn start
        /// all of them, when he is hit all of them, when one is hit that one (see
        /// IllusionHitAsync).
        /// </summary>
        private static async Task DesvanecerLasIlusionesAsync(NetworkStream stream, FightInstance fight,
                                                               Fighter dueno)
        {
            if (dueno == null) return;
            if (dueno.Ilusiones.Count == 0)
            {
                // The copies went one by one, but he is still drawn as hidden on his own
                // side: the switch back is owed all the same, or he stays translucent for
                // the rest of the fight.
                if (dueno.HiddenAmongCopies) await VolverAVerseAsync(fight, dueno);
                return;
            }

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(dueno.Id, Network.FightProtocol.TurnStartSequence)));
            await VolverAVerseAsync(fight, dueno);
            foreach (long id in dueno.Ilusiones.ToList())
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildCopyGone(dueno.Id, id, cameAsSummon: dueno.IsMonster)));
                fight.Quitar(fight.Buscar(id));
            }
            dueno.Ilusiones.Clear();
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), dueno.Id,
                                                       Network.FightProtocol.TurnStartSequence)));
            Program.LogDebug($"[Combat] Les illusions de {dueno.Id} se dissipent.");
        }

        /// <summary>
        /// The switch back to visible, to his own side, the only side that ever saw him
        /// hidden. Idempotent: nothing goes out when he is not hidden.
        /// </summary>
        private static async Task VolverAVerseAsync(FightInstance fight, Fighter dueno)
        {
            if (!dueno.HiddenAmongCopies) return;
            dueno.HiddenAmongCopies = false;
            await ASuBandoAsync(fight, dueno.TeamId, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildVisibility(dueno.Id, dueno.Id, Network.FightProtocol.Visible)));
        }

        /// <summary>
        /// A copy takes a hit: it goes, and nothing else happens to it. The class sheet: "al
        /// primer golpe de daño"; a poison or anything that is not damage leaves it be, which
        /// is what <paramref name="fromTurnTrigger"/> tells apart. When it was the last one
        /// the original is shown again: with no copy left there is nobody to hide among.
        /// </summary>
        private static async Task IllusionHitAsync(NetworkStream stream, FightInstance fight, Fighter copia)
        {
            var dueno = fight.Buscar(copia.Invocador);
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildCopyGone(copia.Invocador, copia.Id,
                                                    cameAsSummon: dueno?.IsMonster ?? copia.IsMonster)));
            fight.Quitar(copia);
            dueno?.Ilusiones.Remove(copia.Id);
            Program.LogDebug($"[Combat] L'illusion {copia.Id} se dissipe en recevant un coup.");

            if (dueno != null && dueno.Ilusiones.Count == 0) await VolverAVerseAsync(fight, dueno);
        }

        /// <summary>
        /// Whoever this fighter carries goes where he goes; whoever he carried is set down where
        /// he fell. Called after every step and every death.
        /// </summary>
        private static void CarriedFollows(FightInstance fight, Fighter carrier)
        {
            if (carrier == null || carrier.Carrying == 0) return;
            var carried = fight.Buscar(carrier.Carrying);
            if (carried == null) { carrier.Carrying = 0; return; }
            carried.CellId = carrier.CellId;
            if (!carrier.IsAlive)
            {
                carried.CarriedBy = 0;
                carrier.Carrying = 0;
                carrier.Buffs.QuitarEstado(Astresang.World.Combat.EffectSupport.CarryingState);
                carried.Buffs.QuitarEstado(Astresang.World.Combat.EffectSupport.CarriedState);
            }
        }

        /// <summary>
        /// Lo que un hechizo deja puesto, y contárselo al cliente.
        ///
        /// El motor decide qué pasa leyendo el EffectsJson del hechizo y el catálogo de efectos;
        /// aquí sólo se manda por el cable: un jxm por cada embrujo, para que salga en el panel, y
        /// una ficha por cada característica que haya cambiado, para que se vea el número.
        ///
        /// Los puntos de acción y de movimiento se tocan además EN EL ACTO, porque un "+1 PA" o un
        /// "-2 PA" no es un adorno del panel: cambia lo que te queda para jugar ese turno.
        /// </summary>
        /// <param name="tirada">
        /// The cast's draw of the random rows, the same one the blows were dealt from. Null
        /// for anything that is not a cast with blows of its own.
        /// </param>
        /// <param name="rondaDelEnganche">
        /// For a trigger fired off a hooked spell, the round the hook was put in; negative at
        /// a cast.
        /// </param>
        internal static async Task AplicarEfectosAsync(NetworkStream stream, FightInstance fight,
                                                      Fighter quienLanza, int hechizo, int grado,
                                                      Fighter objetivo, string disparador,
                                                      int celdaApuntada = -1, bool critico = false,
                                                      IReadOnlyList<Managers.SpellEffect> tirada = null,
                                                      int rondaDelEnganche = -1,
                                                      bool armar = true, bool soloAlObjetivo = false,
                                                      bool conducta = false, IReadOnlySet<int> encadenadosSinAnuncio = null)
        {
            if (hechizo == 0) return;

            // The size of every bomb before anything happens, so that a combo granted from
            // inside a spell -- Mosquete, Kabúm, Último Aliento, a Detonador -- redraws the bomb
            // the way the turn-start combo does. The look is the one thing the client does not
            // work out from the 1060 buff on its own.
            var tamanosAntes = new Dictionary<long, int>();
            foreach (var bomba in TodosLosCombatientes(fight))
            {
                if (bomba != null && bomba.IsAlive && EsBomba(bomba.MonsterId))
                    tamanosAntes[bomba.Id] = Managers.Combo.SizeOf(bomba, fight.RoundNumber);
            }

            List<Managers.Outcome> consecuencias;
            try
            {
                consecuencias = Managers.EffectEngine.Resolver(fight, quienLanza, hechizo, grado,
                                                                 objetivo, disparador, fight.RoundNumber,
                                                                 hondo: 0,
                                                                 celdaApuntada: celdaApuntada,
                                                                 critico: critico,
                                                                 efectosSorteados: tirada,
                                                                 rondaDelEnganche: rondaDelEnganche,
                                                                 armar: armar, soloAlObjetivo: soloAlObjetivo);
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Combat] Le moteur d'effets a planté sur le sort " +
                                 $"{hechizo} : {ex.Message}");
                return;
            }
            if (consecuencias.Count == 0) return;

            // Si el hechizo tiene algo pendiente para más adelante —efectos con un disparador que
            // no es "al lanzar"— se deja apuntado sobre quien lo lleva, para poder dispararlo
            // cuando toque. Es lo que hace falta para el Centinela: sus bajadas de alcance sólo
            // ocurren al andar, y sin acordarse de que el hechizo sigue puesto no hay manera.
            // At a cast, the spell and everything it chained; off a trigger, only what it
            // chained -- the fired spell keeps the hook it has. Furor's decay casts 28604 at
            // grade 3, whose own "1160 under TE" is what takes Furor I away a turn later.
            bool alLanzar = string.Equals(disparador, Managers.EffectEngine.AlLanzar, StringComparison.OrdinalIgnoreCase);
            EngancharLoPendiente(consecuencias, hechizo, grado, quienLanza.Id, fight.RoundNumber,
                                 incluirElPropio: alLanzar, critico: critico, conducta: conducta);

            var fichas = new HashSet<(long Quien, int Caracteristica)>();
            var vidasCambiadas = new Dictionary<long, Fighter>();

            // What this cast sets off on the ones it touches -- a state put or taken, a push, a
            // teleport, points lost, a heal -- fired once everything has been told, in order.
            var disparos = new List<(Fighter Quien, string Disparador, Fighter Fuente)>();
            var yaDisparados = new HashSet<(long, string)>();
            void Disparo(Fighter quienSalta, string queSalta, Fighter fuente)
            {
                if (quienSalta == null || !yaDisparados.Add((quienSalta.Id, queSalta))) return;
                disparos.Add((quienSalta, queSalta, fuente));
                FightEvents.AvisarSaltaPor(fight, quienSalta, queSalta, fuente);   // D1b-53 : los retos
            }

            // EVERY CHAINED CAST IS ANNOUNCED, once, before the first thing it does: the real
            // server sends a jwe 300 for each spell a 792 or a 1160 sets off -- "20577 by the
            // Tymador, 20497 by the bomb, 20500 by the bomb" at every combo -- and the client
            // draws the combo off that cast, not off the buff. Damage chains announce their own
            // per target (the rebound's animation, below) and are left alone here.
            // Per spell AND grade: Furor's cast announces 28604 twice, grade 1 (level 76314)
            // and then grade 3 (76316), and its decay announces the grade it falls to.
            var conDano = new HashSet<(int, int, long)>();
            foreach (var c in consecuencias)
            {
                if (c.NestedDamage && (c.HechizoOrigen, c.NivelOrigen) != (hechizo, grado))
                    conDano.Add((c.HechizoOrigen, c.NivelOrigen, (c.Caster ?? quienLanza).Id));
            }
            var anunciados = new HashSet<(int, int, long)>();

            // lo pisa, y entonces el orden deja de tener sentido.
            // ya en su sitio. No dentro del recorrido: un glifo puede volver a mover a quien
            // A quien ha movido este lanzamiento, para pisarle el suelo cuando esten todos
            var movidos = new List<Fighter>();
            var voyageurs = new List<Fighter>();

            foreach (var c in consecuencias)
            {
                // A spell set off by a trigger -- an armed row, an attitude, a hook at turn start --
                // says so in the log, as DispararAsync does for its trigger: Merkator's 4007 under DM
                // and Kanigroula's 4094 under TB went off with no line at all when the child neither
                // hits nor writes a buff of its own, and nothing showed the bot they had (D1b-113).
                if (c.HechizoEncadenado != 0 && !alLanzar && c.Sobre != null)
                {
                    Program.LogDebug(LineaDelDisparo(disparador, (objetivo ?? quienLanza).Id, c.HechizoOrigen,
                                                     c.HechizoEncadenado, c.GradoEncadenado, c.Sobre.Id));
                }

                if (c.HechizoOrigen != 0 && (c.HechizoOrigen, c.NivelOrigen) != (hechizo, grado))
                {
                    var quienEncadena = c.Caster ?? quienLanza;
                    var clave = (c.HechizoOrigen, c.NivelOrigen, quienEncadena.Id);
                    if (encadenadosSinAnuncio?.Contains(c.HechizoOrigen) != true
                        && !conDano.Contains(clave) && anunciados.Add(clave))
                    {
                        await AnunciarElEncadenadoAsync(fight, quienEncadena, c.Sobre ?? quienEncadena,
                                                        c.HechizoOrigen, c.NivelOrigen);
                    }
                }

                if (c.EnganchePendiente)
                {
                    await AnunciarElVenenoArmadoAsync(fight, quienLanza, c);
                    continue;
                }

                AvisarSiRetiraPuntos(fight, quienLanza, hechizo, c);

                if (c.CambiaLaRecarga)
                {
                    if (!c.Sobre.IsMonster)
                    {
                        var suya = SessionRegistry.FindByCharacter(c.Sobre.Id);
                        if (suya != null)
                            await suya.SendAsync(ConnectionProtocol.Push(Op.Jxc,
                                Network.FightProtocol.BuildCooldowns(c.Sobre.Id, RecargasDe(c.Sobre))));
                    }
                    continue;
                }

                if (c.ActivaSuelo != 0)
                {
                    var suyos = fight.Glifos.Where(g => g.Dueno == (c.Caster ?? quienLanza).Id
                        && (c.ActivaSuelo == Astresang.World.Combat.EffectSupport.TriggerTraps ? g.Tipo == 400
                            : c.ActivaSuelo == Managers.EffectEngine.ActivaLasRunas ? g.Tipo == 2022
                            : g.Tipo != 2022 && g.Tipo != 400))
                        .ToList();
                    if (c.ActivaSuelo == Astresang.World.Combat.EffectSupport.TriggerTraps)
                    {
                        // A trap goes off once, whoever stands in it and how many: its spell finds its own
                        // targets around its centre (ACTION_FORCE_TRAP_TRIGGER, D1b-120).
                        foreach (var piege in suyos)
                        {
                            if (!piege.Gastado) await FireActivatedTrapAsync(stream, fight, piege);
                        }
                        foreach (var parti in fight.BarrerLosGlifos())
                        {
                            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                                Network.FightProtocol.BuildGlyphGone(parti.Dueno, parti.Id)));
                        }
                        continue;
                    }
                    var prestados = PrestarLosEstados(c.EstadosAlActivar);
                    try
                    {
                        foreach (var glifo in suyos)
                        {
                            // A monster's rune goes off once (D1a-40): Kabahal's, activated twice by
                            // the same spell, summoned an Arm, then fired again under it and again.
                            bool runaDeMonstruo = glifo.Tipo == 2022 && fight.Buscar(glifo.Dueno) is { IsMonster: true };
                            if (glifo.Tipo == 2022 && glifo.Gastado) continue;   // usée ou remplacée (D1b-236, 149)
                            bool pris = false;
                            // D1b-236 : un glyphe qui lance un sort qui l'active de nouveau (la Rainikrone, sort 8916 : deux
                            // runes qui lancent 8916, puis l'activation des runes) s'appelait lui-même sans fin : dépassement
                            // de pile, serveur tombé (29/11 9 h 49). Un glyphe en train de partir ne repart pas ; une rune posée
                            // par la cascade elle-même ne part pas ; la chaîne a le plafond de DispararLosGlifosAsync.
                            var enCours = GlifosEnCours.GetOrCreateValue(fight);
                            var plafondId = PlafondDesRunes.GetOrCreateValue(fight);
                            if (HondoDeLaCadena.GetOrCreateValue(fight).Value > 0 && glifo.Id > plafondId.Value) continue;
                            if (HondoDeLaCadena.GetOrCreateValue(fight).Value == 0)
                                plafondId.Value = fight.Glifos.Count == 0 ? 0 : fight.Glifos.Max(g => g.Id);
                            if (!enCours.Add(glifo.Id)) continue;
                            try
                            {
                                foreach (var quien in TodosLosCombatientes(fight).Where(f => f != null && f.IsAlive && glifo.Cubre(f.CellId)).ToList())
                                {
                                    if (!GlyphCatches(fight, glifo, quien, false)) continue;
                                    var hondo = HondoDeLaCadena.GetOrCreateValue(fight);
                                    if (hondo.Value >= TopeDeCadena)
                                    {
                                        Program.LogDebug($"[Combat] Chaîne de {hondo.Value} déclenchements : coupée au glyphe activé {glifo.Id}.");
                                        break;
                                    }
                                    pris = true;
                                    hondo.Value++;
                                    try
                                    {
                                        await FireOneGlyphAsync(stream, fight, glifo, quien, alPisar: false, activado: true);
                                    }
                                    finally
                                    {
                                        hondo.Value--;
                                    }
                                }
                            }
                            finally
                            {
                                enCours.Remove(glifo.Id);
                            }
                            if (!pris) await FireEmptyMonsterRuneAsync(stream, fight, glifo, c.ActivaSuelo);
                            if (runaDeMonstruo) glifo.Gastado = true;
                        }
                    }
                    finally { DevolverLosEstados(prestados); }
                    continue;
                }

                if (c.Revive > 0)
                {
                    await ResucitarAsync(stream, fight, c.Caster ?? quienLanza, c.HechizoOrigen, c.NivelOrigen,
                                         c.Efecto.EffectId, c.Revive,
                                         c.CasillaDeLaInvocacion >= 0 ? c.CasillaDeLaInvocacion : celdaApuntada);
                    continue;
                }

                if (c.PortailsRetires != null)
                    foreach (var retire in c.PortailsRetires) await RetirerPortailAsync(fight, retire);
                if (c.PortailPose != null) await AnnoncerPortailAsync(fight, c.PortailPose);
                if (c.PortailsFermes != null)
                    foreach (var ferme in c.PortailsFermes) await ActivationPortailAsync(fight, quienLanza.Id, ferme);
                if (c.PortailPose != null || c.PortailsRetires != null || c.PortailsFermes != null) continue;

                // A glyph, a trap, an aura laid by the spell: shown, with its cells and the colour
                // its row carries. It fired unseen before -- the player died on a glyph he had no
                // way of seeing.
                if (c.Glifo != null)
                {
                    var dueno = c.Caster ?? quienLanza;
                    int apuntada = c.Glifo.Centro >= 0 ? c.Glifo.Centro : c.Glifo.Casillas.FirstOrDefault();
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildSpellGlyph(dueno.Id, c.Glifo.Id, c.Glifo.Casillas, apuntada,
                                                              c.Glifo.Hechizo, c.HechizoOrigen, c.NivelOrigen,
                                                              c.Glifo.Color)));
                    Program.LogDebug($"[Combat] Glyphe {c.Glifo.Id} de {dueno.Id} : {c.Glifo.Casillas.Count} case(s), " +
                                     $"lance {c.Glifo.Hechizo}, couleur {c.Glifo.Color:X6}, prend fin à la ronde {c.Glifo.CaducaEnRonda}.");
                    // D1b-309d : l'aura d'un monstre donne tant qu'on s'y tient, donc dès qu'elle est posée à qui s'y
                    // tient déjà. Qu'Tan 1195 pose la sienne sous lui à sa fin de tour (3941 : état 168, un tour) ;
                    // elle ne partait qu'au début de son tour suivant, quand elle était déjà tombée : jamais de 168,
                    // et la mort d'un Diablotin Tain collé (952 de 56 sous « E168 ») ne le rendait jamais vulnérable.
                    if (EsAuraDeMonstruo(c.Glifo))
                        foreach (var dedans in fight.Todos.Where(f => f.IsAlive && c.Glifo.Cubre(f.CellId)).ToList())
                            if (GlyphCatches(fight, c.Glifo, dedans, false))
                                await FireOneGlyphAsync(stream, fight, c.Glifo, dedans, true);
                    // D1b-236 (149) : la rune qu'elle remplace (EffectEngine.RemplacerLaMemeRune) s'en va, et le client le voit.
                    if (c.Glifo.Tipo == 2022)
                    {
                        var remplacees = fight.Glifos.Where(g => g != c.Glifo && g.Gastado && g.Tipo == 2022
                            && g.Dueno == c.Glifo.Dueno && g.Hechizo == c.Glifo.Hechizo
                            && g.Casillas.SetEquals(c.Glifo.Casillas)).ToList();
                        foreach (var vieille in remplacees)
                        {
                            fight.Glifos.Remove(vieille);
                            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                                Network.FightProtocol.BuildGlyphGone(vieille.Dueno, vieille.Id)));
                        }
                    }
                    continue;
                }

                // What the target dodged of a removal goes out first, and a removal dodged
                // whole is nothing more than that.
                if (c.PuntosEsquivados > 0)
                {
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildPointsDodged(quienLanza.Id,
                            c.Efecto.EffectId is 1079 or 101 or 84 ? ActionPointsCharacteristic : MovementPointsCharacteristic,
                            c.Sobre.Id, c.PuntosEsquivados)));
                    Program.LogDebug($"[POINTS] {c.Sobre.Id} esquive {c.PuntosEsquivados} point(s) de l'effet " +
                                     $"{c.Efecto.EffectId} du sort {hechizo}.");
                    if (c.Buff == null && c.Caracteristica == 0) continue;
                }

                // The 3793 going off now: an action on the target's cell, and nothing kept.
                if (c.Marcador)
                {
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildScriptMarker(quienLanza.Id, c.NivelOrigen, c.Sobre.CellId,
                                                                c.HechizoOrigen, c.Efecto.Value)));
                    continue;
                }

                // El 141: mata, y por el mismo camino que un golpe, para que se anuncie igual,
                // se le caigan las invocaciones igual y el combate termine igual.
                if (c.Fulmina)
                {
                    if (!c.Sobre.IsAlive) continue;

                    Program.LogDebug($"[Combat] {(c.Caster ?? quienLanza).Id} foudroie " +
                                     $"{c.Sobre.Id} avec le sort {c.HechizoOrigen} " +
                                     $"({c.Sobre.CurrentHP} de vie).");

                    int dondeEstaba = c.Sobre.CellId;
                    await UnGolpeAsync(stream, fight, c.Caster ?? quienLanza, c.HechizoOrigen,
                                       c.Efecto, 0, c.Sobre, 0, 0, false, 0, fulmina: true);

                    // El 405, «mata y reemplaza»: la Siega saca el bicho EN LA CASILLA del que
                    // acaba de caer, no al lado del que lanza. Si el muerto no ha dejado su sitio
                    // libre, la invocación busca hueco como cualquier otra.
                    if (c.Invoca != 0)
                    {
                        var reemplazo = await InvocarAsync(stream, fight, quienLanza, c.Invoca, grado,
                                           c.EnLaCasillaDelMuerto ? dondeEstaba : celdaApuntada,
                                           c.Efecto.EffectId);
                        // And what the spell writes for it ("U"): a Zœuf's hatchling gets its Bébé state
                        // and its half life there, or it came out whole and laid Zœufs of its own. D1a-25.
                        await AplicarLoDelInvocadoAsync(stream, fight, c.Caster ?? quienLanza, c.HechizoOrigen, c.NivelOrigen, reemplazo);
                    }
                    continue;
                }

                // La vida que se va sin ser un golpe —el «-N% PdV»— y la que se transfiere.
                // No pasan por el motor de daño a propósito: no hay elemento, ni resistencias,
                // ni críticos que aplicar, y meterlas por ahí les inventaría los tres.
                if (c.VidaQueSeVa > 0)
                {
                    var origen = c.Efecto.EffectId == Managers.EffectEngine.SalpicaElDanoFinal
                        ? Astresang.World.Fights.DamageSource.Splash
                        : c.Efecto.EffectId == Managers.EffectEngine.ReparteElDano
                            ? Astresang.World.Fights.DamageSource.Share
                            : fight.CurrentDamageSource != Astresang.World.Fights.DamageSource.Direct
                                ? fight.CurrentDamageSource
                                : Astresang.World.Fights.DamageSources.OfTrigger(disparador);
                    // Said to the game as the share and the reflection are: without a damage line the bar
                    // of a monster, and of anybody else's character, never moved (D1b-120).
                    await PierdeVidaSinGolpeAsync(stream, fight, c.Caster ?? quienLanza, c, origen, anunciar: true,
                        elemento: c.Efecto.EffectId == Managers.EffectEngine.SalpicaElDanoFinal ? fight.ElementoDelDisparo : 0);
                    continue;
                }

                if (c.VidaTransferida > 0)
                {
                    var daLaVida = c.Caster ?? quienLanza;
                    // D1b-233 (lot k) : the amount is read off the giver's life when each row is resolved,
                    // before any is paid, so a 90 on two receivers gave twice what he had and left him at
                    // 0 without dying (13234 grade 2, 90 %, from Mot de Solidarité). He keeps one, as
                    // EffectEngine says he does.
                    int cuanto = Math.Min(c.VidaTransferida, daLaVida.CurrentHP - 1);
                    if (cuanto <= 0) continue;
                    daLaVida.TakeDamage(cuanto);
                    c.Sobre.CurrentHP = Math.Min(c.Sobre.MaxHP,
                                                 c.Sobre.CurrentHP + cuanto);

                    Program.LogDebug($"[Combat] {daLaVida.Id} transfère {cuanto} de vie " +
                                     $"à {c.Sobre.Id}.");

                    await RefrescarLaVidaAsync(stream, fight, daLaVida, quienLanza);
                    await RefrescarLaVidaAsync(stream, fight, c.Sobre, quienLanza);
                    continue;
                }

                if (c.NestedDamage)
                {
                    Fighter animationCaster = c.AnimationCaster ?? c.Caster ?? quienLanza;
                    var animationGrade = LimitesDeGrado(c.HechizoOrigen, c.NivelOrigen);
                    if (animationGrade.LevelId > 0)
                    {
                        // A TODOS, no al socket que atiende. La animacion del rebote la tienen
                        // que ver los dos bandos: contra monstruos daba igual porque solo hay una
                        // persona mirando, pero en un desafio o en un koliseo el rival se quedaba
                        // sin ver de donde a donde salta la flecha.
                        await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                            Network.FightProtocol.BuildAction(
                                animationCaster.Id,
                                Network.FightProtocol.Cast,
                                Network.FightProtocol.CastAt(
                                    animationCaster.Id, c.Sobre.Id, c.Sobre.CellId,
                                    c.HechizoOrigen, animationGrade.LevelId,
                                    c.CriticalDamage),
                                Network.FightProtocol.CastDetail)));
                        Program.LogDebug($"[Combat] Animation du sort imbriqué {c.HechizoOrigen} " +
                                         $"{animationCaster.Id} -> {c.Sobre.Id} sur la case " +
                                         $"{c.Sobre.CellId} (niveau {animationGrade.LevelId}).");
                    }

                    int lifeBefore = c.Sobre.CurrentHP;
                    var auteurDuCoup = c.Caster ?? quienLanza;
                    int vieDuLanceur = auteurDuCoup.CurrentHP;
                    await UnGolpeAsync(
                        stream, fight, auteurDuCoup, c.HechizoOrigen, c.Efecto,
                        c.DamageElement, c.Sobre, TirarElDado(c.Efecto, fight, auteurDuCoup), c.DamageDistance,
                        c.CriticalDamage, c.DamageSpellBonus,
                        fromTurnTrigger: disparador != Managers.EffectEngine.AlLanzar,
                        origen: OrigenDe(fight, disparador), grade: c.NivelOrigen);
                    if (auteurDuCoup != c.Sobre && auteurDuCoup.CurrentHP != vieDuLanceur)
                        await RefrescarLaVidaAsync(stream, fight, auteurDuCoup, auteurDuCoup);
                    if (c.Sobre.IsAlive && c.Sobre.CurrentHP != lifeBefore)
                        await RefrescarLaVidaAsync(stream, fight, c.Sobre, quienLanza);
                    continue;
                }

                if (c.Caracteristica == ActionPointsCharacteristic || c.Caracteristica == MovementPointsCharacteristic)
                {
                    // The points in his hand change only while he is the one playing: outside
                    // his turn, what he had left when his last turn ended is nobody's business,
                    // and the row itself is what his next turn starts with. No jwe 101/127 for
                    // it: in the 74 removals of the class captures none travels, the sheet and
                    // the row do the telling.
                    //
                    // TRAZA para medir la retirada de puntos: si el número que se ve en pantalla
                    // no cuadra con éste, el desajuste lo pone el cliente y no nosotros.
                    bool deAccion = c.Caracteristica == ActionPointsCharacteristic;
                    bool enSuTurno = fight.CurrentFighter == c.Sobre;
                    if (c.Cuanto < 0 && quienLanza.TeamId != c.Sobre.TeamId)
                        Disparo(c.Sobre, deAccion ? Managers.EffectEngine.AlPerderPA : Managers.EffectEngine.AlPerderPM, quienLanza);
                    int antes = deAccion ? c.Sobre.CurrentAP : c.Sobre.CurrentMP;
                    if (enSuTurno)
                    {
                        if (deAccion) c.Sobre.CurrentAP = Math.Max(0, c.Sobre.CurrentAP + c.Cuanto);
                        else c.Sobre.CurrentMP = Math.Max(0, c.Sobre.CurrentMP + c.Cuanto);
                    }
                    Program.LogDebug($"[POINTS] {(deAccion ? "PA" : "PM")} de {c.Sobre.Id} : {antes} -> " +
                                     $"{(deAccion ? c.Sobre.CurrentAP : c.Sobre.CurrentMP)} ({c.Cuanto:+#;-#;0}) par l' " +
                                     $"effet {c.Efecto.EffectId} du sort {hechizo}" +
                                     (enSuTurno ? "" : " (hors de son tour : compte pour le suivant)") +
                                     $"; maximum {(deAccion ? c.Sobre.MaxAP : c.Sobre.MaxMP)}, envoûtements dessus : " +
                                     $"{c.Sobre.Buffs.De(c.Caracteristica, fight.RoundNumber)}");

                    fichas.Add((c.Sobre.Id, c.Caracteristica));
                }
                else if (c.Caracteristica != 0)
                {
                    if (c.Caracteristica == AlcanceCaracteristica && c.Cuanto < 0 && quienLanza.TeamId != c.Sobre.TeamId)
                        Disparo(c.Sobre, Managers.EffectEngine.AlPerderAlcance, quienLanza);

                    // Y CUALQUIER OTRA caracteristica que el embrujo haya movido: la potencia, el
                    // alcance, los daños… Aqui no se tocaba nada, asi que un "+250 de potencia" se
                    // apuntaba en el motor -y el daño subia de verdad- pero el panel del cliente
                    // seguia enseñando el numero de antes, y parecia que el embrujo no hacia nada.
                    fichas.Add((c.Sobre.Id, c.Caracteristica));
                }

                // The shield's sheet entry, and the caster's turn end when the effect asks for
                // it (Tymadura's 1031), once everything of this cast has gone out.
                if (c.Escudo > 0)
                {
                    fichas.Add((c.Sobre.Id, Managers.EffectEngine.ShieldCharacteristic));
                    var escudos = StatisticsBehind(fight, quienLanza);
                    if (escudos != null) escudos.ShieldsGiven += c.Escudo;
                }
                if (c.AcabaElTurno) fight.EndTurnRequested = true;

                // Y si era un ROBO, lo que se le ha quitado a uno se le da al otro.
                if (c.LeDaAlLanzador > 0 && quienLanza != c.Sobre)
                {
                    if (c.Caracteristica == ActionPointsCharacteristic)
                    {
                        quienLanza.CurrentAP += c.LeDaAlLanzador;
                        fichas.Add((quienLanza.Id, ActionPointsCharacteristic));
                    }
                    else if (c.Caracteristica == MovementPointsCharacteristic)
                    {
                        quienLanza.CurrentMP += c.LeDaAlLanzador;
                        fichas.Add((quienLanza.Id, MovementPointsCharacteristic));
                    }
                }

                if (c.KamasAVoler > 0)
                    await VolerDesKamasAsync(fight, c.Caster ?? quienLanza, c.Sobre, c.KamasAVoler);

                // Las curaciones.
                if (c.Cura > 0)
                {
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildHeal(quienLanza.Id, c.Cura, c.Sobre.Id)));
                    AnotarLaCura(fight, quienLanza, c.Sobre, c.Cura);
                    Program.LogDebug($"[Combat] Soin de {c.Cura} sur {c.Sobre.Id} par l'effet {c.Efecto.EffectId} " +
                                     $"du sort {c.HechizoOrigen} ; reste à {c.Sobre.CurrentHP}/{c.Sobre.MaxHP}.");
                    Program.LogDebug($"[Combat] {quienLanza.Id} soigne {c.Cura} PV à {c.Sobre.Id} ; " +
                                     $"reste à {c.Sobre.CurrentHP}/{c.Sobre.MaxHP}.");

                    // El Sin Corazon: curarse uno mismo vale, que le curen a uno no.
                    await ChallengeWatcher.HealedAsync(stream, fight, quienLanza, c.Sobre);
                    Disparo(c.Sobre, Managers.EffectEngine.AlSerCurado, quienLanza);
                    Disparo(quienLanza, Managers.EffectEngine.AlCurar, c.Sobre);

                    // The absolute sheet goes out once, after every consequence.
                    vidasCambiadas[c.Sobre.Id] = c.Sobre;
                    continue;
                }

                // D1b-233 : the double of a player (180, the Sram's Double and Comploteur): his sheet, his
                // look, a summon's slot; then what the spell writes for it ("U"), as for any summon.
                if (c.DobleDeJugador)
                {
                    var suyo = c.Caster ?? quienLanza;
                    var doble = await InvocarElDobleDelJugadorAsync(stream, fight, suyo,
                        c.CasillaDeLaInvocacion >= 0 ? c.CasillaDeLaInvocacion : celdaApuntada);
                    await AplicarLoDelInvocadoAsync(stream, fight, suyo, c.HechizoOrigen, c.NivelOrigen, doble);
                    if (doble != null) await RevisarLosRecuentosAsync(stream, fight);
                    continue;
                }

                // Los que sacan un bicho al tablero.
                if (c.Invoca != 0)
                {
                    // Owned by whoever cast the spell that summons -- a sub-cast's own caster -- at
                    // that spell's grade; and what the spell writes for it ("U") done on it.
                    var invoca = c.Caster ?? quienLanza;
                    int suGrado = c.EsDoble ? invoca.GradeIndex + 1 : c.NivelOrigen;
                    if (InvocationsEnZone.EstSortEnchaine(c.HechizoOrigen) && c.Efecto.DiceSide > 0)
                        suGrado = c.Efecto.DiceSide;
                    var nuevo = await InvocarAsync(stream, fight, invoca, c.Invoca, suGrado,
                                                   c.CasillaDeLaInvocacion >= 0 ? c.CasillaDeLaInvocacion : celdaApuntada,
                                                   c.EsDoble ? Network.FightProtocol.Invoca : c.Efecto.EffectId,
                                                   c.EsDoble);
                    await AplicarLoDelInvocadoAsync(stream, fight, invoca, c.HechizoOrigen, c.NivelOrigen, nuevo);
                    if (nuevo != null) await RevisarLosRecuentosAsync(stream, fight);
                    continue;
                }

                // Glyphs taken off the board by a 2018: one jwe 310 each, as when they fall.
                if (c.GlifosQuitados != null)
                {
                    foreach (var g in c.GlifosQuitados)
                    {
                        await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                            Network.FightProtocol.BuildGlyphGone(g.Dueno, g.Id)));
                    }
                    Program.LogDebug($"[Combat] {quienLanza.Id} dissipe {c.GlifosQuitados.Count} glyphe(s) de {c.Sobre.Id}.");
                    continue;
                }

                // Los que mueven a alguien de sitio: se anuncia adónde ha ido a parar.
                if (c.Sigue)
                {
                    // Announced as the jump the client knows: the wire of a walk outside its
                    // walker's turn is not measured, and a wrong one would freeze the client.
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildTeleport(c.Sobre.Id, c.Sobre.Id, c.CasillaHasta)));
                    Program.LogDebug($"[Combat] {c.Sobre.Id} suit {(c.Caster ?? quienLanza).Id} : de {c.CasillaDesde} à {c.CasillaHasta}.");
                    movidos.Add(c.Sobre);
                    continue;
                }

                if (c.Ilusiones != null && quienLanza.IsMonster)
                {
                    // A monster's copies go out as his summons, the block the client knows for a
                    // monster: the 1097 block was only ever measured on a person. Nothing hides
                    // him from his own side, which has no client.
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildTeleport(quienLanza.Id, quienLanza.Id, c.CasillaHasta)));
                    foreach (var copia in c.Ilusiones)
                    {
                        await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                            Network.FightProtocol.BuildSummon(
                                quienLanza.Id, copia.Id, copia.CellId, FacingOf(fight, copia),
                                quienLanza.LookBoneId, quienLanza.MonsterId, quienLanza.GradeIndex + 1, FullSheetOf(copia))));
                    }
                    await ReenviarLaListaAsync(fight);
                    Program.LogDebug($"[Combat] {quienLanza.Id} saute de {c.CasillaDesde} à " +
                                     $"{c.CasillaHasta} et laisse {c.Ilusiones.Count} illusions.");
                    movidos.Add(quienLanza);
                    continue;
                }

                if (c.Ilusiones != null)
                {
                    // In the capture's order: the switch to hidden, the teleport, one block per
                    // copy. The copy's f7 points at the original on the cell he LEFT.
                    //
                    // THE SWITCH GOES TO HIS OWN SIDE ONLY. The capture is the Tymador's own
                    // client, and there the real server marks the original with visibility
                    // state 1, which the client draws as the translucent one among opaque
                    // copies: that is how he tells himself apart. Sent to everybody, the enemy
                    // got the same hint and the copies were pointless. What the enemy's client
                    // receives is not measured -- there is no capture from the other side --
                    // so it gets nothing, which leaves the original and the copies alike.
                    await ASuBandoAsync(fight, quienLanza.TeamId, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildVisibility(quienLanza.Id, quienLanza.Id,
                                                              Network.FightProtocol.Hidden)));
                    quienLanza.HiddenAmongCopies = true;
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildTeleport(quienLanza.Id, quienLanza.Id, c.CasillaHasta)));
                    byte[] look = NormalFightLook(quienLanza);

                    // Two blocks per copy. His own side gets the captured one -- no identity,
                    // a monster's mould of a sheet -- and the other side gets the copy dressed
                    // as him, or hovering it would show no name where hovering him shows his.
                    var ficha = DatabaseManager.GetCharacterById(quienLanza.Id);
                    var comoEl = Network.FightProtocol.PlayerIdentity(ficha?.Breed ?? 0, quienLanza.Name,
                                                                      ficha?.Sex ?? 0, quienLanza.Level);
                    var suFicha = FullSheetOf(quienLanza, conTraza: false);
                    int elOtroBando = quienLanza.TeamId == FightInstance.Azules ? FightInstance.Rojos : FightInstance.Azules;
                    foreach (var copia in c.Ilusiones)
                    {
                        await ASuBandoAsync(fight, quienLanza.TeamId, ConnectionProtocol.Push(Op.Jwe,
                            Network.FightProtocol.BuildIllusion(
                                quienLanza.Id, copia.Id, copia.CellId, FacingOf(fight, copia),
                                c.CasillaDesde, FacingOf(fight, quienLanza),
                                Network.FightProtocol.IllusionSheet(quienLanza.Level), look)));
                        await ASuBandoAsync(fight, elOtroBando, ConnectionProtocol.Push(Op.Jwe,
                            Network.FightProtocol.BuildIllusion(
                                quienLanza.Id, copia.Id, copia.CellId, FacingOf(fight, copia),
                                c.CasillaDesde, FacingOf(fight, quienLanza),
                                suFicha, look, identity: comoEl)));
                    }
                    Program.LogDebug($"[Combat] {quienLanza.Id} saute de {c.CasillaDesde} à " +
                                     $"{c.CasillaHasta} et laisse {c.Ilusiones.Count} illusions.");
                    movidos.Add(quienLanza);
                    continue;
                }

                if (c.Carga)
                {
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildCarry(quienLanza.Id, c.CasillaDesde, c.Sobre.Id)));
                    Program.LogDebug($"[Combat] {quienLanza.Id} porte {c.Sobre.Id} depuis la case {c.CasillaDesde}.");
                    continue;
                }
                if (c.Lanza)
                {
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildThrow(quienLanza.Id, c.Sobre.Id, c.CasillaHasta)));
                    Program.LogDebug($"[Combat] {quienLanza.Id} lance {c.Sobre.Id} sur la case {c.CasillaHasta}.");
                    movidos.Add(c.Sobre);
                    continue;
                }

                if (c.Mueve && c.MueveTambien && c.Efecto.EffectId == Astresang.World.Combat.EffectSupport.SwapPositions)
                {
                    // A swap is ONE frame for the two: jwe 8 with the caster's old cell, the
                    // other and his old cell. Measured on Jugarreta and Impostura; two slides
                    // was what we sent.
                    // The one who swaps is the row's caster (Tambien), not the parent's: the double's 12964,
                    // set off by a hook in the Sram's name, went out as "the Sram swaps with the Sram" (D1b-233).
                    var quienCambia = c.Tambien ?? quienLanza;
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildSwap(quienCambia.Id, c.CasillaDesdeDelOtro,
                                                        c.Sobre.Id, c.CasillaDesde)));
                    Program.LogDebug($"[Combat] {quienCambia.Id} et {c.Sobre.Id} échangent " +
                                     $"{c.CasillaDesdeDelOtro} et {c.CasillaDesde}.");
                    movidos.Add(c.Sobre);
                    movidos.Add(c.Tambien);
                    Disparo(c.Sobre, Managers.EffectEngine.AlCambiarDeSitio, quienLanza);
                    Disparo(c.Tambien, Managers.EffectEngine.AlCambiarDeSitio, quienLanza);
                    continue;
                }

                if (c.Mueve && (EsTeletransporte(c.Efecto.EffectId) || c.Efecto.EffectId == EffectSupport.UsePortal))
                {
                    // A teleport is a jwe 4 with where and who, in the 581 of the captures; a
                    // slide with from and to is what we sent for it. When it is somebody else
                    // who moves -- the bomb Colado mirrors -- the frame goes out in HIS name:
                    // "jwe f3=-17 f14=4 f35{f1=328 f2=-17}", three casts out of three.
                    if (c.TraverseesDePortails != null)
                        await AnnoncerUnDeplacementParPortailsAsync(fight, quienLanza, c);
                    else
                        await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                            Network.FightProtocol.BuildTeleport(c.Sobre.Id, c.Sobre.Id, c.CasillaHasta)));
                    Program.LogDebug($"[Combat] Le sort {hechizo} téléporte {c.Sobre.Id} " +
                                     $"de la case {c.CasillaDesde} à la {c.CasillaHasta}.");
                    movidos.Add(c.Sobre);
                    if (c.TraverseesDePortails != null) voyageurs.Add(c.Sobre);
                    else
                    {
                        Disparo(c.Sobre, Managers.EffectEngine.AlSerTeletransportado, quienLanza);
                        Disparo(c.Sobre, Managers.EffectEngine.AlSerMovido, quienLanza);
                    }

                    // A telefrag: the one who stood there goes to the cell the other left.
                    if (c.Tambien != null)
                    {
                        await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                            Network.FightProtocol.BuildTeleport(c.Tambien.Id, c.Tambien.Id, c.CasillaHastaDelOtro)));
                        Program.LogDebug($"[Combat] Téléfrag : {c.Tambien.Id} passe de {c.CasillaDesdeDelOtro} " +
                                         $"à {c.CasillaHastaDelOtro}.");
                        movidos.Add(c.Tambien);
                        Disparo(c.Tambien, Managers.EffectEngine.AlSerTeletransportado, quienLanza);
                        Disparo(c.Tambien, Managers.EffectEngine.AlSerMovido, quienLanza);
                        Disparo(c.Sobre, Managers.EffectEngine.AlCambiarDeSitio, quienLanza);
                        Disparo(c.Tambien, Managers.EffectEngine.AlCambiarDeSitio, quienLanza);
                    }
                    continue;
                }

                if (c.Mueve)
                {
                    // Por el cable, un desplazamiento viaja SIEMPRE como el 5, whatever moved
                    // it and whichever way it went. It used to pick 6 for a move towards the
                    // caster; measured over the 400 captures, 553 displacements travel as 5 and
                    // not one as 6 -- Imantación's pull and the Tymobot's Aspirador included.
                    int comoViaja = Network.FightProtocol.Alejarse;

                    if (c.TraverseesDePortails != null)
                        await AnnoncerUnDeplacementParPortailsAsync(fight, quienLanza, c);
                    else
                        await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                            Network.FightProtocol.BuildDisplacement(
                                quienLanza.Id, comoViaja, c.Sobre.Id,
                                c.CasillaDesde, c.CasillaHasta)));
                    Program.LogDebug($"[Combat] Le sort {hechizo} déplace {c.Sobre.Id} " +
                                     $"de la case {c.CasillaDesde} à la {c.CasillaHasta}.");

                    // A QUIEN LO MUEVEN TAMBIÉN PISA. El suelo sólo saltaba andando, así que
                    // meter a alguien en un muro de un empujón o de un tirón no le hacía nada
                    // -- ni el muro, ni una trampa, ni un glifo del feca.
                    movidos.Add(c.Sobre);
                    if (c.TraverseesDePortails != null)
                        foreach (var _ in c.TraverseesDePortails) voyageurs.Add(c.Sobre);
                    Disparo(c.Sobre, Managers.EffectEngine.AlSerEmpujado, quienLanza);
                    if (Managers.EffectEngine.EsTiron(c.Efecto.EffectId))
                        Disparo(c.Sobre, Managers.EffectEngine.AlSerAtraido, quienLanza);
                    Disparo(c.Sobre, Managers.EffectEngine.AlSerMovido, quienLanza);

                    // Y el segundo, si el efecto movía a dos. Es el intercambio de posiciones:
                    // sin este anuncio el cliente deja al lanzador pintado donde estaba, y a
                    // partir de ahí su tablero y el nuestro ya no coinciden en nada.
                    if (c.MueveTambien)
                    {
                        await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                            Network.FightProtocol.BuildDisplacement(
                                quienLanza.Id, comoViaja, c.Tambien.Id,
                                c.CasillaDesdeDelOtro, c.CasillaHastaDelOtro)));
                        Program.LogDebug($"[Combat] Et déplace {c.Tambien.Id} de la case " +
                                         $"{c.CasillaDesdeDelOtro} à la {c.CasillaHastaDelOtro}.");
                    }

                    await DanoDeColisionAsync(stream, fight, quienLanza, c);
                    continue;
                }

                // Y el que NO se ha movido ni una casilla pero se ha estampado igual. El motor
                // devuelve una consecuencia sin desplazamiento, y el servidor real hace lo mismo:
                // en ese caso no manda el mensaje de movimiento, sólo el del golpe.
                if (c.CollisionDamage > 0)
                {
                    await DanoDeColisionAsync(stream, fight, quienLanza, c);
                    continue;
                }

                // A state being removed, or effect 406 ("removes the spell's effects"). This is what
                // brings Rage back down cleanly, and what takes the beast form off at once with
                // Apaisement/Affection.
                bool quitaApariencia = false;
                // A dispel that took something: Nelween answers it, on whoever was dispelled. D1a-26.
                if (c.Efecto.EffectId == Managers.EffectEngine.Desembrujar && c.BuffsQuitados.Count > 0)
                    Disparo(c.Sobre, Managers.EffectEngine.AlSerDesembrujado, quienLanza);
                // A dispelled vitality row gives back the life it moved (D1a-59).
                if (Managers.VidaDeLosEmbrujos.Devolver(c.Sobre, c.BuffsQuitados, out int devueltaAlDesembrujar) > 0)
                {
                    await AnunciarLaVidaDevueltaAsync(fight, c.Sobre, devueltaAlDesembrujar);
                    await RefrescarLaVidaAsync(stream, fight, c.Sobre, quienLanza);
                }
                foreach (var quitado in c.BuffsQuitados)
                {
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jya,
                        Network.FightProtocol.BuildBuffGone(c.Sobre.Id, quitado.Numero)));
                    if (quitado.Estado != 0 && quitado.EffectId == Astresang.World.Combat.EffectSupport.AddState
                        && !c.Sobre.Buffs.TieneEstado(quitado.Estado))
                        Disparo(c.Sobre, Managers.EffectEngine.AlQuitarseElEstado(quitado.Estado), quienLanza);
                    // The 952 holding a state off went, and he still has it: it is back on.
                    if (quitado.Estado != 0 && quitado.EffectId == Astresang.World.Combat.EffectSupport.DisableState
                        && c.Sobre.Buffs.TieneEstado(quitado.Estado))
                        Disparo(c.Sobre, Managers.EffectEngine.AlActivarseElEstado(quitado.Estado), quienLanza);
                    if (quitado.Apariencia != 0) quitaApariencia = true;
                    if (quitado.Caracteristica != 0 &&
                        quitado.Caracteristica != ActionPointsCharacteristic &&
                        quitado.Caracteristica != MovementPointsCharacteristic)
                    {
                        fichas.Add((c.Sobre.Id, quitado.Caracteristica));
                    }
                }
                if (quitaApariencia)
                {
                    await AnnounceAppearanceAsync(stream, c.Sobre,
                        c.Sobre.Buffs.AparienciaEn(fight.RoundNumber));
                }

                // A 406 says so after the rows it took: "jwe 406 f33{f2: the spell, f4: on
                // whom}" behind the three jya of Furor's recast in its capture, and behind
                // Tempestad de Potencia's in hers.
                if (c.Efecto.EffectId == Astresang.World.Combat.EffectSupport.RemoveSpellEffects
                    && c.BuffsQuitados.Count > 0)
                {
                    int hechizoQuitado = c.Efecto.Value != 0 ? c.Efecto.Value : c.Efecto.DiceNum;
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildSpellEffectsRemoved(quienLanza.Id, hechizoQuitado, c.Sobre.Id)));
                }

                // The rows the new one replaced go first, gone and expired: Espada del Juicio
                // cast again is "jya 9, jwe 514 {9}, jxm 13" in its capture, never a jxm that
                // reuses the number.
                foreach (var relevado in c.Relevados)
                {
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jya,
                        Network.FightProtocol.BuildBuffGone(c.Sobre.Id, relevado.Numero)));
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildBuffExpired(c.Sobre.Id, relevado.Numero)));
                    if (relevado.Caracteristica != 0 &&
                        relevado.Caracteristica != ActionPointsCharacteristic &&
                        relevado.Caracteristica != MovementPointsCharacteristic)
                    {
                        fichas.Add((c.Sobre.Id, relevado.Caracteristica));
                    }
                }

                if (c.Buff == null) continue;

                // A row that waits: one jxm with trigger "Y", the activation round as its
                // expiry and in its f12, hidden from the panel. What it holds goes out when
                // its round comes, from ApplyDuePendingAsync.
                if (c.Buff.Pendiente)
                {
                    c.Buff.Critico = c.Critico;
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jxm,
                        Network.FightProtocol.BuildBuff(
                            c.Sobre.Id, quienLanza.Id, c.Buff.Numero, c.Efecto.EffectId,
                            c.Efecto.EffectUid, c.Efecto.Value, c.Efecto.DiceNum, c.Efecto.DiceSide,
                            c.HechizoOrigen, Managers.EffectEngine.Esperando, c.Buff.EmpiezaEnRonda,
                            c.Efecto.Dispellable, Network.FightProtocol.HiddenFamily, c.NivelOrigen,
                            critico: c.Critico, activacion: c.Buff.EmpiezaEnRonda)));
                    Program.LogDebug($"[Combat] Envoûtement {c.Buff.Numero} sur {c.Sobre.Id} en attente : effet " +
                                     $"{c.Efecto.EffectId} du sort {c.HechizoOrigen}, se déclenche à la ronde " +
                                     $"{c.Buff.EmpiezaEnRonda}.");
                    continue;
                }

                // A characteristic's row worth zero is known, and changes nothing. And the spell named is
                // the row's own, not the one that chained it (D1b-120).
                if (c.SoloParaElPanel && NoSabeAplicarse(c.Efecto.EffectId)
                    && DatabaseManager.EffectMeta(c.Efecto.EffectId).Characteristic == 0)
                {
                    Program.LogDebug($"[Combat] L'effet {c.Efecto.EffectId} du sort {(c.HechizoOrigen != 0 ? c.HechizoOrigen : hechizo)} " +
                                     $"ne sait pas encore s'appliquer ; envoyé tel quel au panneau " +
                                     $"(valeur {c.Efecto.Value}, dé {c.Efecto.DiceNum}/{c.Efecto.DiceSide}).");
                }

                // Un efecto con varios disparadores se anuncia una vez por cada uno, que es lo que
                // hace el servidor real.
                var (categoria, boost) = DatabaseManager.EffectFamily(c.Efecto.EffectId);
                int familia = Network.FightProtocol.FamiliaDelEmbrujo(c.Efecto.EffectId, categoria, boost);

                // La ronda EN LA QUE SE CAE, no lo que le queda: así lo manda el servidor real.
                int rondas = c.Buff.CaducaEnRonda;

                // A landed removal is announced as the loss it turned out to be: "-N PA" with
                // the N that landed, the family of that effect, and no dice of its own.
                int efectoAnunciado = c.EfectoEnElCable != 0 ? c.EfectoEnElCable : c.Efecto.EffectId;
                int dadoAnunciado = c.EfectoEnElCable != 0 ? -c.Cuanto
                                  : c.FilaEnganchada && c.Efecto.DiceNum == 0 ? c.Efecto.Value
                                  : c.Efecto.DiceNum;
                int caraAnunciada = c.EfectoEnElCable != 0 ? 0 : c.Efecto.DiceSide;
                if (c.EfectoEnElCable != 0)
                {
                    var (categoriaCable, boostCable) = DatabaseManager.EffectFamily(efectoAnunciado);
                    familia = Network.FightProtocol.FamiliaDelEmbrujo(efectoAnunciado, categoriaCable, boostCable);
                }

                // The critical flag is the ROW's: a row out of a spell's critical list, at
                // whatever depth of the chain. Virtud's critical shield is "1040 dice 1100 f9=1
                // uid 383796", 29723's own critical row; Tumulto's critical cast puts 13154's
                // ordinary "+20", which has no critical list, without the flag.
                c.Buff.Critico = c.Critico;
                foreach (var d in c.Efecto.Disparadores())
                {
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jxm,
                        Network.FightProtocol.BuildBuff(
                            c.Sobre.Id, quienLanza.Id, c.Buff.Numero, efectoAnunciado,
                            c.Efecto.EffectUid, c.Efecto.Value, dadoAnunciado, caraAnunciada,
                            c.HechizoOrigen, d, rondas, c.Efecto.Dispellable, familia,
                            c.NivelOrigen, c.Critico)));
                }
                if (c.Buff.Estado != 0 && c.Efecto.EffectId == Astresang.World.Combat.EffectSupport.AddState
                    && !(c.Relevados?.Any(r => r.Estado == c.Buff.Estado) ?? false)
                    && c.Sobre.Buffs.Puestos.Count(b => b.Estado == c.Buff.Estado
                                                       && b.EffectId == Astresang.World.Combat.EffectSupport.AddState) == 1)
                {
                    Disparo(c.Sobre, Managers.EffectEngine.AlPonerseElEstado(c.Buff.Estado), quienLanza);
                    if (c.Sobre.Buffs.TieneEstado(c.Buff.Estado))
                        Disparo(c.Sobre, Managers.EffectEngine.AlActivarseElEstado(c.Buff.Estado), quienLanza);
                }

                if (c.Apariencia != 0)
                {
                    await AnnounceAppearanceAsync(stream, c.Sobre, c.Apariencia);
                }

                Program.LogDebug($"[Combat] Envoûtement {c.Buff.Numero} sur {c.Sobre.Id} : effet " +
                                 $"{c.Efecto.EffectId}" +
                                 (c.Caracteristica != 0 ? $", caractéristique {c.Caracteristica} {c.Cuanto:+#;-#;0}" : "") +
                                 (c.Buff.Estado != 0 ? $", état {c.Buff.Estado}" : "") +
                                 (c.Buff.HechizoAfectado != 0
                                     ? $", {Ajouts.Commun.MotsDuJournal.Mot(Ajouts.Commun.MotsDuJournal.AspectSort, c.Buff.Sobre)} {c.Buff.Cuanto:+#;-#;0} du sort {c.Buff.HechizoAfectado}"
                                     : "") +
                                 $", jusqu'à la ronde {c.Buff.CaducaEnRonda}.");
            }

            // Y ahora si, el suelo de quien haya acabado en otra casilla. A QUIEN LO EMPUJAN
            // TAMBIEN PISA: el suelo solo saltaba andando, asi que meter a alguien en un muro de
            // un empujon o de un tiron no le hacia nada -- ni el muro, ni una trampa, ni un glifo
            // del feca.
            foreach (var movido in movidos) CarriedFollows(fight, movido);
            foreach (var voyageur in voyageurs) await DispararLePassageAsync(stream, fight, voyageur);

            if (movidos.Count > 0)
            {
                await ReconciliarLosMurosAsync(stream, fight);
                foreach (var movido in movidos)
                {
                    if (movido == null || !movido.IsAlive) continue;
                    await DispararLosGlifosAsync(stream, fight, movido, alPisar: true,
                                                 byDisplacement: true);
                }
            }

            foreach (var cambiado in vidasCambiadas.Values)
                await RefrescarLaVidaAsync(stream, fight, cambiado, quienLanza);

            foreach (var (quien, caracteristica) in fichas)
            {
                var ficha = fight.Buscar(quien);
                if (ficha == null) continue;
                var refresco = Refresco(ficha, caracteristica, fight.RoundNumber, fight.CurrentFighter == ficha);

                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                    Network.FightProtocol.BuildSequenceStart(quien, Network.FightProtocol.SheetSequence)));
                await FichaATodosAsync(fight, quien, refresco);
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                    Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), quien,
                                                           Network.FightProtocol.SheetSequence)));
            }

            await AnunciarElAlcanceAsync(stream, fight, consecuencias);

            await RedibujarLasBombasAsync(fight, tamanosAntes);

            // Étape D1b-233o : gone invisible or seen again by this cast, the clients are told.
            await AnunciarLaInvisibilidadAsync(fight);

            foreach (var (quienSalta, queSalta, fuente) in disparos)
            {
                var antes = fight.TriggeringAttacker;
                fight.TriggeringAttacker = fuente;
                if (queSalta == Managers.EffectEngine.AlSerCurado)
                {
                    // D1b-308 : a heal is life gained (VA) and life moved (V) as well; a row
                    // that lists H, VA and V goes off once, as on a blow.
                    var filasAntes = AbrirElGolpe(fight);
                    try
                    {
                        await DispararAsync(stream, fight, quienSalta, queSalta);
                        await DispararAsync(stream, fight, quienSalta, Managers.EffectEngine.AlGanarVida);
                        await DispararAsync(stream, fight, quienSalta, Managers.EffectEngine.AlCambiarLaVida);
                    }
                    finally { CerrarElGolpe(fight, filasAntes); }
                }
                else await DispararAsync(stream, fight, quienSalta, queSalta);
                fight.TriggeringAttacker = antes;
            }
        }

        /// <summary>
        /// The jwe 149 with the new scale for every bomb whose combo size moved during a cast.
        /// Measured in "tymador-explobomba resiliente": one at the tail of every step that
        /// changes the rung. See <see cref="Managers.Combo.SizeOf"/> for the number.
        /// </summary>
        private static async Task RedibujarLasBombasAsync(FightInstance fight, Dictionary<long, int> tamanosAntes)
        {
            foreach (var bomba in TodosLosCombatientes(fight))
            {
                if (bomba == null || !bomba.IsAlive || !EsBomba(bomba.MonsterId)) continue;
                int tamano = Managers.Combo.SizeOf(bomba, fight.RoundNumber);
                if (tamanosAntes.TryGetValue(bomba.Id, out int antes) && antes == tamano) continue;
                if (!tamanosAntes.ContainsKey(bomba.Id) && tamano == Managers.Combo.BaseSize) continue;

                byte[] aspecto = Network.FightProtocol.WithScale(NormalFightLook(bomba), tamano);
                if (aspecto.Length == 0) continue;
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildLookChanged(bomba.Id, aspecto)));
                Program.LogDebug($"[Combo] La bombe {bomba.Id} grandit à {tamano}% " +
                                 $"au niveau {Managers.Combo.LevelOf(bomba)}.");
            }
        }

        /// <summary>
        /// El alcance que han cambiado los embrujos, hechizo por hechizo (hnd y hnk).
        ///
        /// Esto FALTABA ENTERO, y es la razón de que dar alcance no sirviera de nada. El jxm que
        /// ya mandábamos es byte a byte el del servidor real —mismo f1, f4, f6, f8, f10, f14—
        /// pero ése sólo alimenta el panel de efectos: el cliente enseñaba «Disparos Lejanos: +6
        /// de alcance máximo» y seguía iluminando las mismas casillas.
        ///
        /// Las casillas las calcula el cliente con el hnd, uno por hechizo tocado y modificador.
        ///
        /// AQUÍ SÓLO VA EL HND. La primera versión mandaba detrás la ráfaga de hnk, creyendo que
        /// era la declaración que lo acompañaba, y por eso dar alcance no servía absolutamente de
        /// nada: se ponía el modificador y en la misma ráfaga se le decía al cliente que lo
        /// borrara. El hnk es la RETIRADA, y va cuando el embrujo caduca —está puesto en el bucle
        /// de caducados de ConfirmAsync—.
        ///
        /// Medido con reloj sobre «ocra-disparos lejanos»: al lanzar van 68 hnd y CERO hnk; al
        /// caducar, 68 hnk y CERO hnd, y el ciclo se repite igual cuatro veces. En
        /// «ocra-tiro de repliegue» los 60 hnk aparecen solos, justo delante de los 61 jya, sin un
        /// hnd cerca: el hnk vive por su cuenta.
        ///
        /// Se manda el TOTAL que tiene el hechizo ahora, no lo que acaba de sumar este embrujo:
        /// así dos embrujos sobre el mismo hechizo no se pisan, y quitar uno deja el número bueno.
        /// </summary>
        private static async Task AnunciarElAlcanceAsync(
            NetworkStream stream, FightInstance fight,
            List<Managers.Outcome> consecuencias)
        {
            // Quién y qué hechizo han quedado tocados. Se junta primero para no mandar dos veces
            // lo mismo cuando un hechizo lleva el mínimo y el máximo a la vez.
            var tocados = new List<(Fighter Quien, int Hechizo)>();
            foreach (var c in consecuencias)
            {
                var buff = c.Buff;
                if (buff == null || buff.HechizoAfectado == 0) continue;
                if (buff.Sobre != Astresang.World.Fights.SpellAspect.AlcanceMinimo &&
                    buff.Sobre != Astresang.World.Fights.SpellAspect.AlcanceMaximo) continue;
                if (tocados.Exists(t => t.Quien.Id == c.Sobre.Id && t.Hechizo == buff.HechizoAfectado)) continue;
                tocados.Add((c.Sobre, buff.HechizoAfectado));
            }
            if (tocados.Count == 0) return;

            // Primero todos los valores y después todas las declaraciones, que es el orden de la
            // captura: la ráfaga de hnd va junta y la de hnk detrás.
            foreach (var (quien, hechizo) in tocados)
            {
                int minimo = quien.Buffs.DelHechizo(hechizo, Astresang.World.Fights.SpellAspect.AlcanceMinimo,
                                                    fight.RoundNumber);
                int maximo = quien.Buffs.DelHechizo(hechizo, Astresang.World.Fights.SpellAspect.AlcanceMaximo,
                                                    fight.RoundNumber);

                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Hnd,
                    Network.FightProtocol.BuildSpellModifier(
                        quien.Id, Network.FightProtocol.SpellMinRange, hechizo, minimo)));
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Hnd,
                    Network.FightProtocol.BuildSpellModifier(
                        quien.Id, Network.FightProtocol.SpellMaxRange, hechizo, maximo)));
            }

            Program.LogDebug($"[PORTÉE] Portée annoncée pour {tocados.Count} sort(s) " +
                             "avec hnd et hnk.");
        }

        /// <summary>
        /// Los pasivos y las actitudes, lanzados antes del primer turno.
        ///
        /// Es lo que hace el servidor real y el emulador no hacía: entre el "listo" y el primer
        /// turno mete diez secuencias con dieciséis o diecinueve lanzamientos y entre cincuenta y
        /// cinco y setenta y seis jxm. Son los pasivos del personaje —Negro Ébano, La Sangre de
        /// Sacrogrito, Transposición...— lanzados sobre los combatientes. El cliente llega al turno
        /// uno con la pila de embrujos de cada uno ya montada; aquí llegaba vacía, y el panel de
        /// efectos con ella.
        ///
        /// Lo que se lanza son las ACTITUDES que dan los objetos. No hay que adivinar cuáles son:
        /// las dice el efecto 1175 de cada objeto equipado. Y encajan con lo de la captura, porque
        /// un pasivo y una actitud son la misma clase de cosa: en SpellTemplates, los hechizos que
        /// se lanzan a mano llevan typeId 9 y ninguno de éstos lo lleva —los dofus van con el 732—.
        ///
        /// Cada uno va en su secuencia, con la forma de la captura: jto, el jwe del lanzamiento y
        /// los jxm que salgan, y jwi.
        /// </summary>
        private static async Task CascadaDePasivosAsync(NetworkStream stream, FightInstance fight)
        {
            // Where each one stood when the fight began, for effect 784.
            foreach (var luchador in TodosLosCombatientes(fight))
            {
                if (luchador != null && luchador.CasillaAlEmpezarCombate < 0) luchador.CasillaAlEmpezarCombate = luchador.CellId;
            }

            // Both sides: the red one too, whose monsters bring their behaviour spells and whose
            // player, in a duel, his passives. Only the blue side's ever went off.
            foreach (var quien in fight.Azul.Concat(fight.Rojo).ToList())
            {
                // Over a COPY: see ActitudesAsync.
                foreach (int actitud in quien.Buffs.Actitudes.ToList())
                {
                    int grado = quien.Buffs.GradoDeActitud(actitud);
                    int nivelId = LimitesDeGrado(actitud, grado).LevelId;
                    if (nivelId <= 0) (_, nivelId, _) = Managers.SpellEffects.GradoDe(actitud, quien.Level);

                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                        Network.FightProtocol.BuildSequenceStart(quien.Id,
                                                                 Network.FightProtocol.ActionSequence)));

                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildAction(
                            quien.Id, Network.FightProtocol.Cast,
                            Network.FightProtocol.CastAt(quien.Id, quien.Id, quien.CellId, actitud,
                                                         nivelId, critical: false),
                            Network.FightProtocol.CastDetail)));

                    await AplicarEfectosAsync(stream, fight, quien, actitud, grado, quien,
                                              Managers.EffectEngine.AlLanzar, quien.CellId, armar: false,
                                              encadenadosSinAnuncio: Managers.ClassPassives.SilentOpeningSubcastsOf(actitud));

                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                        Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), quien.Id,
                                                               Network.FightProtocol.ActionSequence)));
                }

                if (quien.Buffs.Actitudes.Count > 0)
                {
                    Program.LogDebug($"[Combat] Cascade de {quien.Buffs.Actitudes.Count} " +
                                     $"attitude(s) de {quien.Id} avant le premier tour.");
                }

                // And a monster's behaviour spell.
                if (quien.Conducta.Spell != 0) await LanzarLaConductaAsync(stream, fight, quien);
            }
        }

        /// <summary>
        /// Las actitudes que dan los objetos, disparadas en su momento.
        ///
        /// Cada dofus y cada trofeo regala un "hechizo" por su efecto 1175, y ese hechizo dice
        /// cuándo hace lo suyo. El Dofus Ocre, por ejemplo, tiene un efecto con el disparador "TB"
        /// —principio del turno— que lanza su propio grado 3, y ése es el que da el punto de acción
        /// si no le han pegado a uno.
        /// </summary>
        internal static Task ActitudesAsync(NetworkStream stream, FightInstance fight,
                                           Fighter quien, string disparador)
            => ConElOrigenAsync(fight, disparador, () => ActitudesConSuOrigenAsync(stream, fight, quien, disparador));

        private static async Task ActitudesConSuOrigenAsync(NetworkStream stream, FightInstance fight,
                                                            Fighter quien, string disparador)
        {
            if (quien == null) return;

            // Whatever the attitudes announce goes inside ONE sequence of the bearer's, the
            // ordinary action one, opened right before the first frame goes out and closed at
            // the end; nothing is written when nothing comes out of them. The client only
            // applies what arrives inside an open jto, and the real server wraps a turn
            // trigger's casts exactly so: "jto{-12,3} jwe 300 ... jwe 103 ... jwi" at the
            // Tymobot's turn end -- which is where its death went out bare, and stayed on the
            // client's board -- and "jto{-12,3} jwe 300 jxm jwi" at its turn start.
            //
            // The opening is left with the fight (SequenceToOpen) and happens inside the
            // senders, not here: opening as soon as the engine returned SOMETHING sent an
            // empty "jto jwi" when that something had nothing to announce -- the Tymobot's
            // death trigger re-casting the state removal its turn end had already done -- and
            // an empty pair is a thing the real server never sends. Behind one the client
            // stopped acknowledging sequences and the fight stood still with the clock in
            // the negative.
            //
            // Nested: a death inside these attitudes fires the dead one's own, so a sequence
            // may already be owed. The inner opening runs the outer one first, so the frames
            // land in order -- outer jto, inner jto -- and the outer still closes last.
            bool abierta = false;
            var debidaAntes = fight.SequenceToOpen;
            Func<Task> abrir = null;
            abrir = async () =>
            {
                if (abierta) return;
                abierta = true;
                if (debidaAntes != null) await debidaAntes();
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                    Network.FightProtocol.BuildSequenceStart(quien.Id, Network.FightProtocol.ActionSequence)));
            };
            fight.SequenceToOpen = abrir;

            // Over a COPY: an attitude can disarm itself while it resolves -- the Silver Dofus
            // does, through its own 406 -- and removing from the list being walked threw
            // "Collection was modified" straight out of the connection handler, which is
            // what dropped the Ocra client mid-fight the first time the Dofus fired right.
            foreach (int actitud in quien.Buffs.Actitudes.ToList())
            {
                // El enganche de una actitud está SIEMPRE en su grado uno, no en el más alto que el
                // personaje tenga abierto. Los tres grados del Amarillo Ocre son de nivel mínimo 1,
                // así que preguntar por el grado del personaje devolvía el 3 —el que da el punto de
                // acción— y allí no hay ningún disparador de principio de turno, con lo que la
                // actitud no hacía nada. Los grados de dentro los dice el propio enganche. The
                // one exception is an initial spell of the character's own choices, held at his
                // grade of the choice (see Buffs.GradoDeActitud).
                int grado = quien.Buffs.GradoDeActitud(actitud);
                await AplicarEfectosAsync(stream, fight, quien, actitud, grado, quien, disparador, quien.CellId, armar: false,
                                          rondaDelEnganche: quien.Buffs.RondaDeActitud(actitud));

                // Y los grados que la actitud encadena, por su cuenta. Hace falta porque un grado
                // encadenado puede traer efectos con SU propio disparador: el grado 3 del Amarillo
                // Ocre se lanza al empezar el turno y da el punto de acción en el acto, pero
                // además lleva dentro un "quita el estado" con disparador de FIN de turno, y a ése
                // hay que ir a buscarlo cuando el turno acaba.
                foreach (var efecto in Managers.SpellEffects.De(actitud, grado))
                {
                    if (efecto.EffectId != Managers.EffectEngine.EfectoQueLanzaHechizo) continue;
                    if (efecto.DiceNum <= 0) continue;
                    await AplicarEfectosAsync(stream, fight, quien, efecto.DiceNum,
                                              efecto.DiceSide > 0 ? efecto.DiceSide : 1,
                                              quien, disparador, quien.CellId, armar: false);
                }
            }

            if (abierta)
            {
                // Nothing of ours is owed any more; the outer one, if any, opened with us.
                if (fight.SequenceToOpen == abrir) fight.SequenceToOpen = null;
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                    Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), quien.Id,
                                                           Network.FightProtocol.ActionSequence)));
            }
            else if (fight.SequenceToOpen == abrir)
            {
                // Nothing came out: the sequence never opened, and whatever was owed before
                // us is owed again.
                fight.SequenceToOpen = debidaAntes;
            }
        }

        /// <summary>
        /// Where the blows of something fired under <paramref name="disparador"/> come from: what
        /// the fight is already doing -- a glyph, a poison, a reaction -- else what the trigger
        /// says. A poison's sub-cast is still a poison. D1a-22.
        /// </summary>
        private static Astresang.World.Fights.DamageSource OrigenDe(FightInstance fight, string disparador)
            => fight.CurrentDamageSource != Astresang.World.Fights.DamageSource.Direct
                ? fight.CurrentDamageSource
                : Astresang.World.Fights.DamageSources.OfTrigger(disparador);

        /// <summary>
        /// Runs what a trigger fires with the fight's origin set to it, when nothing has set one
        /// yet: the casts inside a poison or a reaction land as one. D1a-22.
        /// </summary>
        internal static async Task ConElOrigenAsync(FightInstance fight, string disparador, Func<Task> cuerpo)
        {
            // A safety screw, not a rule of the game: a glyph whose blow sets off what lays the glyph
            // goes round through paths no other limit sees, and a stack overflow cannot be caught: it
            // takes the whole server down. Monster 8296 did it (D1a-29b).
            var hondo = HondoDeLaCadena.GetOrCreateValue(fight);
            if (hondo.Value >= TopeDeCadena)
            {
                Program.LogDebug($"[Combat] Chaîne de {hondo.Value} déclenchements : coupée à {disparador}.");
                return;
            }
            hondo.Value++;

            var antes = fight.CurrentDamageSource;
            var momentoAntes = fight.MomentoDelVeneno;
            fight.CurrentDamageSource = OrigenDe(fight, disparador);
            if (disparador == Managers.EffectEngine.AlEmpezarElTurno) fight.MomentoDelVeneno = Managers.EffectEngine.DanoAlEmpezarElTurno;
            else if (disparador == Managers.EffectEngine.AlAcabarElTurno) fight.MomentoDelVeneno = Managers.EffectEngine.DanoAlAcabarElTurno;
            try
            {
                await cuerpo();
            }
            finally
            {
                fight.CurrentDamageSource = antes;
                fight.MomentoDelVeneno = momentoAntes;
                hondo.Value--;
            }
        }

        private const int TopeDeCadena = 50;

        /// <summary>Les glyphes activés en train de partir, par combat (D1b-236) : un glyphe ne se réactive pas lui-même.</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FightInstance, HashSet<int>>
            GlifosEnCours = new();

        /// <summary>Le plus grand numéro de glyphe au début d'une cascade d'activations (D1b-236).</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FightInstance, System.Runtime.CompilerServices.StrongBox<int>>
            PlafondDesRunes = new();

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FightInstance, System.Runtime.CompilerServices.StrongBox<int>>
            HondoDeLaCadena = new();

        /// <summary>How deep triggers may set off triggers before it is a loop in the data.</summary>
        private const int TopeDeDisparosEncadenados = 6;

        /// <summary>
        /// Fires one trigger on a fighter: what his attitudes and his hooked spells hold for it.
        /// The triggers a trigger sets off go the same way, and past a few levels deep they stop.
        /// </summary>
        /// <summary>The triggers D1a-18 taught the server, said in the log when they go off.</summary>
        private static readonly HashSet<string> DisparadoresDelLote2 = new HashSet<string>
        {
            Managers.EffectEngine.AlInvocar, Managers.EffectEngine.AlCambiarDeSitio,
            Managers.EffectEngine.AlCriticoSobreEnemigo, Managers.EffectEngine.AlCriticoSobreAliado,
            Managers.EffectEngine.AlGolpeCritico,
            Managers.EffectEngine.AlGastarPM, Managers.EffectEngine.AlPerderAlcance,
            Managers.EffectEngine.DanoAlEmpezarElTurno, Managers.EffectEngine.DanoAlAcabarElTurno,
            Managers.EffectEngine.AlSerDesembrujado, Managers.EffectEngine.AlPlacar, Managers.EffectEngine.AlSerPlacado,
            Managers.EffectEngine.DanoDeRoboDeVida,
        };

        /// <summary>
        /// D1b-233s : a cast that came out critical fires CC on its caster, once, after the cast, a
        /// spell's or the weapon's, a player's or a monster's. The one aimed at, if any, is the
        /// TriggeringAttacker meanwhile, as the blow's other end is for CDCAC.
        /// </summary>
        internal static async Task DispararElCriticoAsync(NetworkStream stream, FightInstance fight,
                                                          Fighter caster, Fighter apuntado)
        {
            if (caster == null || !caster.IsAlive) return;
            var antes = fight.TriggeringAttacker;
            if (apuntado != null && apuntado != caster) fight.TriggeringAttacker = apuntado;
            try { await DispararAsync(stream, fight, caster, Managers.EffectEngine.AlGolpeCritico); }
            finally { fight.TriggeringAttacker = antes; }
        }

        private static async Task DispararAsync(NetworkStream stream, FightInstance fight,
                                                Fighter quien, string disparador)
        {
            if (quien == null || !quien.IsAlive || string.IsNullOrEmpty(disparador)) return;
            using var sansProjection = Portails.DansLaProjection(fight, quien, null);
            if (fight.TriggerDepth >= TopeDeDisparosEncadenados)
            {
                Program.LogDebug($"[Combat] Déclenchement {disparador} sur {quien.Id} écarté : " +
                                 $"{fight.TriggerDepth} déclenchements enchaînés.");
                return;
            }
            if (DisparadoresDelLote2.Contains(disparador) || disparador.StartsWith("EACT", StringComparison.Ordinal))
                Program.LogDebug($"[Combat] Déclenchement de {disparador} sur {quien.Id}.");
            FightEvents.AvisarSalta(fight, quien, disparador);
            fight.TriggerDepth++;
            try
            {
                await ActitudesAsync(stream, fight, quien, disparador);
                await EngancheAsync(stream, fight, quien, disparador);
            }
            finally
            {
                fight.TriggerDepth--;
            }
        }

        /// <summary>
        /// The triggers of a blow, on both ends of it. On the one hit: damage at all (D), of the
        /// blow's element (DN DE DF DW DA), from his own side (DBA), in melee (DCAC). On the one
        /// who hit: the damage he dealt, by element (CDN CDE CDF CDW CDA) and in melee (CDM) --
        /// Hell Mina counts her players' blows of each element so. The one at the other end is
        /// the fight's TriggeringAttacker meanwhile, for the "O" of the masks and the source of
        /// a 1018.
        /// </summary>
        private static async Task DispararLosDelGolpeAsync(NetworkStream stream, FightInstance fight,
                                                           Fighter caster, Fighter target, int elemento, bool deCerca,
                                                           int dano = 0, bool critico = false,
                                                           Astresang.World.Fights.DamageSource origen = Astresang.World.Fights.DamageSource.Direct,
                                                           string deTurno = null, bool deHechizo = false, bool roboDeVida = false,
                                                           bool deArma = false, bool alGolpeado = true,
                                                           bool alQueGolpea = true, bool elementoSinDano = false)
        {
            var antes = fight.TriggeringAttacker;
            var danoAntes = fight.DanoDelDisparo;
            int elementoAntes = fight.ElementoDelDisparo;
            fight.TriggeringAttacker = caster;
            fight.DanoDelDisparo = dano;
            fight.ElementoDelDisparo = Math.Max(0, elemento);
            if (alGolpeado)
            {
            // "D" is a spell's or a weapon's blow; a poison's is its DTB/DTE (fired by the caller),
            // a glyph's DG, a trap's DT (D1a-59, Managers\DisparadoresDelGolpe.cs).
            foreach (var alRecibir in Managers.DisparadoresDelGolpe.AlRecibir(origen, deTurno,
                         Managers.DisparadoresDelGolpe.EsTrampa(fight), Managers.DisparadoresDelGolpe.DLeeTodo))
                await DispararAsync(stream, fight, target, alRecibir);
            await DispararAsync(stream, fight, target, Managers.EffectEngine.DanoDeElemento(elemento));
            if (caster != target && caster.TeamId == target.TeamId)
                await DispararAsync(stream, fight, target, Managers.EffectEngine.DanoDeAliado);
            // DCAC: a weapon's blow (D1a-69), no longer any blow from next door.
            if (Managers.EffectEngine.EsDcac(deArma, deCerca)) await DispararAsync(stream, fight, target, Managers.EffectEngine.DanoCuerpoACuerpo);
            if (caster.EsInvocado) await DispararAsync(stream, fight, target, Managers.EffectEngine.DanoDeInvocacion);
            // D1a-68: a spell's blow (DS) and a life steal's (DV), never fired before. A row that
            // lists them beside D goes off once all the same (AbrirElGolpe).
            if (deHechizo) await DispararAsync(stream, fight, target, Managers.EffectEngine.DanoDeHechizo);
            if (roboDeVida) await DispararAsync(stream, fight, target, Managers.EffectEngine.DanoDeRoboDeVida);
            }

            // "Dealt damage" (CD*) is damage dealt: none on an invulnerable, and a killing blow's as well
            // (D1b-120, relecture croisée : CDS du 15528). Except the blow's ELEMENT (CDN CDE CDF CDW CDA),
            // which is an attack of that element used, landed or not: Hell Mina's Rage (21552-21555) is
            // consumed by "une attaque de l'élément désigné, même dans le vide sans infliger de dégâts", on
            // her while she is invulnerable (fiche TER-05 du donjon 139). Without it, she never left her
            // invulnerability (D1b-171).
            if ((alQueGolpea || elementoSinDano) && caster != target && caster.IsAlive)
            {
                fight.TriggeringAttacker = target;
                await DispararAsync(stream, fight, caster, Managers.EffectEngine.CausaDanoDeElemento(elemento));
            }
            if (alQueGolpea && caster != target && caster.IsAlive)
            {
                if (deCerca) await DispararAsync(stream, fight, caster, Managers.EffectEngine.CausaDanoDeCerca);
                if (deHechizo) await DispararAsync(stream, fight, caster, Managers.EffectEngine.CausaDanoDeHechizo);
                if (Managers.EffectEngine.EsDcac(deArma, false)) await DispararAsync(stream, fight, caster, Managers.EffectEngine.CausaDanoDeArma);
                if (critico)
                {
                    await DispararAsync(stream, fight, caster, caster.TeamId == target.TeamId
                        ? Managers.EffectEngine.AlCriticoSobreAliado
                        : Managers.EffectEngine.AlCriticoSobreEnemigo);
                }
            }
            fight.TriggeringAttacker = antes;
            fight.DanoDelDisparo = danoAntes;
            fight.ElementoDelDisparo = elementoAntes;
        }

        /// <summary>
        /// El daño de un lanzamiento, con la fórmula de siempre.
        ///
        ///   base × (100 + característica del elemento + potencia) / 100
        ///   menos la resistencia fija, por (1 − resistencia%)
        ///
        /// La cuenta la hace <see cref="Astresang.World.Fights.DamageCalculator"/>, que ya estaba
        /// escrita y es la de Dofus; aquí sólo se elige a quién le toca y se manda el resultado.
        /// </summary>
        /// <param name="tirada">The cast's draw of the random rows; drawn here when null.</param>
        private static async Task HurtAsync(NetworkStream stream, FightInstance fight,
                                            Fighter caster, int spell, int grade, Fighter target,
                                            int celdaApuntada = -1, bool critico = false,
                                            IReadOnlyList<Managers.SpellEffect> tirada = null,
                                            string disparador = Managers.EffectEngine.AlLanzar,
                                            bool soloAlObjetivo = false,
                                            IReadOnlyDictionary<Fighter, int> celdasAlLanzar = null)
        {
            // Un hechizo de zona pega aunque no haya nadie EXACTAMENTE en la casilla apuntada, así
            // que ya no se puede salir de aquí por no tener objetivo directo.
            if (target == null && celdaApuntada < 0) return;

            // El daño sale de los EFECTOS del hechizo, no de un resumen aplanado.
            //
            // Antes se pedía un SpellCombatData que se quedaba con un único par de dados, y sólo
            // miraba los efectos del 96 al 100. Eso rompía tres cosas a la vez: Flecha Voraz pega
            // con el 94 —robo de fuego— y no encajaba, el Ojo de Topo con el 91, y Tiro de
            // Repliegue, que NO tiene ni un efecto de daño, acababa quitando vida igual.
            //
            // Ahora se pregunta al motor qué golpes da este hechizo sobre este objetivo. Si no da
            // ninguno, aquí no se toca a nadie.
            var golpes = spell != 0
                ? Managers.EffectEngine.Golpes(fight, caster, spell, grade, target, celdaApuntada, critico, tirada,
                                               disparador, soloAlObjetivo, celdasAlLanzar)
                : (target != null ? GolpeDelArma(caster, target, critico)
                                  : new List<(Managers.SpellEffect, int, Fighter, int)>());
            if (golpes.Count == 0) return;

            // El dado se tira UNA VEZ por efecto, no una por afectado: si un hechizo de "25 a 30"
            // saca un 26, en el centro de la zona entran 26 y a los de alrededor les entra ese
            // mismo 26 ya rebajado por la distancia. Tirando por cabeza, dos bichos pegados al
            // centro recibirían números distintos y el jugador vería una zona que no cuadra.
            var dados = new Dictionary<int, int>();

            // Life reaches the client as an ABSOLUTE sheet. On a spell with several lines, sending
            // one between each damage figure puts the sheet and the animations in a race and can
            // make the bar visibly climb back up. So the life before the action is remembered and
            // a single final sheet goes out once every line has been applied.
            var vidasAntes = new Dictionary<long, (Fighter Fighter, int Vida)>();
            vidasAntes[caster.Id] = (caster, caster.CurrentHP);
            foreach (var (_, _, aQuien, _) in golpes)
            {
                if (!vidasAntes.ContainsKey(aQuien.Id))
                    vidasAntes[aQuien.Id] = (aQuien, aQuien.CurrentHP);
            }

            foreach (var (efecto, elementoDelGolpe, aQuien, lejos) in golpes)
            {
                if (!dados.TryGetValue(efecto.EffectUid, out int sacado))
                {
                    sacado = TirarElDado(efecto, fight, caster);
                    dados[efecto.EffectUid] = sacado;
                }
                await UnGolpeAsync(stream, fight, caster, spell, efecto, elementoDelGolpe, aQuien,
                                   sacado, lejos, critico,
                                   fromTurnTrigger: !string.Equals(disparador, Managers.EffectEngine.AlLanzar,
                                                                   StringComparison.OrdinalIgnoreCase),
                                   origen: OrigenDe(fight, disparador), grade: grade);
            }

            foreach (var estado in vidasAntes.Values)
            {
                if (estado.Fighter.CurrentHP != estado.Vida)
                    await RefrescarLaVidaAsync(stream, fight, estado.Fighter, caster);
            }
        }

        /// <summary>
        /// Los daños base que salen del dado del efecto: de <c>diceNum</c> a <c>diceSide</c>, los
        /// dos incluidos. Si no hay cara, es un número fijo.
        ///
        /// Antes se cogía el PROMEDIO, así que un hechizo de 25 a 30 pegaba siempre 27 y en el
        /// juego nunca se veía variar un golpe.
        /// </summary>
        private static int TirarElDado(Managers.SpellEffect efecto, FightInstance fight, Fighter quien)
        {
            int minimo = efecto.DiceNum;
            int maximo = Math.Max(efecto.DiceNum, efecto.DiceSide);
            if (maximo <= minimo) return minimo;

            // 781 and 782 on the one who rolls: his dice fall on one face. D1a-18.
            int amanado = quien.Buffs.AzarAmanado(fight.RoundNumber);
            if (amanado != 0)
            {
                Program.LogDebug($"[Combat] Dé truqué de {quien.Id} pour l'effet {efecto.EffectId} : " +
                                 $"{(amanado < 0 ? minimo : maximo)} sur {minimo}-{maximo}.");
                return amanado < 0 ? minimo : maximo;
            }

            return fight.Dado.Entre(minimo, maximo + 1);
        }

        private static readonly Random _dado = new Random();

        /// <summary>
        /// La plantilla del arma que lleva puesta, o cero si va a mano limpia.
        ///
        /// Es lo que el cliente lee para decir con qué has pegado. Sin esto todo golpe salía como
        /// «Puñetazo» aunque el daño y el elemento fueran los de la espada.
        /// </summary>
        private static int ArmaEquipada(Fighter caster)
        {
            if (caster.Id != GameState.CharacterId) return 0;

            // La misma casilla que mira GetEquippedWeaponAsSpell: la 1 es la mano.
            const int CasillaDelArma = 1;
            foreach (var pieza in GameState.GetInventoryCopy())
                if (pieza.Position == CasillaDelArma) return pieza.ItemId;
            return 0;
        }

        /// <summary>
        /// El golpe del arma equipada, que sigue viniendo del resumen de siempre; a mano limpia, el
        /// puñetazo (étape D1b-113).
        /// </summary>
        internal static List<(Managers.SpellEffect Efecto, int Elemento, Fighter Sobre, int Lejos)>
            GolpeDelArma(Fighter caster, Fighter target, bool critico = false)
        {
            var fuera = new List<(Managers.SpellEffect, int, Fighter, int)>();
            var arma = DatabaseManager.GetEquippedWeaponAsSpell(GameState.CharacterId);
            // Sans arme, le coup de poing : il ne frappait rien du tout (« Lance le sort 0 (grade 0) »
            // au contact de la Haute Truche, ni dégât ni DCAC ; 4e tour de D1a-82, lot 2).
            if (arma == null) return GolpeAMano(target, critico);
            if (arma.BaseDamageMin <= 0 && arma.BaseDamageMax <= 0) return fuera;

            // UN GOLPE POR LÍNEA. Antes salía uno solo, con la línea de más daño y el número de
            // efecto a cero, así que un arma de tres líneas enseñaba una cifra en el chat y las
            // otras dos no existían. El número de efecto importa: es lo que hace que el cliente
            // escriba «de daños de agua» o «de robo de vida», y el cero no lo usa el servidor real
            // en ningún sitio.
            //
            // El arma pega a uno solo y a bocajarro, así que no hay distancia al centro que valga.
            // El uid de efecto tiene que ser distinto en cada línea o el dado se tiraría una vez
            // para las tres: quien las recorre las agrupa por ese uid.
            int cual = 0;
            foreach (var (efecto, elemento, minimo, maximo) in arma.WeaponLines)
            {
                fuera.Add((new Managers.SpellEffect
                {
                    EffectId = efecto,
                    EffectUid = -(++cual),
                    DiceNum = minimo,
                    DiceSide = maximo,
                }, elemento, target, 0));
            }

            // Y si por lo que sea no hay líneas, se pega con lo que había: mejor un golpe que
            // ninguno.
            if (fuera.Count == 0)
            {
                fuera.Add((new Managers.SpellEffect
                {
                    EffectId = 0,
                    DiceNum = arma.BaseDamageMin,
                    DiceSide = arma.BaseDamageMax,
                }, arma.Element, target, 0));
            }
            return fuera;
        }

        /// <summary>The punch's spell: 0, the weapon's id on the wire, and its only grade in SpellLevels.</summary>
        internal const int HechizoDelPunetazo = 0;
        internal const int GradoDelPunetazo = 1;

        /// <summary>
        /// Le coup de poing (étape D1b-113) : les lignes de dégâts du sort 0 de SpellLevels, comme l'officiel
        /// (effet 100, 6 à 7 neutre ; 9 à 10 en coup critique), rien d'écrit dans le code. Une ligne par
        /// effet de dégâts, sur la cible seule, au contact : le coup d'arme sans arme.
        /// </summary>
        internal static List<(Managers.SpellEffect Efecto, int Elemento, Fighter Sobre, int Lejos)>
            GolpeAMano(Fighter target, bool critico = false)
        {
            var fuera = new List<(Managers.SpellEffect, int, Fighter, int)>();
            if (target == null) return fuera;
            IReadOnlyList<Managers.SpellEffect> filas = critico
                ? Managers.SpellEffects.Criticos(HechizoDelPunetazo, GradoDelPunetazo)
                : null;
            if (filas == null || filas.Count == 0) filas = Managers.SpellEffects.De(HechizoDelPunetazo, GradoDelPunetazo);
            foreach (var efecto in filas)
            {
                if (!Managers.EffectEngine.EsDeDano(efecto.EffectId)) continue;
                int elemento = efecto.Element >= 0 ? efecto.Element : DatabaseManager.EffectElement(efecto.EffectId);
                fuera.Add((efecto, elemento, target, 0));
            }
            if (fuera.Count == 0)
                Program.LogDebug($"[Combat] Coup de poing sans ligne de dégâts : sort {HechizoDelPunetazo} " +
                                 $"grade {GradoDelPunetazo} absent de SpellLevels.");
            return fuera;
        }

        /// <summary>
        /// Whose characteristics a hit scales with: the summoner for a bomb, the caster for
        /// everybody else.
        /// </summary>
        /// <remarks>
        /// Identity stays with the caster -- the bomb is still who is announced as hitting, whose
        /// combo is read, whose spell buffs apply. Only the NUMBERS come from the Rogue: element,
        /// power, flat and critical damage, and the final-damage modifier. That is the standard
        /// rule for bombs and it is what the captures show, see <see cref="UnGolpeAsync"/>.
        /// </remarks>
        private static Fighter StatSourceOf(FightInstance fight, Fighter caster)
        {
            if (caster != null && caster.EsInvocado && EsBomba(caster.MonsterId))
                return fight.Buscar(caster.Invocador) ?? caster;
            return caster;
        }

        internal static async Task UnGolpeAsync(NetworkStream stream, FightInstance fight,
                                               Fighter caster, int spell,
                                               Managers.SpellEffect efecto, int elemento,
                                               Fighter target, int sacadoDelDado, int lejosDelCentro,
                                               bool critical, int? capturedSpellBonus = null,
                                               bool fulmina = false, bool fromTurnTrigger = false,
                                               Astresang.World.Fights.DamageSource? origen = null,
                                               bool interceptado = false, int grade = 1)
        {
            // Where the blow comes from (D1a-22): what the caller says, else what the fight is
            // doing -- a glyph, a poison, a reaction --, and a share of a blow is a splash.
            var deDonde = Managers.EffectEngine.ModoDe(efecto.EffectId) == Managers.EffectEngine.ModoDeDano.DanoSufrido
                ? Astresang.World.Fights.DamageSource.Splash
                : origen ?? (fight.CurrentDamageSource != Astresang.World.Fights.DamageSource.Direct
                    ? fight.CurrentDamageSource
                    : fromTurnTrigger ? Astresang.World.Fights.DamageSource.Reaction
                                      : Astresang.World.Fights.DamageSource.Direct);

            // A poison's blow is a kind of its own, by the moment of the turn: "D|DTB|DTE" in the
            // data means D alone does not say it. D1a-26.
            string deTurno = !fulmina && deDonde == Astresang.World.Fights.DamageSource.Poison
                ? fight.MomentoDelVeneno : null;

            // The other kinds the data names (D1a-68, read off the client's texts): a spell's blow,
            // DS ("renvoie une partie des dommages de sorts subis", not the weapon's, not a poison's,
            // a glyph's nor a collision's); a life steal's, DV; a summon's, DI.
            bool deHechizo = !fulmina && spell != 0
                && (deDonde == Astresang.World.Fights.DamageSource.Direct
                    || deDonde == Astresang.World.Fights.DamageSource.Reaction);
            bool roboDeVida = !fulmina && Managers.EffectEngine.EsRoboDeVida(efecto.EffectId);
            // A weapon's blow (DCAC, D1a-69): no spell behind it, struck directly.
            bool deArma = !fulmina && spell == 0 && deDonde == Astresang.World.Fights.DamageSource.Direct;

            if (deHechizo && deDonde == Astresang.World.Fights.DamageSource.Direct && caster != target)
            {
                bool deLejos = Astresang.World.Maps.MapGeometry.Distance(caster.CellId, target.CellId) > 1;
                var declencheurs = deLejos ? new[] { "D", "DS", "DR" } : new[] { "D", "DS", "DM" };
                if (Managers.EffectEngine.RenvoieLeSort(fight, caster, target, spell, grade, declencheurs))
                {
                    await ChallengeWatcher.AttackedAsync(stream, fight, caster, target, deDonde);
                    target = caster;
                    deDonde = Astresang.World.Fights.DamageSource.Reflection;
                    interceptado = true;
                }
            }

            // "Intercepta los daños" (765): whoever put it on the target takes the blow in his
            // place, all of it, with his own resistances and his own invulnerability -- "le
            // lanceur subit les dommages à la place des alliés" -- and no further: a blow is
            // intercepted once. A kill is not a blow. D1a-22.
            if (!fulmina && !interceptado)
            {
                long suyo = target.Buffs.Interceptor(fight.RoundNumber, target.Id);
                var quienIntercepta = suyo != 0 ? fight.Buscar(suyo) : null;
                if (quienIntercepta != null && quienIntercepta.IsAlive && !quienIntercepta.EsIlusion)
                {
                    Program.LogDebug($"[Combat] {quienIntercepta.Id} intercepte l'effet {efecto.EffectId} du " +
                                     $"sort {spell} destiné à {target.Id}.");
                    int vidaAntes = quienIntercepta.CurrentHP;
                    // Para los retos, el golpe va a quien se apuntó: el que se mete en medio no
                    // cambia a quién está atacando el jugador. D1a-27.
                    await ChallengeWatcher.AttackedAsync(stream, fight, caster, target, deDonde);
                    await UnGolpeAsync(stream, fight, caster, spell, efecto, elemento, quienIntercepta,
                                       sacadoDelDado, lejosDelCentro, critical, capturedSpellBonus,
                                       fromTurnTrigger: fromTurnTrigger, origen: deDonde, interceptado: true, grade: grade);
                    if (quienIntercepta.IsAlive && quienIntercepta.CurrentHP != vidaAntes)
                        await RefrescarLaVidaAsync(stream, fight, quienIntercepta, caster);
                    return;
                }
            }

            // A copy goes at the first point of damage and takes none; a poison, which arrives
            // on a turn trigger, does not count. And the original's copies all go when HE is
            // hit -- and he takes the damage as anybody.
            if (target.EsIlusion)
            {
                if (!fromTurnTrigger) await IllusionHitAsync(stream, fight, target);
                return;
            }
            if (target.Ilusiones.Count > 0 && !fromTurnTrigger)
            {
                await DesvanecerLasIlusionesAsync(stream, fight, target);
            }

            // El elemento lo dice el catálogo: 0 neutral, 1 tierra, 2 fuego, 3 agua, 4 aire.
            var element = elemento switch
            {
                1 => Astresang.World.Fights.ElementType.Earth,
                2 => Astresang.World.Fights.ElementType.Fire,
                3 => Astresang.World.Fights.ElementType.Water,
                4 => Astresang.World.Fights.ElementType.Air,
                _ => Astresang.World.Fights.ElementType.Neutral,
            };

            // WHOSE NUMBERS THE HIT SCALES WITH. For anybody but a bomb, its own. A bomb has no
            // characteristics of its own -- no intelligence, no power, no flat damage -- so its
            // explosion came out as the bare die: "14 pasa a 45" in the log for an Explobomba at
            // Combo XI, while a wall of the very same dice, cast in the Rogue name, hit for 171.
            //
            // Measured in "tymador-bomba de agua y sismobomba resiliente": an explosion at Combo V
            // hits -1, -2 and -4 for 102, 91 and 91, on the same scale as the walls of that fight
            // (28 to 86). Explosions and walls scale alike, and walls scale with the Rogue.
            var fuente = StatSourceOf(fight, caster);

            // INVULNERABLE: a state the client's catalogue flags -- Influencia's 269 is
            // "Invulnerable" and nothing else -- takes the whole blow away, and the blow still
            // goes out: in the Influencia capture the Presión that follows lands as "jwe 97
            // f40{f2: the victim, f4: the element}", no amount, no erosion, and the target
            // keeps every point. Nothing of the blow happens: no erosion, no life steal, no
            // trigger of "when hit".
            int lejos = Astresang.World.Maps.MapGeometry.Distance(caster.CellId, target.CellId);

            // A Pacifista deals no damage at all: Klim's Carcassetagne leaves the players unable to hurt.
            if (!fulmina && Managers.SpellStates.KeepsFromDealingDamage(caster))
            {
                Program.LogDebug($"[Combat] {caster.Id} ne peut pas faire de dégâts : l'effet {efecto.EffectId} n'enlève rien à {target.Id}.");
                return;
            }

            if (!fulmina && Managers.SpellStates.ShieldsFromBlow(target, lejos))
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildDamage(caster.Id, efecto.EffectId, target.Id, 0, elemento)));
                Program.LogDebug($"[Combat] {target.Id} est invulnérable : l'effet {efecto.EffectId} " +
                                 $"du sort {spell} ne lui enlève rien.");

                // But it is still a blow, and what waits on being hit goes off: Conde Kontatrás
                // is invulnerable for the whole fight, and being HIT is what throws him on an even
                // turn and lifts it -- the guide's "every hit on him". Not the "hit by an enemy"
                // of the attitudes (DBE), which the Influencia capture shows untouched.
                var filasAntes = AbrirElGolpe(fight);
                try
                {
                    var antes = fight.TriggeringAttacker;
                    var golpeDeTurnoAntes = fight.GolpeDeTurno;
                    fight.TriggeringAttacker = caster;
                    fight.GolpeDeTurno = deTurno;
                    string alcance = lejos <= 1 ? Managers.EffectEngine.CuandoMePeganDeCerca
                                                : Managers.EffectEngine.CuandoMePeganDeLejos;
                    if (deTurno != null) await DispararAsync(stream, fight, target, deTurno);
                    await DispararAsync(stream, fight, target, alcance);
                    fight.TriggeringAttacker = antes;
                    fight.GolpeDeTurno = golpeDeTurnoAntes;
                    await DispararLosDelGolpeAsync(stream, fight, caster, target, elemento, lejos <= 1, sacadoDelDado, critical,
                                                   deDonde, deTurno, deHechizo, roboDeVida, deArma, alQueGolpea: false,
                                                   elementoSinDano: true);
                }
                finally
                {
                    CerrarElGolpe(fight, filasAntes);
                }
                return;
            }

            // Lo que ha salido del dado, tirado una vez para todo el lanzamiento.
            int baseDamage = sacadoDelDado;
            if (Managers.EffectEngine.PegaSegunLosPMRestantes(efecto.EffectId))
            {
                baseDamage = Managers.EffectEngine.BaseSegunLosPMRestantes(sacadoDelDado, caster);
                Program.LogDebug($"[Combat] L'effet {efecto.EffectId} frappe {baseDamage} avec le dé à " +
                                 $"{sacadoDelDado} et {caster.CurrentMP}/{caster.MaxMP} PM.");
            }

            // Blows whose number is not the die grown by the caster: a share of a life, a fixed
            // amount, a share of eroded life or of the previous blow, or damage per point spent.
            var modo = Managers.EffectEngine.ModoDe(efecto.EffectId);
            bool sinCaracteristicas = modo != Managers.EffectEngine.ModoDeDano.Normal;
            if (sinCaracteristicas)
            {
                baseDamage = Managers.EffectEngine.BaseDelModo(efecto, sacadoDelDado, caster, target, fight);
                Program.LogDebug($"[Combat] L'effet {efecto.EffectId} ({Ajouts.Commun.MotsDuJournal.Mot(Ajouts.Commun.MotsDuJournal.ModeDegats, modo)}) " +
                                 $"frappe {baseDamage} avec le dé à {sacadoDelDado}.");
            }

            // Y lo que le hayan sumado a ESE hechizo por embrujo: el efecto 293, "+#3 de daños
            // básicos". Flecha Helada se lo pone a sí misma, así que la segunda vez que se lanza
            // pega más que la primera.
            int deEmbrujo = capturedSpellBonus ?? caster.Buffs.DelHechizo(
                spell, Astresang.World.Fights.SpellAspect.DanoBase, fight.RoundNumber);
            if (deEmbrujo != 0)
            {
                baseDamage += deEmbrujo;
                Program.LogDebug($"[Combat] Le sort {spell} a {deEmbrujo:+#;-#;0} de dégâts " +
                                 $"de base par envoûtement : base {baseDamage}.");
            }

            // Los daños fijos van al FINAL, sin multiplicar por la característica ni por la
            // potencia: los generales de la característica 16 más los del elemento con el que se
            // pega (88 a 92), y si el golpe sale crítico, además los daños críticos (86).
            int flat = ConBonos(fuente, DanoFijoCaracteristica, fuente.FlatDamage, fight.RoundNumber)
                     // 283, "+#3 de daños" of this one spell: flat, where 293 is its base (D1b-120).
                     + caster.Buffs.DelEfecto(Astresang.World.Combat.EffectSupport.SpellDamage, spell, fight.RoundNumber)
                     + (critical ? ConBonos(fuente, DanoCriticoCaracteristica, fuente.CriticalDamage, fight.RoundNumber) : 0);

            // Y la caída de la zona: el que está en el centro se lleva el golpe entero y a cada
            // casilla de distancia se le quita el tanto por ciento que diga el hechizo. Se aplica
            // ANTES de las características y las resistencias, sobre los daños base, que es lo que
            // el efecto describe.
            int enElBorde = Managers.EffectEngine.ConLaCaidaDeLaZona(baseDamage, efecto, lejosDelCentro);
            if (enElBorde != baseDamage)
            {
                Program.LogDebug($"[Combat] {target.Id} est à {lejosDelCentro} case(s) du centre : " +
                                 $"les dégâts de base passent de {baseDamage} à {enElBorde} " +
                                 $"({efecto.PasoDeCaida}% par case, maximum {efecto.TopeDeCaida}).");
                baseDamage = enElBorde;
            }

            // LAS CARACTERÍSTICAS CON SUS BONOS DE COMBATE. Ésta era la mitad que faltaba de
            // Tiros Potentes: sus +250 de potencia se guardaban como embrujo y se anunciaban al
            // panel, pero la fórmula de daño seguía leyendo el número de siempre, así que el
            // hechizo no hacía pegar más. El total de una característica es lo de base, más los
            // pergaminos y el equipo —que ya venían en el Fighter—, más lo que pongan los hechizos
            // mientras dure el combate.
            int elementoDelPersonaje = ConBonos(fuente, CaracteristicaDelElemento(element),
                                                fuente.GetStatForElement(element), fight.RoundNumber);
            int potencia = ConBonos(fuente, PotenciaCaracteristica, fuente.Power, fight.RoundNumber);

            int damage = Astresang.World.Fights.DamageCalculator.CalculateDamage(
                baseDamage: baseDamage,
                element: element,
                statValue: sinCaracteristicas ? 0 : elementoDelPersonaje,
                power: sinCaracteristicas ? 0 : potencia,
                flatElementDamage: sinCaracteristicas ? 0 : fuente.GetFlatDamageForElement(element),
                flatDamage: sinCaracteristicas ? 0 : flat,
                // 671 is the one the official name calls "not reduced" (D1b-120).
                targetResPct: efecto.EffectId == Astresang.World.Combat.EffectSupport.CasterLifeNotReduced
                    ? 0 : ResistanceDeLaCible(target, element, fight.RoundNumber),
                targetFlatRes: 0);
            damage = Portails.Amplifier(fight, caster, damage);

            // La forme bestiale pose +20 sur la caractéristique 107, dont la base vaut 100.
            // C'est un multiplicateur final : il s'applique après caractéristiques/résistances et
            // avant les multiplicateurs de dégâts subis de la cible.
            int finalInfligido = 100 + fuente.Buffs.De(DanoFinalInfligidoCaracteristica,
                                                       fight.RoundNumber);
            if (finalInfligido != 100)
            {
                int antes = damage;
                damage = Math.Max(0, (int)Math.Round(damage * finalInfligido / 100.0));
                Program.LogDebug($"[Combat] {caster.Id} frappe avec les dégâts finaux à " +
                                 $"{finalInfligido}% : {antes} devient {damage}.");
            }

            // EL COMBO. Va con los multiplicadores del que pega y no con los del que recibe,
            // porque es suyo: cada combo hace que la bomba estalle más fuerte, del 0% en Combo I
            // al 360% en Combo XV. Se lee del estado que lleva puesto y no de los embrujos, que
            // se acumulan uno por peldaño y darían 120% donde toca 60%.
            int combo = Managers.Combo.PercentOf(caster);

            // A WALL IS CAST IN THE ROGUE NAME, AND THE ROGUE CARRIES NO COMBO. So this read zero
            // for every wall, and a Combo X wall hit for the same 160-170 as a Combo I one. The
            // combo of a wall is the combo of the bombs holding it up -- "los muros se benefician
            // de la mitad del combo", says the sheet -- and which bomb when they differ it does
            // not say: the highest is the inference already written down where the walls are
            // raised, and it stays an inference here.
            if (Managers.BombWalls.WallSpell.Values.Contains(spell))
            {
                combo = 0;
                var muro = Managers.BombWalls.Covering(TodosLosCombatientes(fight), caster,
                                                       target.CellId);
                if (muro != null)
                {
                    foreach (var bomba in muro.Bombs)
                        combo = Math.Max(combo, Managers.Combo.PercentOf(bomba));
                }
                combo /= 2;
            }

            if (combo != 0)
            {
                int antesDelCombo = damage;
                damage = Math.Max(0, (int)Math.Round(damage * (100 + combo) / 100.0));
                Program.LogDebug($"[Combo] {caster.Id} est au niveau " +
                                 $"{Managers.Combo.LevelOf(caster)}, +{combo}% : " +
                                 $"{antesDelCombo} devient {damage}.");
            }

            // What the caster deals, in percent, multiplying everything above: a dream's "%
            // damage". Its guide: every bonus adds up first, and the % of damage multiplies last.
            if (caster.DamageDealtPercent != 100 && damage > 0)
            {
                int antesDelPorcentaje = damage;
                damage = Math.Max(0, (int)Math.Round(damage * caster.DamageDealtPercent / 100.0));
                Program.LogDebug($"[Combat] {caster.Id} fait {caster.DamageDealtPercent}% de dégâts : " +
                                 $"{antesDelPorcentaje} devient {damage}.");
            }

            // THE KINDS OF THIS BLOW, for the rows that name one: "D" any, "DM"/"DCAC" from
            // next door, "DR" from further away, "DTB"/"DTE" a poison at a turn's start or end.
            bool deCerca = Astresang.World.Maps.MapGeometry.Distance(caster.CellId, target.CellId) <= 1;
            var clases = new List<string> { "D", deCerca ? Managers.EffectEngine.CuandoMePeganDeCerca
                                                         : Managers.EffectEngine.CuandoMePeganDeLejos };
            if (Managers.EffectEngine.EsDcac(deArma, deCerca)) clases.Add(Managers.EffectEngine.DanoCuerpoACuerpo);
            if (deTurno != null) clases.Add(deTurno);
            // DS, DV, DI as conditions too: Glotonería's -N on spells' blows only, Protección
            // Remendada's on the summons' (D1a-68).
            if (deHechizo) clases.Add(Managers.EffectEngine.DanoDeHechizo);
            if (roboDeVida) clases.Add(Managers.EffectEngine.DanoDeRoboDeVida);
            if (caster.EsInvocado) clases.Add(Managers.EffectEngine.DanoDeInvocacion);

            // Los MULTIPLICADORES de quien lo recibe: "daños sufridos x110%" es el efecto 1163, el
            // que pone Represalias. Van al final, sobre el daño ya calculado. Salto's is a row
            // under "D", read by any blow of the round.
            int multiplica = target.Buffs.Multiplicador(DanoSufridoPorCiento, fight.RoundNumber, clases);
            if (multiplica != 100)
            {
                int antes = damage;
                damage = (int)Math.Round(damage * multiplica / 100.0);
                Program.LogDebug($"[Combat] {target.Id} subit les dégâts à {multiplica}% : " +
                                 $"{antes} devient {damage}.");
            }

            // "-N de daños recibidos" (105, 265): a flat cut at the end of the sum, from the
            // rows the target holds for blows of this KIND -- Remisión's on a bomb is ranged
            // blows only. A kill is not a blow.
            if (!fulmina && damage > 0)
            {
                int reduccion = target.Buffs.ReduccionDeDanoRecibido(fight.RoundNumber, clases);
                if (reduccion > 0)
                {
                    int antes = damage;
                    damage = Math.Max(0, damage - reduccion);
                    Program.LogDebug($"[Combat] {target.Id} reçoit {reduccion} dégâts de moins " +
                                     $"({(deCerca ? "au corps à corps" : "à distance")}) : {antes} devient {damage}.");
                }
            }

            // What changes the blow before it lands, the shield included (D1b-120): a dodge, the chance, the
            // conversion into heals -- the damage is not taken and then healed, it is never taken.
            if (!fulmina && damage > 0)
            {
                damage = await CambiarElGolpeAsync(stream, fight, caster, target, damage, deCerca, deDonde, clases);
            }

            // FULMINAR: el efecto 141 del catálogo, «Mata al objetivo». No es un golpe muy grande,
            // es otra cosa, y por eso entra AQUÍ y no arriba: ni el dado, ni las resistencias, ni
            // los porcentajes pueden dejar a nadie exactamente en cero. Se le quita la vida que
            // tenga y se sigue por el mismo camino que cualquier golpe —el anuncio, la muerte, el
            // botín, el fin del combate—, que es lo único que hay que compartir.
            if (fulmina) damage = target.CurrentHP;

            // EL ESCUDO se come el golpe antes que la vida, y no lo para todo: lo que sobra sigue
            // su camino. Va antes del recorte a la vida que queda, porque un golpe de doscientos
            // contra un escudo de ciento cincuenta son cincuenta de vida, no doscientos.
            if (!fulmina && target.PuntosDeEscudo > 0)
            {
                int antesDelEscudo = damage;
                damage = target.PasarPorElEscudo(damage);
                Program.LogDebug($"[Combat] Le bouclier de {target.Id} absorbe " +
                                 $"{antesDelEscudo - damage} sur {antesDelEscudo} ; il lui reste " +
                                 $"{target.PuntosDeEscudo} de bouclier.");
            }

            // Lo que se ANUNCIA nunca puede pasar de la vida que le queda. Si a un pío de setenta
            // le entran doscientos, el golpe que ve el jugador es de setenta: por encima de eso no
            // hay vida que quitar, y el número que sobra sólo confunde.
            int aplicado = Math.Min(damage, target.CurrentHP);

            // A threshold (2872) holds the life where it stands: the blow that reaches it goes no
            // further, and the threshold goes -- setting off "TR" and the spell that put it.
            Astresang.World.Fights.Buff umbralCruzado = null;
            if (!fulmina && aplicado > 0)
            {
                foreach (var umbral in target.Buffs.Puestos
                             .Where(b => b.EffectId == Managers.EffectEngine.Umbral && !b.Pendiente && b.Vivo(fight.RoundNumber))
                             .OrderByDescending(b => b.Cuanto).ToList())
                {
                    int suelo = Math.Max(1, (int)Math.Ceiling(target.MaxHP * umbral.Cuanto / 100.0));
                    if (target.CurrentHP <= suelo || target.CurrentHP - aplicado > suelo) continue;
                    aplicado = target.CurrentHP - suelo;
                    umbralCruzado = umbral;
                    Program.LogDebug($"[Combat] {target.Id} reste à son seuil de {umbral.Cuanto}% ({suelo} de vie).");
                    break;
                }
            }

            // A blow that would kill the bearer of a share (1061 under D) is split BEFORE it lands:
            // "D" does not go off on the dead, and his allies take their part of it all the same.
            // The D that follows does not split it again (FightInstance.GolpeYaRepartido). D1a-66.
            // D1a-69: so is a blow that does not kill him, when it is one D goes off on -- before,
            // it landed whole and D gave him back all but his share as a HEAL, setting off "H"
            // and the heals' counters on a blow. Now he takes his share and nothing comes back.
            bool repartidoAntes = false;
            bool mortal = aplicado >= target.CurrentHP;
            if (!fulmina && aplicado > 0 && !target.Muriendo
                && (mortal || Managers.DisparadoresDelGolpe.AlRecibir(deDonde, deTurno,
                        Managers.DisparadoresDelGolpe.EsTrampa(fight), Managers.DisparadoresDelGolpe.DLeeTodo)
                    .Contains(Managers.EffectEngine.AlRecibirDano)))
            {
                var reparten = Managers.EffectEngine.RepartenElGolpe(fight, target, fight.RoundNumber);
                if (reparten.Count >= 2)
                {
                    int parte = damage / reparten.Count;
                    Program.LogDebug($"[Combat] Le coup de {damage} {(mortal ? "qui allait tuer" : "sur")} {target.Id} est partagé avant de " +
                                     $"tomber entre {reparten.Count} (effet 1061) : {parte} chacun.");
                    foreach (var otro in reparten.Skip(1))
                    {
                        if (parte <= 0 || !otro.IsAlive) continue;
                        await PierdeVidaSinGolpeAsync(stream, fight, caster, new Managers.Outcome
                        {
                            Sobre = otro, Caster = caster, VidaQueSeVa = parte, HechizoOrigen = spell,
                            Efecto = new Managers.SpellEffect { EffectId = Managers.EffectEngine.ReparteElDano },
                        }, Astresang.World.Fights.DamageSource.Splash, anunciar: true);
                    }
                    damage = parte;
                    aplicado = Math.Min(damage, target.CurrentHP);
                    fight.GolpeYaRepartido = target.Id;
                    repartidoAntes = true;
                }
            }

            // Gone off by his own spell, where the data's guide says only "killed" counts (D1b-120).
            if (fulmina && caster == target && Managers.ReglagesMortsVolontaires.NoEsMatado(spell))
                target.Muriendo = true;

            // The blow that finishes him: what fires on his death goes first, with him still
            // standing. If that finished him on its own -- a Polvo bomb blowing itself up --
            // the death has been announced in there and this blow has nothing left to take.
            if (aplicado >= target.CurrentHP && !target.Muriendo)
            {
                if (!await AlMorirAsync(stream, fight, target, caster))
                {
                    if (repartidoAntes) fight.GolpeYaRepartido = 0;
                    return;
                }
                aplicado = Math.Min(damage, target.CurrentHP);
            }

            target.TakeDamage(aplicado);
            target.DanoRecibidoEnElTurno += aplicado;
            if (fight.DanoDeLaTirada.Lanzador == caster.Id && fight.DanoDeLaTirada.Hechizo == spell)
                fight.DanoDeLaTirada = (caster.Id, spell, fight.DanoDeLaTirada.Dano + aplicado);
            AnotarElGolpe(fight, caster, target, aplicado, fromTurnTrigger);
            AvisarLaPerdida(fight, target, caster, aplicado, elemento, spell, efecto.EffectId, deDonde, interceptado);

            // Aqui se rompen el Intocable -si el que pierde vida es aliado- y el Elemental.
            await ChallengeWatcher.DamagedAsync(stream, fight, target, aplicado, caster, elemento, deDonde, interceptado);

            // Y la EROSIÓN: además de la vida de ahora, cada golpe se lleva un pellizco del tope.
            //
            // Cuánto lo dice la característica 75 del que recibe, que se llama "Erosión" en el
            // catálogo del cliente y viaja en la ficha de combate; en la captura del Ocra vale 10.
            // Con mil de vida y un golpe de cien, el bicho se queda en 900/990.
            //
            // Se erosiona sobre el daño CALCULADO, no sobre el recortado: pegarle doscientos a uno
            // que tiene setenta de vida erosiona por doscientos.
            int porcientoDeErosion = target.Otra(Fighter.CaracteristicaDeErosion)
                                   + target.Buffs.De(Fighter.CaracteristicaDeErosion, fight.RoundNumber);
            int erosionado = target.Erosionar(damage, porcientoDeErosion);
            if (erosionado > 0)
            {
                Program.LogDebug($"[Combat] {target.Id} perd {erosionado} de vie max par érosion " +
                                 $"({porcientoDeErosion}% de {damage}) ; reste à " +
                                 $"{target.CurrentHP}/{target.MaxHP}, {target.VidaErosionada} érodés.");
            }

            // Le han pegado, y eso lo miran las actitudes: es la mitad de la regla del Dofus Ocre.
            if (aplicado > 0 && caster.TeamId != target.TeamId) target.LeHanPegado = true;

            // El f14 es EL NÚMERO DE EFECTO, no un código de elemento: el 91 es robo de agua, el
            // 96 daños de agua, el 99 daños de fuego... Iba clavado al 91, así que todo golpe se
            // anunciaba como robo de agua fuera del elemento que fuera.
            //
            // A KILL IS NOT A HIT ON THE WIRE. The 141 takes the life here, but the real server
            // announces nothing for it beyond the death itself: of the 431 deaths in the class
            // and combat captures, not one is preceded by a "jwe 141", and the Tymobot's own
            // turn-end death is "jwe 300 jya jwe 300 jwe 103", no damage frame anywhere.
            if (!fulmina)
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildDamage(caster.Id, efecto.EffectId,
                                                      target.Id, aplicado, elemento, erosionado)));
            }

            // EL ROBO DE VIDA. Los efectos 91 a 95 no son daño a secas: son «robo de agua»,
            // «robo de tierra», «robo de aire», «robo de fuego» y «robo neutral», y el 82 es el
            // robo neutral fijo. Los seis pegan igual que un daño normal y ADEMÁS curan a quien
            // lanza por la mitad de lo que han quitado.
            //
            // Aquí se trataban como daño y nada más, así que el Ocra pegaba con Flecha Voraz y no
            // se curaba. Y explica de paso lo del arma: la espada del personaje lleva
            // «[91, 0, 27, 33]», que no es daño de agua sino ROBO de agua, y su golpe principal
            // se quedaba a medias.
            //
            // La mitad, redondeando hacia abajo, y nunca por encima del tope: quien está a tope
            // de vida no gana nada. Se cura sobre lo APLICADO, no sobre lo calculado: si al
            // objetivo le quedaban veinte y el golpe era de trescientos, se roban diez.
            if (aplicado > 0 && Managers.EffectEngine.EsRoboDeVida(efecto.EffectId))
            {
                int curado = Math.Min(aplicado / 2, Math.Max(0, caster.MaxHP - caster.CurrentHP));
                if (curado > 0)
                {
                    caster.CurrentHP += curado;
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        Network.FightProtocol.BuildHeal(caster.Id, curado, caster.Id)));
                    AnotarLaCura(fight, caster, caster, curado);
                    Program.LogDebug($"[Combat] Vol de vie de l'effet {efecto.EffectId} : " +
                                     $"{caster.Id} se soigne de {curado} sur les {aplicado} retirés ; " +
                                     $"reste à {caster.CurrentHP}/{caster.MaxHP}.");
                }
            }

            // EL REENVÍO (107, 220 y el del equipo, característica 50): una cantidad fija por línea
            // de golpe directo, con tope en la mitad de lo recibido -- nada de venenos, glifos ni
            // otro reenvío. Es el golpe de un hechizo o del arma, y le vuelve a quien pegó. D1a-22.
            if (aplicado > 0 && !fulmina && caster != target && caster.IsAlive
                && deDonde == Astresang.World.Fights.DamageSource.Direct)
            {
                var deEseGolpe = new List<string>(clases);
                if (caster.TeamId != target.TeamId) deEseGolpe.Add(Managers.EffectEngine.CuandoMePegan);
                int devuelve = Math.Min(aplicado / 2, target.Otra(Fighter.CaracteristicaDeReenvio)
                                                      + target.Buffs.DanoDevuelto(fight.RoundNumber, deEseGolpe));
                if (devuelve > 0)
                {
                    Program.LogDebug($"[Combat] {target.Id} renvoie {devuelve} des {aplicado} dégâts à {caster.Id}.");
                    await PierdeVidaSinGolpeAsync(stream, fight, target, new Managers.Outcome
                    {
                        Sobre = caster, Caster = target, VidaQueSeVa = devuelve, HechizoOrigen = spell,
                        Efecto = new Managers.SpellEffect { EffectId = Astresang.World.Fights.Buffs.DanoDevueltoFila },
                    }, Astresang.World.Fights.DamageSource.Reflection, anunciar: true);
                }
            }

            // HurtAsync enverra la fiche de vie une seule fois, après toutes les lignes du sort.
            // Ici, on ne fait qu'appliquer et annoncer ce composant individuel.

            // What the blow sets off, with the one who dealt it at hand for the "O" of the
            // masks: when hit by an enemy (DBE), and when hurt from next door (DM) or from
            // further away (DR), by anybody -- Remisión on a bomb throws its own Tymador back
            // when he hits it in melee. Melee is the attacker one cell away, "cuerpo a cuerpo"
            // in the sheets; the rest is ranged. A kill is not a blow.
            fight.TriggeringAttacker = caster;
            // The blow is at hand for what these set off as well, not only for D: Nileza answers
            // a ranged blow (DR) with 200% of it in air (1225). D1a-22.
            var danoDelDisparoAntes = fight.DanoDelDisparo;
            fight.DanoDelDisparo = fulmina ? 0 : damage;
            // And its element, for a 1223 under DM or DR as for one under D (D1b-120, relecture croisée).
            int elementoDelDisparoAntes = fight.ElementoDelDisparo;
            fight.ElementoDelDisparo = Math.Max(0, elemento);
            // A poison's own trigger first: the rows that list it with D go off on it, once.
            var golpeDeTurnoDeAntes = fight.GolpeDeTurno;
            fight.GolpeDeTurno = deTurno;
            var filasDelGolpeAntes = AbrirElGolpe(fight);
            try
            {
            if (deTurno != null && target.IsAlive) await DispararAsync(stream, fight, target, deTurno);
            if (target.LeHanPegado)
            {
                await ActitudesAsync(stream, fight, target, Managers.EffectEngine.CuandoMePegan);
                await EngancheAsync(stream, fight, target, Managers.EffectEngine.CuandoMePegan);
            }
            if (aplicado > 0 && !fulmina && target.IsAlive)
            {
                string alcance = deCerca
                    ? Managers.EffectEngine.CuandoMePeganDeCerca
                    : Managers.EffectEngine.CuandoMePeganDeLejos;
                await ActitudesAsync(stream, fight, target, alcance);
                await EngancheAsync(stream, fight, target, alcance);
                // D1b-308 : he lost life (VE), his life moved (V); once a blow, as the rest.
                await DispararAsync(stream, fight, target, Managers.EffectEngine.AlPerderVida);
                await DispararAsync(stream, fight, target, Managers.EffectEngine.AlCambiarLaVida);
                fight.DanoDelDisparo = danoDelDisparoAntes;
                await DispararLosDelGolpeAsync(stream, fight, caster, target, elemento, deCerca, damage, critical,
                                               deDonde, deTurno, deHechizo, roboDeVida, deArma);
            }
            else if (aplicado > 0 && !fulmina)
            {
                // The blow killed him: nothing fires on the dead, but his attacker did deal it.
                fight.DanoDelDisparo = danoDelDisparoAntes;
                await DispararLosDelGolpeAsync(stream, fight, caster, target, elemento, deCerca, damage, critical,
                                               deDonde, deTurno, deHechizo, roboDeVida, deArma, alGolpeado: false);
            }
            }
            finally
            {
                CerrarElGolpe(fight, filasDelGolpeAntes);
            }
            fight.DanoDelDisparo = danoDelDisparoAntes;
            fight.ElementoDelDisparo = elementoDelDisparoAntes;
            fight.GolpeDeTurno = golpeDeTurnoDeAntes;
            if (repartidoAntes) fight.GolpeYaRepartido = 0;
            if (umbralCruzado != null && target.IsAlive && target.Buffs.QuitarFila(umbralCruzado))
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jya,
                    Network.FightProtocol.BuildBuffGone(target.Id, umbralCruzado.Numero)));
                await DispararAsync(stream, fight, target, Managers.EffectEngine.AlCruzarElUmbral(umbralCruzado.HechizoOrigen));
            }
            fight.TriggeringAttacker = null;

            Program.LogDebug($"[Combat] {aplicado} dégâts à {target.Id} (calculé {damage}) ; " +
                             $"il lui reste {target.CurrentHP}.");

            // La muerte, LA ÚLTIMA. Y sin mandar antes una ficha con la vida a cero: el servidor
            // real no la manda, la vida la descuenta el cliente del golpe de arriba, y mandarla
            // hacía que el bicho se cayera muerto antes de que se viera la animación.
            if (!target.IsAlive)
            {
                // What goes off on his death has already gone off, above, with him standing.
                CarriedFollows(fight, target);
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildDeath(caster.Id, target.Id)));
                Program.LogDebug($"[Combat] {target.Id} n'a plus de vie.");

                // Orden de muertes, remate cuerpo a cuerpo y caida junto a un obstaculo: se juzgan aqui.
                await ChallengeWatcher.DiedAsync(stream, fight, target, caster, deDonde);
                await ChallengeWatcher.AllyDiedAsync(stream, fight, target);

                await CaenSusInvocadosAsync(stream, fight, target);
                await ReenviarLaListaAsync(fight);

                // Y si el que ha caído era una bomba, el muro que sostenía se cae con ella. Sin
                // esto las casillas rojas se quedaban pintadas hasta el siguiente turno, que es
                // lo que se veía después de un Detonador: bombas muertas y muro entero.
                await ReconciliarLosMurosAsync(stream, fight);
            }
        }

        /// <summary>
        /// The rows of the target that change a blow before it lands (D1b-120): 9, a close blow dodged by
        /// stepping back; 79, healed x#2 by #3 % of chances and otherwise hurt x#1; 1164, #3 % of it
        /// healed in its place. What is left of the blow comes back.
        /// </summary>
        private static async Task<int> CambiarElGolpeAsync(NetworkStream stream, FightInstance fight, Fighter caster,
                                                           Fighter target, int damage, bool deCerca,
                                                           Astresang.World.Fights.DamageSource deDonde,
                                                           List<string> clases)
        {
            int ronda = fight.RoundNumber;
            // A cast is dodged whole: rolled at its first line and kept for the others, in whatever run they
            // are, and for whoever intercepts them. A poison, a glyph or a return is never dodged.
            bool directo = caster != target && deDonde == Astresang.World.Fights.DamageSource.Direct;
            var esquivas = directo ? fight.EsquivasDeLaTirada : null;
            var clave = (caster.Id, target.Id);
            bool yaEsquivado = false;
            bool yaRodado = esquivas != null && esquivas.TryGetValue(clave, out yaEsquivado);
            if (yaRodado && yaEsquivado) return 0;
            var esquiva = target.Buffs.LaQueLeeElGolpe(Astresang.World.Combat.EffectSupport.DodgeHit, ronda, clases);
            if (!yaRodado && esquiva != null && deCerca && directo)
            {
                bool esquivado = fight.Dado.Entre(0, CienPorCien) < esquiva.Dado;
                if (esquivas != null) esquivas[clave] = esquivado;
                if (esquivado)
                {
                    Program.LogDebug($"[Combat] {target.Id} esquive le coup de {caster.Id} " +
                                     $"({esquiva.Dado} %, effet 9 du sort {esquiva.HechizoOrigen}).");
                    await RetrocederAlEsquivarAsync(stream, fight, caster, target, esquiva.Cara);
                    return 0;
                }
            }

            var suerte = target.Buffs.LaQueLeeElGolpe(Astresang.World.Combat.EffectSupport.HealOrMultiply, ronda, clases);
            if (suerte != null)
            {
                if (fight.Dado.Entre(0, CienPorCien) < suerte.Valor)
                {
                    Program.LogDebug($"[Combat] {target.Id} change un coup de {damage} en soin x{suerte.Cara} " +
                                     $"(effet 79 du sort {suerte.HechizoOrigen}).");
                    await CurarEnLugarDelGolpeAsync(stream, fight, caster, target, damage * suerte.Cara);
                    return 0;
                }
                Program.LogDebug($"[Combat] {target.Id} subit un coup de {damage} x{suerte.Dado} " +
                                 $"(effet 79 du sort {suerte.HechizoOrigen}).");
                damage *= suerte.Dado;
            }

            var convierte = target.Buffs.LaQueLeeElGolpe(Astresang.World.Combat.EffectSupport.DamageIntoHeal, ronda, clases);
            if (convierte != null && damage > 0)
            {
                Program.LogDebug($"[Combat] {target.Id} convertit un coup de {damage} en soin à {convierte.Valor} % " +
                                 $"(effet 1164 du sort {convierte.HechizoOrigen}).");
                await CurarEnLugarDelGolpeAsync(stream, fight, caster, target, damage * convierte.Valor / CienPorCien);
                return 0;
            }
            return damage;
        }

        /// <summary>
        /// Life that was lent and comes back, said to the game as the heal it is for the bar: only a player's
        /// own sheet carried it (D1b-120). Inside a sequence, like everything the game applies.
        /// </summary>
        private static async Task AnunciarLaVidaDevueltaAsync(FightInstance fight, Fighter quien, int vuelve)
        {
            if (quien == null || !quien.IsAlive || vuelve <= 0) return;
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildHeal(quien.Id, vuelve, quien.Id)));
        }

        /// <summary>The steps back of a dodge: as many as are free, and none for who cannot be moved.</summary>
        private static async Task RetrocederAlEsquivarAsync(NetworkStream stream, FightInstance fight, Fighter caster,
                                                            Fighter target, int pasos)
        {
            if (pasos <= 0 || target.EstaCargado || Managers.SpellStates.PinsInPlace(target)) return;
            var ocupadas = new HashSet<int>(TodosLosCombatientes(fight)
                .Where(f => f != null && f.IsAlive && !f.EstaCargado && f != target).Select(f => f.CellId));
            int desde = target.CellId;
            var retirada = Astresang.World.Maps.Zone.Push(caster.CellId, caster.CellId, desde, pasos,
                pisables: MapManager.GetFightWalkable(fight.ArenaMapId), ocupadas: ocupadas,
                paran: Managers.BombWalls.StoppingCells(fight, target));
            if (retirada.ToCell == desde) return;
            target.MoverA(retirada.ToCell);
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildDisplacement(target.Id, Network.FightProtocol.Alejarse, target.Id,
                                                        desde, retirada.ToCell)));
            CarriedFollows(fight, target);
            await DispararLosGlifosAsync(stream, fight, target, alPisar: true, byDisplacement: true);
        }

        /// <summary>The heal a blow turned into, capped at what is missing.</summary>
        private static async Task CurarEnLugarDelGolpeAsync(NetworkStream stream, FightInstance fight, Fighter caster,
                                                            Fighter target, int puntos)
        {
            int curado = Math.Min(puntos, Math.Max(0, target.MaxHP - target.CurrentHP));
            if (curado <= 0 || !target.IsAlive) return;
            target.CurrentHP += curado;
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildHeal(target.Id, curado, target.Id)));
            AnotarLaCura(fight, target, target, curado);
            await RefrescarLaVidaAsync(stream, fight, target, caster);
        }

        /// <summary>
        /// El daño de haberse estampado al recibir un empujón, y el que se lleva quien hizo de
        /// pared.
        ///
        /// El motor ya ha hecho la cuenta —ver la rama de empuje de EffectEngine— y aquí sólo se
        /// cobra: se recorta por la vida que queda, se erosiona, se anuncia y se mira si alguien se
        /// ha muerto. Es la misma puerta por la que pasa un golpe normal, a propósito: matar por
        /// colisión tiene que anunciarse igual que matar de un flechazo.
        ///
        /// Van los DOS en la misma secuencia y en este orden —primero el empujado con el golpe
        /// entero, detrás la pared con la mitad—, que es como salen las 9 parejas medidas.
        /// </summary>
        private static async Task DanoDeColisionAsync(NetworkStream stream, FightInstance fight,
                                                      Fighter quienEmpuja, Managers.Outcome c)
        {
            if (c.CollisionDamage <= 0) return;

            await UnEstampadoAsync(stream, fight, quienEmpuja, c.Sobre, c.CollisionDamage,
                                   contraCombatiente: c.Blocker != null);

            if (c.Blocker != null && c.CollisionDamageToBlocker > 0)
            {
                await UnEstampadoAsync(stream, fight, quienEmpuja, c.Blocker,
                                       c.CollisionDamageToBlocker, indirecto: true);
            }
        }

        /// <summary>Un solo golpe de colisión, contra uno solo.</summary>
        private static async Task UnEstampadoAsync(NetworkStream stream, FightInstance fight,
                                                   Fighter quienEmpuja, Fighter quien, int dano,
                                                   bool indirecto = false, bool contraCombatiente = false)
        {
            if (quien == null || !quien.IsAlive || dano <= 0) return;

            // PD and PMD belong to the pushed fighter. Obligación arms PMD on the fighters
            // around Obsidiantre, who cast back at him on impact. PPD belongs to the blocker
            // (Klim arms it on himself). Both can react before the life loss is checked.
            {
                var antes = fight.TriggeringAttacker;
                fight.TriggeringAttacker = quienEmpuja;
                if (indirecto)
                {
                    await DispararAsync(stream, fight, quien, Managers.EffectEngine.AlChocarleUnEmpujado);
                }
                else
                {
                    await DispararAsync(stream, fight, quien, Managers.EffectEngine.AlChocarEmpujado);
                    if (contraCombatiente)
                        await DispararAsync(stream, fight, quien, Managers.EffectEngine.AlChocarContraCombatiente);
                }
                fight.TriggeringAttacker = antes;
                if (!quien.IsAlive) return;
            }

            // And an invulnerable one loses nothing to it, the same as to a spell's blow.
            if (Managers.SpellStates.ShieldsFromBlow(quien, 1))
            {
                Program.LogDebug($"[Combat] {quien.Id} est invulnérable : le choc ne lui enlève rien.");
                return;
            }

            // Lo que se anuncia nunca puede pasar de la vida que le queda, igual que en un golpe
            // normal: por encima de eso no hay vida que quitar.
            int aplicado = Math.Min(dano, quien.CurrentHP);
            if (aplicado >= quien.CurrentHP && !quien.Muriendo)
            {
                if (!await AlMorirAsync(stream, fight, quien, quienEmpuja)) return;
                aplicado = Math.Min(dano, quien.CurrentHP);
            }
            quien.TakeDamage(aplicado);
            AnotarElGolpe(fight, quienEmpuja, quien, aplicado, push: true);

            // La erosión se calcula sobre el daño ENTERO, no sobre el recortado. Medido: en el
            // koliseo hay un golpe de 663 anunciado como 417 —recortado por la vida— y con la
            // erosión en 66, que es la décima parte de 663 y no de 417.
            int porciento = quien.Otra(Fighter.CaracteristicaDeErosion) +
                            quien.Buffs.De(Fighter.CaracteristicaDeErosion, fight.RoundNumber);
            int erosionado = quien.Erosionar(dano, porciento);

            AvisarLaPerdida(fight, quien, quienEmpuja, aplicado, -1, 0, 0, Astresang.World.Fights.DamageSource.Collision);
            await ChallengeWatcher.DamagedAsync(stream, fight, quien, aplicado, quienEmpuja, -1,
                                                Astresang.World.Fights.DamageSource.Collision);

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildPushDamage(quienEmpuja.Id, quien.Id, aplicado, erosionado)));

            if (aplicado > 0 && quienEmpuja.TeamId != quien.TeamId) quien.LeHanPegado = true;

            await RefrescarLaVidaAsync(stream, fight, quien, quienEmpuja);

            Program.LogDebug($"[Combat] {quien.Id} s'écrase en étant poussé : {aplicado} dégâts " +
                             $"(calculé {dano}, érosion {erosionado}) ; il lui reste {quien.CurrentHP}.");

            if (quien.LeHanPegado)
            {
                await ActitudesAsync(stream, fight, quien, Managers.EffectEngine.CuandoMePegan);
                await EngancheAsync(stream, fight, quien, Managers.EffectEngine.CuandoMePegan);
            }

            if (quien.IsAlive) return;

            // What goes off on his death has already gone off, above, with him standing.
            CarriedFollows(fight, quien);
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildDeath(quienEmpuja.Id, quien.Id)));
            Program.LogDebug($"[Combat] {quien.Id} n'a plus de vie à cause de la poussée.");

            await ChallengeWatcher.DiedAsync(stream, fight, quien, quienEmpuja,
                                             Astresang.World.Fights.DamageSource.Collision);
            await ChallengeWatcher.AllyDiedAsync(stream, fight, quien);
            await CaenSusInvocadosAsync(stream, fight, quien);
            await ReenviarLaListaAsync(fight);
        }

        /// <summary>The share of a hundred a chance is rolled against.</summary>
        private const int CienPorCien = 100;

        /// <summary>A second, in the tenths the turn clock counts.</summary>
        private const int DecimasPorSegundo = 10;

        /// <summary>
        /// How long this turn lasts with what the fighter holds (D1b-120): 2883 sets every turn of his, 3407
        /// the next one, 3408 adds to the next one. The rows of "the next one" are spent by it.
        /// </summary>
        internal static (int Decimas, List<Astresang.World.Fights.Buff> Gastadas) DuracionDelTurno(
            Fighter quien, int ronda, int deSiempre)
        {
            int dura = deSiempre, deMas = 0;
            int? proximo = null;
            var gastadas = new List<Astresang.World.Fights.Buff>();
            foreach (var fila in quien.Buffs.Puestos.ToList())
            {
                if (!fila.Vivo(ronda) || fila.Cuanto <= 0) continue;
                switch (fila.EffectId)
                {
                    case Astresang.World.Combat.EffectSupport.TurnTime:
                        dura = fila.Cuanto * DecimasPorSegundo;
                        break;
                    case Astresang.World.Combat.EffectSupport.NextTurnTime:
                        proximo = fila.Cuanto * DecimasPorSegundo;
                        gastadas.Add(fila);
                        break;
                    case Astresang.World.Combat.EffectSupport.NextTurnTimePlus:
                        deMas += fila.Cuanto * DecimasPorSegundo;
                        gastadas.Add(fila);
                        break;
                }
            }
            gastadas.RemoveAll(fila => !quien.Buffs.QuitarFila(fila));
            return ((proximo ?? dura) + deMas, gastadas);
        }

        /// <summary>
        /// Says a loss of life: in the log, with where it came from, and on the bus
        /// (<see cref="FightEvents.PierdeVida"/>), for the challenges of D1a-27 and whoever else
        /// listens. Called right after the life went, with what really went. D1a-22.
        /// </summary>
        private static void AvisarLaPerdida(FightInstance fight, Fighter quien, Fighter autor, int cuanto,
                                            int elemento, int hechizo, int efecto,
                                            Astresang.World.Fights.DamageSource origen, bool interceptado = false)
        {
            if (quien == null || cuanto <= 0) return;
            Program.LogDebug($"[Combat] Origine des dégâts : {cuanto} à {quien.Id} de {autor?.Id ?? 0}, {Ajouts.Commun.MotsDuJournal.Mot(Ajouts.Commun.MotsDuJournal.OrigineDegats, origen)}" +
                             $"{(Astresang.World.Fights.DamageSources.IsAutomatic(origen) ? " (automatique)" : "")}" +
                             $"{(interceptado ? ", intercepté" : "")}, effet {efecto} du sort {hechizo}.");
            FightEvents.AvisarPierdeVida(fight, new PerdidaDeVida(quien.Id, autor?.Id ?? 0, cuanto, elemento, hechizo,
                                                                  efecto, origen, interceptado));
        }

        /// <summary>
        /// Life that goes without being a blow -- a splash (1223), a share (1061), a "-N% PdV" --
        /// taken the way a blow takes it: the shield first, what fires on a death with him still
        /// standing, the challenges, the bus, and the death announced. Before D1a-22 the life went
        /// and nothing else: a share that killed left the body standing at zero.
        /// </summary>
        internal static async Task PierdeVidaSinGolpeAsync(NetworkStream stream, FightInstance fight,
                                                          Fighter autor, Managers.Outcome c,
                                                          Astresang.World.Fights.DamageSource origen,
                                                          bool anunciar = false, int elemento = 0)
        {
            var quien = c.Sobre;
            if (quien == null || !quien.IsAlive) return;

            int leQuedaba = quien.CurrentHP;
            int quita = Math.Min(quien.PasarPorElEscudo(c.VidaQueSeVa), quien.CurrentHP);
            if (quita > 0 && quita >= quien.CurrentHP && !quien.Muriendo)
            {
                if (!await AlMorirAsync(stream, fight, quien, autor)) return;
                quita = Math.Min(quita, quien.CurrentHP);
            }
            quien.TakeDamage(quita);
            if (c.Buff != null) c.Buff.Cuanto = quita;
            Program.LogDebug($"[Combat] Vie retirée à {quien.Id} : {c.VidaQueSeVa} PV " +
                             $"({leQuedaba} -> {quien.CurrentHP}) par l'effet {c.Efecto.EffectId}.");
            if (quita <= 0) return;

            AvisarLaPerdida(fight, quien, autor, quita, -1, c.HechizoOrigen, c.Efecto.EffectId, origen);
            await ChallengeWatcher.DamagedAsync(stream, fight, quien, quita, autor, -1, origen);
            if (anunciar)
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildDamage(autor.Id, c.Efecto.EffectId, quien.Id, quita, elemento)));
            }
            await RefrescarLaVidaAsync(stream, fight, quien, autor);
            if (quien.IsAlive) return;

            CarriedFollows(fight, quien);
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildDeath(autor.Id, quien.Id)));
            Program.LogDebug($"[Combat] {quien.Id} n'a plus de vie à cause de l'effet {c.Efecto.EffectId}.");
            await ChallengeWatcher.DiedAsync(stream, fight, quien, autor, origen);
            await ChallengeWatcher.AllyDiedAsync(stream, fight, quien);
            await CaenSusInvocadosAsync(stream, fight, quien);
            await ReenviarLaListaAsync(fight);
            await ReconciliarLosMurosAsync(stream, fight);
        }

        /// <summary>
        /// Al que se muere se le caen TODAS sus invocaciones, en el acto.
        ///
        /// No es que dejen de contar para el final del combate: es que desaparecen. Una baliza no
        /// sobrevive a su Ocra ni llega a jugar el turno que tuviera pendiente.
        /// </summary>
        private static async Task CaenSusInvocadosAsync(NetworkStream stream, FightInstance fight,
                                                        Fighter muerto)
        {
            if (muerto != null && !fight.Muertos.Contains(muerto)) fight.Muertos.Add(muerto);

            // A monster's doing goes with it: its rows on everybody, the states only they held and
            // the rows it armed. A Pépite's mark on Crunchidor, an Éclat's invulnerability on its
            // escort, a Malamibe's lock on the next one stayed after they died.
            if (muerto != null && EsDelBandoDeLosMonstruos(fight, muerto))
            {
                foreach (var otro in TodosLosCombatientes(fight).ToList())
                {
                    if (otro == null || otro == muerto || !otro.IsAlive) continue;
                    var quitados = otro.Buffs.QuitarLoDe(muerto.Id, muerto.AntesDeMorir);
                    foreach (var quitado in quitados)
                    {
                        await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jya,
                            Network.FightProtocol.BuildBuffGone(otro.Id, quitado.Numero)));
                    }
                    // Its "+1000 vitalidad" goes with it: the maximum came down only at the turn
                    // sweep, and a row taken here never got there (D1a-59).
                    if (Managers.VidaDeLosEmbrujos.Devolver(otro, quitados, out int devueltaAlMorir) > 0)
                    {
                        await AnunciarLaVidaDevueltaAsync(fight, otro, devueltaAlMorir);
                        await RefrescarLaVidaAsync(stream, fight, otro, otro);
                    }
                    foreach (var estado in quitados.Where(q => q.Estado != 0 && q.EffectId == Astresang.World.Combat.EffectSupport.AddState)
                                                   .Select(q => q.Estado).Distinct())
                    {
                        if (!otro.Buffs.TieneEstado(estado))
                            await DispararAsync(stream, fight, otro, Managers.EffectEngine.AlQuitarseElEstado(estado));
                    }
                }
            }

            if (muerto != null) await DispararLosDeUnaMuerteAsync(stream, fight, muerto);

            if (muerto == null) return;

            await RetirerLesPortailsDuMortAsync(fight, muerto);
            var suyos = LosQueCaenCon(fight, muerto);
            // A summon's go with it, except what it summoned while dying: that takes its place (an Abono's
            // next one), and falls with the one they all come from.
            if (muerto.EsInvocado && muerto.SuyosAlMorir is { } antes) suyos.RemoveAll(f => !antes.Contains(f.Id));
            if (suyos.Count == 0) return;

            foreach (var invocado in suyos)
            {
                invocado.CurrentHP = 0;
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildDeath(muerto.Id, invocado.Id)));
                if (invocado.EsCompagnon) Ajouts.Compagnons.Compagnons.Tombe(fight, invocado, muerto);
            }

            // Y fuera del carrusel, para que no les llegue a tocar.
            fight.RebuildTurnOrderOnFighterDeath();

            Program.LogDebug($"[Combat] Avec {muerto.Id} tombent ses {suyos.Count} invocation(s) : " +
                             $"{string.Join(", ", suyos.ConvertAll(f => f.Id.ToString()))}.");
        }

        /// <summary>
        /// The living summons that come from this fighter, through as many summons as it takes, dead ones
        /// included; a controlled one through the summoner it had before too (D1b-120).
        /// </summary>
        private static List<Fighter> LosQueCaenCon(FightInstance fight, Fighter quien)
        {
            bool VieneDeEl(Fighter hijo)
            {
                var vistos = new HashSet<long>();
                var porMirar = new Stack<Fighter>();
                porMirar.Push(hijo);
                while (porMirar.Count > 0)
                {
                    var este = porMirar.Pop();
                    foreach (long padre in new[] { este.Invocador, InvocateurDAvantLeControle(este) })
                    {
                        if (padre == 0) continue;
                        if (padre == quien.Id) return true;
                        if (vistos.Add(padre) && fight.Buscar(padre) is { } arriba) porMirar.Push(arriba);
                    }
                }
                return false;
            }

            // D1b-290 : le compagnon tombe avec son maître (comme sur l'officiel), sans être une invocation.
            return fight.Azul.Concat(fight.Rojo)
                        .Where(f => f != quien && f.IsAlive &&
                                    ((f.EsInvocado && VieneDeEl(f)) || Ajouts.Compagnons.Compagnons.TombeAvec(f, quien)))
                        .ToList();
        }

        /// <summary>
        /// Cuántas casillas hay de una a otra.
        ///
        /// Esto lo hacía con <see cref="Diamond"/>, que está ESPEJADO respecto a la retícula del
        /// cliente: para las filas pares le da la vuelta al eje y, y para las impares desplaza
        /// además el x. Con esas coordenadas, las "cuatro casillas de al lado" que salían no eran
        /// las de al lado, y por eso se veía a un pío andar por encima de otro: no es que no
        /// mirara si estaba ocupada —sí lo mira—, es que comprobaba la casilla equivocada.
        ///
        /// La retícula buena es la de <see cref="MapGeometry"/>, que es la que usa el combate para
        /// el alcance, la línea de visión y los empujes.
        /// </summary>
        private static int CellDistance(int from, int to) => MapGeometry.Distance(from, to);

        /// <summary>
        /// Si se puede pisar una casilla EN COMBATE. Manda la lista de la arena, no la de paseo:
        /// el anillo exterior de un mapa de combate no se pisa aunque fuera del combate sí.
        /// </summary>
        private static bool PisableEnCombate(FightInstance fight, int cell)
        {
            var pisables = MapManager.GetFightWalkable(fight.MapId);
            if (pisables != null) return pisables.Contains(cell);
            return MapManager.IsCellWalkable(fight.MapId, cell);
        }

        private static bool Occupied(FightInstance fight, int cell)
        {
            foreach (var f in fight.Azul) if (f.IsAlive && f.CellId == cell) return true;
            foreach (var f in fight.Rojo) if (f.IsAlive && f.CellId == cell) return true;
            return false;
        }

        /// <summary>
        /// ¿Queda alguien de pie en los dos bandos? Si no, se acaba.
        ///
        ///   kuf   se acabó
        ///   jyg   cómo ha quedado cada uno
        ///   y de vuelta al mapa de superficie
        /// </summary>
        /// <summary>
        /// El final que está esperando a que el cliente acuse la última secuencia, y el número de
        /// acción que espera. Mientras esté puesto, la pantalla de fin de combate está en el aire.
        /// </summary>

        /// <summary>
        /// El cliente ha acusado una secuencia (jti). Si el combate estaba esperando justo a ésta,
        /// ahora sí se le puede enseñar el final.
        ///
        /// Esto es lo que faltaba para que el último golpe se viera. El combate se acababa dentro
        /// del mismo golpe que lo terminaba, así que el kuf y el jyg salían pegados al del hechizo
        /// y el cliente enseñaba la pantalla de resultados antes de animar nada: ni el hechizo, ni
        /// el daño, ni la muerte. Esperando al acuse, el cliente ya ha tragado la secuencia entera.
        /// </summary>
        private static async Task AcuseAsync(NetworkStream stream, byte[] payload)
        {
            // EL COMBATE DE QUIEN MANDA EL ACUSE, no el ultimo que se quedo esperando en todo el
            // servidor: con dos peleas a la vez, el acuse de una cerraba la otra y le pagaba a
            // quien no era.
            var fight = GetCurrentFight();
            if (fight == null || fight.FinPendiente == 0) return;

            int acusada = Network.FightProtocol.ReadSequenceAck(payload);
            if (acusada != 0 && acusada < fight.FinPendiente) return;

            fight.FinPendiente = 0;
            await EndFightAsync(fight);
        }

        /// <summary>
        /// Abandonment follows the death handshake measured in the three captures that carry a
        /// kme: «Combate/combate contra poutch nivel 75 sin dialogar con poutch maestro-marcadores
        /// permanentes-punetazo-hechizos sacro-rendirse.pcapng», «Combate/aceptar desafio-combate
        /// completo-abandonar al final.pcapng» and «Combate/entrar a combate-cerrar juego para
        /// emular desconexion-reconectar-aceptar reanudar combate.pcapng». The fighter dies inside
        /// a sequence of kind 5, a jxh follows, and the result screen waits for the acknowledgement
        /// rather than cutting through an unfinished cast.
        /// </summary>
        public static async Task AbandonAsync(NetworkStream stream)
        {
            var fight = GetCurrentFight();
            if (fight == null)
            {
                Program.LogDebug("[Combat] kme ignoré : la session n'a pas de combat actif.");
                return;
            }
            if (AbandonaEnLaColocacion(fight, GameState.CharacterId)
                && QuedanCompaneros(fight, GameState.CharacterId))
            {
                // A varios (étape D1b-07): se va él solo y los demás siguen colocándose.
                await SalirDeLaColocacionAsync(fight, GameState.CharacterId);
                return;
            }
            if (AbandonaEnLaColocacion(fight, GameState.CharacterId))
            {
                // Abandonar en la colocación (étape D1a-44): antes el botón no hacía nada hasta
                // el final de la cuenta atrás. Se arranca el combate como al vencer el plazo y
                // el abandono sigue igual que en plena partida: derrota y vuelta al mapa.
                Program.LogDebug($"[Combat] Abandon pendant le placement du combat #{fight.FightId} : " +
                                 "le combat est lancé puis abandonné.");
                await StartFightAsync(fight);
            }
            if (fight.State != FightState.Ongoing)
            {
                Program.LogDebug($"[Combat] kme ignoré pour le combat #{fight.FightId} dans l'état " +
                                 $"{Ajouts.Commun.MotsDuJournal.Mot(Ajouts.Commun.MotsDuJournal.EtatCombat, fight.State)}.");
                return;
            }

            // A varios (étape D1b-07): las tramas de aqui abajo van a todos los del combate (por
            // su lista, no por el mapa: dos combates comparten arena), y si su bando sigue en pie
            // el combate continua para los demas y el que se rinde se va solo (al final).
            //
            // Lo que YA funciona para ese dia, y son dos listas distintas a proposito: la RONDA la
            // rehace Agrupar, que filtra por IsAlive, asi que al que abandona no le vuelve a tocar
            // el turno nunca; y el CARRUSEL lo dibuja el cliente con la lista de equipos, que
            // conserva a sus muertos, asi que se queda en pantalla en gris y no se renumeran los
            // huecos de los demas.
            var quitter = AbandoningFighter(fight, GameState.CharacterId);
            if (quitter == null)
            {
                Program.LogDebug($"[Combat] kme ignoré : le personnage {GameState.CharacterId} " +
                                 $"n'est pas un combattant vivant du combat #{fight.FightId}.");
                return;
            }

            if (fight.CurrentFighter == quitter) PararElReloj(fight);
            FightEvents.AvisarAbandona(fight, quitter);

            // EL AUTOR DE LA SECUENCIA ES EL LUCHADOR DEL TURNO, no el que se rinde, y las dos
            // capturas parecian contradecirse hasta mirar quien muere dentro:
            //
            //   poutch nivel 75  jto 08a28280c8e708 1005   autor = el jugador, que es el unico
            //                    jwe muere  a28280c8e708   y ademas es de quien es el turno
            //
            //   aceptar desafio  jto 08a282f0a6c408 1005   autor = el OTRO jugador
            //                    jwe muere  a28280c8e708   pero el que muere es el nuestro
            //
            // O sea que el que se rinde es el del jwe de dentro, y el que envuelve es el del turno.
            // Con quitter.Id en las dos, la segunda captura queda desmentida.
            var author = (fight.CurrentFighter ?? quitter).Id;

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(author,
                                                         Network.FightProtocol.SurrenderSequence)));

            quitter.CurrentHP = 0;
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildDeath(quitter.Id, quitter.Id)));
            await CaenSusInvocadosAsync(stream, fight, quitter);
            await ReenviarLaListaAsync(fight);

            int closure = fight.SiguienteAccion();
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(closure, author,
                                                       Network.FightProtocol.SurrenderSequence)));

            // Y el jxh detras, que las tres capturas mandan ahi y el cliente contesta con jwz. En
            // «aceptar desafio» ese jwz es el UNICO acuse que llega: no hay jti por ninguna parte,
            // asi que esperar solo al jti dejaria la pantalla de resultado sin salir.
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jxh,
                Network.FightProtocol.BuildConfirmTurn(author)));

            Program.LogDebug($"[Combat] Le personnage {quitter.Id} a abandonné le combat #{fight.FightId} ; " +
                             $"attente de l'action jti {closure} avant l'écran de résultat.");
            bool acabado = await CheckFightOverAsync(stream, fight, closure);

            // A varios (étape D1b-07): si su bando sigue, se va ya, solo, y el combate continúa.
            if (!acabado && QuedanCompaneros(fight, quitter.Id))
                await SalirEnPlenoCombateAsync(fight, quitter);
        }

        /// <summary>Un luchador vivo que pide abandonar mientras se colocan (étape D1a-44).</summary>
        internal static bool AbandonaEnLaColocacion(FightInstance? fight, long characterId) =>
            fight != null && fight.State == FightState.Placement && fight.Buscar(characterId) is { IsAlive: true };

        // ═══════════════════════════════════════════════════════════════════════
        //  Combates a varios contra monstruos (étape D1b-07)
        // ═══════════════════════════════════════════════════════════════════════
        //
        // Quién entra lo decide Astresang/CombatsGroupe; aquí sólo se hace lo que el koliseo ya
        // hacía: cada uno se construye desde su sesión y recibe su entrada por su socket. Y quien
        // se va de un combate en el que se quedan otros de su bando se va SOLO: el combate sigue.

        /// <summary>
        /// Mete en el combate a los del grupo de quien ataca que están en el mismo mapa, en juego y
        /// libres. Devuelve sus sesiones, para mandarles la entrada cuando el combate esté hecho.
        /// </summary>
        /// <summary>
        /// Relecture D1b-197 (H3) : dans une salle d'expédition, chaque participant doit avoir un
        /// contrat valide pour cette salle ; sinon il n'engage pas et ne rejoint pas le combat.
        /// </summary>
        private static bool ExpeditionPermet(long personnage, long carte)
        {
            if (Ajouts.Expeditions.DialogueHomer.Monde.PeutCombattre(personnage, carte)) return true;
            Console.WriteLine($"[Expéditions] {personnage} ne combat pas en {carte} : pas de contrat valide pour cette salle.");
            return false;
        }

        private static List<GameSession> MeterAlGrupo(FightInstance fight, long mapId, long mobId)
        {
            var entran = new List<GameSession>();
            // D1b-246 : seuls entrent d'office ceux qui ont coché « rejoindre automatiquement les
            // combats du groupe » (comme l'officiel), ou tout le groupe si le serveur le force
            // (combats_groupe.actif, non par défaut). Les autres rejoignent par l'épée.
            bool force = Ajouts.CombatsGroupe.CombatsGroupe.Actif;
            // Un kanojedo y un sueño son de uno: el saco de entrenamiento y la sala del sueño de
            // cada cual.
            if (Managers.Kanojedo.IsDojo(mapId)) return entran;
            // D1b-285 : un rêve à plusieurs, ses rêveurs entrent avec celui qui attaque ; seul, il reste à un.
            HashSet<long>? reveurs = null;
            if (Managers.Dreams.IsDreamMap(mapId))
            {
                var reve = Managers.Dreams.De(GameState.CharacterId);
                if (reve == null) return entran;
                reveurs = Managers.Dreams.SonadoresDe(reve.CharacterId).ToHashSet();
                if (reveurs.Count < 2) return entran;
            }

            long chef = GameState.CharacterId;
            var grupo = Parties.Of(chef);
            if (grupo == null || !Parties.IsInParty(chef)) return entran;

            // Un combat de quête réservé à ceux qui ont la quête (Marteau-Aigri, D1b-84) : les
            // autres restent dehors, comme derrière la cascade de l'officiel.
            bool areneDAmes = fight.Reglas == FightRules.AreneDAmes;
            var deQuete = areneDAmes ? null : Managers.Vagues.VoirLePrevu(chef)?.Quete;

            var miembros = new List<Ajouts.CombatsGroupe.CombatsGroupe.Membre>();
            foreach (long id in Parties.MembersOf(grupo))
            {
                if (reveurs != null && !reveurs.Contains(id)) continue;     // D1b-285 : pas un rêveur de ce rêve
                var s = SessionRegistry.FindByCharacter(id);
                if (deQuete != null && id != chef && !Managers.Quests.PeutRejoindre(s?.State.Quests, deQuete))
                {
                    Program.LogDebug($"[Groupe] Combat #{fight.FightId} : {id} n'entre pas dans {deQuete.Cle} (sans la quête à cette étape).");
                    continue;
                }
                if (id != chef && !Ajouts.CombatsGroupe.RejoindreAutomatique.EntreDOffice(
                        force, Ajouts.CombatsGroupe.RejoindreAutomatique.Coche(id))) continue;
                if (id != chef && !ExpeditionPermet(id, mapId)) continue;
                bool ocupado = s != null && (s.State.IsInFight || s.State.FightId != 0 || FightOf(id) != null);
                miembros.Add(new Ajouts.CombatsGroupe.CombatsGroupe.Membre(
                    id, s?.Stream != null, s?.IsInWorld == true, s?.MapId ?? 0, ocupado));
            }

            var ids = Ajouts.CombatsGroupe.CombatsGroupe.QuiSuit(chef, mapId, miembros,
                Ajouts.CombatsGroupe.CombatsGroupe.MaxJoueurs);
            foreach (long id in ids)
            {
                var sesion = SessionRegistry.FindByCharacter(id);
                if (sesion?.Stream == null) continue;

                // Un compagnon qui utilise une pierre à son tour poursuit sa requête.
                if (areneDAmes && !sesion.UnoCadaVez.Wait(0)) continue;
                try
                {
                    using (SessionContext.Push(sesion))
                    {
                        var suyo = sesion.State;
                        if (areneDAmes && (!sesion.IsInWorld || suyo.CharacterId != id || suyo.MapId != mapId
                            || suyo.IsInFight || suyo.FightId != 0 || FightOf(id) != null))
                            continue;

                        var luchador = BuildPlayerFighter(fight);
                        fight.AddPlayer(luchador);
                        PlacerDansCombat(fight, luchador, suyo, mobId);
                    }
                    entran.Add(sesion);
                }
                catch (Exception ex) when (areneDAmes)
                {
                    Program.LogDebug($"[Arène des âmes] Le compagnon {id} n'a pas pu entrer : {ex.Message}");
                }
                finally
                {
                    if (areneDAmes) sesion.UnoCadaVez.Release();
                }
            }

            if (entran.Count > 0)
            {
                Program.LogDebug($"[Groupe] Combat #{fight.FightId} : entrent avec {chef} " +
                                 $"{string.Join(", ", entran.Select(s => s.CharacterId))}.");
            }
            return entran;
        }

        /// <summary>La entrada al combate de los compañeros, cada uno desde su contexto, y el aviso.</summary>
        private static async Task EntradaDelGrupoAsync(FightInstance fight, List<GameSession> companeros)
        {
            if (companeros == null || companeros.Count == 0) return;

            foreach (var sesion in companeros)
            {
                try
                {
                    using (SessionContext.Push(sesion))
                    {
                        await SendFightEntryAsync(sesion.Stream, fight);
                    }
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Groupe] L'entrée de {sesion.CharacterId} a échoué : {ex.Message}");
                }
            }

            foreach (var sesion in companeros)
            {
                await AvisarAlCombateAsync(fight, "rejoint", sesion.State.CharacterName);
            }
        }

        /// <summary>Una línea de chat a cada uno de los del combate, en su idioma.</summary>
        private static Task AvisarAlCombateAsync(FightInstance fight, string clave, string nombre)
            => ACadaUnoAsync(fight, sesion => WriteFrameAsync(sesion.Stream, ConnectionProtocol.Push(Op.Lqn,
                   ConnectionProtocol.BuildNotice(Ajouts.CombatsGroupe.TextesCombatsGroupe.Get(
                       sesion.State.Language, clave, nombre)))));

        /// <summary>
        /// Se acaba el plazo de la colocación: todos los que faltan quedan listos y se empieza.
        /// </summary>
        private static async Task VencerLaColocacionAsync(FightInstance fight)
        {
            if (fight == null || fight.State != FightState.Placement) return;

            var faltan = fight.Todos.Where(x => !x.IsMonster && !x.EsInvocado && !x.IsReady)
                                    .Select(x => x.Id).ToList();
            bool todos = false;
            foreach (long id in faltan)
            {
                todos = fight.SetFighterReady(id);
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Kah,
                    Network.FightProtocol.BuildReadyAck(id)));
            }
            if (faltan.Count == 0) todos = fight.SetFighterReady(0);

            if (todos) await StartFightAsync(fight);
        }

        /// <summary>
        /// Si en el bando de este personaje queda otra PERSONA en pie que no se haya ido (un aliado
        /// que maneja el servidor no cuenta: sin nadie, el combate no sigue). Es lo que decide que
        /// quien se va lo haga solo.
        /// </summary>
        internal static bool QuedanCompaneros(FightInstance fight, long characterId)
        {
            int bando = fight.EquipoDe(characterId);
            if (bando < 0) return false;
            return fight.Bando(bando).Exists(x => x.Id != characterId && x.IsAlive && !x.IsMonster
                                                  && !x.EsInvocado && !fight.Salidos.Contains(x.Id));
        }

        /// <summary>
        /// Se va en la colocación de un combate en el que quedan otros: fuera del tablero, de vuelta
        /// a su mapa sin castigo, y los demás siguen colocándose.
        /// </summary>
        private static async Task SalirDeLaColocacionAsync(FightInstance fight, long characterId)
        {
            var quien = fight.Buscar(characterId);
            if (quien == null) return;
            string nombre = quien.Name;

            fight.ForgetReady(characterId);
            fight.Salidos.Add(characterId);
            // Sin FightEvents.AvisarAbandona: el diario sólo sigue el combate desde que empieza, y
            // el motor avisa del abandono desde un único sitio (FightEventsTests).
            fight.Quitar(quien);
            // D1b-290 : son compagnon s'en va avec lui.
            foreach (var suyo in fight.Azul.Where(f => f.EsCompagnon && f.MaitreCompagnon == characterId).ToList())
            {
                fight.Quitar(suyo);
                Console.WriteLine($"[Compagnons] Compagnon {suyo.CompagnonId} ({suyo.Id}) quitte le placement du combat " +
                                  $"#{fight.FightId} avec son maître {characterId}.");
            }

            await SalirSoloAsync(SessionContext.Current, fight, derrota: false);

            // A los que se quedan: la lista sin él y dónde está cada uno.
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jzu,
                Network.FightProtocol.BuildTeams(CarouselOrder(fight))));
            var spots = new List<(int, int, long)>();
            foreach (var otro in fight.Todos) spots.Add((otro.CellId, FacingOf(fight, otro), otro.Id));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Kmk,
                Network.FightProtocol.BuildFightersPlaced(spots)));
            await AvisarAlCombateAsync(fight, "quitte", nombre);
            // D1b-246 : si c'était le chef, le suivant du camp le devient, et ses verrous s'allument.
            await ACadaUnoAsync(fight, async otro =>
            {
                foreach (long chefDuCamp in Ajouts.CombatsGroupe.RejoindreCombat.ChefsDesCamps(fight, otro.CharacterId))
                    await otro.SendAsync(ConnectionProtocol.Push(Op.Kae,
                        Network.FightProtocol.BuildFighterInFight(chefDuCamp, fight.FightId)));
            });

            Program.LogDebug($"[Groupe] {characterId} quitte le placement du combat #{fight.FightId} ; " +
                             "les autres continuent.");

            // Si los que quedan ya estaban todos listos, a pelear.
            if (fight.State == FightState.Placement && fight.SetFighterReady(0)) await StartFightAsync(fight);
        }

        /// <summary>
        /// Se ha rendido en pleno combate y su bando sigue: se va ya, con la derrota (vida y
        /// vuelta como al perder), sin pantalla de resultados ni reparto. Si era su turno, pasa al
        /// siguiente desde la sesión de uno que se queda.
        /// </summary>
        private static async Task SalirEnPlenoCombateAsync(FightInstance fight, Fighter quitter)
        {
            bool eraSuTurno = fight.CurrentFighter == quitter;
            fight.Salidos.Add(quitter.Id);

            await SalirSoloAsync(SessionContext.Current, fight, derrota: true);
            await AvisarAlCombateAsync(fight, "quitte", quitter.Name);
            Program.LogDebug($"[Groupe] {quitter.Id} quitte le combat #{fight.FightId} ; les autres continuent.");

            if (!eraSuTurno || fight.State != FightState.Ongoing) return;
            var otro = QuienLlevaElCombate(fight, quitter.TeamId);
            if (otro?.Stream == null) return;
            using (SessionContext.Push(otro))
            {
                await PassTurnAsync(otro.Stream);
            }
        }

        /// <summary>
        /// La salida de UNA persona de un combate que sigue: el kuf de «se acabó» para ella, su
        /// ficha y la vuelta a su mapa (o al de la derrota). No toca el combate: los demás siguen.
        /// </summary>
        private static async Task SalirSoloAsync(GameSession sesion, FightInstance fight, bool derrota)
        {
            var flujo = sesion.Stream!;
            ActivityJournal.Current.Write("fight.left", sesion.AccountId, sesion.CharacterId,
                new { fightId = fight.FightId, derrota });

            await WriteFrameAsync(flujo, ConnectionProtocol.Push(Op.Kuf,
                Network.FightProtocol.BuildFightOver()));
            if (derrota && fight.Reglas.ReparteBotin) VieJoueur.ApresDefaite(StatsHandler.GetPlayerMaxHp());
            await WriteFrameAsync(flujo, ConnectionProtocol.Push(Op.Kub,
                ConnectionProtocol.BuildCharacteristics()));

            GameState.CurrentFightMobId = 0;
            var suyo = sesion.State;
            long back = suyo.RoleplayMapId != 0 ? suyo.RoleplayMapId : fight.RoleplayMapId;
            suyo.IsInFight = false;
            suyo.FightId = 0;
            BackToRoleplayMap();

            if (derrota && fight.Reglas.ReparteBotin)
            {
                var retorno = RetourDefaite.Pour(fight);
                if (retorno.Carte != 0 && (retorno.Carte != back || fight.Reglas == FightRules.AreneDAmes))
                {
                    back = retorno.Carte;
                    suyo.MapId = retorno.Carte;
                    suyo.CellId = retorno.Case;
                    DatabaseManager.SaveCurrentCharacter();
                }
            }

            await WriteFrameAsync(flujo, ConnectionProtocol.Push(Op.Kml));
            await WriteFrameAsync(flujo, ConnectionProtocol.Push(Op.Kmp));
            await WriteFrameAsync(flujo, ConnectionProtocol.BuildRegenerationStarted(
                ConnectionProtocol.RegenerationRate));
            suyo.RegenerationStartedUtc = DateTime.UtcNow;
            await WriteFrameAsync(flujo, ConnectionProtocol.BuildLoadMap(back));
            await WriteFrameAsync(flujo, ConnectionProtocol.BuildMapClock());
        }

        // ─── Lo de los retos, a todos los del combate (D1b-07) ─────────────────
        //
        // ChallengeHandler y ChallengeWatcher escribían al socket de quien hizo la acción. A varios,
        // el kww de un reto fijado, el kwl de uno roto o cumplido y la marca del kwm tienen que
        // verse en todas las pantallas: si no, el reto se queda girando para los demás.

        /// <summary>La misma trama de retos a todos los del combate.</summary>
        internal static Task RetosATodosAsync(FightInstance fight, byte[] frame) => ATodosAsync(fight, frame);

        /// <summary>Una trama de retos construida para cada uno (su idioma).</summary>
        internal static Task RetosACadaUnoAsync(FightInstance fight, Func<GameSession, byte[]> trama)
            => ACadaUnoAsync(fight, sesion => WriteFrameAsync(sesion.Stream, trama(sesion)));

        // ─── El staff: ganar y anular un combate (étape D1a-15) ─────────────────
        //
        // Lo piden las órdenes de FightStaff (.gagner, .annuler) desde la sesión del staff, que
        // no es la de nadie del combate. Por eso todo esto corre DENTRO de la sesión de una
        // persona del combate y con su candado (MiTurno): es el mismo que toman su cliente y los
        // relojes, así que la orden no se cuela a media ráfaga de un monstruo ni de un turno.

        /// <summary>Cuánto se espera al candado del combate antes de rendirse.</summary>
        private static readonly TimeSpan PlazoDelStaff = TimeSpan.FromSeconds(10);

        // ─── El banco de rejuego (étape D1a-16) ──────────────────────────────────

        /// <summary>
        /// Un combate sacado de una foto del diario entra entre los que están en marcha. Sólo el
        /// banco de rejuego: en el servidor, un combate nace de un grupo de monstruos o de un reto.
        /// </summary>
        internal static void RejeuInstaller(FightInstance fight)
        {
            fight.EstUnRejeu = true;
            _activeFights[fight.FightId] = fight;
        }

        internal static void RejeuRetirer(FightInstance fight) => _activeFights.TryRemove(fight.FightId, out _);

        /// <summary>
        /// Un camino hacia una casilla, para el jugador simulado del auto-test del banco: uno al azar
        /// entre los que más le acercan.
        /// </summary>
        internal static List<int> RejeuCaseVers(FightInstance fight, Fighter quien, int casilla, Random hasard)
        {
            var alcance = RejeuChemins(fight, quien);
            if (alcance.Count == 0) return new List<int>();
            int mejor = alcance.Keys.Min(c => MapGeometry.Distance(c, casilla));
            var buenas = alcance.Where(p => MapGeometry.Distance(p.Key, casilla) == mejor).OrderBy(p => p.Key).ToList();
            return buenas[hasard.Next(buenas.Count)].Value;
        }

        internal static Dictionary<int, List<int>> RejeuChemins(FightInstance fight, Fighter quien)
            => Managers.MonsterTactics.Reachable(BoardOf(fight), quien);

        /// <summary>Le chemin vers la case atteignable la plus éloignée de celle-ci (banc, D1a-39).</summary>
        internal static List<int> RejeuCaseLoinDe(FightInstance fight, Fighter quien, int casilla)
        {
            var alcance = Managers.MonsterTactics.Reachable(BoardOf(fight), quien);
            if (alcance.Count == 0) return new List<int>();
            return alcance.OrderByDescending(p => MapGeometry.Distance(p.Key, casilla)).ThenBy(p => p.Key).First().Value;
        }

        /// <summary>El final que esperaba el acuse del cliente: en el banco no hay cliente que acuse.</summary>
        internal static async Task RejeuFinirSiPendienteAsync(FightInstance fight)
        {
            if (fight.FinPendiente == 0) return;
            fight.FinPendiente = 0;
            await EndFightAsync(fight);
        }

        /// <summary>Un combate en marcha por su id, o null.</summary>
        internal static FightInstance? CombatePorId(long fightId)
            => _activeFights.TryGetValue(fightId, out var fight) ? fight : null;

        /// <summary>Los combates en marcha.</summary>
        internal static IReadOnlyList<FightInstance> CombatesEnMarcha() => _activeFights.Values.ToList();

        /// <summary>
        /// La persona del combate en cuya sesión se hace lo que pide el staff: una del bando
        /// <paramref name="preferido"/> si la hay, si no cualquiera. Null si no queda nadie
        /// conectado.
        /// </summary>
        internal static GameSession? QuienLlevaElCombate(FightInstance fight, int preferido)
        {
            var gente = Publico(fight).Where(s => s.Stream != null).ToList();
            return gente.FirstOrDefault(s => fight.EquipoDe(s.CharacterId) == preferido) ?? gente.FirstOrDefault();
        }

        /// <summary>
        /// El bando <paramref name="ganador"/> gana: los que siguen de pie enfrente caen, como en
        /// un abandono, y el combate se acaba por el camino de siempre, con su reparto normal
        /// (experiencia, kamas, botín, retos, misiones). Null si se hizo; si no, el motivo.
        /// </summary>
        /// <summary>Combates que el staff arranca para ganarlos: sin cascada de pasivos (D1b-235 lot 17).</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, byte> ArrancaElStaffSet = new();
        private static class ArrancaElStaff
        {
            internal static void Add(long id) => ArrancaElStaffSet[id] = 0;
            internal static bool Remove(long id) => ArrancaElStaffSet.TryRemove(id, out _);
        }

        internal static async Task<string?> GanarPorElStaffAsync(FightInstance fight, int ganador)
        {
            var sesion = QuienLlevaElCombate(fight, ganador);
            if (sesion == null) return "personne du combat n'est connecté";

            var turno = sesion.UnoCadaVez;
            if (!await turno.WaitAsync(PlazoDelStaff)) return "le combat est occupé, réessaie";
            try
            {
                using (SessionContext.Push(sesion))
                {
                    if (CombatePorId(fight.FightId) != fight) return "le combat vient de se finir";

                    // En la colocación, se arranca primero, como hace el abandono (D1a-44).
                    if (fight.State == FightState.Placement)
                    {
                        ArrancaElStaff.Add(fight.FightId);
                        try { await StartFightAsync(fight); }
                        finally { ArrancaElStaff.Remove(fight.FightId); }
                    }
                    if (fight.State != FightState.Ongoing) return "le combat n'est pas en cours";

                    var caen = fight.Bando(ganador == FightInstance.Azules ? FightInstance.Rojos : FightInstance.Azules)
                                    .Where(f => f.IsAlive).ToList();
                    if (caen.Count == 0) return "personne à faire tomber en face";

                    FightEvents.AvisarGanaElStaff(fight, ganador);
                    PararElReloj(fight);
                    // Fini maintenant, vagues restantes comprises (D1b-108) : l'arène vidée n'en appelle plus.
                    AcabarLasOleadas(fight, $"le staff fait gagner le camp {ganador}");
                    var author = (fight.CurrentFighter ?? caen[0]).Id;

                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                        Network.FightProtocol.BuildSequenceStart(author,
                                                                 Network.FightProtocol.SurrenderSequence)));
                    foreach (var cae in caen)
                    {
                        cae.CurrentHP = 0;
                        await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                            Network.FightProtocol.BuildDeath(cae.Id, cae.Id)));
                    }
                    await ReenviarLaListaAsync(fight);
                    int closure = fight.SiguienteAccion();
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                        Network.FightProtocol.BuildSequenceEnd(closure, author,
                                                               Network.FightProtocol.SurrenderSequence)));

                    Program.LogDebug($"[Staff] Combat #{fight.FightId} : le camp {ganador} gagne, " +
                                     $"{caen.Count} tombent.");
                    // Sin esperar al acuse: quien manda aquí es el staff, no un golpe que animar.
                    await CheckFightOverAsync(sesion.Stream!, fight);
                    return null;
                }
            }
            finally
            {
                turno.Release();
            }
        }

        /// <summary>
        /// El combate se anula: nadie gana ni pierde, nadie cobra nada, el grupo de monstruos se
        /// queda en su mapa y cada uno vuelve al sitio de donde salió. Null si se hizo; si no, el
        /// motivo.
        /// </summary>
        internal static async Task<string?> AnularPorElStaffAsync(FightInstance fight)
        {
            var sesion = QuienLlevaElCombate(fight, FightInstance.Azules);
            if (sesion == null)
            {
                // Nadie conectado (todos fuera, esperando a volver): basta con soltarlo.
                PararElReloj(fight);
                AcabarLasOleadas(fight, "le staff annule le combat");   // D1b-108
                fight.CancelPlacementTimer();
                FightEvents.AvisarAnulaSinNadie(fight);
                _activeFights.TryRemove(fight.FightId, out _);
                return null;
            }

            var turno = sesion.UnoCadaVez;
            if (!await turno.WaitAsync(PlazoDelStaff)) return "le combat est occupé, réessaie";
            try
            {
                using (SessionContext.Push(sesion))
                {
                    if (CombatePorId(fight.FightId) != fight) return "le combat vient de se finir";

                    PararElReloj(fight);
                    fight.CancelPlacementTimer();
                    fight.FinPendiente = 0;
                    AcabarLasOleadas(fight, "le staff annule le combat");   // D1b-108

                    FightEvents.AvisarAnula(fight);
                    await ACadaUnoAsync(fight, s => AnularParaUnoAsync(s, fight));
                    _activeFights.TryRemove(fight.FightId, out _);

                    Program.LogDebug($"[Staff] Combat #{fight.FightId} annulé.");
                    return null;
                }
            }
            finally
            {
                turno.Release();
            }
        }

        /// <summary>
        /// El final de un combate anulado para UNA persona: el kuf de «se acabó», sin lista de
        /// resultados ni reparto, su ficha otra vez y la vuelta al mapa como al final de siempre.
        /// </summary>
        private static async Task AnularParaUnoAsync(GameSession sesion, FightInstance fight)
        {
            ActivityJournal.Current.Write("fight.cancelled", sesion.AccountId, sesion.CharacterId,
                new { fightId = fight.FightId });

            await WriteFrameAsync(sesion.Stream!, ConnectionProtocol.Push(Op.Kuf,
                Network.FightProtocol.BuildFightOver()));
            await WriteFrameAsync(sesion.Stream!, ConnectionProtocol.Push(Op.Kub,
                ConnectionProtocol.BuildCharacteristics()));

            // El grupo NO se borra: el combate no ha pasado.
            GameState.CurrentFightMobId = 0;
            long back = sesion.State.RoleplayMapId != 0 ? sesion.State.RoleplayMapId : fight.RoleplayMapId;
            LeaveFight();

            await WriteFrameAsync(sesion.Stream!, ConnectionProtocol.Push(Op.Kml));
            await WriteFrameAsync(sesion.Stream!, ConnectionProtocol.Push(Op.Kmp));
            await WriteFrameAsync(sesion.Stream!, ConnectionProtocol.BuildRegenerationStarted(
                ConnectionProtocol.RegenerationRate));
            sesion.State.RegenerationStartedUtc = DateTime.UtcNow;
            await WriteFrameAsync(sesion.Stream!, ConnectionProtocol.BuildLoadMap(back));
            await WriteFrameAsync(sesion.Stream!, ConnectionProtocol.BuildMapClock());

            Program.LogDebug($"[Staff] Combat #{fight.FightId} annulé pour {sesion.State.CharacterName} : " +
                             $"retour sur la carte {back}.");
        }

        internal static Fighter? AbandoningFighter(FightInstance? fight, long characterId)
        {
            if (fight == null || fight.State != FightState.Ongoing) return null;
            // En los dos equipos: en un desafio el retado esta en el rojo, y buscandolo solo en el
            // azul su «abandonar» no encontraba a nadie y no hacia nada.
            var suyo = fight.Buscar(characterId);
            return suyo != null && suyo.IsAlive ? suyo : null;
        }

        /// <summary>
        /// Los puntos de vida que da el nivel, sin la vitalidad: cincuenta de salida y cinco por
        /// nivel. Es la misma cuenta que hace StatsHandler.GetPlayerMaxHp antes de sumarle nada.
        /// </summary>
        private static int LifeFromLevel(int level) => StatsHandler.VieDeBase(level);   // D1b-216 : la seule formule (Oméga sans vie)

        /// <summary>Lo que cuesta lanzar algo cuando no se sabe: el coste corriente de un hechizo.</summary>
        private const int DefaultCastCost = 3;

        /// <summary>
        /// Los PA que se cobran. El coste corriente (3) sólo cuando el grado no se encontró
        /// (LevelId 0); un hechizo cuyo grado cuesta de verdad 0 PA se lanza gratis (étape
        /// D1a-44: antes se cobraba 3 PA, y hay 2 871 grados a 0 PA en SpellLevels).
        /// </summary>
        internal static int CosteAPagar(int cost, int levelId) =>
            levelId == 0 && cost <= 0 ? DefaultCastCost : Math.Max(0, cost);

        /// <summary>
        /// El grado que el personaje tiene abierto de un hechizo: lo que cuesta y su identificador.
        ///
        /// Sale de SpellLevels, que es de donde lo saca el propio cliente para pintar el número en
        /// el icono; si el hechizo no está, se cobra el corriente y no hay identificador.
        ///
        /// Hacen falta LOS DOS. El coste, para descontar los puntos de acción; y el
        /// SpellLevels.Id, porque el jwe del lanzamiento lo lleva junto al del hechizo y sin él el
        /// cliente no sabe qué está pintando. Van juntos en la misma consulta para que no puedan
        /// salir de filas distintas.
        /// </summary>
        private static (int Cost, int LevelId, int Grade) GradeOf(int spellId, int level)
        {
            var todo = LimitesDe(spellId, level);
            return (todo.Cost, todo.LevelId, todo.Grade);
        }

        /// <summary>Lo que un hechizo cuesta y lo que le limita, todo de la misma fila.</summary>
        public readonly record struct LimitesDelHechizo(
            int Cost, int LevelId, int Grade,
            int PorTurno, int PorObjetivo, int Intervalo, int EsperaInicial,
            int CriticoPropio, int AlcanceMinimo = 0, int AlcanceMaximo = 0,
            bool NeedFreeCell = false, bool NeedTakenCell = false);

        /// <summary>
        /// Los límites de lanzamiento, que salen de las mismas columnas de SpellLevels de las que
        /// sale el coste:
        ///
        ///   MaxCastPerTurn     cuántas veces por turno       MaxCastPerTarget  y por objetivo
        ///   MinCastInterval    rondas hasta poder repetirlo  InitialCooldown   la espera de salida
        ///
        /// El GRADO importa y por eso entra en la clave: Paso de Cacería pasa de tres rondas de
        /// intervalo en su grado uno a dos en los grados dos y tres, y con la caché guardada sólo
        /// por hechizo el primer personaje que lanzara fijaba el número para todos los demás.
        /// </summary>
        private static LimitesDelHechizo LimitesDe(int spellId, int level)
        {
            if (spellId == 0) return new LimitesDelHechizo(DefaultCastCost, 0, 1, 0, 0, 0, 0, 0);

            int nivel = Math.Max(1, level);
            if (_grades.TryGetValue((spellId, nivel), out var conocido)) return conocido;

            var salida = new LimitesDelHechizo(0, 0, 1, 0, 0, 0, 0, 0);
            try
            {
                using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                    DatabaseManager.WorldConnectionString);
                connection.Open();

                var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT APCost, Id, Grade, MaxCastPerTurn, MaxCastPerTarget, " +
                    "MinCastInterval, InitialCooldown, CriticalHitProbability, " +
                    "MinRange, MaxRange, NeedFreeCell, NeedTakenCell FROM SpellLevels " +
                    "WHERE SpellId = $id AND MinPlayerLevel <= $lvl ORDER BY Grade DESC LIMIT 1;";
                command.Parameters.AddWithValue("$id", spellId);
                command.Parameters.AddWithValue("$lvl", nivel);

                using var reader = command.ExecuteReader();
                if (reader.Read())
                {
                    salida = new LimitesDelHechizo(
                        (int)reader.GetInt64(0), (int)reader.GetInt64(1), (int)reader.GetInt64(2),
                        reader.IsDBNull(3) ? 0 : (int)reader.GetInt64(3),
                        reader.IsDBNull(4) ? 0 : (int)reader.GetInt64(4),
                        reader.IsDBNull(5) ? 0 : (int)reader.GetInt64(5),
                        reader.IsDBNull(6) ? 0 : (int)reader.GetInt64(6),
                        reader.IsDBNull(7) ? 0 : (int)reader.GetInt64(7),
                        reader.IsDBNull(8) ? 0 : (int)reader.GetInt64(8),
                        reader.IsDBNull(9) ? 0 : (int)reader.GetInt64(9),
                        !reader.IsDBNull(10) && reader.GetInt64(10) != 0,
                        !reader.IsDBNull(11) && reader.GetInt64(11) != 0);
                }
            }
            catch (Exception ex)
            {
                // Aquí había un catch mudo. Las columnas de intervalo no están en el CREATE TABLE
                // del emulador, así que una base regenerada las perdería y todos los hechizos
                // pasarían a costar tres puntos de acción sin que se notara.
                Program.LogDebug($"[Combat] Impossible de lire les limites du sort {spellId} " +
                                 $"pour le niveau {nivel} : {ex.Message}");
            }

            _grades[(spellId, nivel)] = salida;
            return salida;
        }

        /// <summary>
        /// Étape D1b-45 : le bit de <c>SpellLevels.Flags</c> qui dit que la portée du sort se modifie
        /// (rangeCanBeBoosted du client). Relevé sur les données : 47 sorts du Cra sur 51 l'ont, 3 de
        /// l'Iop sur 51, aucun des 38 du Sacrieur, comme sur l'officiel.
        /// </summary>
        public const long FlagPorteeModifiable = 64;

        /// <summary>
        /// La portée maximale d'un sort au lancer : la base, plus la portée du personnage (équipement
        /// et caractéristique 19, bonus comme retraits) seulement si la portée est modifiable, plus
        /// ce qui vise ce sort-là (toujours). Peut passer sous la portée minimale : le sort ne part plus.
        /// </summary>
        public static int AlcanceMaximoEfectivo(int baseMax, bool modificable, int porteeDuPerso, int delHechizo)
            => baseMax + (modificable ? porteeDuPerso : 0) + delHechizo;

        public static bool EsPorteeModifiable(long flags) => (flags & FlagPorteeModifiable) != 0;

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, long> _drapeauxDeSort = new();

        /// <summary>
        /// La portée de ce niveau de sort se modifie-t-elle ? Lu à part (et gardé) : une base sans la
        /// colonne Flags (bases d'essai) ne doit rien casser ; sans réponse, oui, comme avant.
        /// </summary>
        public static bool PorteeModifiable(int levelId) => EsPorteeModifiable(DrapeauxDeSort(levelId));

        private static long DrapeauxDeSort(int levelId)
        {
            if (levelId <= 0) return FlagPorteeModifiable;
            if (_drapeauxDeSort.TryGetValue(levelId, out var connu)) return connu;
            long drapeaux = FlagPorteeModifiable;
            try
            {
                using var connection = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                connection.Open();
                var command = connection.CreateCommand();
                command.CommandText = "SELECT Flags FROM SpellLevels WHERE Id = $id;";
                command.Parameters.AddWithValue("$id", levelId);
                object? v = command.ExecuteScalar();
                if (v != null && v != DBNull.Value) drapeaux = Convert.ToInt64(v);
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Combat] Portée modifiable du niveau {levelId} illisible : {ex.Message}");
            }
            _drapeauxDeSort[levelId] = drapeaux;
            return drapeaux;
        }

        /// <summary>Exact hidden-spell grade used by chained cast animations.</summary>
        private static LimitesDelHechizo LimitesDeGrado(int spellId, int grade)
        {
            int exactGrade = Math.Max(1, grade);
            var cacheKey = (spellId, -exactGrade);
            if (_grades.TryGetValue(cacheKey, out var known)) return known;

            var result = new LimitesDelHechizo(0, 0, exactGrade, 0, 0, 0, 0, 0);
            try
            {
                using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                    DatabaseManager.WorldConnectionString);
                connection.Open();

                var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT APCost, Id, Grade, MaxCastPerTurn, MaxCastPerTarget, " +
                    "MinCastInterval, InitialCooldown, CriticalHitProbability, " +
                    "MinRange, MaxRange, NeedFreeCell, NeedTakenCell FROM SpellLevels " +
                    "WHERE SpellId = $id AND Grade = $grade LIMIT 1;";
                command.Parameters.AddWithValue("$id", spellId);
                command.Parameters.AddWithValue("$grade", exactGrade);

                using var reader = command.ExecuteReader();
                if (reader.Read())
                {
                    result = new LimitesDelHechizo(
                        (int)reader.GetInt64(0), (int)reader.GetInt64(1), (int)reader.GetInt64(2),
                        reader.IsDBNull(3) ? 0 : (int)reader.GetInt64(3),
                        reader.IsDBNull(4) ? 0 : (int)reader.GetInt64(4),
                        reader.IsDBNull(5) ? 0 : (int)reader.GetInt64(5),
                        reader.IsDBNull(6) ? 0 : (int)reader.GetInt64(6),
                        reader.IsDBNull(7) ? 0 : (int)reader.GetInt64(7),
                        reader.IsDBNull(8) ? 0 : (int)reader.GetInt64(8),
                        reader.IsDBNull(9) ? 0 : (int)reader.GetInt64(9),
                        !reader.IsDBNull(10) && reader.GetInt64(10) != 0,
                        !reader.IsDBNull(11) && reader.GetInt64(11) != 0);
                }
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Combat] Impossible de lire le grade exact {exactGrade} du sort " +
                                 $"{spellId} : {ex.Message}");
            }

            _grades[cacheKey] = result;
            return result;
        }

        /// <summary>
        /// Los límites de cada hechizo por grado, ya leídos.
        ///
        /// Era un Dictionary normal, y lo escriben varias sesiones a la vez: dos combates
        /// lanzando hechizos distintos en el mismo instante pueden pillar el diccionario a medio
        /// redimensionar, y eso no da una excepción —da un bucle infinito dentro del propio
        /// Dictionary, con el hilo comiéndose un núcleo entero para siempre—. Es el fallo de
        /// concurrencia más desagradable que hay en .NET porque no deja rastro: no hay excepción,
        /// no hay registro, sólo un servidor que va cada vez peor.
        /// </summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int Hechizo, int Nivel), LimitesDelHechizo> _grades
            = new System.Collections.Concurrent.ConcurrentDictionary<(int, int), LimitesDelHechizo>();

        /// <summary>
        /// El jugador pasa turno (jxy, vacío), o se le acaba el tiempo.
        ///
        ///   jyt   se acabó el turno
        ///   jto / jxc / jwi   el bloque de cierre
        ///   jxh   y a por el siguiente
        /// </summary>
        public static async Task PassTurnAsync(NetworkStream stream)
        {
            var fight = GetCurrentFight();
            if (fight == null || fight.State != FightState.Ongoing || fight.CurrentFighter is not { } ending) return;
            await PassTurnAsync(stream, fight, ending);
        }

        private static async Task PassTurnAsync(NetworkStream stream, FightInstance fight, Fighter ending,
                                               IReadOnlyList<Fighter>? ordreAvant = null, int placeAvant = -1)
        {
            // Parar el reloj DE ESTE combate: si el turno se pasa a mano no debe saltar después.
            PararElReloj(fight);

            // El final de turno es del COMBATE, no de quien lo pulsa: las cuatro tramas que vienen
            // hablan del combatiente que acaba y las tienen que ver los dos.
            //
            // FIRST the jyt, THEN what the attitudes do at turn end. It was the other way round,
            // and the Tymobot's own death -- its passive's 141 on the TE trigger -- went out
            // before the turn had ended and outside any sequence, and the client left it standing
            // on the board. Measured: "jyt -12" first, then "jto{-12,3} jwe 300 … jwe 103 … jwi".
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jyt,
                Network.FightProtocol.BuildTurnEnd(ending.Id)));

            FightEvents.AvisarAcabaTurno(fight, ending);

            // Lo que las actitudes tengan que hacer al acabar el turno. Aquí es donde el Amarillo
            // Ocre se quita el estado de "me han pegado", para que el turno siguiente vuelva a
            // mirarlo limpio.
            if (ordreAvant == null || ending.IsAlive)
            {
                await ActitudesAsync(stream, fight, ending, Managers.EffectEngine.AlAcabarElTurno);
                await EngancheAsync(stream, fight, ending, Managers.EffectEngine.AlAcabarElTurno);
            }

            // Les états tenus jusqu'à la fin de son tour (voir Parcours.EtatTenu) tombent ici.
            foreach (var tenu in ending.Buffs.Puestos
                         .Where(b => b.CaducaEnRonda >= 0 && !b.Pendiente && fight.RoundNumber >= b.CaducaEnRonda
                                     && Managers.Parcours.EtatTenu(ending.MonsterId, b.Estado)).ToList())
            {
                if (ending.Buffs.QuitarFila(tenu))
                    await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jya,
                        Network.FightProtocol.BuildBuffGone(ending.Id, tenu.Numero)));
            }

            // And the turn-end glyphs under him (402).
            if (ending.IsAlive)
            {
                foreach (var glifo in fight.LosQueAcaban(ending.CellId))
                {
                    if (!GlyphCatches(fight, glifo, ending, false)) continue;
                    await FireOneGlyphAsync(stream, fight, glifo, ending, alPisar: false);
                    if (!ending.IsAlive) break;
                }
            }

            // A turn-end effect can be the one that empties a side -- a poison, a Tymobot that
            // was the last of its team -- and then there is no next turn to hand out.
            if (await CheckFightOverAsync(stream, fight)) return;

            // Las esperas bajan una ronda AL ACABAR el turno de su dueño, y el jxc de cierre ya
            // las lleva bajadas: medido en la captura de Agudeza Absoluta, lanzada en la ronda 8
            // con intervalo 4 —el jxc de ese turno dice 3, el de la 9 dice 2, el de la 10 uno, el
            // de la 11 cero y se relanza en la 12—. Ocho más cuatro, doce.
            foreach (var hechizo in new List<int>(ending.Recarga.Keys))
            {
                if (ending.Recarga[hechizo] > 0) ending.Recarga[hechizo]--;
            }
            // Los retos de posicion se juzgan AQUI, con el que acaba todavia donde acabo y con sus
            // PM sin reponer. Va antes de limpiar los contadores del turno, que el Versatil los usa.
            if (fight.Reglas.HayRetos) await ChallengeWatcher.TurnEndedAsync(stream, fight, ending);

            ending.LanzadosEsteTurno.Clear();
            ending.LanzadosPorObjetivo.Clear();

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(ending.Id,
                                                         Network.FightProtocol.TurnEndSequence)));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jxc,
                Network.FightProtocol.BuildCooldowns(ending.Id, RecargasDe(ending))));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), ending.Id,
                                                       Network.FightProtocol.TurnEndSequence)));

            // Si con éste se cierra la vuelta, empieza ronda nueva y hay que decirlo: el jxz es lo
            // que hace subir el numerito del carrusel, y sin él se queda clavado en 1 para siempre.
            // Se mira la ronda, no si era el último de la lista: con los últimos del orden muertos,
            // NextTurn da la vuelta igual y la ronda pasaba sin anuncio ni oleada (D1a-35, D1a-33).
            int rondaDeAntes = fight.RoundNumber;
            if (fight.CurrentFighter == ending) fight.NextTurn();
            else fight.NextTurn(ordreAvant, placeAvant);

            if (fight.RoundNumber != rondaDeAntes)
            {
                // La ronda la sube fight.NextTurn() al dar la vuelta al orden; aqui solo se
                // anuncia. Antes se subia ademas un contador estatico aparte, y eran dos numeros
                // distintos siguiendose el uno al otro.
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jxz,
                    Network.FightProtocol.BuildRound(fight.RoundNumber)));
                Program.LogDebug($"[Combat] Début de la ronde {fight.RoundNumber}.");

                // El Imprevisible senala otro enemigo en cada turno global.
                await ChallengeWatcher.RoundStartedAsync(stream, fight);

                // The wave of a wave dungeon whose round it is (D1a-31).
                if (await DungeonWavesAtRoundAsync(stream, fight)) return;
            }

            await AskToConfirmAsync(stream, fight, deQuien: ending.Id);
        }

        public static async Task RefreshPlayerSpellBarAsync(NetworkStream stream)
        {
            if (!GameState.IsInFight || !Managers.SpellTable.IsLoaded || GetCurrentFight() == null)
                return;

            var layout = Managers.FightSpellLayout.Current(GameState.Breed,
                                                           GameState.CharacterLevel,
                                                           SessionContext.Current.AccountId);
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jyy,
                Network.FightProtocol.BuildSpellBar(GameState.CharacterId,
                                                    layout.Spells, layout.Bar)));
            Program.LogDebug($"[Combat] Barre de sorts du combat rafraîchie avec " +
                             $"{layout.Spells.Count} sorts au niveau {GameState.CharacterLevel}.");
        }

        /// <summary>
        /// Builds the joo (movement broadcast) exactly as the official server emits it:
        ///   joo { f1 = fighterId, f2 = &lt;PACKED path&gt;, f5 = final orientation }
        /// Field 2 is a packed repeated int32: the cell varints are concatenated WITHOUT tags.
        /// Writing them as tagged fields (08 xx 08 xx ...) corrupts the path, because the client
        /// reads the 0x08 as just another cell number.
        /// Verified against the capture: f2 = ac03 ab03 b803 c603 ... for [428,427,440,454,...].
        /// </summary>
        public static byte[] BuildJooMovementPacket(long fighterId, List<int> pathCells, int orientation = 3)
        {
            using var packed = new MemoryStream();
            foreach (var c in pathCells)
            {
                ProtoMessage.WriteVarInt(packed, (ulong)c);
            }

            var jooMsg = new ProtoMessage();
            jooMsg.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = fighterId });
            jooMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = packed.ToArray() });
            jooMsg.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 0, VarIntValue = orientation });

            return BuildGameNodePacket("type.ankama.com/joo", jooMsg.ToByteArray());
        }

        /// <summary>
        /// Variation of a combat characteristic (AP = 1, MP = 23, health = 19).
        ///
        /// The three fields of the value block are OPTIONAL, and the client tells "present with a
        /// value of zero" apart from "absent". The official capture makes it plain: during the turn
        /// it sends {f2 = -accumulated loss, f4 = maximum, f8 = loss}, but when the points are
        /// restored it sends ONLY {f4 = maximum}. Writing "f2 = 0" is not the same as leaving it
        /// out: the client reads it as "apply a variation of zero" and leaves the counter where it
        /// was. That is why AP/MP stayed at zero when your turn came round again.
        /// </summary>
        public static byte[] BuildJvmPacket(long fighterId, int statId, int accumulatedDelta, int maxStatValue)
        {
            var f8Sub = new ProtoMessage();
            if (accumulatedDelta != 0)
            {
                f8Sub.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = accumulatedDelta });
            }
            f8Sub.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 0, VarIntValue = maxStatValue });
            if (accumulatedDelta != 0)
            {
                f8Sub.Fields.Add(new ProtoField { FieldNumber = 8, WireType = 0, VarIntValue = Math.Abs(accumulatedDelta) });
            }

            var f4Inner = new ProtoMessage();
            f4Inner.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 2, BytesValue = f8Sub.ToByteArray() });
            f4Inner.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 0, VarIntValue = statId });

            var f3Sub = new ProtoMessage();
            f3Sub.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = 2 });
            f3Sub.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 2, BytesValue = f4Inner.ToByteArray() });

            var jvmMsg = new ProtoMessage();
            jvmMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = fighterId });
            jvmMsg.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 2, BytesValue = f3Sub.ToByteArray() });

            return BuildGameNodePacket("type.ankama.com/jvm", jvmMsg.ToByteArray());
        }

        // There used to be a "life variation" jvm here on characteristic 19. It did nothing: the
        // health bar is moved by the damage jtx itself, and 19 is not health. It is removed rather
        // than leaving a made-up message in circulation.

        // The per-turn cast counters used to be two static dictionaries here, and the doc comment
        // that stood in this spot described them as if they were still fields. They now live on the
        // FightInstance -- keyed by caster as well as spell, and emptied in NextTurn -- because as
        // process-wide state keyed by spell alone, two players in two different fights spent each
        // other's casts, and nothing ever cleared them, so after three casts of a spell (summed
        // over every player and every fight since boot) it was refused for everybody until a
        // restart. See FightInstance.CastsThisTurn and CastCounterIsolationTests.
        //
        // The number matters to the client rather than only to us: it reads it out of the cast
        // packet (f7.f5) and compares it against the spell's limit to grey the icon out.

        private static async Task HandleCombatMoveRequest(NetworkStream stream, byte[] payload)
        {
            var fight = GetCurrentFight();
            if (fight == null) return;
            var current = fight.CurrentFighter;
            if (current == null || !JoueCeTour(fight, GameState.CharacterId)) return;

            // AVISO: esto NO es por donde se anda en combate, aunque lo parezca por el nombre.
            //
            // Andar en combate es el jrw, y lo resuelve WalkAsync. Medido sobre la captura
            // «combate contra 4 poutchs nivel 25»: el cliente manda jrw catorce veces y jzy UNA,
            // la de colocarse antes de empezar. Esta función sólo se alcanza con un jzy cuando el
            // combate ya está en marcha, y eso el cliente no lo manda.
            //
            // Buscaba «jyz» —la z y la y cambiadas de sitio, el mismo desliz que ya apareció en
            // HandlePlacementCellChangeRequest— y como ExtractMessagePayload compara la url entera
            // y exacta, devolvía null siempre. Se corrigen las letras y se deja: cuesta cero y
            // arreglado no engaña al siguiente que lo lea. Lo que NO se puede hacer es tomarlo por
            // el manejador del movimiento, que es justo lo que despistó a la auditoría.
            var inner = ExtractMessagePayload(payload, Op.Uri(Op.Jzy));
            if (inner == null) inner = ExtractMessagePayload(payload, Op.Uri(Op.Joi));

            var vertices = new List<int>();
            if (inner != null)
            {
                try
                {
                    var msg = ProtoMessage.Parse(inner);
                    foreach (var f in msg.Fields)
                    {
                        if (f.FieldNumber == 3)
                        {
                            if (f.WireType == 0)
                            {
                                int val = (int)f.VarIntValue;
                                vertices.Add(val % 4096);
                            }
                            else if (f.WireType == 2)
                            {
                                int pos = 0;
                                while (pos < f.BytesValue.Length)
                                {
                                    int val = (int)ReadVarInt(f.BytesValue, ref pos);
                                    vertices.Add(val % 4096);
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            if (vertices.Count == 0) return;

            // COMBAT walkability, not the one in map_walkable_cells.json: that one trims the map
            // borders (it was generated to place mobs in roleplay) and left out the arena's outer
            // ring, which you can perfectly well walk on during a fight.
            var arenaWalkable = MapManager.GetFightWalkable(fight.ArenaMapId);
            var expandedPath = MapGeometry.ExpandPath(vertices, arenaWalkable);

            if (expandedPath.Count <= 1) return;

            int steps = Math.Min(expandedPath.Count - 1, current.CurrentMP);
            var actualPath = expandedPath.Take(steps + 1).ToList();

            current.AccumulatedMpLoss += steps;
            current.CurrentMP -= steps;
            current.CellId = actualPath.Last();

            Program.LogDebug($"[Combat] Déplacement en combat du joueur #{current.Id} : {actualPath.Count} cases jusqu'à la case {current.CellId} ({steps} PM utilisés, {current.CurrentMP} PM restants).");

            var jud4Start = new ProtoMessage();
            jud4Start.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = 4 });
            jud4Start.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = current.Id });
            await ATodosAsync(fight, BuildGameNodePacket("type.ankama.com/jud", jud4Start.ToByteArray()));

            await ATodosAsync(fight, BuildJooMovementPacket(current.Id, actualPath));

            var jud3 = new ProtoMessage();
            jud3.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = 3 });
            jud3.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = current.Id });
            await ATodosAsync(fight, BuildGameNodePacket("type.ankama.com/jud", jud3.ToByteArray()));

            await ATodosAsync(fight, BuildJvmPacket(current.Id, 23, -current.AccumulatedMpLoss, current.MaxMP));

            var juc3 = new ProtoMessage();
            juc3.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = 3 });
            juc3.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = current.Id });
            juc3.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = 1 });
            await ATodosAsync(fight, BuildGameNodePacket("type.ankama.com/juc", juc3.ToByteArray()));

            var jtxMsg = new ProtoMessage();
            var f6Sub = new ProtoMessage();
            f6Sub.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = current.Id });
            f6Sub.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = -steps });
            jtxMsg.Fields.Add(new ProtoField { FieldNumber = 6, WireType = 2, BytesValue = f6Sub.ToByteArray() });
            jtxMsg.Fields.Add(new ProtoField { FieldNumber = 13, WireType = 0, VarIntValue = 129 });
            jtxMsg.Fields.Add(new ProtoField { FieldNumber = 29, WireType = 0, VarIntValue = current.Id });
            await ATodosAsync(fight, BuildGameNodePacket("type.ankama.com/jtx", jtxMsg.ToByteArray()));

            var juc4End = new ProtoMessage();
            juc4End.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = 4 });
            juc4End.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = current.Id });
            juc4End.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = 1 });
            await ATodosAsync(fight, BuildGameNodePacket("type.ankama.com/juc", juc4End.ToByteArray()));
        }

        // =========================================================================
        // PACKET BUILDERS AND SENDERS (100% Organic Protobuf Construction)
        // =========================================================================

        public static byte[] BuildJpfPacket(long mobContextId)
        {
            int subAreaId = 450;
            var fight = GetCurrentFight();
            long mId = fight != null ? fight.RoleplayMapId : GameState.MapId;
            if (MapManager.Maps.TryGetValue(mId, out var mInfo) && mInfo.SubAreaId != 0)
            {
                subAreaId = mInfo.SubAreaId;
            }

            var jpfSub = new ProtoMessage();

            var f1Sub = new ProtoMessage();
            f1Sub.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = subAreaId });
            f1Sub.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 0, VarIntValue = 5 });
            jpfSub.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = f1Sub.ToByteArray() });

            var boneSub = new ProtoMessage();
            boneSub.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = 3273 });
            boneSub.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 0, VarIntValue = 3 });
            boneSub.Fields.Add(new ProtoField { FieldNumber = 6, WireType = 0, VarIntValue = 3 });

            var f3Sub = new ProtoMessage();
            f3Sub.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = boneSub.ToByteArray() });

            var actorSub = new ProtoMessage();
            actorSub.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = -1 });
            actorSub.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 2, BytesValue = f3Sub.ToByteArray() });
            actorSub.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 0, VarIntValue = 1 });

            var lookSub = new ProtoMessage();
            lookSub.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = 3256 });
            lookSub.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = 3 });

            var f2Sub = new ProtoMessage();
            f2Sub.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = lookSub.ToByteArray() });
            f2Sub.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = actorSub.ToByteArray() });

            jpfSub.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = f2Sub.ToByteArray() });
            jpfSub.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = mobContextId });

            var jpfMsg = new ProtoMessage();
            jpfMsg.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = jpfSub.ToByteArray() });

            return BuildGameNodePacket("type.ankama.com/jpf", jpfMsg.ToByteArray());
        }

        public static List<byte[]> BuildPlacementPossiblePositionsPackets(FightInstance fight)
        {
            var list = new List<byte[]>();

            byte[] nameBytes = System.Text.Encoding.UTF8.GetBytes(GameState.CharacterName);

            var lookBreedSub = new ProtoMessage();
            lookBreedSub.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = nameBytes });
            lookBreedSub.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = GameState.Breed });

            var memberSub = new ProtoMessage();
            memberSub.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = fight.ChallengerLeaderId });
            memberSub.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 2, BytesValue = lookBreedSub.ToByteArray() });

            var memberOuter = new ProtoMessage();
            memberOuter.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = memberSub.ToByteArray() });

            // Send jyf #1 (Team 0: Player Team)
            var msg1 = new ProtoMessage();
            var team0Wrapper = new ProtoMessage();
            team0Wrapper.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = fight.ChallengerLeaderId });
            team0Wrapper.Fields.Add(new ProtoField { FieldNumber = 7, WireType = 0, VarIntValue = 1 });
            team0Wrapper.Fields.Add(new ProtoField { FieldNumber = 8, WireType = 2, BytesValue = memberOuter.ToByteArray() });

            msg1.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = team0Wrapper.ToByteArray() });
            msg1.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = 300 });
            list.Add(BuildGameNodePacket("type.ankama.com/jyf", msg1.ToByteArray()));

            // Send jyf #2 (Team 1: Monster Team)
            var msg2 = new ProtoMessage();
            var team1Wrapper = new ProtoMessage();
            team1Wrapper.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = fight.DefenderLeaderId });
            team1Wrapper.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 0, VarIntValue = 1 });
            team1Wrapper.Fields.Add(new ProtoField { FieldNumber = 6, WireType = 0, VarIntValue = 1 });
            team1Wrapper.Fields.Add(new ProtoField { FieldNumber = 7, WireType = 0, VarIntValue = 1 });

            msg2.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = team1Wrapper.ToByteArray() });
            msg2.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = 300 });
            list.Add(BuildGameNodePacket("type.ankama.com/jyf", msg2.ToByteArray()));

            return list;
        }

        private static async Task SendFightStarting(NetworkStream stream, FightInstance fight)
        {
            var msg = new ProtoMessage();
            msg.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = 300 });
            msg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = fight.ChallengerLeaderId });
            msg.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = 4 });
            msg.Fields.Add(new ProtoField { FieldNumber = 6, WireType = 0, VarIntValue = fight.DefenderLeaderId });

            byte[] env = BuildGameNodePacket(Op.Uri(Op.Jya), msg.ToByteArray());
            await WriteFrameAsync(stream, env);
            Program.LogDebug($"[Combat] jya (FightStarting) envoyé pour Challenger={fight.ChallengerLeaderId}, Défenseur={fight.DefenderLeaderId}.");
        }

        public static byte[] BuildFighterShowBytes(Fighter fighter)
        {
            int cellId = fighter.CellId;
            int dir = fighter.TeamId == 0 ? 3 : 7;
            long fighterId = fighter.Id; // -1, -2 for monsters, CharacterId for player

            // 1. Position submessage: f1=0, f2=cellId, f5=dir
            var posMsg = new ProtoMessage();
            posMsg.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = 0 });
            posMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = cellId });
            posMsg.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 0, VarIntValue = dir });
            byte[] posBytes = posMsg.ToByteArray();

            // 2. Fighter inner location: f4 = { f1 = posBytes, f3 = fighterId }
            var fighterInnerLoc = new ProtoMessage();
            fighterInnerLoc.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = posBytes });
            fighterInnerLoc.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = fighterId });

            // 3. Team submessage: f2 = teamId, f3 = 1, f4 = fighterInnerLoc
            var teamMsg = new ProtoMessage();
            teamMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = fighter.TeamId });
            teamMsg.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = 1 });
            teamMsg.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 2, BytesValue = fighterInnerLoc.ToByteArray() });

            // 4. Stats submessage (lgk): 36 canonical entries matching official PCAP
            var statsMsg = new ProtoMessage();
            statsMsg.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = 2 });

            void AddStatEntry(int? statId, ProtoMessage valMsg)
            {
                var entry = new ProtoMessage();
                entry.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = valMsg.ToByteArray() });
                if (statId.HasValue)
                {
                    entry.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 0, VarIntValue = statId.Value });
                }
                statsMsg.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 2, BytesValue = entry.ToByteArray() });
            }

            void AddSimpleVal(int? statId, int val)
            {
                var vSub = new ProtoMessage();
                vSub.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = val });
                AddStatEntry(statId, vSub);
            }

            void AddBaseBonusVal(int? statId, int baseVal, int bonusVal)
            {
                var vSub = new ProtoMessage();
                if (baseVal != 0) vSub.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = baseVal });
                if (bonusVal != 0) vSub.Fields.Add(new ProtoField { FieldNumber = 7, WireType = 0, VarIntValue = bonusVal });
                AddStatEntry(statId, vSub);
            }

            // 1. AP (statId 1)
            if (!fighter.IsMonster) AddBaseBonusVal(1, fighter.MaxAP, 0);
            else AddSimpleVal(1, fighter.MaxAP);

            // 2. MP (statId 23)
            if (!fighter.IsMonster) AddBaseBonusVal(23, fighter.MaxMP, 0);
            else AddSimpleVal(23, fighter.MaxMP);

            // 3-6. 37, 33, 35, 36 (empty)
            AddStatEntry(37, new ProtoMessage());
            AddStatEntry(33, new ProtoMessage());
            AddStatEntry(35, new ProtoMessage());
            AddStatEntry(36, new ProtoMessage());

            // 7. 34 (Total HP - 12 for monster, empty for player)
            if (fighter.IsMonster) AddSimpleVal(34, 12);
            else AddStatEntry(34, new ProtoMessage());

            // 8-15. 58, 54, 56, 57, 55, 85, 87, 101 (empty)
            AddStatEntry(58, new ProtoMessage());
            AddStatEntry(54, new ProtoMessage());
            AddStatEntry(56, new ProtoMessage());
            AddStatEntry(57, new ProtoMessage());
            AddStatEntry(55, new ProtoMessage());
            AddStatEntry(85, new ProtoMessage());
            AddStatEntry(87, new ProtoMessage());
            AddStatEntry(101, new ProtoMessage());

            // 16-17. 27, 28 (1 for monster, empty for player)
            if (fighter.IsMonster) { AddSimpleVal(27, 1); AddSimpleVal(28, 1); }
            else { AddStatEntry(27, new ProtoMessage()); AddStatEntry(28, new ProtoMessage()); }

            // 18. 93 (val 3)
            AddSimpleVal(93, 3);

            // 19-20. 79, 78 (empty)
            AddStatEntry(79, new ProtoMessage());
            AddStatEntry(78, new ProtoMessage());

            // 21. 44, la iniciativa. Estaba a base 5 y bonus 12, que son los números del personaje
            // de la captura. Va la del combatiente, partida igual que en la ficha de roleplay: lo
            // invertido en la base y lo del equipo en el bonus. El monstruo lo manda vacío, que es
            // lo que hace la captura.
            //
            // Sale del GameState de ESTA sesión, como todo lo demás de este método: con varios
            // jugadores en un combate habrá que sacarlo del propio combatiente.
            if (!fighter.IsMonster) AddBaseBonusVal(44, StatsHandler.IniciativaInvertida(),
                                                        StatsHandler.IniciativaDelEquipo());
            else AddStatEntry(44, new ProtoMessage());

            // 22. STATID 0 = LIFE POINTS / MAX HP! (statId = null -> omitted f5)
            //
            // Ojo con lo que va aquí en el caso del JUGADOR: los puntos de vida que NO salen de la
            // vitalidad, o sea los cincuenta de salida más cinco por nivel. La vitalidad la pone el
            // cliente por su cuenta, que para eso ya conoce sus objetos, y lo que mandemos aquí se
            // le SUMA.
            //
            // Se veía en dos sitios a la vez. Mandando GetPlayerMaxHp() —que ahora sí incluye el
            // equipo, desde que LoadInventory lee bien los efectos— el personaje entraba en combate
            // con 8556 de vida en vez de 4803: la vitalidad contada dos veces, la del cliente y la
            // nuestra. Y antes de eso, cuando el equipo valía cero, seguía sobrando la vitalidad
            // BASE: fuera de combate ponía 4803 y dentro 4806, tres de más, que son justo los tres
            // puntos de Vitality de la ficha. Con la vida pelada del nivel cuadran los dos casos.
            //
            // Los monstruos van al revés: ahí sí va su vida entera, porque el cliente no sabe nada
            // de ellos.
            if (!fighter.IsMonster) AddBaseBonusVal(null, LifeFromLevel(fighter.Level), 0);
            else AddSimpleVal(null, fighter.MaxHP);

            // 23. 11 (Vitality: player bonus; monster empty)
            if (!fighter.IsMonster) AddBaseBonusVal(11, 0, GameState.TotalVitality + StatsHandler.GetEquipBonus(11));
            else AddStatEntry(11, new ProtoMessage());

            // 25. 97 (empty)
            AddStatEntry(97, new ProtoMessage());

            // 26-36. 107, 150, 120..125, 141..143 = 100
            AddSimpleVal(107, 100);
            AddSimpleVal(150, 100);
            for (int s = 120; s <= 125; s++) AddSimpleVal(s, 100);
            for (int s = 141; s <= 143; s++) AddSimpleVal(s, 100);

            // 5. Fighter sub-field 3: f1 = teamMsg, f2 = (player ? playerId : 0), f4 = statsMsg, f7 = (monster ? f7Sub : null)
            var fighterSub3 = new ProtoMessage();
            fighterSub3.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = teamMsg.ToByteArray() });
            fighterSub3.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = fighter.IsMonster ? 0 : fighterId });
            fighterSub3.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 2, BytesValue = statsMsg.ToByteArray() });

            if (fighter.IsMonster)
            {
                int mId = fighter.MonsterId > 0 ? fighter.MonsterId : 3273;
                int gr = fighter.GradeIndex + 1;
                var f7Inner = new ProtoMessage();
                f7Inner.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = mId });
                f7Inner.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = gr });
                f7Inner.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 0, VarIntValue = 3 });

                var f7Outer = new ProtoMessage();
                f7Outer.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = f7Inner.ToByteArray() });
                fighterSub3.Fields.Add(new ProtoField { FieldNumber = 7, WireType = 2, BytesValue = f7Outer.ToByteArray() });
            }
            else
            {
                // Block f9: the PLAYER's sheet (name and level). It is the counterpart of the f7
                // monsters use, and without it the client shows "???" and "Lv. 0" on mouse over.
                // Structure decoded from the capture (a level 2 character):
                //   f9 { f3 { f2 = 1 },
                //        f4 { f2 = <breed>, f3 = 3, f4 = 1, f5 { f2 = <level>, f4 = 3 } },
                //        f6 = -1,
                //        f7 = "<name>" }          <- the character name as raw UTF-8 bytes
                var f9Level = new ProtoMessage();
                f9Level.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = fighter.Level });
                f9Level.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 0, VarIntValue = 3 });

                var f9Breed = new ProtoMessage();
                f9Breed.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = GameState.Breed });
                f9Breed.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = 3 });
                f9Breed.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 0, VarIntValue = 1 });
                f9Breed.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 2, BytesValue = f9Level.ToByteArray() });

                var f9Flag = new ProtoMessage();
                f9Flag.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = 1 });

                var f9 = new ProtoMessage();
                f9.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 2, BytesValue = f9Flag.ToByteArray() });
                f9.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 2, BytesValue = f9Breed.ToByteArray() });
                f9.Fields.Add(new ProtoField { FieldNumber = 6, WireType = 0, VarIntValue = -1 });
                f9.Fields.Add(new ProtoField
                {
                    FieldNumber = 7,
                    WireType = 2,
                    BytesValue = System.Text.Encoding.UTF8.GetBytes(fighter.Name ?? GameState.CharacterName ?? "")
                });

                fighterSub3.Fields.Add(new ProtoField { FieldNumber = 9, WireType = 2, BytesValue = f9.ToByteArray() });
            }

            // 6. Entity details field 2:
            var entityDetails = new ProtoMessage();

            if (!fighter.IsMonster)
            {
                byte[] playerLookBytes = (GameState.LookBytes != null && GameState.LookBytes.Length > 0)
                    ? GameState.LookBytes
                    : NetworkEnvelope.ConvertHexStringToByteArray("08-01-18-03-22-18-A2-8B-9B-0F-CB-E5-F6-15-A4-E1-B9-19-92-A6-C8-20-88-8C-A0-28-F5-B7-CB-34-2A-03-5B-E4-10-42-01-34-32-02-20-01-38-09");
                entityDetails.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = playerLookBytes });
            }
            else
            {
                int boneId = fighter.LookBoneId > 0 ? fighter.LookBoneId : 3256;
                var monsterLookMsg = new ProtoMessage();
                monsterLookMsg.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = boneId });
                monsterLookMsg.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = 3 });
                entityDetails.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = monsterLookMsg.ToByteArray() });

                var boneSub = new ProtoMessage();
                boneSub.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = boneId });
                boneSub.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = 3 });
                boneSub.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 0, VarIntValue = 3 });

                var boneWrapper = new ProtoMessage();
                boneWrapper.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = boneSub.ToByteArray() });
                entityDetails.Fields.Add(new ProtoField { FieldNumber = 7, WireType = 2, BytesValue = boneWrapper.ToByteArray() });
            }

            entityDetails.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 2, BytesValue = fighterSub3.ToByteArray() });

            // 7. Outer jxx payload: f2 = { f1 = posBytes, f2 = entityDetails, f3 = fighterId }
            var jxxInnerPayload = new ProtoMessage();
            jxxInnerPayload.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = posBytes });
            jxxInnerPayload.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = entityDetails.ToByteArray() });
            jxxInnerPayload.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 0, VarIntValue = fighterId });

            var jxxOuterPayload = new ProtoMessage();
            jxxOuterPayload.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = jxxInnerPayload.ToByteArray() });

            return BuildGameNodePacket("type.ankama.com/jxx", jxxOuterPayload.ToByteArray());
        }

        private static async Task SendFighterShow(NetworkStream stream, Fighter fighter)
        {
            byte[] packet = BuildFighterShowBytes(fighter);
            await WriteFrameAsync(stream, packet);
            Program.LogDebug($"[Combat] jxx organique envoyé pour {(fighter.IsMonster ? $"monstre ID {fighter.MonsterId} (combattant ID {fighter.Id}, BoneId {fighter.LookBoneId})" : $"joueur ID {fighter.Id}")} sur la case {fighter.CellId}.");
        }

        // =========================================================================
        // HELPERS
        // =========================================================================

        private static uint ReadVarInt(byte[] data, ref int pos)
        {
            uint value = 0;
            int shift = 0;
            while (pos < data.Length)
            {
                byte b = data[pos++];
                value |= (uint)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
            }
            return value;
        }
    }
}
