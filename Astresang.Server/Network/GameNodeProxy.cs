using Astresang.Core.Securite;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using Google.Protobuf;
using Astresang.Server.Handlers;
using Astresang.Protocol;
using Astresang.Protocol.Wire;
using Astresang.Server.Ajouts.Echange;
using Astresang.Server.Ajouts.Hdv;
using Astresang.Server.Ajouts.Marche;

namespace Astresang.Server.Network
{
    public static class GameNodeProxy
    {
        private static TcpListener? _tcpListener;
        private static bool _isRunning;

        private static CancellationTokenSource? _cts;

        /// <summary>
        /// Las conexiones vivas ahora mismo, una por cliente. Es lo que permite mandarle algo a
        /// uno concreto o a todos los de un mapa sin pasar el socket de mano en mano.
        /// </summary>
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, GameSession>
            SesionesVivas = new System.Collections.Concurrent.ConcurrentDictionary<Guid, GameSession>();

        public static void Start(int port)
        {
            if (_isRunning) return;
            _isRunning = true;
            _cts = new CancellationTokenSource();

            _tcpListener = new TcpListener(ServerBinding.TcpAddress, port);
            _tcpListener.Start();

            Console.WriteLine($"[+] Émulation du nœud de jeu sur le port TCP {port} (en ligne)");

            _ = Task.Run(async () =>
            {
                while (_isRunning && _tcpListener != null)
                {
                    try
                    {
                        var client = await _tcpListener.AcceptTcpClientAsync(_cts.Token);
                        _ = HandleGameNodeConnection(client);
                    }
                    catch (Exception ex)
                    {
                        if (!_isRunning) break;
                        Console.WriteLine($"[Erreur d'accueil du nœud de jeu] {ex.Message}");
                    }
                }
            });
        }

        /// <summary>
        /// Coupe les joueurs à l'arrêt du serveur (étape D1b-123), une fois les écoutes fermées : tout
        /// le monde est écrit, chaque connexion est fermée (le jeu le voit tout de suite au lieu
        /// d'attendre la mort du processus), et l'on attend que chaque sortie ait fini d'écrire.
        /// </summary>
        /// <returns>Combien de connexions ont été coupées.</returns>
        internal static int CouperLesJoueurs(TimeSpan attente)
        {
            var sessions = SesionesVivas.Values.ToList();
            if (sessions.Count == 0) return 0;

            Managers.MicroSauvegardes.AlArret();
            foreach (var session in sessions)
            {
                try { session.Stream?.Socket?.Shutdown(SocketShutdown.Both); } catch (Exception) { }
                try { session.Stream?.Socket?.Close(); } catch (Exception) { }
            }
            bool parties = SpinWait.SpinUntil(() => sessions.All(s => !SesionesVivas.ContainsKey(s.Id)), attente);
            Console.WriteLine($"[Arrêt] {sessions.Count} connexion(s) de jeu coupée(s)" +
                              (parties ? ", toutes enregistrées." : ", toutes n'ont pas fini à temps."));
            return sessions.Count;
        }

        public static void Stop()
        {
            if (!_isRunning) return;
            _isRunning = false;
            _cts?.Cancel();
            _tcpListener?.Stop();
            _tcpListener = null;
        }

        private static async Task HandleGameNodeConnection(TcpClient client)
        {
            using (client)
            {
                try
                {
                    Console.WriteLine($"[+] Client connecté au nœud de jeu ! ({MasquageJournal.Valeur(client.Client.RemoteEndPoint?.ToString())})");
                    var stream = client.GetStream();

                    // La sesión de ESTA conexión, atada al hilo antes de leer nada.
                    //
                    // Sin esto no funcionaba nada: hay 295 sitios que piden SessionContext.State y
                    // no había ni un solo Push en todo el proyecto, así que el primero que pedía
                    // el estado se llevaba una excepción por delante y la conexión se cerraba. Es
                    // el "No game session is bound to the current async flow" que salía nada más
                    // elegir personaje.
                    //
                    // Va aquí y envolviendo el bucle entero porque AsyncLocal se hereda hacia
                    // dentro: todo lo que se espere desde este punto ve la misma sesión sin que
                    // haya que pasarla a mano por doscientas firmas.
                    var sesion = new GameSession(stream);
                    if (!SessionRegistry.Register(sesion))
                    {
                        Console.WriteLine("[Nœud de jeu] Connexion refusée : la limite de 8 clients est atteinte.");
                        return;
                    }
                    SesionesVivas[sesion.Id] = sesion;
                    // Étape D1b-141b (faille 33) : la place est prise avant le ticket ; sans ticket dans le délai, coupée.
                    using var veille = Securite.DelaiIdentification.Surveiller(
                        client.Client, () => sesion.IsAuthenticated, $"Nœud de jeu {client.Client.RemoteEndPoint}");

                    try
                    {
                        using (SessionContext.Push(sesion))
                        {
                            byte[] payload = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(stream);
                            if (payload == null) return;

                            string payloadStr = Encoding.UTF8.GetString(payload);
                            await HandleGameNodeSessionAsync(sesion, stream, payload, payloadStr);
                        }
                    }
                    finally
                    {
                        await CerrarSesionAsync(sesion, "Nœud de jeu");

                        SesionesVivas.TryRemove(sesion.Id, out _);
                        SessionRegistry.Unregister(sesion);
                        Console.WriteLine($"[Nœud de jeu] Session {sesion.Id} fermée ; " +
                                          $"{SesionesVivas.Count} encore connecté(s).");
                    }
                }
                catch (Exception e)
                {
                    Console.WriteLine($"[-] Connexion au nœud de jeu fermée : {e.Message}");
                }
            }
        }

