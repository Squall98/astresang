using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Los Sueños Infinitos: abrir la ventana, empezar, moverse de sala y salir.
    /// </summary>
    /// <remarks>
    /// El ciclo entero, medido sobre las trece capturas de <c>Sueños Infinitos/</c>:
    ///
    /// <code>
    ///   C-&gt;S  iwo          usar el pozo, que es un interactivo corriente
    ///   S-&gt;C  iyj          el mapa del sueño: once salas y el grafo que las une
    ///   C-&gt;S  ixf { f1 }   empezar en la dificultad que lleva dentro
    ///   S-&gt;C  izg + jru    el estado, y el cambio de mapa a la primera sala
    ///   S-&gt;C  ixa          el acuse, vacío y por la raíz 3
    ///   C-&gt;S  iwo          elegir puerta
    ///   S-&gt;C  izg + jru    estado nuevo, y a la sala siguiente
    ///   C-&gt;S  iyx          salir
    ///   S-&gt;C  jru + ixg + iom  y el iyb «0801» por la raíz 3
    /// </code>
    ///
    /// Lo bueno de esto es cuánto se apoya en lo que ya hay: el pozo y cada puerta son
    /// <c>iwo</c>, el interactivo de toda la vida; las salas se pueblan con filas de
    /// <see cref="Dreams"/> sacadas de MapMobs; y la modificación de cada sala es un efecto del
    /// mismo catálogo que mueve el motor de hechizos.
    /// </remarks>
    public static class DreamHandler
    {
        /// <summary>
        /// El Plano Astral, que es a donde lleva el boton del menu.
        /// </summary>
        /// <remarks>
        /// Medido: el jru que sigue al iyc va al 238551040, que en nuestra propia base es la
        /// subarea 938, «Dominios de Draconiros». Es el vestibulo de los Suenos, no una sala.
        /// </remarks>
        public const long PlanoAstral = 238551040;

        // ═══════════════════════════════════════════════════════════════════
        //  El boton del menu
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>
        /// El boton de Suenos Infinitos del menu, y la tecla T (iyc).
        /// </summary>
        /// <remarks>
        /// No abre la ventana: TELETRANSPORTA al Plano Astral, y alli el pozo es el que la abre.
        /// Medido en la captura, donde al iyc le siguen un jru al plano y el iom de siempre.
        ///
        /// Se apunta de donde viene para poder devolverlo: si ya esta en el plano no se hace nada,
        /// que si no un segundo toque a la tecla se guardaria el plano como sitio de vuelta y el
        /// jugador se quedaria alli para siempre.
        /// </remarks>
        public static async Task ToAstralPlaneAsync(NetworkStream stream)
        {
            if (Ajouts.Commun.RoutesAncienneChaine.RefuserSiCoupee(Op.Iyc)) return;   // D1b-129b : hors de l'aiguillage
            if (GameState.MapId == PlanoAstral)
            {
                Console.WriteLine("[Songes] Déjà dans le Plan astral.");
                return;
            }

            Dreams.RecordarDeDondeViene(GameState.CharacterId, GameState.MapId, GameState.CellId);

            int aterriza = await TeleportHandler.ToMapAsync(stream, PlanoAstral, 0);
            Console.WriteLine($"[Songes] {GameState.CharacterId} vers le Plan astral, case {aterriza}.");
        }

        // ═══════════════════════════════════════════════════════════════════
        //  Abrir la ventana
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>Enseña el mapa del sueño. Es lo que contesta al usar el pozo.</summary>
        public static async Task ShowAsync(NetworkStream stream)
        {
            var yo = GameState.CharacterId;

            // The dream the character has going, to continue; with none, an empty iyj, and the
            // window only offers a new one -- the long capture, whose player has none, gets zero
            // bytes. A new dream was created here and shown as one to continue, with the header
            // of a capture's: 5 points and 1 MP that were nobody's.
            var sueno = Dreams.De(yo);

            // Primero soltar el elemento. En la captura de Pesadilla II el orden es exacto:
            //
            //   C->S iwo  0887a20110e0f720
            //   S->C iwn  080110e0f72020b80128a28280c8e708
            //   S->C iyj  (618 B)
            //
            // Y el orden importa: sin el iwn el cliente sigue teniendo el pozo por ocupado y no
            // abre la ventana que le llega detrás. No da ningún error; simplemente no pasa nada,
            // que es lo que se vio al pulsarlo. El f4 de ese iwn es 184, la misma habilidad que
            // ya se anuncia en el f11.
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwn, ConnectionProtocol.BuildElementInUse(
                    Dreams.ElementoDelPozo, Dreams.HabilidadDelPozo, yo)));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iyj, DreamProtocol.BuildDreamMap(sueno)));

            Console.WriteLine(sueno == null
                ? $"[Songes] Puits de {yo} : aucun rêve à continuer."
                : $"[Songes] Puits de {yo} : rêve de difficulté {sueno.Dificultad} dans la salle {sueno.Actual}, " +
                  $"{sueno.DreamPoints} points de rêve.");
        }

        // ═══════════════════════════════════════════════════════════════════
        //  Empezar y descartar
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>Empezar un sueño (ixf f1) o entrar en el que ya hay (ixf f2).</summary>
        /// <remarks>
        /// El f2 se leyó mal durante un tiempo: se tomó por «descartar» porque las capturas donde
        /// aparece se llaman «descartar el sueño en curso». Los bytes dicen otra cosa. En
        /// «continuar sueño infinito» y en «Sueño II-descartar», el mismo «12020801» va seguido de
        /// un izg y de un jru A UNA SALA: el jugador ENTRA.
        ///
        ///   C->S ixf  12020801
        ///   S->C izg  (1150 B)
        ///   S->C jru  108080b071      -> 237764608, la sala en la que estaba
        ///   S->C ixa  (raíz 3, vacío)
        ///
        /// Y descartar no tiene mensaje propio: en «Sueño III-descartar» y «paradoja I-descartar»
        /// el cliente manda directamente el f1 con la dificultad nueva. La ventana de «ya tienes
        /// un sueño en curso» se resuelve en el cliente; al servidor sólo le llega el comienzo.
        /// </remarks>
        public static async Task StartOrDiscardAsync(NetworkStream stream, byte[] payload)
        {
            if (Ajouts.Commun.RoutesAncienneChaine.RefuserSiCoupee(Op.Ixf)) return;   // D1b-129b : hors de l'aiguillage
            byte[]? ixf = ConnectionProtocol.ReadPayload(payload, Op.Ixf);
            if (ixf == null) return;

            int dificultad = 0;
            bool continuar = false;
            string? graine = null;

            foreach (var field in ProtoMessage.Parse(ixf).Fields)
            {
                if (field.WireType != 2 || field.BytesValue == null) continue;

                if (field.FieldNumber == 1)
                {
                    // Empezar: la dificultad va en el f3 de dentro.
                    foreach (var dentro in ProtoMessage.Parse(field.BytesValue).Fields)
                    {
                        if (dentro.FieldNumber == 3 && dentro.WireType == 0)
                        {
                            dificultad = (int)dentro.VarIntValue;
                        }
                        // D1b-283 : la graine d'une épreuve, la chaîne f1 de l'ixd du .proto (déduit, pas mesuré).
                        else if (dentro.FieldNumber == 1 && dentro.WireType == 2 && dentro.BytesValue != null)
                        {
                            graine = System.Text.Encoding.UTF8.GetString(dentro.BytesValue);
                        }
                    }
                }
                else if (field.FieldNumber == 2)
                {
                    continuar = true;
                }
            }

            long yo = GameState.CharacterId;

            if (continuar)
            {
                var enCurso = Dreams.De(yo);
                if (enCurso == null)
                {
                    Console.WriteLine($"[Songes] {yo} veut continuer mais n'a aucun rêve en cours.");
                    return;
                }

                Console.WriteLine($"[Songes] {yo} continue dans la salle {enCurso.Actual}.");

                await EntrarEnSalaAsync(stream, enCurso, enCurso.Actual);

                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Answer(Op.Ixa, null, ConnectionProtocol.RequestId(payload)));
                return;
            }

            if (dificultad <= 0 || dificultad > Dreams.MaximaDificultad)
            {
                Console.WriteLine($"[Songes] Difficulté {dificultad} hors de l'échelle de 1 à " +
                                  $"{Dreams.MaximaDificultad}. ixf : " +
                                  Convert.ToHexString(ixf).ToLowerInvariant());
                return;
            }

            // D1b-285 : commencer son propre rêve, c'est quitter celui d'un autre ; et un nouveau rêve n'a plus
            // les invités de l'ancien.
            if (Dreams.EsHuesped(yo)) Dreams.Despedir(yo);
            foreach (long ancien in Dreams.DespedirATodos(yo))
                Console.WriteLine($"[Songes] {ancien} n'est plus invité : {yo} commence un autre rêve.");

            var epreuve = DreamTables.TrialBySeed(graine);
            var sueno = Dreams.Crear(yo, GameState.CharacterName, GameState.CharacterLevel,
                                     dificultad, GameState.MapId, GameState.CellId, GameState.Breed,
                                     epreuve?.Id ?? 0);
            Persist(sueno);
            if (epreuve != null)
                Console.WriteLine($"[Songes] {yo} commence l'épreuve {epreuve.Seed} ({epreuve.Id}) en difficulté {dificultad}.");
            else if (!string.IsNullOrEmpty(graine))
                Console.WriteLine($"[Songes] Graine « {graine} » inconnue des épreuves du client : songe ordinaire.");

            Console.WriteLine($"[Songes] {yo} commence en difficulté {dificultad} : " +
                              $"{sueno.Salas.Count} salles.");

            await EntrarEnSalaAsync(stream, sueno, 0);

            // El acuse va por la raíz 3, vacío, con el id de la petición.
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Answer(Op.Ixa, null, ConnectionProtocol.RequestId(payload)));

            // D1b-285 : « le chef entre dans le Puits, les autres membres reçoivent une invitation ».
            await DreamPartyHandler.InviteThePartyAsync(sueno, "début du rêve");
        }

        // ═══════════════════════════════════════════════════════════════════
        //  Moverse
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>
        /// Una puerta del sueño, pulsada. Devuelve falso si esa habilidad no es de ninguna puerta.
        /// </summary>
        /// <remarks>
        /// Se llama desde el manejador de interactivos, antes de que trate el iwo como lo que trata
        /// siempre: dentro de un sueño las puertas son interactivos que no existen en el mapa de
        /// rol, así que el camino normal no sabría qué hacer con ellas.
        /// </remarks>
        public static async Task<bool> TryDoorAsync(NetworkStream stream, int elementId)
        {
            // A dream's doors and fountain are on its own maps: out in the world, a dream left
            // to be continued has nothing to say about what the player clicks.
            if (!Dreams.IsDreamMap(GameState.MapId)) return false;
            var sueno = Dreams.De(GameState.CharacterId);
            if (sueno == null) return false;

            var actual = sueno.SalaActual;
            if (actual == null) return false;

            // D1b-285 : « Seul le propriétaire du songe peut déverrouiller une salle » (InfoMessage 623). La
            // fontaine reste à tous : les points de rêve sont ceux du groupe.
            bool fontaine = actual.EsFuente && elementId == Dreams.FountainOf(actual);
            if (!fontaine && sueno.CharacterId != GameState.CharacterId)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Lqn,
                    ConnectionProtocol.BuildInfoMessage(InfoMessages.Warning, DreamPartyHandler.OnlyTheOwnerUnlocks)));
                Console.WriteLine($"[Songes] {GameState.CharacterId}, invité, ne peut pas ouvrir une porte du rêve de {sueno.CharacterId}.");
                return true;
            }

            // The Fontaine onirique of a fountain room: the shop, not a way out.
            if (actual.EsFuente && elementId == Dreams.FountainOf(actual))
            {
                await ShopAsync(stream, sueno, elementId);
                return true;
            }

            // Y no se sale de una sala sin haberla limpiado. La guía lo dice de la única manera
            // que importa: «es absolutamente imposible volver atrás» una vez entras, y se avanza
            // sala a sala peleando. Con las puertas abiertas desde el principio se podía recorrer
            // el sueño entero sin dar un golpe, cobrando los puntos de todas las salas.
            //
            // La entrada y la última no tienen grupo, así que no bloquean.
            if (!SalaSuperada(actual))
            {
                Console.WriteLine($"[Songes] La salle {actual.Id} a encore son groupe debout : " +
                                  "la porte ne s'ouvre pas.");
                return false;
            }

            // Las puertas son los elementos del propio mapa de la sala, en su orden: la primera
            // lleva a la primera salida, la segunda a la segunda. Los mapas de la subárea 904
            // traen tres, que es también el máximo de salidas que se ha medido en una sala.
            for (int cual = 0; cual < actual.Salidas.Count; cual++)
            {
                if (Dreams.PuertaDe(actual, cual) != elementId) continue;

                // Soltar la puerta ANTES del izg y del jru. Medido en la captura de Sueño III:
                //
                //   C->S iwo  08d0a59f0310f7f620          el elemento 539511
                //   S->C iwn  080110f7f62020b80128…       con la habilidad 184
                //   S->C izg  (833 B)
                //   S->C jru  108090b071
                //
                // Es el mismo orden que el del pozo, y saltárselo tiene el mismo precio: el
                // cliente se queda con la puerta por ocupada y no pasa nada de lo que venga
                // detrás. Sin un solo error.
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Iwn, ConnectionProtocol.BuildElementInUse(
                        elementId, Dreams.HabilidadDelPozo, GameState.CharacterId)));

                await EntrarEnSalaAsync(stream, sueno, actual.Salidas[cual]);
                return true;
            }

            return false;
        }

        /// <summary>¿Se puede salir ya de esta sala?</summary>
        /// <remarks>
        /// Una sala sin grupo —la entrada y la última— se cruza sin más. Una de pelea hace falta
        /// haberla ganado: <see cref="Dreams.Sala.Hecha"/> lo pone el final del combate.
        ///
        /// Se mira también si el grupo sigue plantado, y no sólo la marca, porque son dos cosas
        /// distintas: la marca dice que se ganó, y el grupo en pie dice que sigue ahí. Con sólo
        /// una de las dos, un sueño continuado tras reconectar dejaría pasar sin pelear.
        /// </remarks>
        private static bool SalaSuperada(Dreams.Sala sala)
        {
            if (sala.Miembros.Count == 0) return true;
            if (sala.Hecha) return true;
            return sala.Plantado == 0;
        }

        /// <summary>Mete al jugador en una sala: el estado y el cambio de mapa.</summary>
        private static async Task EntrarEnSalaAsync(NetworkStream stream, Dreams.Sueno sueno,
                                                    int salaId)
        {
            int pointsBefore = sueno.DreamPoints;
            var sala = Dreams.Enter(sueno, salaId, out var gained);
            if (sala == null) return;
            _enElSueno[GameState.CharacterId] = true;

            // El potenciador y los puntos se cobran AL ENTRAR, antes de pelear, y una sola vez por sala.
            if (gained != null || sueno.DreamPoints != pointsBefore)
            {
                Console.WriteLine($"[Songes] Salle {sala.Id} : +{sueno.DreamPoints - pointsBefore} points de rêve, " +
                                  $"{sueno.DreamPoints} au total" +
                                  (gained != null ? $"; bonus {gained.Efecto} de {gained.Valor}, " +
                                                    $"{sueno.Ganados.Count} jusqu'ici." : "."));
            }

            // Pisar la Fuente abre la franja siguiente, porque la fuente es a la vez la última
            // sala de ésta y la primera de la que viene: «Chaque palier commencera toujours par
            // une Fontaine Onirique». Si no se añade aquí, el jugador entra en una sala sin
            // salidas y se queda encerrado, que es lo que pasaba.
            if (Dreams.Closes(sala) && sala.Salidas.Count == 0)
            {
                Dreams.AnadirFranja(sueno);
                Console.WriteLine($"[Songes] Tranche {sueno.Franja} ouverte : " +
                                  $"{sueno.Salas.Count} salles au total.");
            }

            Persist(sueno);

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Izg, StateOf(sueno)));

            // Y el cambio de mapa: al mapa DE LA SALA, que es uno de los 484 de la subárea 904
            // hechos para esto, no al del grupo de monstruos. Mandarle al del grupo es lo que le
            // dejaba de pie en Frigost, andando por el mundo y sin minimapa.
            long mapa = sala.MapaDeLaSala;
            if (mapa == 0)
            {
                Console.WriteLine($"[Songes] La salle {salaId} n'a plus de carte à elle.");
                return;
            }

            // El grupo se planta ANTES del cambio de mapa: el jss que el cliente pide justo
            // después es el que lleva los actores, y un grupo plantado un instante tarde no
            // aparece hasta que se vuelve a entrar.
            if (sala.EsFuente) { if (sala.HasReyGob) PlantarLaTienda(sala); } else PlantarElGrupo(sala);

            int aterriza = await TeleportHandler.ToMapAsync(stream, mapa, 0);

            Console.WriteLine($"[Songes] Salle {salaId} (rangée {sala.Fila}) : carte {mapa}, " +
                              $"groupe {sala.Grupo} de la carte {sala.MapaId} avec " +
                              $"{sala.Miembros.Count} monstre(s), effet {sala.Efecto} de " +
                              $"{sala.Valor}. Arrive sur {aterriza}.");

            // D1b-285 : le propriétaire change de salle, ses invités le suivent.
            if (sueno.CharacterId == GameState.CharacterId)
                await DreamPartyHandler.FollowAsync(sueno);
        }

        /// <summary>
        /// D1b-285 : un invité rejoint la salle où est le rêve, sans la « payer » une seconde fois : l'état
        /// (avec les rêveurs) puis le changement de carte. Le groupe y est déjà planté par le propriétaire.
        /// </summary>
        internal static async Task SeguirAsync(NetworkStream stream, Dreams.Sueno sueno)
        {
            var sala = sueno.SalaActual;
            if (sala == null || sala.MapaDeLaSala == 0) return;
            _enElSueno[GameState.CharacterId] = true;
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Izg, StateOf(sueno)));
            if (sala.EsFuente) { if (sala.HasReyGob) PlantarLaTienda(sala); } else PlantarElGrupo(sala);
            if (GameState.MapId != sala.MapaDeLaSala)
                await TeleportHandler.ToMapAsync(stream, sala.MapaDeLaSala, 0);
            Console.WriteLine($"[Songes] {GameState.CharacterId} suit le rêve de {sueno.CharacterId} dans la salle {sala.Id} " +
                              $"(carte {sala.MapaDeLaSala}).");
        }

        /// <summary>
        /// Pone al vendedor en la Fuente Onírica.
        /// </summary>
        /// <remarks>
        /// No hace falta protocolo nuevo: la fuente de los Sueños es un NPC y punto. Se coloca
        /// como cualquier otro y el motor de diálogos hace el resto; lo que ofrece va escrito en
        /// su respuesta, con el porcentaje de puntos que da.
        /// </remarks>
        private static void PlantarLaTienda(Dreams.Sala sala)
        {
            if (sala.MapaDeLaSala == 0) return;

            Managers.Npcs.PonerDelSueno(sala.MapaDeLaSala, Dreams.ReyGob,
                                        Dreams.CasillaDelReyGob, Dreams.OrientacionDelReyGob);
        }

        /// <summary>
        /// Pone en la sala los monstruos que le tocan, si no están ya.
        /// </summary>
        /// <remarks>
        /// Sin esto la sala está vacía y no hay nada que atacar: el cliente pide la pelea con un
        /// hqa que lleva el id contextual de un grupo del mapa, así que si no hay grupo no hay
        /// manera de empezar. En la captura de Sueño III se ve el hqa con ese negativo justo antes
        /// del kub, y hasta ahí llega la sala sin dar ningún error: simplemente no se puede pelear.
        ///
        /// La entrada y la última no llevan grupo, que es lo que dicen las nueve capturas.
        /// </remarks>
        private static void PlantarElGrupo(Dreams.Sala sala)
        {
            if (sala.Miembros.Count == 0 || sala.MapaDeLaSala == 0) return;

            // Ya plantado: se vuelve a entrar en la misma sala al continuar un sueño.
            if (sala.Plantado != 0
                && MobSpawnManager.GetMobGroupById(sala.Plantado) != null) return;

            var grupo = MobSpawnManager.SpawnComposed(sala.MapaDeLaSala, sala.Miembros);
            if (grupo == null)
            {
                Console.WriteLine($"[Songes] La salle {sala.Id} n'a pas pu placer son groupe.");
                return;
            }

            sala.Plantado = grupo.MobId;
        }

        /// <summary>
        /// Se ha ganado la pelea de una sala: la marca hecha.
        /// </summary>
        /// <remarks>
        /// Devuelve verdadero si el grupo derrotado era el de una sala, que es lo que le dice al
        /// motor de combate que NO reponga otro en su sitio.
        ///
        /// Winning pays nothing: the room paid its dream points when it was entered. In the long
        /// capture the izg that follows a win carries the same f11 as the one of the entrance,
        /// and only the f18 and f19 change. This used to add the room's score to the f8, which is
        /// the bonus to experience and loot: 220% became 275% in three rooms.
        /// </remarks>
        public static bool SalaLimpiada(long grupoDerrotado, long mapa)
        {
            if (grupoDerrotado == 0 || !Dreams.IsDreamMap(mapa)) return false;

            var sueno = Dreams.De(GameState.CharacterId);
            if (sueno == null) return false;

            foreach (var sala in sueno.Salas)
            {
                if (sala.Plantado != grupoDerrotado) continue;

                sala.Plantado = 0;
                if (sala.Hecha) return true;

                sala.Hecha = true;
                Persist(sueno);

                Console.WriteLine($"[Songes] Salle {sala.Id} nettoyée ; {sueno.DreamPoints} points de rêve.");
                return true;
            }

            return false;
        }

        /// <summary>Vuelve a mandar el estado del sueño, si es que hay uno y se está en él.</summary>
        /// <remarks>
        /// Only on one of the dream's maps. The izg is what turns the client's dream interface on
        /// -- the panel, and the band and depth in place of the map's name and coordinates -- and
        /// a dream left behind is still there to be continued: sent after any fight, it put the
        /// dream's interface over a dungeon's exit.
        /// </remarks>
        public static async Task RefrescarEstadoAsync(NetworkStream stream)
        {
            if (!Dreams.IsDreamMap(GameState.MapId)) return;
            var sueno = Dreams.De(GameState.CharacterId);
            if (sueno == null) return;

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Izg, StateOf(sueno)));
        }

        /// <summary>The izg of a dream, with the bestiary of the room one stands in.</summary>
        internal static byte[] StateOf(Dreams.Sueno sueno)
            => DreamProtocol.BuildDreamState(sueno, BestiaryOf(sueno.SalaActual,
                   sueno.SalaActual?.EsFinal == true ? Dreams.FinalRulesOf(sueno.Dificultad).BaseLevel : 0),
                   DreamPartyHandler.DreamersOf(sueno));

        // ═══════════════════════════════════════════════════════════════════
        //  The bestiary
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>
        /// The monsters of a room as the fight will have them: each built by the fight's own
        /// <see cref="FightHandler.BuildMonsterFighter"/>, on the cell the fight will place it on.
        /// Empty when the room has no fight left to win.
        /// </summary>
        /// <remarks>
        /// What the real server lists are its dream's monsters, scaled to the dream's level --
        /// monster 209, 580 life points at its fifth grade, has 5,510 in the bestiary. The monsters
        /// here are the world group the room plants, at their own grades, and the bestiary shows
        /// them as they are: showing scaled figures for unscaled monsters would be a lie. The
        /// Fin du rêve's first wave is the exception, because its fight does scale it: there the
        /// bestiary gets its level too.
        /// </remarks>
        internal static List<DreamProtocol.Beast> BestiaryOf(Dreams.Sala? sala, int level = 0)
        {
            var beasts = new List<DreamProtocol.Beast>();
            if (sala == null || sala.Miembros.Count == 0 || sala.Hecha) return beasts;

            var group = MobSpawnManager.ComposeOffMap(sala.Miembros);
            if (group == null) return beasts;

            var cells = FightHandler.DefenderPlacement(sala.MapaDeLaSala);
            for (int i = 0; i < group.Members.Count; i++)
            {
                var member = group.Members[i];
                int cell = i < cells.Count ? cells[i] : cells.FirstOrDefault();
                var fighter = FightHandler.BuildMonsterFighter(member, -(i + 1), cell);
                if (level > 0) Dreams.ScaleTo(fighter, level);
                beasts.Add(new DreamProtocol.Beast(cell, fighter.MonsterId, fighter.Level,
                                                   Dreams.IsBoss(fighter.MonsterId), StatsOf(fighter)));
            }
            return beasts;
        }

        /// <summary>
        /// A monster's characteristics as the bestiary lists them, in the order of the captures:
        /// life, AP, the five resistances that are not zero, initiative, evasion and lock, MP when
        /// it has some, and the two dodges. Evasion and lock are what the fight gives a monster --
        /// nothing, today -- and not a figure of their own.
        /// </summary>
        internal static List<(int Characteristic, int Value)> StatsOf(Fighter monster)
        {
            var stats = new List<(int, int)> { (LifePoints, monster.MaxHP), (ActionPoints, monster.MaxAP) };
            foreach (var (id, value) in new[]
                     {
                         (EarthResistance, monster.EarthResPct), (FireResistance, monster.FireResPct),
                         (WaterResistance, monster.WaterResPct), (AirResistance, monster.AirResPct),
                         (NeutralResistance, monster.NeutralResPct),
                     })
            {
                if (value != 0) stats.Add((id, value));
            }
            stats.Add((Initiative, monster.Initiative));
            stats.Add((Evasion, monster.Otras.GetValueOrDefault(Evasion)));
            stats.Add((Lock, monster.Otras.GetValueOrDefault(Lock)));
            if (monster.MaxMP != 0) stats.Add((MovementPoints, monster.MaxMP));
            stats.Add((EffectEngine.EsquivaPA, monster.Otras.GetValueOrDefault(EffectEngine.EsquivaPA)));
            stats.Add((EffectEngine.EsquivaPM, monster.Otras.GetValueOrDefault(EffectEngine.EsquivaPM)));
            return stats;
        }

        // The characteristics of datos/characteristics.json the bestiary lists.
        private const int LifePoints = 0;
        private const int ActionPoints = 1;
        private const int MovementPoints = 23;
        private const int EarthResistance = 33;
        private const int FireResistance = 34;
        private const int WaterResistance = 35;
        private const int AirResistance = 36;
        private const int NeutralResistance = 37;
        private const int Initiative = 44;
        private const int Evasion = 78;
        private const int Lock = 79;

        // ═══════════════════════════════════════════════════════════════════
        //  The fountain's shop
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>
        /// The Fontaine onirique used: its element let go (iwn, skill 355), the state again with
        /// the shop's offers in its f6, and ixm, which opens the shop's window.
        /// </summary>
        /// <remarks>
        /// ixm is read off the client, not a capture -- the one capture at a fountain never
        /// touches it. Its handlers raise the client event bxv, and the three methods of the
        /// dream's window manager that take bxv are the three that call InfiniteDreamShopUi.Setup.
        /// Nothing else raises bxv. Without it, the fountain was clicked and nothing opened.
        /// </remarks>
        private static async Task ShopAsync(NetworkStream stream, Dreams.Sueno sueno, int elementId)
        {
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwn, ConnectionProtocol.BuildElementInUse(
                    elementId, Dreams.FountainSkill, GameState.CharacterId)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Izg, StateOf(sueno)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Ixm));
            Console.WriteLine($"[Songes] Fontaine de la salle {sueno.Actual} : " +
                              $"{sueno.SalaActual?.Offers?.Count ?? 0} offre(s), {sueno.DreamPoints} points de rêve.");
        }

        // ═══════════════════════════════════════════════════════════════════
        //  The loot table and the positions
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>ixq: the loot table of the room one stands in, answered by izo.</summary>
        public static async Task DropTableAsync(NetworkStream stream, byte[] payload)
        {
            var sueno = Dreams.De(GameState.CharacterId);
            var drops = DropsOf(sueno?.SalaActual);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Answer(Op.Izo, DreamProtocol.BuildDropTable(drops),
                                          ConnectionProtocol.RequestId(payload)));
            Console.WriteLine($"[Songes] Table de butin de la salle {sueno?.Actual} : {drops.Count} ligne(s).");
        }

        /// <summary>
        /// What the room's fight can drop, as the fight rolls it: the Astresang coin of every monster,
        /// always and added up, then each item of the monsters' own tables and of their global
        /// ones, at the best chance any of them gives, with its criterion when it has one.
        /// </summary>
        /// <remarks>
        /// The real table is the dream's own -- 61 lines of dream loot under dream criteria in
        /// the capture. The monsters here are the world's and drop what they drop in the world,
        /// and the table says so rather than promising the dream's.
        /// </remarks>
        internal static List<(string Criterion, int Item, int Quantity, double Percent)> DropsOf(Dreams.Sala? sala,
                                                                                                  bool? moneda = null)
        {
            // The same chance the fight rolls: the server's rate is in it. The coin is cut until
            // the shop's session [MA.13].
            bool conMoneda = moneda ?? Vendors.MonnaieActive;
            var taux = new ContexteTaux { Niveau = GameState.CharacterLevel, Personnage = GameState.CharacterId };

            var lines = new List<(string Criterion, int Item, int Quantity, double Percent)>();
            if (sala == null || sala.Miembros.Count == 0) return lines;

            var group = MobSpawnManager.ComposeOffMap(sala.Miembros);
            if (group == null) return lines;

            int coins = 0;
            var best = new Dictionary<(string, int), double>();
            void Keep(string criterion, int item, double percent)
            {
                var key = (criterion ?? "", item);
                if (!best.TryGetValue(key, out double had) || percent > had) best[key] = percent;
            }

            foreach (var member in group.Members)
            {
                int monster = member.Monster?.Id ?? 0;
                if (conMoneda) coins += AstresangCoin.RewardFor(member.Level);
                foreach (var drop in DatabaseManager.GetMonsterDrops(monster, member.GradeIndex))
                    Keep("", drop.ObjectId, RegistreTaux.Actuel.Chance(GainTaux.Butin, taux, drop.PercentDrop));
                foreach (var drop in DatabaseManager.GetMonsterGlobalDrops(monster))
                    Keep(drop.ReceiverCriterion, drop.ObjectId, RegistreTaux.Actuel.Chance(GainTaux.Butin, taux, drop.PercentDrop));
            }

            if (coins > 0) lines.Add(("", AstresangCoin.TemplateId, coins, 100.0));
            foreach (var ((criterion, item), percent) in best.OrderByDescending(kv => kv.Value))
                lines.Add((criterion, item, 1, percent));
            return lines;
        }

        /// <summary>
        /// kaz: where a fight on this map would place everybody, answered by jxj -- the cells a
        /// fight here is placed from, computed as the fight computes them.
        /// </summary>
        public static async Task PositionsAsync(NetworkStream stream, byte[] payload)
        {
            long map = GameState.MapId;
            long arena = MapManager.ResolveArenaMapId(map);
            var (attackers, defenders) = FightHandler.Placement(map);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Answer(Op.Jxj, DreamProtocol.BuildPositions(arena, map, attackers, defenders),
                                          ConnectionProtocol.RequestId(payload)));
            Console.WriteLine($"[Songes] Positions de la carte {map} : {attackers.Count} et {defenders.Count} cases.");
        }

        /// <summary>
        /// iym: buying at the fountain. Its price off the dream points, its bonuses gained, and the
        /// izg again with what the shop has left.
        /// </summary>
        /// <remarks>
        /// Read off the client: the shop's reward line, clicked, raises the command dbo, and the
        /// client's dream sender turns dbo into iym. Measured in our own game since: clicking
        /// "Psst Psst" sends iym { f1: 149 }, the f10 of that offer. The answer to it is not known:
        /// the izg that follows is what tells the client.
        /// </remarks>
        public static async Task BuyAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? iym = ConnectionProtocol.ReadPayload(payload, Op.Iym);
            if (iym == null) return;
            Console.WriteLine($"[Songes] iym (achat, déduit) : {Convert.ToHexString(iym).ToLowerInvariant()}");

            var sueno = Dreams.De(GameState.CharacterId);
            if (sueno == null)
            {
                Console.WriteLine("[Songes] iym sans rêve en cours.");
                return;
            }

            int which = 0;
            foreach (var f in ProtoMessage.Parse(iym).Fields)
                if (f.FieldNumber == 1 && f.WireType == 0) which = (int)f.VarIntValue;

            var bought = Dreams.Buy(sueno, which, out string refusal);
            if (bought == null)
                Console.WriteLine($"[Songes] Rien acheté avec {which} : {refusal}.");
            else
                Console.WriteLine($"[Songes] Récompense {bought.Id} achetée pour {bought.Price} : " +
                                  $"{string.Join(", ", bought.Bonuses.Select(b => $"{b.Efecto} de {b.Valor}"))}; " +
                                  $"{sueno.DreamPoints} points de rêve restants.");

            if (bought != null) Persist(sueno);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Izg, StateOf(sueno)));
        }

        // ═══════════════════════════════════════════════════════════════════
        //  La tormenta y la salida
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>La tormenta astral (izh): another group for the room, on another map.</summary>
        /// <remarks>
        /// Medido: el cliente lo manda vacío y vuelven un izg, un jru y un izj «1001». And what it
        /// does is measured too, in the Paradoja II capture that uses two: the room stays "1", its
        /// bestiary changes, the jru goes to another map, and f7 -- the storms left -- goes from 2
        /// to 1 to nothing. The guide says the same: "changer un groupe de monstres d'une salle".
        /// It used to take the player to the room's first exit, fight or no fight.
        ///
        /// Not in a fight: pressed there, the map changed under a fight still going on. Not with
        /// none left, and not where there is no group to change -- renewing a fountain's offers
        /// is its other use, and there are only the five measured ones to offer.
        /// </remarks>
        public static async Task AstralStormAsync(NetworkStream stream)
        {
            var sueno = Dreams.De(GameState.CharacterId);
            if (sueno == null) return;

            var actual = sueno.SalaActual;
            string? refusal =
                sueno.CharacterId != GameState.CharacterId ? "only the dream's owner (D1b-285)"
                : Network.SessionContext.State.FightId != 0 ? "in a fight"
                : sueno.Tormentas <= 0 ? "no storm left"
                : actual == null || actual.Miembros.Count == 0 || actual.Hecha ? "no group to change here"
                : null;
            if (refusal != null)
            {
                Console.WriteLine($"[Songes] Tempête astrale de {sueno.CharacterId} refusée : {refusal}.");
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Izg, StateOf(sueno)));
                return;
            }

            Dreams.Reroll(sueno, actual!);
            sueno.Tormentas--;
            await EntrarEnSalaAsync(stream, sueno, actual!.Id);

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Izj, DreamProtocol.BuildStorm()));

            Console.WriteLine($"[Songes] Tempête astrale de {sueno.CharacterId} : salle {actual.Id} retirée au sort, " +
                              $"{sueno.Tormentas} restante(s).");
        }

        /// <summary>Salir del sueño (iyx) y volver a donde se estaba.</summary>
        public static async Task LeaveAsync(NetworkStream stream, byte[] payload)
        {
            var sueno = Dreams.De(GameState.CharacterId);
            if (sueno == null) return;

            // D1b-285 : un invité qui sort quitte le rêve des autres ; le rêve continue sans lui.
            if (sueno.CharacterId != GameState.CharacterId)
            {
                await DreamPartyHandler.SendOutAsync(stream, GameState.CharacterId, sueno, "sortie");
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Answer(Op.Iyb, DreamProtocol.BuildLeft(), ConnectionProtocol.RequestId(payload)));
                return;
            }

            // A donde estaba ANTES DE PULSAR EL BOTON, no al mapa desde el que empezo el sueno:
            // a esas alturas ese mapa ya es el propio Plano Astral, y devolverlo alli lo dejaria
            // dando vueltas por el vestibulo.
            var (mapa, casilla) = Dreams.DeDondeViene(sueno.CharacterId);
            if (mapa == 0) { mapa = sueno.MapaDeVuelta; casilla = sueno.CasillaDeVuelta; }

            if (mapa != 0 && mapa != PlanoAstral)
            {
                await TeleportHandler.ToMapAsync(stream, mapa, casilla);
            }
            else
            {
                // Sin sitio conocido, al plano: es de donde se entro y siempre existe.
                await TeleportHandler.ToMapAsync(stream, PlanoAstral, 0);
            }

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ixg));
            MarkLeft();
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iom));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Answer(Op.Iyb, DreamProtocol.BuildLeft(),
                                          ConnectionProtocol.RequestId(payload)));

            Console.WriteLine($"[Songes] {sueno.CharacterId} sort du rêve dans la salle " +
                              $"{sueno.Actual} avec {sueno.DreamPoints} point(s) de rêve.");

            // Leaving keeps the dream: the well offers it to continue, in the captures and here.
            // Only its groups leave their maps.
            Dreams.Unplant(sueno);
            Persist(sueno);
        }

        // ═══════════════════════════════════════════════════════════════════
        //  The Fin du rêve, and the end of a dream
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>A Fin du rêve going on: whose, its rules, and the waves that have fallen.</summary>
        private sealed class FinalFight
        {
            public long CharacterId { get; init; }
            public Dreams.FinalRules Rules { get; init; } = Dreams.FinalRulesOf(1);
            public int Cleared { get; set; }
            /// <summary>Le staff a fini le combat (D1b-108) : la vague présente compte, plus aucune ne vient.</summary>
            public bool SinMas { get; set; }
        }

        /// <summary>
        /// Le staff finit le combat d'une Fin du rêve (D1b-108) : la vague qui tombe est la dernière.
        /// Rien hors d'une Fin du rêve.
        /// </summary>
        internal static void AcabarLasOleadas(Astresang.World.Fights.FightInstance fight, string porque)
        {
            if (!_finales.TryGetValue(fight.FightId, out var state) || state.SinMas) return;
            state.SinMas = true;
            Console.WriteLine($"[Songes] Fin du rêve, combat #{fight.FightId} : {porque}, plus aucune vague ne vient.");
        }

        private static readonly ConcurrentDictionary<long, FinalFight> _finales = new();

        /// <summary>
        /// A fight has just been built. On the dream's last room it is the Fin du rêve: its first
        /// wave is brought to its level, and its waves are counted from here.
        /// </summary>
        internal static void OnFightCreated(Astresang.World.Fights.FightInstance fight)
        {
            if (!Dreams.IsDreamMap(fight.RoleplayMapId)) return;
            var sueno = Dreams.De(GameState.CharacterId);
            var sala = sueno?.SalaActual;
            if (sueno == null || sala == null || !sala.EsFinal || sala.MapaDeLaSala != fight.RoleplayMapId) return;

            var rules = Dreams.FinalRulesOf(sueno.Dificultad);
            foreach (var monster in fight.Rojo) Dreams.ScaleTo(monster, rules.BaseLevel);
            _finales[fight.FightId] = new FinalFight { CharacterId = sueno.CharacterId, Rules = rules };
            Console.WriteLine($"[Songes] Fin du rêve de {sueno.CharacterId} : vague 1 au niveau {rules.BaseLevel}, " +
                              $"{rules.MinWaves} pour gagner, {(rules.MaxWaves > 0 ? rules.MaxWaves.ToString() : "aucun")} maximum.");
        }

        /// <summary>
        /// A wave of the Fin du rêve has fallen: the next one -- its monsters, its level and its
        /// number -- or null when there is none, and the fight ends.
        /// </summary>
        internal static (List<(int Monstruo, int Grado)> Members, int Level, int Wave)? NextWave(
            Astresang.World.Fights.FightInstance fight)
        {
            if (!_finales.TryGetValue(fight.FightId, out var state)) return null;
            state.Cleared++;
            LogErosion(fight, $"vague {state.Cleared} vaincue");             // D1b-284 : l'érosion reste d'une vague à l'autre
            if (state.SinMas) return null;
            if (state.Rules.MaxWaves > 0 && state.Cleared >= state.Rules.MaxWaves) return null;

            int wave = state.Cleared + 1;
            int level = state.Rules.BaseLevel + state.Rules.Step * state.Cleared;
            Console.WriteLine($"[Songes] Fin du rêve : vague {state.Cleared} vaincue, vague {wave} au niveau {level}.");
            return (Dreams.FinalWave(wave), level, wave);
        }

        /// <summary>
        /// A fight in a dream's room is over: where the player goes, and what he is told.
        /// </summary>
        /// <remarks>
        /// The Fin du rêve ends the dream won once its minimum of waves has fallen -- 1 in a Rêve,
        /// 3 in a Paradoxe and a Cauchemar -- whether the fight ends by the last wave or by the
        /// player falling after that. Any other loss ends the dream, unless a Draconiros arena is
        /// left: then it is spent and the room can be tried again, which is what the capture of
        /// "Sueño III-pelear-morir-reaparecer en sala" shows -- the f17 gone after the death, the
        /// player back in the room. A dream that ends sends the player out, where he came from.
        /// </remarks>
        internal static (long MapOut, int CellOut, string? Notice, bool Ended) AfterTheFight(
            Astresang.World.Fights.FightInstance fight, bool won)
        {
            _finales.TryRemove(fight.FightId, out var final);
            if (!Dreams.IsDreamMap(fight.RoleplayMapId)) return (0, 0, null, false);
            long yo = GameState.CharacterId;

            // D1b-285 : à plusieurs, cette fin passe par chaque joueur du combat. Le premier décide pour le rêve
            // (fin, arène, bribes) ; les suivants reprennent sa décision pour eux-mêmes.
            if (_decisiones.TryGetValue(fight.FightId, out var dicho) && dicho.Done.Add(yo)) return ForTheOthers(dicho, won, yo);

            var sueno = Dreams.De(yo);
            var sala = sueno?.SalaActual;
            if (sueno == null || sala == null || sala.MapaDeLaSala != fight.RoleplayMapId) return (0, 0, null, false);
            var dreamers = Dreams.SonadoresDe(sueno.CharacterId);

            if (final != null)
            {
                LogErosion(fight, won ? "fin du combat, gagné" : "fin du combat, perdu");   // D1b-284
                int cleared = final.Cleared;
                DreamPartyHandler.RecordLadder(fight, sueno, cleared);      // D1b-285 : le classement
                if (won || cleared >= final.Rules.MinWaves)
                {
                    string done = CommandTexts.Get("dream.completed", cleared);
                    Decide(fight, new Decision(sueno, dreamers, true, done));
                    End(sueno, accomplished: true, fight);
                    var (map, cell) = ExitOf(yo, sueno);
                    return (map, cell, done, true);
                }
            }

            if (won)
            {
                Decide(fight, new Decision(sueno, dreamers, false, null));
                PayReflections(sueno, sala, yo);                             // D1b-284 : les reflets de la salle
                return (0, 0, null, false);
            }

            if (sueno.Arena > 0)
            {
                sueno.Arena--;
                sueno.SandUsed = true;                                       // D1b-283 : plus « immortel » (EY, EZ)
                Persist(sueno);
                string arena = CommandTexts.Get("dream.arena");
                Decide(fight, new Decision(sueno, dreamers, false, arena));
                return (0, 0, arena, false);
            }

            string over = CommandTexts.Get("dream.over");
            Decide(fight, new Decision(sueno, dreamers, true, over));
            End(sueno, accomplished: false, fight);
            var (outMap, outCell) = ExitOf(yo, sueno);
            return (outMap, outCell, over, true);
        }

        /// <summary>Ce que le premier joueur d'un combat de rêve a décidé pour tous (D1b-285).</summary>
        private sealed record Decision(Dreams.Sueno Sueno, List<long> Dreamers, bool Ended, string? Notice)
        {
            /// <summary>Les joueurs déjà passés par cette fin (le premier, qui décide, compris).</summary>
            public HashSet<long> Done { get; } = new();
        }

        private static readonly ConcurrentDictionary<long, Decision> _decisiones = new();

        private static void Decide(Astresang.World.Fights.FightInstance fight, Decision d)
        {
            if (_decisiones.Count > 500) _decisiones.Clear();
            d.Done.Add(GameState.CharacterId);
            _decisiones[fight.FightId] = d;
        }

        /// <summary>Un autre rêveur du même combat : la sortie si le rêve est fini, ses reflets si la salle est gagnée.</summary>
        private static (long, int, string?, bool) ForTheOthers(Decision d, bool won, long yo)
        {
            if (!d.Dreamers.Contains(yo)) return (0, 0, null, false);
            if (d.Ended)
            {
                var (map, cell) = ExitOf(yo, d.Sueno);
                return (map, cell, d.Notice, true);
            }
            if (won && d.Sueno.SalaActual is { } sala) PayReflections(d.Sueno, sala, yo);
            return (0, 0, d.Notice, false);
        }

        /// <summary>Où sort un rêveur à la fin du rêve : d'où il venait ; le propriétaire, au pire là d'où il est entré.</summary>
        private static (long Map, int Cell) ExitOf(long character, Dreams.Sueno sueno)
        {
            var (mapa, casilla) = Dreams.DeDondeViene(character);
            if (mapa == 0 && character == sueno.CharacterId) { mapa = sueno.MapaDeVuelta; casilla = sueno.CasillaDeVuelta; }
            if (mapa == 0 || Dreams.IsDreamMap(mapa)) { mapa = PlanoAstral; casilla = 0; }
            return (mapa, casilla);
        }

        /// <summary>
        /// A dream over: forgotten, off the base, and where the player goes out to. Accomplished, it pays
        /// its Bribes de rêve first (étape D1b-283).
        /// </summary>
        private static (long Map, int Cell) End(Dreams.Sueno sueno, bool accomplished = false,
                                                Astresang.World.Fights.FightInstance? fight = null)
        {
            // D1b-285 : chaque rêveur reçoit ses bribes (InfoMessage 1709 : « un songe auquel vous avez participé »).
            var dreamers = Dreams.SonadoresDe(sueno.CharacterId);
            if (accomplished)
                foreach (long dreamer in dreamers) PayFragments(sueno, dreamer);

            var (mapa, casilla) = ExitOf(sueno.CharacterId, sueno);

            // Les invités qui n'étaient pas dans ce combat sortent d'eux-mêmes ; ceux du combat sortent par sa fin.
            var inFight = fight?.Azul.Where(f => !f.IsMonster).Select(f => f.Id).ToHashSet() ?? new HashSet<long>();
            foreach (long guest in Dreams.DespedirATodos(sueno.CharacterId))
                if (!inFight.Contains(guest)) DreamPartyHandler.SendOutLater(guest, sueno, "rêve fini");

            Dreams.Olvidar(sueno.CharacterId);
            DatabaseManager.DeleteDream(sueno.CharacterId);
            Console.WriteLine($"[Songes] Le rêve de {sueno.CharacterId} est fini ; sortie vers la carte {mapa}" +
                              (dreamers.Count > 1 ? $" ; {dreamers.Count} rêveurs." : "."));
            return (mapa, casilla);
        }

        /// <summary>
        /// ".sueno": the dream carried forward by <see cref="Dreams.SkipTo"/>, and the player into
        /// the room it reached -- the groups it left planted gone first, and, when he was out in
        /// the world, that map noted as the way back, for the dream to send him there at its end.
        /// </summary>
        internal static async Task<(Dreams.SkipOutcome Outcome, Dreams.Sala? Room, int Skipped)> SkipToAsync(
            NetworkStream stream, Dreams.Sueno sueno, int? row)
        {
            var result = Dreams.SkipTo(sueno, row);
            if (result.Outcome != Dreams.SkipOutcome.Done || result.Room == null) return result;

            Dreams.Unplant(sueno);
            if (!Dreams.IsDreamMap(GameState.MapId) && GameState.MapId != PlanoAstral)
                Dreams.RecordarDeDondeViene(sueno.CharacterId, GameState.MapId, GameState.CellId);

            Console.WriteLine($"[Songes] {sueno.CharacterId} saute à la salle {result.Room.Id} (rangée {result.Room.Fila}) : " +
                              $"{result.Skipped} combat(s) comptés gagnés en chemin.");
            await EntrarEnSalaAsync(stream, sueno, result.Room.Id);
            return result;
        }

        // ═══════════════════════════════════════════════════════════════════
        //  Les bribes de rêve (étape D1b-283)
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>La Bribe de rêve, objet 32080 du client.</summary>
        public const int DreamFragment = 32080;

        /// <summary>
        /// Le message de fin, InfoMessage 1709 du client : texte 1150056, « Un songe auquel vous avez participé
        /// a été terminé : vous avez obtenu $quantity{0} Bribes de rêve. »
        /// </summary>
        public const int FragmentsMessage = 1709;

        // Les compteurs des succès des Songes, par intensité (le branchement des critères est fait par D1b-297).
        public const string FragmentsCounter = "ET";          // 8869, 8877, 8886 : bribes, intensité X ou +
        public const string FragmentsNoSandCounter = "EY";    // « immortel » : sans Sable de Draconiros
        public const string FragmentsNoBuyCounter = "EW";     // « économe » : sans achat à la Fontaine
        public const string FragmentsPerfectCounter = "EZ";   // « parfait » : ni l'un ni l'autre
        public const string TrialCounter = "EJ";              // 9016-9019, 9021 : épreuve gagnée, par succès

        /// <summary>
        /// Ce qu'un songe accompli ajoute aux compteurs : ses bribes sous ET à son intensité, et sous EY, EW,
        /// EZ selon les drapeaux du rêve enregistré ; l'épreuve gagnée sous EJ, à la clé de son succès, si
        /// l'intensité atteint celle que le client lui donne.
        /// </summary>
        internal static Dictionary<(string Genre, int Cle), long> FragmentCounters(Dreams.Sueno sueno, int fragments)
        {
            var ajouts = new Dictionary<(string, int), long>();
            int intensity = sueno.Dificultad;
            if (fragments > 0)
            {
                ajouts[(FragmentsCounter, intensity)] = fragments;
                if (!sueno.SandUsed) ajouts[(FragmentsNoSandCounter, intensity)] = fragments;
                if (!sueno.Bought) ajouts[(FragmentsNoBuyCounter, intensity)] = fragments;
                if (!sueno.SandUsed && !sueno.Bought) ajouts[(FragmentsPerfectCounter, intensity)] = fragments;
            }
            var trial = sueno.Trial > 0 ? DreamTables.TrialById(sueno.Trial) : null;
            if (trial != null && trial.Achievement > 0 && intensity >= trial.Intensity)
                ajouts[(TrialCounter, trial.Achievement)] = 1;
            return ajouts;
        }

        /// <summary>
        /// Met les bribes au sac, en base, et rend ce que le jeu doit recevoir. Remplaçable par les tests,
        /// qui n'ont pas de personnage en base.
        /// </summary>
        internal static Func<long, int, IReadOnlyList<byte[]>> PutFragments = PutFragmentsInTheBag;

        /// <summary>Note les compteurs dans le suivi des succès du joueur. Remplaçable par les tests.</summary>
        internal static Func<IReadOnlyDictionary<(string, int), long>, bool> NoteCounters = NoteInTheAchievements;

        private static IReadOnlyList<byte[]> PutFragmentsInTheBag(long character, int fragments)
            => PutInTheBag(character, DreamFragment, fragments);

        /// <summary>Met un objet au sac, en base, et rend les lignes du sac à envoyer au jeu.</summary>
        private static IReadOnlyList<byte[]> PutInTheBag(long character, int gid, int quantity)
        {
            // Jamais de ligne de sac pour un personnage qui n'existe pas (les rêveurs fictifs des tests).
            if (!CharacterExists(character)) throw new InvalidOperationException($"personnage {character} absent de la base");
            var lines = DatabaseManager.AddItemsToInventory(character,
                new Dictionary<int, int> { [gid] = quantity });
            if (lines.Count == 0) return Array.Empty<byte[]>();
            // D1b-285 : l'inventaire en mémoire n'est rafraîchi que dans la session du personnage servi.
            if (character == GameState.CharacterId) GameState.SetInventory(DatabaseManager.LoadInventory(character));
            return Ajouts.Objets.PilesAffichees.Suivre(lines);
        }

        private static bool CharacterExists(long character)
        {
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM Characters WHERE Id = $id;";
            command.Parameters.AddWithValue("$id", character);
            return Convert.ToInt64(command.ExecuteScalar()) > 0;
        }

        private static bool NoteInTheAchievements(IReadOnlyDictionary<(string, int), long> ajouts)
        {
            var suivi = Ajouts.Succes.ServiceSucces.Suivi(Network.SessionContext.State);
            return suivi != null && suivi.Ajouter(ajouts);
        }

        /// <summary>Ce qui attend la prochaine carte chargée : la ligne du sac et le message de fin.</summary>
        private static readonly ConcurrentDictionary<long, List<byte[]>> _pending = new();

        /// <summary>
        /// Les bribes d'un songe accompli, selon InfiniteDreamIntensities : au sac tout de suite (en base), les
        /// compteurs posés, et le jeu prévenu à la carte qui suit le combat (la fin de combat ne laisse pas
        /// écrire ici). Rend le nombre de bribes versées.
        /// </summary>
        internal static int PayFragments(Dreams.Sueno sueno) => PayFragments(sueno, sueno.CharacterId);

        /// <summary>
        /// Les bribes d'un songe accompli pour un de ses rêveurs (D1b-285) : versées dans la session du rêveur
        /// quand il est connecté (son sac en mémoire, ses compteurs de succès) ; sinon en base seulement.
        /// </summary>
        internal static int PayFragments(Dreams.Sueno sueno, long dreamer)
        {
            var other = dreamer == GameState.CharacterId ? null : SessionRegistry.FindByCharacter(dreamer);
            using (other != null ? SessionContext.Push(other) : null)
                return PayFragmentsHere(sueno, dreamer, notable: dreamer == sueno.CharacterId || other != null
                                                                  || dreamer == GameState.CharacterId);
        }

        private static int PayFragmentsHere(Dreams.Sueno sueno, long dreamer, bool notable)
        {
            int fragments = DreamTables.FragmentsOf(sueno.Dificultad);
            var frames = new List<byte[]>();
            if (fragments > 0)
            {
                try
                {
                    frames.AddRange(PutFragments(dreamer, fragments));
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Songes] Bribes de {dreamer} non versées : {ex.Message}");
                    return 0;
                }
                frames.Add(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildInfoMessage(
                    InfoMessages.Info, FragmentsMessage, fragments.ToString())));
            }

            var counters = FragmentCounters(sueno, fragments);
            bool noted = false;
            try { noted = notable && counters.Count > 0 && NoteCounters(counters); }
            catch (Exception ex) { Console.WriteLine($"[Songes] Compteurs des bribes non notés : {ex.Message}"); }

            if (frames.Count > 0)
                _pending.AddOrUpdate(dreamer, frames, (_, had) => { had.AddRange(frames); return had; });

            // D1b-284 : « ET(2) » et non « ET[2] » : le masquage des journaux prend « [2] » pour une adresse IP
            // (IPAddress.TryParse("2") réussit) et l'écrivait « *** » (vu par la campagne songes du bot).
            string listed = string.Join(", ", counters.Select(c => $"{c.Key.Genre}({c.Key.Cle})+{c.Value}"));
            Console.WriteLine($"[Songes] Songe de {dreamer} fini en intensité {sueno.Dificultad} : " +
                              $"{fragments} bribe(s) de rêve (objet {DreamFragment}) au sac ; compteurs {listed}" +
                              (noted ? "" : " (non notés : pas de suivi des succès)") +
                              $" ; sable {(sueno.SandUsed ? "oui" : "non")}, achat {(sueno.Bought ? "oui" : "non")}" +
                              (sueno.Trial > 0 ? $", épreuve {sueno.Trial}." : "."));
            return fragments;
        }

        // ═══════════════════════════════════════════════════════════════════
        //  Reflets oniriques et érosion (étape D1b-284)
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>Le Reflet onirique, objet 32079 du client : ingrédient des objets légendaires.</summary>
        public const int DreamReflection = 32079;

        /// <summary>Les reflets d'une salle gagnée, par intensité : content/songes/reflets.json.</summary>
        public const string ReflectionsFile = "songes/reflets.json";

        /// <summary>
        /// Valeurs de repli, SUPPOSÉES (le client ne les porte pas) : les salles de combat d'un songe
        /// rapportent des Reflets oniriques à toutes les intensités (guide du jeu 3.3) ; le nombre croît avec elle.
        /// </summary>
        private static readonly int[] ReflectionsFallback = { 0, 2, 3, 4, 6, 7, 8, 10, 12, 14, 16 };

        private static Dictionary<int, int>? _reflections;

        /// <summary>Les Reflets oniriques d'une salle de combat gagnée à cette intensité.</summary>
        internal static int ReflectionsOf(int intensity)
        {
            _reflections ??= LoadReflections(Astresang.Launcher.Paths.ContentFile(ReflectionsFile));
            if (_reflections.TryGetValue(intensity, out int n)) return Math.Max(0, n);
            return intensity >= 1 && intensity < ReflectionsFallback.Length ? ReflectionsFallback[intensity] : 0;
        }

        /// <summary>Lit le fichier des reflets ({ "par_intensite": { "1": 2, … } }) ; rien de lisible : les valeurs de repli.</summary>
        internal static Dictionary<int, int> LoadReflections(string path)
        {
            var d = new Dictionary<int, int>();
            try
            {
                if (!System.IO.File.Exists(path)) return d;
                using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("par_intensite", out var par)) return d;
                foreach (var e in par.EnumerateObject())
                    if (int.TryParse(e.Name, out int k) && e.Value.TryGetInt32(out int v)) d[k] = v;
            }
            catch (Exception ex) { Console.WriteLine($"[Songes] {ReflectionsFile} illisible : {ex.Message}"); }
            return d;
        }

        /// <summary>Pour les tests : relire le fichier des reflets.</summary>
        internal static void ForgetReflections() => _reflections = null;

        /// <summary>Met les reflets au sac, en base. Remplaçable par les tests.</summary>
        internal static Func<long, int, IReadOnlyList<byte[]>> PutReflections =
            (character, n) => PutInTheBag(character, DreamReflection, n);

        /// <summary>
        /// Une salle de combat gagnée : ses Reflets oniriques au sac, tout de suite (en base), le jeu prévenu à la
        /// carte qui suit (comme les bribes). Rien pour une salle sans groupe ni pour la Fin du rêve. Rend le nombre versé.
        /// </summary>
        internal static int PayReflections(Dreams.Sueno sueno, Dreams.Sala sala) => PayReflections(sueno, sala, sueno.CharacterId);

        /// <summary>Les reflets de la salle pour un rêveur du combat (D1b-285 : chacun les siens).</summary>
        internal static int PayReflections(Dreams.Sueno sueno, Dreams.Sala sala, long dreamer)
        {
            if (sala.Miembros.Count == 0 || sala.EsFinal) return 0;
            int n = ReflectionsOf(sueno.Dificultad);
            if (n <= 0) return 0;
            IReadOnlyList<byte[]> frames;
            try { frames = PutReflections(dreamer, n); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Songes] Reflets de {dreamer} non versés : {ex.Message}");
                return 0;
            }
            if (frames.Count > 0)
            {
                var copy = frames.ToList();
                _pending.AddOrUpdate(dreamer, copy, (_, had) => { had.AddRange(copy); return had; });
            }
            sueno.Reflections += n;
            Persist(sueno);
            Console.WriteLine($"[Songes] Salle {sala.Id} gagnée par {dreamer} en intensité {sueno.Dificultad} : " +
                              $"{n} reflet(s) onirique(s) (objet {DreamReflection}) au sac, {sueno.Reflections} dans ce songe.");
            return n;
        }

        /// <summary>
        /// L'érosion des joueurs de la Fin du rêve, au journal : elle n'est pas soignée d'une vague à l'autre (le
        /// combat continue), ce que le jeu 3.3 dit de la salle finale. Rend le nombre de lignes écrites.
        /// </summary>
        internal static int LogErosion(Astresang.World.Fights.FightInstance fight, string moment)
        {
            int lines = 0;
            foreach (var f in fight.Azul.Where(f => !f.IsMonster && f.Invocador == 0))
            {
                Console.WriteLine($"[Songes] Érosion de {f.Name} ({moment}) : {f.VidaErosionada} PV max perdus, " +
                                  $"{f.CurrentHP}/{f.MaxHP} PV (base {f.VidaBase}), gardée d'une vague à l'autre.");
                lines++;
            }
            return lines;
        }

        /// <summary>Envoie au jeu ce qu'un songe fini lui doit, une fois.</summary>
        internal static async Task SendPendingAsync(NetworkStream stream, long character)
        {
            if (!_pending.TryRemove(character, out var frames)) return;
            foreach (var frame in frames) await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, frame);
        }

        /// <summary>Oublie ce qui attend un personnage (tests).</summary>
        internal static void ForgetPending(long character) => _pending.TryRemove(character, out _);

        /// <summary>Pour les tests : ce qui attend un personnage.</summary>
        internal static int PendingFor(long character) => _pending.TryGetValue(character, out var f) ? f.Count : 0;

        /// <summary>Whether the last map each character loaded was one of the dream's.</summary>
        private static readonly ConcurrentDictionary<long, bool> _enElSueno = new();

        /// <summary>The dream's interface already closed by whoever sent the ixg.</summary>
        internal static void MarkLeft() => _enElSueno[GameState.CharacterId] = false;

        /// <summary>
        /// A map loaded, however the player got there. Out of the dream's maps by any way but its
        /// own exit -- the Merkasako and its zaap, a teleport, a command -- the client still has the
        /// dream's interface up, and only the ixg takes it down: the real server sends it on its
        /// own, with no iyx before it, in "sueño infinito largo" and "recibir invitacion a
        /// sueños". The dream is kept, as the exit keeps it, and its groups leave their maps.
        /// </summary>
        public static async Task OnMapLoadedAsync(NetworkStream stream)
        {
            long yo = GameState.CharacterId;
            await SendPendingAsync(stream, yo);                              // D1b-283 : les bribes d'un songe fini
            bool aqui = Dreams.IsDreamMap(GameState.MapId);
            bool antes = _enElSueno.TryGetValue(yo, out bool estaba) && estaba;
            _enElSueno[yo] = aqui;

            // And back onto a dream's map from outside it -- H out of the Merkasako lands where it
            // was opened -- is the same as waking there: the room again, its group planted back
            // and the interface up, or the Plano Astral when there is no dream to go back to.
            // Without it the room stood empty, and a room with no group counts as passed.
            if (!antes && aqui)
            {
                await OnWorldEntryAsync(stream);
                return;
            }
            if (!antes || aqui) return;

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Ixg));
            if (Dreams.EsHuesped(yo))                                        // D1b-285 : l'invité s'en va, le rêve reste
            {
                long dueno = Dreams.DuenoDe(yo);
                Dreams.Despedir(yo);
                Console.WriteLine($"[Songes] {yo} a quitté les cartes du rêve de {dueno} : il n'en est plus.");
                await DreamPartyHandler.RefreshAllAsync(dueno);
                return;
            }
            var sueno = Dreams.De(yo);
            if (sueno != null)
            {
                Dreams.Unplant(sueno);
                Persist(sueno);
            }
            Console.WriteLine($"[Songes] {yo} a quitté les cartes du rêve sans sa sortie : l'interface est fermée.");
        }

        /// <summary>Saves a dream, so a disconnection or a restart does not lose it.</summary>
        internal static void Persist(Dreams.Sueno sueno)
            => DatabaseManager.SaveDream(sueno.CharacterId, Dreams.Serialize(sueno));

        /// <summary>
        /// The world entered on a dream's map: the dream again -- its state, its room's group, its
        /// panel -- or, with no dream to go back to, the Plano Astral. A player who logged in
        /// there after a restart stood in a room with no dream around it and no way out.
        /// </summary>
        public static async Task OnWorldEntryAsync(NetworkStream stream)
        {
            if (!Dreams.IsDreamMap(GameState.MapId)) return;

            var sueno = Dreams.De(GameState.CharacterId);
            if (sueno?.SalaActual == null)
            {
                Console.WriteLine($"[Songes] {GameState.CharacterId} se réveille sur une carte de rêve sans rêve : " +
                                  "vers le Plan astral.");
                await TeleportHandler.ToMapAsync(stream, PlanoAstral, 0);
                return;
            }

            Console.WriteLine($"[Songes] {GameState.CharacterId} de retour dans la salle {sueno.Actual} du rêve.");
            if (sueno.CharacterId != GameState.CharacterId) { await SeguirAsync(stream, sueno); return; }   // D1b-285
            await EntrarEnSalaAsync(stream, sueno, sueno.Actual);
        }
    }
}