        public static async Task HandleGameNodeSessionAsync(GameSession session, NetworkStream stream,
                                                            byte[] firstPayload, string firstPayloadStr)
        {
            if (!ReferenceEquals(session.Stream, stream))
                throw new InvalidOperationException("The game stream does not belong to this session.");

            byte[] payload = firstPayload;
            string payloadStr = firstPayloadStr;
            bool isAuthenticated = false;
            bool hasSentIthBurst = false;

            // The map block goes out once per entry into the world. kqo, which used to trigger it,
            // turns out to be a heartbeat that repeats every five seconds.
            bool hasSentMapBlock = false;

            // Account and server for this session, resolved when redeeming the ticket the client
            // presents in kqz. Without this the character list would be the same for everyone.
            long sessionAccountId = 0;
            int sessionServerId = 0;

            if (payloadStr.Contains(Op.Uri(Op.Lqu)) || payloadStr.Contains(Op.Uri(Op.Hoy)) || payloadStr.Contains(Op.Uri(Op.Hmt)) || payloadStr.Contains("type.ankama.com/knx"))
            {
                byte[] hoyFrame = NetworkEnvelope.ConvertHexStringToByteArray("1D-1A-1B-0A-19-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-68-6F-79-12-04-08-1E-10-01");
                await Astresang.Protocol.NetworkMessage.WriteRawFrameAsync(stream, hoyFrame);
                Console.WriteLine("[Nœud de jeu 3.6.10.10] Hello du serveur de jeu envoyé (hoy)");
            }

            while (_isRunning)
            {
                // Never trust a context inherited across the lifetime of a connection here.
                // Several connections execute this loop concurrently, and every packet must be
                // rebound from the GameSession that OWNS this exact NetworkStream before any
                // GameState/SessionContext facade is read. This is deliberately repeated for
                // every packet rather than relying on the outer connection scope.
                using var packetSession = SessionContext.Push(session);

                GameServerProxy.LogTraffic(GameServerProxy.DelClienteEnJuego, payload, payload.Length);

                // A client flooding the server is cut before its message is handled (étape D1a-30).
                if (Securite.PaquetsImpossibles.MessageRecu(session)) return;

                var requete = ClasserRequeteClient(payload, payloadStr);
                if (Securite.PaquetsImpossibles.OrdreSansPersonnage(session, payloadStr))
                {
                    // Refused and written down in there; nothing to answer, and the next frame is
                    // read at the bottom of the loop as usual.
                }
                else if (requete == RequeteClient.IgnorerEtRelever)
                {
                    UnknownPackets.RecordFrame(payload, UnknownPackets.Kind.Silenced);
                }
                else if (await Ajouts.Commun.Aiguillage.TraiterAsync(session, stream, payload, payloadStr)
                         != Ajouts.Commun.Aiguillage.Issue.PasAMoi)
                {
                    // A message with a route of its own (étape D1b-02): handled, or refused before
                    // the ticket, in there. Everything else goes on down the old chain unchanged.
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kqz)))
                {
                    // The client presents the ticket handed to it by the connection server. From
                    // here on the session knows which account it serves, and answers it with the
                    // burst that ends in the character list.
                    isAuthenticated = true;
                    if (HandleTicketPresentation(payload, ref sessionAccountId, ref sessionServerId))
                    {
                        var characters = DatabaseManager.GetCharactersByAccountId(sessionAccountId, sessionServerId);

                        // One of them still in a fight: the burst stops short of the list, and
                        // the list goes out with the kvd behind it when the client asks (kvc).
                        // Sending the list inside the burst and the kvd after it -- behind the
                        // jtg -- put the client on the character screen anyway.
                        bool backIntoAFight = characters.Any(c => FightHandler.FightToRejoin(c.Id) != null);
                        foreach (byte[] frame in ConnectionProtocol.BuildWelcomeBurst(characters, withList: !backIntoAFight))
                        {
                            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, frame);
                        }
                        Console.WriteLine($"[Nœud de jeu] Salve envoyée au compte {sessionAccountId} : " +
                                          $"{characters.Count} personnage(s) sur le serveur {sessionServerId}" +
                                          (backIntoAFight ? ", dont un encore en combat." : "."));
                    }
                    else
                    {
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine("[Nœud de jeu] Ticket invalide ou expiré. Fermeture de la session.");
                        Console.ResetColor();
                        return;
                    }
                }
                else if (payloadStr.Contains("type.ankama.com/krt"))
                {
                    // Comes along with kqz and expects no response of its own.
                }
                else if (payloadStr.Contains("type.ankama.com/kqq"))
                {
                    // Going back to the character list or to the server list. In the real capture
                    // the server only answers kqr and it is the client that closes the connection
                    // and redoes the handshake with the connection server. Both ways back are
                    // handled the same: the client decides which of the two screens it lands on.
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                        ConnectionProtocol.Push(Op.Kqr, BuildKqrPayload(sessionAccountId)));
                    // Si se sale estando en un combate, hay que devolverlo al mapa de superficie:
                    // el de arena es de instancia y quedarse ahí es quedarse encerrado.
                    //
                    // But the fight itself stays, the same as when the socket simply dies: the
                    // character is still in it, the next character list carries the kvd, and he
                    // can come back. LeaveFight -- which throws the whole fight away -- is only
                    // for a fight he could not go back to anyway.
                    if (FightHandler.FightToRejoin(SessionContext.State.CharacterId) != null)
                    {
                        FightHandler.BackToRoleplayMap();
                        SessionContext.State.IsInFight = false;
                        SessionContext.State.FightId = 0;
                    }
                    else
                    {
                        FightHandler.LeaveFight();
                    }
                    if (SessionContext.Current.IsInWorld)
                    {
                        // Ce personnage s'en va : il s'écrit comme à la fermeture du jeu (étape D1b-03).
                        // Rien ne l'écrivait ici, et le prochain personnage choisi remplace sa mémoire.
                        try { DatabaseManager.SauvegarderPersonnage(SessionContext.Current); }
                        catch (Exception ex) { Console.WriteLine($"[Nœud de jeu] Sauvegarde impossible au retour : {ex.Message}"); }
                        await SessionRegistry.BroadcastToMapAsync(
                            SessionContext.State.MapId,
                            ConnectionProtocol.BuildActorLeft(SessionContext.State.CharacterId),
                            SessionContext.Current.Id);
                        SessionContext.Current.LeaveWorld();
                        Ajouts.Commun.Accroches.PublierSortie(SessionContext.Current); // étape D1b-02
                    }
                    // Fuera del grupo también (étape D1a-44): después IsInWorld es falso y el
                    // cierre del socket ya no lo sacaba, así que los demás seguían viéndolo.
                    try { await Handlers.PartyHandler.DisconnectedAsync(SessionContext.State.CharacterId); }
                    catch (Exception ex) { Console.WriteLine($"[Nœud de jeu] Groupe au retour : {ex.Message}"); }
                    hasSentMapBlock = false;
                    Console.WriteLine("[Nœud de jeu] Le client revient en arrière : kqr envoyé et session libérée.");
                }
                else if (!isAuthenticated && (payloadStr.Contains(Op.Uri(Op.Hmt)) || payloadStr.Contains(Op.Uri(Op.Ise)) || payloadStr.Contains("type.ankama.com/jtk") || payloadStr.Contains("type.ankama.com/knx") || payloadStr.Contains(Op.Uri(Op.Hoy))))
                {
                    isAuthenticated = true;
                    await CharacterSelectionHandler.HandleAuthRequest(stream, payload, payloadStr);
                }
                // Careful: kqu no longer belongs here. In 3.6.10.10 it is a message pushed by the
                // server inside the welcome burst, not a client request.
                else if (payloadStr.Contains(Op.Uri(Op.Jto)) || payloadStr.Contains("type.ankama.com/kpc") || payloadStr.Contains(Op.Uri(Op.Ksx)) || payloadStr.Contains(Op.Uri(Op.Kpa)))
                {
                    await CharacterSelectionHandler.HandleCharacterListRequest(stream, payload, payloadStr, sessionAccountId, sessionServerId);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Kvz)))
                {
                    // Crear un personaje. El isAuthenticated es la primera de las dos guardas: la
                    // segunda está dentro de CreateAsync, que rechaza una cuenta sin resolver. Van
                    // las dos porque a esta misma rama se llega también desde GameServerProxy.
                    await CharacterCreationHandler.CreateAsync(stream, payload, sessionAccountId,
                                                               sessionServerId);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Luy)))
                {
                    // Aceptar o rechazar la partida de koliseo que se acaba de encontrar. NO es
                    // apuntarse: su campo 2 es un booleano, no un indice de modalidad.
                    await KoliseoHandler.AnswerOfferAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Lsm)))
                {
                    // Lo mismo, pero con un grupo ya formado.
                    await KoliseoHandler.EnrolPartyAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Lte)))
                {
                    await KoliseoHandler.ReturnAsync(stream);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Lux)))
                {
                    // El cliente pide las modalidades del koliseo.
                    await KoliseoHandler.SendModesAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Hph)))
                {
                    // Retar a otro jugador.
                    await ChallengeDuelHandler.OfferAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Hpu)))
                {
                    // Y su respuesta: con f2 acepta, sin el rechaza.
                    await ChallengeDuelHandler.AnswerAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Kwa)))
                {
                    // La papelera. Sin esta respuesta el popup de confirmación no llega a abrirse.
                    await CharacterDeletionHandler.AskAsync(stream, payload, sessionAccountId,
                                                            sessionServerId);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Kvu)))
                {
                    // Borrar un personaje. Las dos guardas de siempre: isAuthenticated aquí y la
                    // cuenta resuelta dentro, porque el id lo elige el cliente.
                    await CharacterDeletionHandler.DeleteAsync(stream, payload, sessionAccountId,
                                                               sessionServerId);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kvh)))
                {
                    await CharacterDeletionHandler.CloseAsync(stream);
                }
                else if (payloadStr.Contains(Op.Uri(PideNombre)))
                {
                    // El botón del dado: un nombre al azar. El cliente lo pide con kwd (vacío) y
                    // recibe kvk; antes se escuchaba kvk, que sólo va del servidor al cliente, y el
                    // dado no hacía nada (étape D1a-44; docs/NOTAS_MIGRACION_AUTH.md).
                    await CharacterCreationHandler.SuggestNameAsync(stream);
                }
                else if (session.IsInWorld
                         && (payloadStr.Contains(Op.Uri(Op.Kvw)) || payloadStr.Contains(Op.Uri(Op.Ksl))
                             || payloadStr.Contains(Op.Uri(Op.Kvl)) || payloadStr.Contains(Op.Uri(Op.Kwb))))
                {
                    // Already in the world: the client's second kvw, or an order it never gives
                    // (étape D1b-123). Only kqq takes a character out of the world.
                    CharacterSelectionHandler.IgnorerChoixEnJeu(session, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kvw)) || payloadStr.Contains(Op.Uri(Op.Ksl))
                         || payloadStr.Contains(Op.Uri(Op.Kvl)))
                {
                    // Character selection. We check that it belongs to this session's account:
                    // the client picks the id, so it cannot be trusted.
                    //
                    // El kvl es el mismo paso pero recién creado el personaje: en la captura de una
                    // creación que sale bien, el cliente manda kvl justo detrás del kvi y entra al
                    // mundo sin pasar por la lista.
                    if (!CharacterSelectionHandler.HandleCharacterSelectionRequest(payload, sessionAccountId))
                    {
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine("[Nœud de jeu] Choix du personnage refusé. Fermeture de la session.");
                        Console.ResetColor();
                        return;
                    }

                    // Picking a character that is still in a fight the ordinary way -- not the
                    // kwb of "go on then" -- is turning the fight down: he gives it up, the
                    // others get his surrender, and he enters the world where he left it.
                    var turnedDown = FightHandler.FightToRejoin(GameState.CharacterId);
                    if (turnedDown != null)
                    {
                        await FightHandler.AbandonFromOutsideAsync(turnedDown, GameState.CharacterId);
                    }

                    // A fresh entry into the world: the map block is owed again.
                    hasSentMapBlock = false;
                    if (!await EnterWorldAsync(stream)) return;
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Kvc)))
                {
                    // The client asks for the list. On an ordinary login it already has it; when
                    // a character is still in a fight this is where it goes, with the empty kvd
                    // behind it: "do not stop here". The client answers kwb, handled below.
                    var characters = DatabaseManager.GetCharactersByAccountId(sessionAccountId, sessionServerId);
                    var stillFighting = characters.FirstOrDefault(c => FightHandler.FightToRejoin(c.Id) != null);
                    if (stillFighting != null)
                    {
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                            ConnectionProtocol.Push(Op.Kvi, ConnectionProtocol.BuildCharactersList(characters)));
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                            ConnectionProtocol.Push(Op.Kvd));
                        Console.WriteLine($"[Nœud de jeu] {stillFighting.Name} est encore en combat : kvi et kvd envoyés.");
                    }
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Kwb)))
                {
                    // "Go on then": the answer to the kvd. The character is the one of this
                    // account still in a fight; the message itself names nobody.
                    long back = 0;
                    Astresang.World.Fights.FightInstance? fightToRejoin = null;
                    foreach (var candidate in DatabaseManager.GetCharactersByAccountId(sessionAccountId, sessionServerId))
                    {
                        fightToRejoin = FightHandler.FightToRejoin(candidate.Id);
                        if (fightToRejoin != null) { back = candidate.Id; break; }
                    }
                    if (fightToRejoin == null
                        || !CharacterSelectionHandler.SelectCharacter(back, sessionAccountId))
                    {
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine("[Nœud de jeu] kwb sans combat où revenir. Fermeture de la session.");
                        Console.ResetColor();
                        return;
                    }

                    hasSentMapBlock = false;
                    FightHandler.RejoinState(fightToRejoin);
                    if (!await EnterWorldAsync(stream)) return;
                }
                else if ((requete == RequeteClient.PlateauCombat || payloadStr.Contains(Op.Uri(Op.Kmv)))
                         && FightHandler.PendingResume() is { } reprise)
                {
                    // Back into a fight already running: the board as it is now, once, and the
                    // client picks the fight up from there. The placement case is not this: it
                    // goes through the preparation below, from scratch, as the capture does.
                    await FightHandler.ResumeForOneAsync(stream, reprise);
                }
                else if ((requete == RequeteClient.PlateauCombat || payloadStr.Contains("type.ankama.com/jrh")
                          || payloadStr.Contains(Op.Uri(Op.Kmv)))
                         && FightHandler.PendingPreparation() is { } preparation)
                {
                    // En combate, quien está en el mapa no se manda con un jss: son las jxg de la
                    // preparación, y sólo cuando el cliente las pide. Ese es el orden de la
                    // captura, y mandarlas antes del cambio de mapa hace que las descarte.
                    //
                    // Le client demande le plateau avec ijm, accompagné de kmv. Les deux
                    // peuvent déclencher le même envoi, une fois par combattant.
                    await FightHandler.SendPreparationAsync(stream, preparation);
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                        ConnectionProtocol.BuildActorsComplete());
                }
                else if (requete == RequeteClient.PlateauCombat)
                {
                    // Aucune préparation ou reprise en attente pour ce personnage.
                }
                else if (payloadStr.Contains("type.ankama.com/jrh"))
                {
                    // Peleando, el mapa ya está puesto: mandarle el jss del mapa de superficie lo
                    // sacaría del combate.
                    //
                    // Y esto NO puede ser un continue. La lectura de la trama siguiente está al
                    // FINAL del cuerpo de este while, así que saltar a la condición se la salta:
                    // el payload sigue siendo el mismo, se vuelve a entrar por esta misma rama, y
                    // se vuelve a saltar. Para siempre, sin un solo await por medio, o sea girando
                    // a plena máquina y sin volver a leer un byte de ese cliente nunca más.
                    var here = GameState.IsInFight
                        ? null
                        : DatabaseManager.GetCharacterById(GameState.CharacterId);

                    // The client asks who is on the map. Without an answer it draws an empty map:
                    // no avatar, no NPCs, no monsters.
                    if (here != null)
                    {
                        // The green marks go out FIRST, before the actor list. That is not a style
                        // choice: in all 20 captures that load a map, iom comes before jss and
                        // never after -- empty ones and full ones alike, "iom (0)" then "jss
                        // (3589)", "iom (96)" then "jss (3895)". This server sent it after the
                        // actors were complete, and the client drew nothing, which is exactly what
                        // it looks like when the marks arrive for a map the client considers
                        // finished. Same frames, same contents, wrong side of the actor list.
                        //
                        // Nothing open survives a map change either: otherwise the X of the new
                        // map's zaap is taken by a conversation the player left behind.
                        NpcHandler.Forget();
                        WorkshopHandler.Forget();
                        Ajouts.Decouvertes.Decouvertes.SurCarte(GameState.CharacterId, GameState.MapId); // étape D1b-39 : zaap découvert en entrant sur sa carte
                        await Handlers.DreamHandler.OnMapLoadedAsync(stream);
                        await Managers.Quests.SendMarksAsync(stream, GameState.MapId);

                        byte[] actors = ConnectionProtocol.Push(Op.Jss,
                            ConnectionProtocol.BuildMapActors(GameState.MapId, here,
                                                              GameState.CellId, GameState.Orientation,
                                                              sessionAccountId));
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, actors);

                        // And straight behind it, the mark that says there are no more actors. In
                        // every capture that loads a map lva comes immediately after jss, and
                        // without it the client never counts the map as loaded: two seconds later
                        // it asks again with knm, kno and kny and goes round once more.
                        // Dentro del merkasako van además los muebles y los permisos, que en la
                        // captura salen entre el jss y el lva.
                        if (Managers.Merkasako.IsHavenBag(GameState.MapId))
                        {
                            await MerkasakoHandler.SendFurnitureAsync(stream);
                        }


                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                            ConnectionProtocol.BuildActorsComplete());

                        // Y lo que depende de haber llegado aquí: los objetivos que se cumplen
                        // pisando un mapa o una zona.
                        //
                        // AQUÍ y no en MapLoadHandler, que es donde estaba y no servía. El kkr que
                        // atiende aquel sólo llega en la carga inicial del mundo; andar de un mapa
                        // a otro no lo manda, y se ve en el registro: cuatro cambios de mapa
                        // seguidos —154011397, 154010885, 154010884, 154010883— y ni una llamada a
                        // las marcas, así que el NPC que sí tenía una misión que dar salía sin la
                        // exclamación encima. Este bloque, en cambio, es por donde pasan las cinco
                        // formas de llegar a un mapa, porque el cliente siempre pide los actores.
                        var mapaInfo = MapManager.GetMapInfo(GameState.MapId);
                        await Managers.Quests.OnMapEnteredAsync(stream, GameState.MapId,
                                                                mapaInfo?.SubAreaId ?? 0);

                        Console.WriteLine($"[Nœud de jeu] Acteurs de la carte {GameState.MapId} envoyés : " +
                                          $"{here.Name} sur la case {GameState.CellId}.");
                    }
                }
                else if (requete == RequeteClient.BlocCarte)
                {
                    // Le bloc qui contient jru a souvent déjà été envoyé dès lqc.
                    if (session.IsInWorld && await SendMapBlockOnceAsync(stream, hasSentMapBlock, Op.Kmr))
                        hasSentMapBlock = true;
                }
                else if (payloadStr.Contains(Op.Uri(Op.Lqc)))
                {
                    // lqc es el cliente diciendo que ya ha digerido el primer bloque. Aquí es donde
                    // toca darle el mapa.
                    //
                    // Antes esperábamos al primer kqo, que es el latido y llega cada cinco segundos:
                    // en el registro del cliente real pasaron 4,8 s entre elegir personaje y recibir
                    // el mapa. Ese hueco es el destello de Incarnam vacío antes del fundido a negro:
                    // el cliente ya está en el mundo, no sabe todavía en qué mapa, y mientras tanto
                    // enseña su escena por defecto, que es la de Incarnam. Por eso sonaba también su
                    // música en la pantalla de personajes.
                    Console.WriteLine("[Nœud de jeu] Le client a confirmé avec lqc.");
                    if (await SendMapBlockOnceAsync(stream, hasSentMapBlock, Op.Lqc)) hasSentMapBlock = true;
                }
                // ─── 3.6.10.10 world messages. The joi/jos/jpp branches further down belong to
                // an earlier version of the protocol and this client never sends them.
                else if (payloadStr.Contains(Op.Uri(Op.Jrw)))
                {
                    // Andar es el mismo mensaje dentro y fuera del combate. Peleando lo resuelve el
                    // manejador de combate, que además gasta puntos de movimiento; si cayera aquí,
                    // el personaje se movería por el tablero gratis y sin avisar a nadie.
                    //
                    // Va por HandleFightMessageAsync y no directo a WalkAsync: ese es el que coge
                    // el candado de la sesión. Llamando a WalkAsync a pelo, andar era lo ÚNICO del
                    // combate que se saltaba el candado, así que podía cruzarse con el reloj de
                    // turno —que también toca el combate y escribe en el socket— y dejar el estado
                    // a medias. Y de paso hacía inalcanzable la rama del jrw que ya existía dentro
                    // del manejador de combate.
                    if (GameState.IsInFight) await FightHandler.HandleFightMessageAsync(stream, payload, payloadStr);
                    else await WorldMoveHandler.ConfirmMovementAsync(stream, payload);
                }
                else if (payloadStr.Contains("type.ankama.com/jqi"))
                {
                    await WorldMoveHandler.AllowMapExitAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Jqk)))
                {
                    hasSentMapBlock = true;   // the map block belongs to entering the world, not to this
                    await WorldMoveHandler.ChangeMapAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kum)))
                {
                    await CharacteristicsHandler.SpendAsync(stream, payload);
                }
                else if (payloadStr.Contains("type.ankama.com/kuh"))
                {
                    await CharacteristicsHandler.ResetAsync(stream);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Iuk)))
                {
                    await EquipmentHandler.MoveAsync(stream, payload, sessionAccountId);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Ktm)))
                {
                    // Chat : commandes du staff, contrôle (muet, gel, flood, liens, mots), écho et
                    // diffusion, tout dans ChatHandler (étape DP-19).
                    await ChatHandler.HandleChannelMessageAsync(stream, payload, sessionAccountId);
                }
                // Los grupos. Se invita por nombre y se acepta por id de grupo, asi que cada uno
                // tiene su mensaje; ver Handlers.PartyHandler.
                else if (payloadStr.Contains(Op.Uri(Op.Ime)))
                {
                    await Handlers.PartyHandler.InviteAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Ijx)))
                {
                    await Handlers.PartyHandler.AcceptAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Iki)))
                {
                    await Handlers.PartyHandler.RefuseAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Inh)))
                {
                    await Handlers.PartyHandler.LeaveAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Ili)))
                {
                    await Handlers.PartyHandler.KickAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Ima)))
                {
                    await Handlers.PartyHandler.PromoteAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Ktb)))
                {
                    await Handlers.PrivateMessageHandler.WhisperAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jjg)))
                {
                    // Crear un gremio.
                    await Handlers.GuildHandler.CreateAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jho)))
                {
                    // Abandonar el gremio.
                    await Handlers.GuildHandler.LeaveAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jlx)))
                {
                    // La pestaña de candidaturas. Va delante del jml al abrir la ventana.
                    await Handlers.GuildHandler.ApplicationsAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jml)))
                {
                    // Abrir la ventana de gremio: pedir rangos, miembros y cabecera.
                    await Handlers.GuildHandler.OpenWindowAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jii)))
                {
                    // La pestaña de la ventana. Se contesta con lo mismo que al jml, porque el
                    // cliente NO siempre manda el jml: tras volver a entrar con un gremio ya hecho
                    // mandaba jlk y jii y se quedaba esperando, y la ventana salía negra. Con
                    // esto la ventana tiene su cabecera y sus miembros venga o no el jml.
                    await Handlers.GuildHandler.OpenWindowAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jiy)))
                {
                    // La ficha del anuario o las contribuciones que quedan, según la pestaña.
                    await Handlers.GuildHandler.TabAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jfp)))
                {
                    await Handlers.GuildHandler.BenefitsAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jcs)))
                {
                    await Handlers.GuildHandler.RanksAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jct)))
                {
                    await Handlers.GuildHandler.EditRankAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jck)))
                {
                    await Handlers.GuildHandler.SetRightsAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jcv)))
                {
                    await Handlers.GuildHandler.CreateRankAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jjj)))
                {
                    await Handlers.GuildHandler.NoteAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jim)))
                {
                    await Handlers.GuildHandler.LogAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jcc)))
                {
                    await Handlers.GuildHandler.SetProfileAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jjm)))
                {
                    await Handlers.GuildHandler.SearchAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jlt)))
                {
                    // Ver una candidatura.
                    await Handlers.GuildHandler.ApplicationDetailAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jjn)))
                {
                    // Aceptar una candidatura.
                    await Handlers.GuildHandler.AcceptApplicationAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jiz)))
                {
                    // Contestar a una invitación de gremio.
                    await Handlers.GuildHandler.AnswerInvitationAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jki)))
                {
                    // Abrir la tienda del gremio.
                    await Handlers.GuildHandler.OpenShopAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jkw)))
                {
                    // Comprar un oráculo.
                    await Handlers.GuildHandler.BuyOracleAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jky)))
                {
                    // Activarlo.
                    await Handlers.GuildHandler.ActivateOracleAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Jlb)))
                {
                    // Contribuir al gremio.
                    await Handlers.GuildHandler.ContributeAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Iyc)))
                {
                    // El boton de Suenos Infinitos del menu, y la tecla T: al Plano Astral.
                    await DreamHandler.ToAstralPlaneAsync(stream);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Ixf)))
                {
                    // Empezar un sueno, o descartar el que hubiera.
                    await DreamHandler.StartOrDiscardAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Iym)))
                {
                    // Buying at the fountain (inferred).
                    await DreamHandler.BuyAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Ixq)))
                {
                    // The loot table of the dream's room.
                    await DreamHandler.DropTableAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Kaz)))
                {
                    // Where a fight here would place everybody.
                    await DreamHandler.PositionsAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Izh)))
                {
                    // La tormenta astral.
                    await DreamHandler.AstralStormAsync(stream);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Iyx)))
                {
                    // Salir del sueno.
                    await DreamHandler.LeaveAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Iwo)))
                {
                    // Todos los elementos pasan por el mismo registro; él decide qué acción hay
                    // detrás sin mezclar datos entre mapas ni entre sockets.
                    await InteractiveActionHandler.UseAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Jbn)))
                {
                    // El botón del merkasako, y la tecla H.
                    hasSentMapBlock = true;
                    await MerkasakoHandler.EnterFromOutsideAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Jbl)))
                {
                    // Cambiarse de decorado dentro del merkasako.
                    hasSentMapBlock = true;
                    await MerkasakoHandler.ChangeThemeAsync(stream, payload);
                }
                else if (payloadStr.Contains("type.ankama.com/jbv"))
                {
                    // Abrir el menú de gestión, para colocar muebles.
                    await MerkasakoHandler.OpenEditorAsync(stream);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Jbg)))
                {
                    // Un trozo de la habitación. Se junta y se guarda al cerrar el menú.
                    MerkasakoHandler.CollectFurniture(payload);
                }
                else if (payloadStr.Contains("type.ankama.com/jbk")
                         || payloadStr.Contains("type.ankama.com/jav")
                         || payloadStr.Contains("type.ankama.com/jaw"))
                {
                    // Cerrar el menú de gestión. Los tres llegan seguidos al aceptar.
                    await MerkasakoHandler.CloseEditorAsync(stream);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kcr)))
                {
                    // Mover un objeto entre la bolsa y el cofre. The same kcr lays a stack on a
                    // commission's offer, on a workshop's bench, or on a magus table.
                    if (!await CommissionHandler.OfferAsync(stream, payload)
                        && !await WorkshopHandler.MoveAsync(stream, payload))
                        await ChestHandler.MoveAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kew)))
                {
                    // A recipe picked in the workshop's list.
                    await WorkshopHandler.SelectRecipeAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kdx)))
                {
                    // How many times to craft it.
                    await WorkshopHandler.CountAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kep)))
                {
                    // Ready: a commission's customer, or in a workshop the craft button.
                    if (!await CommissionHandler.ReadyAsync(stream, payload))
                        await WorkshopHandler.CraftAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kcj)))
                {
                    // A rune on the magus table.
                    await WorkshopHandler.RuneAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kbj)))
                {
                    // Break what is on the grinder.
                    await WorkshopHandler.BreakAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kbl)))
                {
                    // An invitation to a commission, from the magus or from the customer.
                    await CommissionHandler.InviteAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kgi)))
                {
                    // Accepting it.
                    await CommissionHandler.AcceptAsync(stream);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kgd)))
                {
                    // The magus moves one of the customer's stacks onto the table or back.
                    await CommissionHandler.MoveAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Irl)))
                {
                    // A job's settings as an artisan.
                    await ArtisanHandler.SettingsAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kef)))
                {
                    // In or out of the public artisans' list.
                    await ArtisanHandler.ToggleListingAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Isr)))
                {
                    // One job's artisans.
                    await ArtisanHandler.ListAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kee)))
                {
                    // Kamas in an exchange: a commission's payment.
                    await CommissionHandler.PaymentAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Itr)))
                {
                    // The client asks for its inventory again. Silenced until now; the real
                    // server answers ivx and hlm the twelve times it is captured.
                    await WorkshopHandler.InventoryAsync(stream);
                }
                else if (payloadStr.Contains("type.ankama.com/lyk"))
                {
                    // Abrir la ventana de apariencias.
                    await AppearanceHandler.OpenAsync(stream, sessionAccountId);
                }
                else if (payloadStr.Contains("type.ankama.com/lyy"))
                {
                    // El estado de esa ventana.
                    await AppearanceHandler.SendStateAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Lys)))
                {
                    // Ponerse una prenda; el hueco lo resuelve el servidor.
                    await AppearanceHandler.WearAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Lyf)))
                {
                    // Poner o quitar en un hueco concreto.
                    await AppearanceHandler.AssignAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Lxg)))
                {
                    // Enseñar u ocultar una prenda.
                    await AppearanceHandler.ToggleAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Lxw)))
                {
                    // El aura.
                    await AppearanceHandler.AuraAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Lze)))
                {
                    // Elegir título en la ventana de apariencia. Solo toca el borrador.
                    await WardrobeHandler.ChooseTitleAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Lwm)))
                {
                    // Elegir ornamento.
                    await WardrobeHandler.ChooseOrnamentAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Lxs)))
                {
                    // El botón Guardar de esa ventana.
                    await WardrobeHandler.SaveAsync(stream, payload, sessionAccountId);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Iuw)))
                {
                    // Destruir un objeto del inventario.
                    await DestroyItemHandler.DestroyAsync(stream, payload);
                }
                else if (payloadStr.Contains("type.ankama.com/kla"))
                {
                    // El botón de cerrar del diálogo. Va vacío y espera respuesta: khd si lo que
                    // está abierto es el cofre o la tienda de un NPC, kld si es la lista del zaap.
                    //
                    // El cliente manda el kla DOS veces seguidas al cerrar una tienda, con menos de
                    // un milisegundo entre medias, y el servidor real contesta un solo khd. Como el
                    // primero ya deja la tienda cerrada, el segundo cae en el zaap y se va con un
                    // kld que el cliente ignora, igual que hoy.
                    //
                    // Y LA CONVERSACIÓN, que faltaba aquí. Había una segunda rama para el kla más
                    // abajo, con NpcHandler.CloseAsync, y no se alcanzaba nunca: ésta la atrapa
                    // primero y se iba por el zaap, que manda el kld con la razón 10. La de cerrar
                    // una conversación es la 1 —98 de los kld capturados la llevan— y con la 10 el
                    // cliente deja la ventana puesta. Por eso la equis no cerraba nunca.
                    //
                    // Va DELANTE del zaap porque el zaap es el caso por defecto y no tiene guarda
                    // propia: con la conversación abierta, cualquier orden que deje el zaap antes
                    // se queda con la X que era del diálogo.
                    if (await CommissionHandler.CloseAsync()) { }
                    else if (WorkshopHandler.IsOpen) await WorkshopHandler.CloseAsync(stream);
                    else if (BinHandler.IsOpen) await BinHandler.CloseAsync(stream);
                    else if (ChestHandler.IsOpen) await ChestHandler.CloseAsync(stream);
                    else if (NpcHandler.IsShopOpen) await NpcHandler.CloseShopAsync(stream);
                    else if (NpcHandler.IsDialogueOpen) await NpcHandler.CloseAsync(stream, payload);
                    else await NpcHandler.FermerCroixSansRienAsync(stream);   // D1b-205
                }
                else if (payloadStr.Contains(Op.Uri(Op.Hjc)))
                {
                    // Ha elegido destino en la lista del zaap.
                    hasSentMapBlock = true;   // el bloque del mapa es de entrar al mundo, no de esto
                    await ZaapTravelHandler.TravelAsync(stream, payload);
                }
                else if (isAuthenticated && payloadStr.Contains(Op.Uri(Op.Hmt)))
                {
                    // Cambiar un hechizo por su variante. Antes caía en la lista de mensajes que
                    // se ignoran en silencio, que es por lo que elegir una variante no hacía nada.
                    await SpellHandler.HandleVariantAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Itz)))
                {
                    // Editing a slot of the shortcut bar. The server answers with the very same
                    // entry it was given, y además se apunta dónde quedó: si no, la barra se
                    // rehace igual en cada sesión y lo que el jugador coloque se pierde al salir.
                    //
                    //   itz: f2 { f2: hueco, f6 { f2: hechizo } }, f3: qué barra
                    byte[]? itz = ConnectionProtocol.ReadPayload(payload, Op.Itz);
                    if (itz != null)
                    {
                        RememberShortcut(itz);
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                            ConnectionProtocol.Push(Op.Ivk, itz));
                    }
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kqo)))
                {
                    // kqo is a heartbeat, not a request for the map. The client sends it every five
                    // seconds for as long as it is in the world and the real server answers it with
                    // kqy alone: twenty-four in a row, 5.000 ms apart, in the tutorial capture.
                    //
                    // Answering it with the map block is what made the client reload the world over
                    // and over: the block carries jru, and jru means "load this map". So the block
                    // goes out on the first kqo of the entry and the heartbeat gets its own answer
                    // from then on. The block already opens with a kqy of its own, which is why the
                    // first one is not answered twice.
                    // El lqc suele haberlo mandado ya, así que esto no hace nada; sigue aquí porque
                    // no todo lo que se conecta manda lqc —el cliente de pruebas, sin ir más lejos—
                    // y sin mapa no hay mundo.
                    if (await SendMapBlockOnceAsync(stream, hasSentMapBlock, "premier kqo"))
                    {
                        hasSentMapBlock = true;
                    }
                    else
                    {
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                            ConnectionProtocol.BuildHeartbeatAnswer());
                    }
                }
                else if (payloadStr.Contains(Op.Uri(Op.Loy)))
                {
                    Console.WriteLine("[Nœud de jeu] loy reçu du client (chargement du monde confirmé). Carte chargée. Envoi de lok et jdj...");
                    
                    // Send lok (SelectedServerData / Game State configuration)
                    byte[] lokBytes = NetworkEnvelope.ConvertHexStringToByteArray("1A-1E-0A-1C-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6C-6F-6B-12-05-10-01-18-CD-01");
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, lokBytes);
                    
                    // Send jdj (Server date / Maintenance synchronization)
                    byte[] jdjBytes = NetworkEnvelope.ConvertHexStringToByteArray("12-3A-12-2D-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6A-64-6A-12-16-12-14-32-30-32-36-2D-30-36-2D-33-30-54-30-35-3A-30-30-3A-30-30-5A-18-FF-FF-FF-FF-FF-FF-FF-FF-FF-01");
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, jdjBytes);
                    
                    Console.WriteLine("[Nœud de jeu] Paquets d'état lok et jdj envoyés.");
                }
                else if (payloadStr.Contains("type.ankama.com/kkn"))
                {
                    Console.WriteLine("[Nœud de jeu] kkn reçu du client. Envoi de la salve d'initialisation...");
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, TransitionPacketsBuilder.BuildKkpMessage());
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, TransitionPacketsBuilder.BuildKkmMessage());
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, TransitionPacketsBuilder.BuildKrbMessage());
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, TransitionPacketsBuilder.BuildIlcMessage());
                    
                    // Patch joh dynamically with character's map ID
                    byte[] patchedJoh = PatchJohPacket(TransitionPacketsBuilder.BuildJohMessage(), GameState.MapId);
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, patchedJoh);
                    
                    int subAreaId = 1;
                    try
                    {
                        var mapInfo = MapManager.GetMapInfo(GameState.MapId);
                        if (mapInfo != null)
                        {
                            subAreaId = mapInfo.SubAreaId;
                        }
                    }
                    catch { }
                    if (subAreaId == 444) subAreaId = 20663;

                    foreach (var lor in TransitionPacketsBuilder.BuildLorList())
                    {
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, lor);
                    }
                    
                    // Dynamically send character's real stats (kri)
                    byte[]? updatedKri = StatsHandler.BuildUpdatedKriPacket();
                    if (updatedKri != null)
                    {
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, updatedKri);
                    }
                    
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, TransitionPacketsBuilder.BuildHmdMessage());
                    
                    foreach (var itp in TransitionPacketsBuilder.BuildItpList())
                    {
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, itp);
                    }
                    Console.WriteLine("[Nœud de jeu] Salve d'initialisation envoyée.");
                }
                else if (payloadStr.Contains(Op.Uri(Op.Lpj)))
                {
                    Console.WriteLine("[Nœud de jeu] lpj reçu du client. Envoi de la réponse lpe...");
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, TransitionPacketsBuilder.BuildLpeMessage());
                }
                else if (payloadStr.Contains("type.ankama.com/hmv"))
                {
                    Console.WriteLine("[Nœud de jeu] hmv reçu du client. Envoi des listes officielles de canaux de chat hnk et kqm...");
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, TransitionPayloads.hnk);
                    
                    int subAreaId = 1;
                    try
                    {
                        var mapInfo = MapManager.GetMapInfo(GameState.MapId);
                        if (mapInfo != null)
                        {
                            subAreaId = mapInfo.SubAreaId;
                        }
                    }
                    catch { }

                    if (subAreaId == 444)
                    {
                        subAreaId = 20663;
                    }

                    foreach (var kqm in TransitionPayloads.kqmList)
                    {
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, kqm);
                    }
                }
                else if (payloadStr.Contains("type.ankama.com/ibt"))
                {
                    if (!hasSentIthBurst)
                    {
                        hasSentIthBurst = true;
                        Console.WriteLine("[Nœud de jeu] ibt reçu du client. Envoi de la dernière salve d'initialisation (ith, icg, klt, klp)...");
                        
                        int subAreaId = 1;
                        try
                        {
                            var mapInfo = MapManager.GetMapInfo(GameState.MapId);
                            if (mapInfo != null)
                            {
                                subAreaId = mapInfo.SubAreaId;
                            }
                        }
                        catch { }
                        if (subAreaId == 444) subAreaId = 20663;

                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, TransitionPacketsBuilder.BuildIcgMessage());
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, TransitionPacketsBuilder.BuildIcgMessage());
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, TransitionPacketsBuilder.BuildIcgMessage());
                        
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, TransitionPacketsBuilder.BuildIthMessage());
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, TransitionPacketsBuilder.BuildKltMessage());
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, TransitionPacketsBuilder.BuildKlpMessage());
                        Console.WriteLine("[Nœud de jeu] Dernière salve d'initialisation envoyée.");
                    }
                    else
                    {
                        Console.WriteLine("[Nœud de jeu] ibt reçu en double du client. Ignoré.");
                    }
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kkr)) || payloadStr.Contains(Op.Uri(Op.Jqf)) || payloadStr.Contains("type.ankama.com/igx"))
                {
                    await MapLoadHandler.HandleMapLoadRequest(stream, payload);
                }
                else if (payloadStr.Contains("type.ankama.com/joi"))
                {
                    // CAREFUL: this branch and the fight-message one (further down) both match 'joi'.
                    // Since this is an if/else-if chain, the first match wins. During a fight the
                    // movement must be resolved by FightHandler (it expands the path, spends MP and
                    // emits jud/joo/jvm/juc); if it fell through to here, the player teleported.
                    if (GameState.IsInFight)
                    {
                        await FightHandler.HandleFightMessageAsync(stream, payload, payloadStr);
                    }
                    else
                    {
                        await MapChangeHandler.HandleMovementRequest(stream, payload);
                    }
                }
                else if (payloadStr.Contains(Op.Uri(Op.Jos)))
                {
                    await MapChangeHandler.HandleMapChangeRequest(stream, payload);
                }
                else if (payloadStr.Contains("type.ankama.com/jpp"))
                {
                    await MapChangeHandler.HandleMovementConfirm(stream);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Isi)))
                {
                    await InventoryHandler.HandleItemMovementRequest(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Iov)))
                {
                    // Ha clicado un NPC: según la acción, se le abre la tienda o el diálogo.
                    await NpcHandler.InteractAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Ioy)))
                {
                    // Ha elegido una respuesta del diálogo.
                    await NpcHandler.ReplyAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kea)))
                {
                    // Comprarle algo al NPC que tiene la tienda abierta.
                    await NpcHandler.BuyAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Ieo)))
                {
                    // ¿Por qué paso va esta misión? Se contesta con el idu.
                    await QuestHandler.StepAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Idw)))
                {
                    // El cliente da un objetivo por cumplido. Es él quien lo sabe: los de texto
                    // libre piden pulsar algo de la interfaz y de eso aquí no se ve nada.
                    await QuestHandler.ObjectiveAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Iec)))
                {
                    // Pregunta por una misión suya, justo después de cogerla.
                    await QuestHandler.DetailAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Mga)))
                {
                    // Ha pulsado el botón de cobrar un logro. El -1 es «todos los que me debas».
                    await AchievementHandler.ClaimAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Krc)))
                {
                    await StatsHandler.HandleStatsUpgradeRequest(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Hqa)))
                {
                    // Atacar a un grupo de monstruos. Es lo que manda el cliente de verdad al
                    // lanzar un combate: lleva el id contextual del grupo.
                    await FightHandler.AttackAsync(stream, payload);
                }
                else if (payloadStr.Contains(Op.Uri(Op.Jzy)) || payloadStr.Contains(Op.Uri(Op.Kaq))
                         || payloadStr.Contains("type.ankama.com/jwz") || payloadStr.Contains("type.ankama.com/jxy")
                         || payloadStr.Contains(Op.Uri(Op.Jwh))
                         || payloadStr.Contains(Op.Uri(Op.Jwn))
                         || payloadStr.Contains(Op.Uri(Op.Jti))
                         || payloadStr.Contains(Op.Uri(Op.Kme))
                         || payloadStr.Contains(Op.Uri(Op.Hoy))
                         || payloadStr.Contains(Op.Uri(Op.Kwr)) || payloadStr.Contains(Op.Uri(Op.Kwj))
                         || payloadStr.Contains(Op.Uri(Op.Kwv)) || payloadStr.Contains(Op.Uri(Op.Kwi))
                         || payloadStr.Contains(Op.Uri(Op.Kwo)) || payloadStr.Contains(Op.Uri(Op.Kxb)))
                {
                    // Colocarse, declararse listo, las opciones del combate y los RETOS. Los demás
                    // que había aquí —jxx, jyk, jyz, jza, jwe, jrb, jub, jxw— o no existen en la
                    // 3.6.10.10 o los manda el servidor, no el cliente.
                    //
                    // Los seis de retos estaban atendidos dentro del manejador de combate pero no
                    // aquí, así que no llegaban: esta puerta es una lista cerrada. El sintoma era
                    // que el boton de aceptar el reto no hacia nada y que al empezar el combate
                    // salia un reto distinto de los dos ofrecidos, porque el kwv de elegir se
                    // perdia por el camino y el servidor acababa rellenando el hueco el solo.
                    await FightHandler.HandleFightMessageAsync(stream, payload, payloadStr);
                }
                else if (payloadStr.Contains("type.ankama.com/kqn"))
                {
                    await ChatHandler.HandleChatMessage(stream, payload, sessionAccountId);
                }
                else if (payloadStr.Contains("type.ankama.com/itn"))
                {
                    byte[] rawItt = NetworkEnvelope.ConvertHexStringToByteArray("22-22-08-FF-FF-FF-FF-FF-FF-FF-FF-FF-01-12-15-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-69-74-77");
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, rawItt);
                }
                else if (payloadStr.Contains("type.ankama.com/jte"))
                {
                    byte[] rawJtf = NetworkEnvelope.ConvertHexStringToByteArray("0A-1B-12-19-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6A-74-6F-12-02-10-01");
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, rawJtf);
                    Console.WriteLine("[Nœud de jeu] Réponse jtf envoyée");
                }
                else if (payloadStr.Contains(Op.Uri(Op.Kod)))
                {
                    Console.WriteLine("[Nœud de jeu] Demande de battement/ping reçue (kod) [3.6]");
                    byte[] rawKns = NetworkEnvelope.ConvertHexStringToByteArray("1A-1B-0A-19-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6B-6E-73-12-02-08-01");
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, rawKns);
                    Console.WriteLine("[Nœud de jeu] Réponse de battement/pong envoyée (kns)");
                }
                else
                {
                    // Clean and silence known client-side notification payloads that don't require responses
                    // (e.g. UI logs, almanax requests, heartbeats, recipes) to prevent console flooding.
                    string cleanPayload = payloadStr.Replace("?", "").Trim();
                    if (RequeteSansGestionnaireARelever(payload)
                        || cleanPayload.Contains(Op.Kmw) || cleanPayload.Contains("klw") || cleanPayload.Contains("knb") || 
                        cleanPayload.Contains("klo") || cleanPayload.Contains("kmt") || cleanPayload.Contains(Op.Jgv) || 
                        cleanPayload.Contains(Op.Jfc) || cleanPayload.Contains(Op.Kqk) || 
                        cleanPayload.Contains(Op.Itr) || cleanPayload.Contains(Op.Knc) || cleanPayload.Contains("kna") || 
                        cleanPayload.Contains(Op.Hmt) || cleanPayload.Contains("lxi") || cleanPayload.Contains(Op.Jqf) ||
                        // kmv comes with jrh on every map load and expects nothing back; hnn is the
                        // client saying which spell the pointer is on.
                        cleanPayload.Contains(Op.Kmv) || cleanPayload.Contains(Op.Hnn))
                    {
                        // Silenciado, pero no perdido. La lista de arriba son diecisiete opcodes
                        // escritos a mano hace tiempo para que la consola no se inundara, y no hay
                        // ninguna medida detras de que ninguno de ellos necesite respuesta: lo que
                        // hay es que un dia molestaban. Apuntarlos aparte permite volver a mirarlos
                        // sin volver a llenar la pantalla.
                        UnknownPackets.RecordFrame(payload, UnknownPackets.Kind.Silenced);
                    }
                    else
                    {
                        UnknownPackets.RecordFrame(payload, UnknownPackets.Kind.Unhandled);

                        // Never its content (étape D1b-123): an unknown message can carry a code or a
                        // credential. The shape is what one works from; paquetes.db keeps a masked sample.
                        Console.ForegroundColor = ConsoleColor.Cyan;
                        Console.WriteLine($"[Nœud de jeu] 🔍 PAQUET CLIENT NON GÉRÉ DÉTECTÉ : {UnknownPackets.Decrire(payload)}");
                        ReportSpellIds(payload);
                        Console.ResetColor();
                    }
                }

                // Too many impossible orders: the connection goes, the player can come back. It is
                // not a sanction (étape D1a-30). Returning closes it the same way a dead socket does.
                if (Securite.PaquetsImpossibles.ACouper(session)) return;

                payload = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(stream);
                if (payload == null) break;
                payloadStr = Encoding.UTF8.GetString(payload);
            }
        }

        internal enum RequeteClient
        {
            Autre,
            PlateauCombat,
            BlocCarte,
            IgnorerEtRelever,
        }

        internal static RequeteClient ClasserRequeteClient(byte[] frame, string texte)
        {
            // Le test texte évite de décoder les trames hors de cette liste. Seul le type
            // de la requête fait foi, même si son corps contient une autre URL de type.
            if (!texte.Contains(Op.Uri(Op.Ijm)) && !texte.Contains(Op.Uri(Op.Kmr))
                && !IgnoresExpres.Keys.Any(o => texte.Contains(Op.Uri(o))))
                return RequeteClient.Autre;

            var enveloppe = Envelope.Read(frame);
            // Le lecteur compte la descente jusqu'au parent du Any.
            if (enveloppe.Direction != FrameDirection.ClientRequest || enveloppe.Depth != 1)
                return RequeteClient.Autre;

            return enveloppe.Opcode switch
            {
                Op.Ijm => RequeteClient.PlateauCombat,
                Op.Kmr => RequeteClient.BlocCarte,
                // Rôle ou état à renvoyer non établi. Garder le relevé structuré sans
                // fabriquer de réponse ni alimenter les alertes du journal.
                { } o when IgnoresExpres.ContainsKey(o) => RequeteClient.IgnorerEtRelever,
                _ => RequeteClient.Autre,
            };
        }

        /// <summary>
        /// Les requêtes du client ignorées exprès, toujours, avant toute route (étapes D1b-163 et D1b-233u) :
        /// code -> pourquoi rien ne part. Relevées en silence (paquets.db), jamais une alerte du journal.
        /// Une raison « à mesurer » : la réponse du vrai serveur n'est pas connue, on n'en fabrique pas.
        /// </summary>
        internal static readonly IReadOnlyDictionary<string, string> IgnoresExpres =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [Op.Ivp] = "à mesurer : vide, envoyé par la boucle horaire du client (HourLoopUpdate) et à chaque combat ; aucune réponse vue dans les captures.",
                [Op.Lzh] = "à mesurer : vide, juste avant kmv et jrh à l'entrée sur une carte ; le vrai serveur répond lzl, dont le contenu n'est pas établi.",
                [Op.Krv] = "à mesurer : longue clé du client juste après la salve d'accueil ; l'émulateur ne la renvoie pas exprès (docs/opcodes.md).",
                [Op.Jew] = "à mesurer : vide, une fois à l'entrée dans le monde (demande d'un écran) ; rien n'en dépend, réponse inconnue.",
            };

        /// <summary>
        /// Les requêtes qui ont un gestionnaire seulement dans certains cas, ou aucun (étapes D1b-163b et
        /// D1b-233u) : quand rien ne les a prises, elles arrivent au repli et y sont ignorées exprès, pour ces raisons.
        /// </summary>
        internal static readonly IReadOnlyDictionary<string, string> IgnoresAuRepli =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [Op.Hom] = "à mesurer : vide, une fois à l'entrée dans le monde (avec knm et kno) ; réponse inconnue.",
                [Op.Hos] = "à mesurer : un texte et un entier, une fois à l'entrée dans le monde ; rôle inconnu.",
                [Op.Jha] = "à mesurer : un booléen, une fois à l'entrée dans le monde (module du client de jew, kpb, koc) ; rôle inconnu.",
                [Op.Lrd] = "à mesurer : vide, demande de rafraîchir la clé d'API web du client (boutique, services Ankama) ; rien de cela ici.",
                [Op.Kus] = "à mesurer : deux structures lcf, vu deux fois ; rôle inconnu.",
                [Op.Idt] = "bouton « Quitter le tutoriel » : traité par RoutesTutoriel dans le tutoriel ; hors du tutoriel il n'y a rien à quitter.",
                [ProtocoleTransfert.ToutDuSac] = "« tout transférer du sac » : traité banque ou échange ouvert ; sans fenêtre ouverte il n'y a rien à transférer.",
                [ProtocoleHdv.MiseEnVente] = "mise en vente : traitée HDV ouvert (RoutesHdv) ; sans HDV ouvert la demande n'a pas de cible.",
                [MarcheInterrompue.Message] = "arrêt en marchant : traité par RoutesMarche (sans condition) ; gardé ici si la table des routes est vide.",
            };

        internal static bool RequeteSansGestionnaireARelever(byte[] frame)
        {
            var enveloppe = Envelope.Read(frame);
            // Dans le repli de la boucle, les routes conditionnelles (transfert et vente)
            // et le gestionnaire de marche ont déjà eu la possibilité de prendre la requête.
            return enveloppe.Direction == FrameDirection.ClientRequest && enveloppe.Depth == 1
                && enveloppe.Opcode is { } o && IgnoresAuRepli.ContainsKey(o);
        }

        /// <summary>
        /// What follows a selection, whoever made it: the character's things are read from the
        /// database, the session enters the world, and blocks 1 and 2 go out. False when the
        /// character is not in the database, which closes the session.
        /// </summary>
        private static async Task<bool> EnterWorldAsync(NetworkStream stream)
        {
            // Block 1 of the world entry, replayed from the 3.6.10.10 capture with the identity
            // rebuilt from the database. The real server stops here and waits for the client to
            // confirm with lqc before sending anything else.
            var chosen = DatabaseManager.GetCharacterById(GameState.CharacterId);
            if (chosen == null)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"[Nœud de jeu] Le personnage {GameState.CharacterId} n'est pas dans la base.");
                Console.ResetColor();
                return false;
            }

            Managers.Equipment.LoadFrom(chosen.Id);
            Managers.SpellChoices.LoadFrom(chosen.Id);
            Managers.Quests.LoadFrom(chosen.Id);
            Managers.Achievements.LoadFrom(chosen.Id);
            SessionContext.State.ElementsUsed = DatabaseManager.LoadElementsUsed(chosen.Id);

            SessionContext.Current.EnterWorld();

            // Somebody going back into a fight is not on a roleplay map for anybody to see.
            if (!GameState.IsInFight)
            {
                await SessionRegistry.BroadcastToMapAsync(
                    SessionContext.State.MapId,
                    ConnectionProtocol.Push(Op.Jsn, ConnectionProtocol.BuildActorRefreshed(
                        chosen, SessionContext.State.CellId, SessionContext.State.Orientation,
                        SessionContext.Current.AccountId)),
                    SessionContext.Current.Id);
            }

            await WorldEntry.SendAfterCharacterAsync(stream, chosen);

            // Block 2 goes out straight after. In the capture the client asks for it with lqc,
            // and it does send that lqc here too, only later: it comes once the client has
            // digested block 1, by which time ours has already sent block 2. Waiting for it
            // would leave the client without the catalogues for no reason.
            await WorldEntry.SendAfterConfirmAsync(stream, chosen);
            await Managers.Achievements.SendListAsync(stream); // étape D1b-135 : la liste des succès (mft)
            Ajouts.Commun.Accroches.PublierEntree(SessionContext.Current); // étape D1b-02
            return true;
        }

        /// <summary>
        /// Manda el bloque del mapa, una sola vez por entrada al mundo.
        ///
        /// El bloque lleva un jru, y jru quiere decir "carga este mapa": mandarlo dos veces hace
        /// que el cliente recargue el mundo una y otra vez. Devuelve si lo ha mandado.
        /// </summary>
        private static async Task<bool> SendMapBlockOnceAsync(NetworkStream stream, bool alreadySent,
                                                              string reason)
        {
            if (alreadySent) return false;

            var character = DatabaseManager.GetCharacterById(GameState.CharacterId);
            if (character == null) return false;

            // El personaje y el mapa van en la traza a proposito: cuando dos clientes entran a la
            // vez, es lo primero que hay que mirar para saber si se han cruzado.
            Console.WriteLine($"[Nœud de jeu] Envoi du bloc de carte ({reason}) : " +
                              $"{GameState.CharacterName} sur la carte {GameState.MapId}.");
            await WorldEntry.SendMapAsync(stream, character, GameState.MapId,
                                          GameState.IsInFight ? FightHandler.FightOf(GameState.CharacterId) : null);

            // Y lo que uno tiene de adorno, que el servidor real manda una sola vez, aquí: los
            // títulos y ornamentos disponibles, y cuál lleva puesto.
            await WardrobeHandler.SendOwnedAsync(stream, SessionContext.Current.AccountId);

            // Y su diario de misiones, por lo mismo: el de la captura ya no viaja.
            await Managers.Quests.SendJournalAsync(stream);

            // Y la marca verde sobre quien tenga algo que ofrecer en este mapa.
            await Managers.Quests.SendMarksAsync(stream, GameState.MapId);
            return true;
        }

        /// <summary>
        /// Dice si un mensaje que no sabemos manejar lleva dentro el id de un hechizo que hace
        /// pareja con otro. El cambio de variante tiene que ser uno de estos, y así se identifica
        /// el mensaje la primera vez que alguien cambia una variante en vez de adivinarlo.
        /// </summary>
        private static void ReportSpellIds(byte[] payload)
        {
            if (!Managers.SpellTable.IsLoaded) return;

            var found = new List<string>();
            foreach (long value in AllVarInts(payload))
            {
                if (value <= 0 || value > int.MaxValue) continue;
                var pair = Managers.SpellTable.PairOf((int)value);
                if (pair != null) found.Add($"{value} (paire {pair.Id} : {pair.Base}/{pair.Variant})");
            }

            if (found.Count == 0) return;
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"  ⇒ contient des sorts en paire : {string.Join(", ", found)}");
            Console.WriteLine("     si ceci est apparu en changeant une variante, c'est le message qui la change.");
            Console.ResetColor();
        }

        /// <summary>Todos los números del mensaje, entrando en los submensajes que lo parezcan.</summary>
        private static IEnumerable<long> AllVarInts(byte[] message, int depth = 0)
        {
            if (depth > 6) yield break;

            List<ProtoField> fields;
            try { fields = new List<ProtoField>(ProtoMessage.Parse(message).Fields); }
            catch { yield break; }

            foreach (var field in fields)
            {
                if (field.WireType == 0) yield return field.VarIntValue;
                else if (field.WireType == 2 && field.BytesValue != null && field.BytesValue.Length > 0)
                {
                    foreach (long value in AllVarInts(field.BytesValue, depth + 1)) yield return value;
                }
            }
        }

        /// <summary>
        /// Apunta el hueco de la barra que el cliente acaba de mover.
        ///
        ///   itz: f2 { f2: hueco, f6 { f2: hechizo } }, f3: qué barra
        ///
        /// Leído de una captura real de arrastrar tres hechizos del panel a la barra: el cliente
        /// manda un itz por cada uno y el servidor devuelve el mismo contenido en un ivk. El hueco
        /// cero no viaja, como todo cero en proto3, y una entrada sin f6 es un hueco que se vacía.
        /// Guardarlo es lo que hace que la barra siga igual en la siguiente sesión.
        /// </summary>
        /// <summary>
        /// Lo que se hace al cerrarse la conexión de un jugador, por el puerto que sea (étape D1a-44).
        /// Había dos copias, la del 5555 (GameServerProxy, el camino real) y la del 5556, y a cada
        /// una le faltaba algo: al 5555 sacar de la arena antes de guardar y anular el encargo de
        /// artesano; al 5556 el grupo. Y las dos sólo sacaban del grupo si el personaje seguía en
        /// el mundo, que tras volver a la lista ya no es así: quedaba un miembro fantasma.
        /// </summary>
        internal static async Task CerrarSesionAsync(GameSession sesion, string quien)
        {
            if (sesion.IsInWorld)
            {
                try
                {
                    await SessionRegistry.BroadcastToMapAsync(
                        sesion.MapId,
                        ConnectionProtocol.BuildActorLeft(sesion.CharacterId),
                        sesion.Id);
                }
                catch { }
                sesion.LeaveWorld();
                using (SessionContext.Push(sesion))
                    Ajouts.Commun.Accroches.PublierSortie(sesion); // étape D1b-02
            }
            Ajouts.Commun.EtatModules.Oublier(sesion);

            if (sesion.State.CharacterId > 0)
            {
                try
                {
                    using (SessionContext.Push(sesion))
                        await Handlers.PartyHandler.DisconnectedAsync(sesion.State.CharacterId);
                }
                catch { }
            }

            // A commission half done ends for the one left behind too.
            try { await CommissionHandler.AbandonAsync(sesion); } catch { }
            try { await ArtisanHandler.LeftAsync(sesion); } catch { }

            if (sesion.State.CharacterId > 0)
            {
                try
                {
                    using (SessionContext.Push(sesion))
                    {
                        // Off the arena first. A client closed in the middle of a fight was being
                        // saved on the tactical map, and came back to it on the next login.
                        FightHandler.BackToRoleplayMap();
                    }
                    // La routine unique des sauvegardes de session (étape D1b-03).
                    DatabaseManager.SauvegarderPersonnage(sesion);
                    Console.WriteLine($"[{quien}] {sesion.State.CharacterName} sauvegardé en " +
                                      $"sortant : carte {sesion.State.MapId}, case {sesion.State.CellId}.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[{quien}] Sauvegarde impossible à la déconnexion : {ex.Message}");
                }
            }
        }

        /// <summary>Lo que manda el dado del nombre en la creación de personaje (C→S, vacío).</summary>
        internal const string PideNombre = "kwd";

        private static void RememberShortcut(byte[] itz)
        {
            try
            {
                int bar = 0;
                byte[]? shortcut = null;
                foreach (var field in ProtoMessage.Parse(itz).Fields)
                {
                    if (field.FieldNumber == 2 && field.WireType == 2) shortcut = field.BytesValue;
                    else if (field.FieldNumber == 3 && field.WireType == 0) bar = (int)field.VarIntValue;
                }

                if (shortcut == null) return;
                if (bar == 0)
                {
                    // La barra de objetos, que antes no se guardaba (étape D1a-44).
                    Managers.BarraDeObjetos.Guardar(SessionContext.State.CharacterId, shortcut);
                    return;
                }
                if (bar != ConnectionProtocol.SpellBar) return;

                int slot = 0, spellId = 0;
                foreach (var field in ProtoMessage.Parse(shortcut).Fields)
                {
                    if (field.FieldNumber == 2 && field.WireType == 0) slot = (int)field.VarIntValue;
                    else if (field.FieldNumber == 6 && field.WireType == 2)
                    {
                        foreach (var inner in ProtoMessage.Parse(field.BytesValue).Fields)
                        {
                            if (inner.FieldNumber == 2 && inner.WireType == 0)
                                spellId = (int)inner.VarIntValue;
                        }
                    }
                }

                // Placer, pas PutInBar : le sort remplacé, s'il n'est plus sur la barre, reste retiré (D1b-213).
                Managers.SpellChoices.Placer(slot, spellId);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Nœud de jeu] Lecture de l'itz impossible : {ex.Message}");
            }
        }

        /// <summary>
        /// Redeems the ticket the client presents in kqz and binds the session to an account,
        /// server and language. The ticket travels in field 2 of the message.
        /// </summary>
        private static bool HandleTicketPresentation(byte[] payload, ref long accountId, ref int serverId)
        {
            try
            {
                byte[]? kqz = ConnectionProtocol.ReadPayload(payload, Op.Kqz);
                if (kqz == null || kqz.Length == 0) return false;

                var msg = ProtoMessage.Parse(kqz);
                var ticketField = msg.Fields.FirstOrDefault(f => f.FieldNumber == 2 && f.WireType == 2);
                if (ticketField == null) return false;

                string ticket = Encoding.UTF8.GetString(ticketField.BytesValue);
                var session = SessionRegistry.Redeem(ticket);
                if (session == null) return false;

                accountId = session.AccountId;
                serverId = session.ServerId;
                // El idioma en el que está el juego de verdad, si lo dice (étape D1a-44). El del
                // ticket sale del registro del lanzamiento y, si ése no lo tenía o ya no estaba,
                // caía en «es»: las respuestas y los avisos del servidor salían en español con el
                // juego en francés.
                string idioma = IdiomaDelCliente(kqz) ?? session.Language;
                if (idioma != session.Language)
                    Console.WriteLine($"[Nœud de jeu] Langue du jeu : {idioma} (celle du lancement disait {session.Language}).");
                SessionContext.Current.BindAccount(accountId, serverId, idioma);
                return true;
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Nœud de jeu] Erreur à l'échange du ticket : {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// El idioma que el juego pone en el kqz (f3, dos letras: «es» en las seis capturas que lo
        /// llevan), o null si no viene o no es uno de los tres que el servidor sabe hablar.
        /// </summary>
        internal static string? IdiomaDelCliente(byte[] kqz)
        {
            try
            {
                var campo = ProtoMessage.Parse(kqz).Fields.FirstOrDefault(f => f.FieldNumber == 3 && f.WireType == 2);
                if (campo == null) return null;
                string codigo = Encoding.UTF8.GetString(campo.BytesValue).Trim().ToLowerInvariant();
                return codigo is "fr" or "en" or "es" ? codigo : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// Reply to the "go back" request: a session id and a one.
        /// </summary>
        /// <remarks>
        /// EL ID SE REGISTRA ANTES DE MANDARLO, y esto era lo que dejaba colgado «Cambiar de
        /// servidor».
        ///
        /// La forma estaba bien: el servidor real manda aquí un GUID CON GUIONES, 36 caracteres
        /// —«desde world a eleccion servidor.pcapng» abre con
        /// <c>kqr (40) 0a24 b00dae9b-e88d-4b5c-9110-e54f3ffaeb40 2001</c>— y nosotros mandábamos
        /// uno igual. Lo que faltaba es que el nuestro no lo conocía nadie después.
        ///
        /// Lo que hace el cliente con él está medido en el registro del jugador: cierra la
        /// conexión, abre otra, y presenta ESE MISMO id como su identidad. El último que mandamos
        /// fue b52b…16eb y es exactamente el que llegó de vuelta y rechazamos, con
        /// «The presented token does not match any account». Todos los tokens que este servidor
        /// acuñaba eran de 32 caracteres —Guid "N" o dieciséis bytes en hexadecimal— así que un
        /// id de 36 no podía coincidir con ninguno por definición.
        ///
        /// Registrarlo no abre nada: lo acuña el servidor, va por el socket ya autenticado de esa
        /// cuenta, y vale para lo mismo que el token de juego que ya se reparte.
        /// </remarks>
        private static byte[] BuildKqrPayload(long accountId)
        {
            string sessionId = Guid.NewGuid().ToString();

            if (accountId > 0)
            {
                ClientLaunchRegistry.RegisterToken(accountId, sessionId);
                // Astresang (étape D1b-04) : depuis le monde de test, l'id passe aussi par auth.db, car le
                // jeu revient à la liste par le serveur de connexion de l'officiel.
                Ajouts.Mondes.Mondes.RetourALaListe(accountId, sessionId);
                Console.WriteLine($"[Nœud de jeu] Retour arrière du compte {accountId} : on lui donne l'" +
                                  "id de session ; il sera reconnu à sa reconnexion.");
            }
            else
            {
                Console.WriteLine("[Nœud de jeu] Retour arrière sans compte identifié : l'id de session " +
                                  "n'est pas enregistré et la reconnexion sera refusée.");
            }

            return Pb.New()
                .Str(1, sessionId)
                .Var(4, 1)
                .Build();
        }

        // Aquí vivía PatchJpvEnteringPacket, que abría el jpv que salía hacia el cliente, buscaba
        // en él tres ids de personaje de las capturas con las que se arrancó el emulador, escritos
        // a mano, y los cambiaba por el del jugador. Uno de los tres es de los que el guardia de
        // RegressionGuardTests tiene prohibidos, así que ni se repiten aquí.
        //
        // No lo llamaba nadie: el jpv hace tiempo que se construye en MapLoadHandler con el id
        // bueno desde el principio, así que no había nada que parchear. Fuera, junto con los tres
        // números.

        private static byte[] PatchJohPacket(byte[] packetPayload, long mapId)
        {
            try
            {
                var rootMsg = ProtoMessage.Parse(packetPayload);
                var rootField = rootMsg.Fields.FirstOrDefault(f => f.FieldNumber == 3 && f.WireType == 2);
                if (rootField == null) return packetPayload;

                var wrapperMsg = ProtoMessage.Parse(rootField.BytesValue);
                var wrapperField = wrapperMsg.Fields.FirstOrDefault(f => f.FieldNumber == 1 && f.WireType == 2);
                if (wrapperField == null) return packetPayload;

                var anyMsg = ProtoMessage.Parse(wrapperField.BytesValue);
                var anyValueField = anyMsg.Fields.FirstOrDefault(f => f.FieldNumber == 2 && f.WireType == 2);
                if (anyValueField == null) return packetPayload;

                var johMsg = ProtoMessage.Parse(anyValueField.BytesValue);
                var mapIdField = johMsg.Fields.FirstOrDefault(f => f.FieldNumber == 2 && f.WireType == 0);
                if (mapIdField != null)
                {
                    mapIdField.VarIntValue = mapId;
                }
                else
                {
                    johMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = mapId });
                }

                anyValueField.BytesValue = johMsg.ToByteArray();
                wrapperField.BytesValue = anyMsg.ToByteArray();
                rootField.BytesValue = wrapperMsg.ToByteArray();

                return rootMsg.ToByteArray();
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[-] Erreur en corrigeant le paquet joh : {ex.Message}");
                return packetPayload;
            }
        }

    }
}
