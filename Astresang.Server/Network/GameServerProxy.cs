using Astresang.Core.Securite;
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher;

namespace Astresang.Server.Network
{
    /// <summary>
    /// Port 5555. Two different protocols come through it, and which one it is gets decided by
    /// the first frame of each connection:
    ///
    ///   - Connection server: bare messages. The client authenticates with the account token,
    ///     receives the server list, picks one and receives a ticket.
    ///   - Game server: messages wrapped in type.ankama.com. The client presents the ticket
    ///     (kqz) and from there the session carries on in GameNodeProxy, which answers with
    ///     the character list and then with the world entry, all over the same connection.
    ///
    /// The client opens a fresh connection for each phase, which is why one port serves both.
    /// </summary>
    public static class GameServerProxy
    {
        private static TcpListener? _tcpListener;
        private static bool _isRunning;
        public static bool IsRunning => _isRunning;
        private static CancellationTokenSource? _cts;

        public static void Start(int port)
        {
            if (_isRunning) return;
            _cts = new CancellationTokenSource();

            // Igual que en el Zaap: la bandera, después del bind. Si no, IsRunning miente.
            _tcpListener = new TcpListener(ServerBinding.TcpAddress, port);
            _tcpListener.Start();
            _isRunning = true;

            Console.WriteLine($"[+] Émulation du serveur de jeu sur le port TCP {port} (protocole binaire)");
            Console.WriteLine($"[+] Les journaux du serveur de jeu seront enregistrés dans {Paths.TrafficLog}");

            _ = Task.Run(async () =>
            {
                while (_isRunning && _tcpListener != null)
                {
                    try
                    {
                        var client = await _tcpListener.AcceptTcpClientAsync(_cts.Token);
                        _ = HandleGameClient(client);
                    }
                    catch (Exception ex)
                    {
                        if (!_isRunning) break;
                        Console.WriteLine($"[Erreur d'accueil du serveur de jeu] {ex.Message}");
                    }
                }
            });
        }

        public static void Stop()
        {
            if (!_isRunning) return;
            _isRunning = false;
            _cts?.Cancel();
            _tcpListener?.Stop();
            _tcpListener = null;
        }

        private static async Task HandleGameClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    Console.WriteLine($"[+] Client connecté au serveur de jeu ({MasquageJournal.Valeur(client.Client.RemoteEndPoint?.ToString())})");
                    var clientStream = client.GetStream();

                    // Étape D1b-141b (faille 33) : qui ne s'identifie pas dans le délai est coupé, sinon il
                    // garde sa place pour toujours. Le test change quand on sait à quelle phase on est.
                    Func<bool> identifiee = () => false;
                    using var veille = Securite.DelaiIdentification.Surveiller(
                        client.Client, () => identifiee(), $"Connexion de jeu {client.Client.RemoteEndPoint}");

                    byte[] firstPayload = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(clientStream);
                    if (firstPayload == null) return;

                    LogTraffic("C->S", firstPayload, firstPayload.Length);
                    string firstPayloadStr = Encoding.UTF8.GetString(firstPayload);

                    if (firstPayloadStr.Contains(ConnectionProtocol.UriPrefix))
                    {
                        // Game phase. It starts with kqz (the ticket) and carries on with
                        // character selection and world entry over this same connection.
                        Console.WriteLine($"[+] Protocole du nœud de jeu détecté sur le port {Instancia.Actual.PuertoJuego} !");
                        await HandleBoundGameSessionAsync(clientStream, firstPayload, firstPayloadStr,
                            session => identifiee = () => session.IsAuthenticated);
                    }
                    else
                    {
                        Console.WriteLine($"[+] Protocole du serveur de connexion détecté sur le port {Instancia.Actual.PuertoJuego} !");
                        await HandleConnectionServerSessionAsync(clientStream, firstPayload, () => identifiee = () => true);
                    }
                }
                catch (Exception e)
                {
                    Console.WriteLine($"[-] Connexion TCP de jeu fermée : {e.Message}");
                }
            }
        }

        /// <summary>
        /// Port 5555 is the route used by the real client for the game phase. It must create the
        /// same socket-owned GameSession as the dedicated GameNode listener. Previously it called
        /// the dispatcher directly, without a GameSession or SessionContext.Push; consequently
        /// every client fell back to SessionContext's single shared "Suelta" state. The last
        /// character loaded then became the identity/map/look seen while processing every socket.
        /// </summary>
        /// <summary>
        /// La direccion del otro extremo del socket, sin el puerto. Si no se puede leer se
        /// devuelve vacio: no saber la IP no es motivo para tirar la conexion.
        /// </summary>
        private static string RemoteIp(NetworkStream stream)
        {
            try
            {
                return TerminalTls.IpReelle((stream.Socket?.RemoteEndPoint) as System.Net.IPEndPoint);
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static async Task HandleBoundGameSessionAsync(NetworkStream stream,
                                                              byte[] firstPayload,
                                                              string firstPayloadStr,
                                                              Action<GameSession>? suivre = null)
        {
            var session = new GameSession(stream);
            suivre?.Invoke(session);
            if (!SessionRegistry.Register(session))
            {
                Console.WriteLine("[Serveur de jeu] Connexion de jeu refusée : la limite de 8 clients est atteinte.");
                return;
            }

            // De donde viene, para poder decirselo la proxima vez que entre.
            session.State.ClientIp = RemoteIp(stream);

            // Étape D1b-141b (faille 33) : pas plus de N connexions sans ticket d'une même adresse.
            if (Securite.DelaiIdentification.TropSansTicket(session.State.ClientIp,
                    SessionRegistry.SansTicketDepuis(session.State.ClientIp)))
            {
                SessionRegistry.Unregister(session);
                Console.WriteLine($"[Serveur de jeu] {session.State.ClientIp} : trop de connexions sans ticket, refusée.");
                return;
            }

            GameNodeProxy.SesionesVivas[session.Id] = session;
            Console.WriteLine($"[Serveur de jeu] Socket liée à la session {session.Id}.");

            try
            {
                using (SessionContext.Push(session))
                {
                    await GameNodeProxy.HandleGameNodeSessionAsync(
                        session, stream, firstPayload, firstPayloadStr);
                }
            }
            finally
            {
                // El mismo cierre que el del 5556 (étape D1a-44): grupo, arena, encargos, guardar.
                await GameNodeProxy.CerrarSesionAsync(session, "Serveur de jeu");

                GameNodeProxy.SesionesVivas.TryRemove(session.Id, out _);
                SessionRegistry.Unregister(session);
                Console.WriteLine($"[Serveur de jeu] Session {session.Id} libérée.");
            }
        }

        private static async Task HandleConnectionServerSessionAsync(NetworkStream clientStream, byte[] firstPayload,
                                                                       Action? identifie = null)
        {
            byte[] payload = firstPayload;

            // The account is resolved when the token is presented and remembered for the rest
            // of the connection, because the server-selection message no longer carries it.
            long accountId = 0;
            string lang = "0";

            while (_isRunning)
            {
                try
                {
                    var req = Astresang.Protocol.GameMessage.Parser.ParseFrom(payload);
                    if (req.Auth != null)
                    {
                        if (!string.IsNullOrEmpty(req.Auth.Lang)) lang = req.Auth.Lang;

                        if (req.Auth.Ticket != null)
                        {
                            accountId = ResolveAccount(req.Auth.Ticket.TokenData?.Token);
                            if (accountId <= 0)
                            {
                                Console.ForegroundColor = ConsoleColor.Red;
                                Console.WriteLine("[Serveur de connexion] Compte introuvable à partir du " +
                                                  "jeton. Fermeture de la connexion.");
                                Console.ResetColor();
                                return;
                            }

                            identifie?.Invoke();
                            byte[] accepted = BuildAuthenticationAccepted(accountId, lang);
                            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(clientStream, accepted);
                        }
                        else if (req.Auth.SelectedServer != null)
                        {
                            int selectedServerId = req.Auth.SelectedServer.ServerId;

                            if (accountId <= 0)
                            {
                                Console.WriteLine("[Serveur de connexion] Choix de serveur sans compte " +
                                                  "identifié. Fermeture de la connexion.");
                                return;
                            }

                            // Closed servers still show up in the list but do not accept players.
                            // We check it here as well, in case the client lets it through.
                            // Astresang (étape D1b-04) : deux mondes, leur état, et le monde de test
                            // réservé au staff et aux bêta-testeurs, même s'il est demandé à la main.
                            string? refus = Ajouts.Mondes.Mondes.Refus(accountId, selectedServerId);
                            if (refus != null)
                            {
                                Console.WriteLine($"[Serveur de connexion] Serveur {selectedServerId} refusé au compte " +
                                                  $"{accountId} : {refus}. Aucun ticket émis.");
                                return;
                            }

                            // The ticket is single-use and binds the next connection to this
                            // account and this server. Without it, the game session would have
                            // no idea who it is serving.
                            // THE LANGUAGE COMES FROM THE LAUNCH, NOT FROM THIS MESSAGE.
                            //
                            // `lang` here is whatever the client put in its authentication
                            // request, and it starts at the string "0": a session issued from it
                            // fell through the normaliser to Spanish every time, so the whole
                            // translation did nothing.
                            //
                            // The real code is two doors back. The launcher starts the client with
                            // --langCode and registers that in ClientLaunchRegistry, keyed by
                            // account, which is the same account we are issuing this ticket for.
                            // Measured in the nine authentication captures: the client does send
                            // its two-letter code, but in kqz field 3 -"es" in all six that carry
                            // it- and not in the field this proxy reads.
                            string idioma = ClientLaunchRegistry.TryGetByAccount(accountId, out var lanzamiento)
                                          && lanzamiento != null
                                ? lanzamiento.Language
                                : lang;

                            bool ailleurs = Ajouts.Mondes.Mondes.EstAilleurs(selectedServerId);
                            var ticket = SessionRegistry.Issue(accountId, selectedServerId, idioma, ailleurs);
                            var (hote, portMonde) = Ajouts.Mondes.Mondes.Adresse(selectedServerId);

                            byte[] response = ConnectionProtocol.BuildServerSelected(
                                lang, ticket.Value, hote, portMonde, portMonde);

                            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(clientStream, response);
                            Console.WriteLine($"[Serveur de connexion] Le compte {accountId} rejoint le serveur " +
                                              $"{selectedServerId}{(ailleurs ? " (monde de test, ticket dans auth.db)" : "")}. " +
                                              $"Ticket émis ; le client se reconnectera à {hote}:{portMonde}.");

                            // The client closes this connection and opens another one with the ticket.
                            return;
                        }
                    }
                }
                catch (Exception protoEx)
                {
                    Program.LogDebug($"[Serveur de connexion] Trame non reconnue : {protoEx.Message}");
                }

                payload = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(clientStream);
                if (payload == null) break;
                LogTraffic("C->S", payload, payload.Length);
            }
            Console.WriteLine("[-] Session du serveur de connexion fermée.");
        }

        /// <summary>
        /// Resolves the account from the game token the client presents. The token is issued by
        /// the launcher on login and stored on the account.
        /// </summary>
        private static long ResolveAccount(string? token)
        {
            if (!string.IsNullOrWhiteSpace(token))
            {
                long byToken = ClientLaunchRegistry.ResolveToken(token);
                if (byToken > 0)
                {
                    Console.WriteLine($"[Serveur de connexion] Jeton reconnu : compte {byToken}.");
                    return byToken;
                }
                // Astresang (étape D1b-04) : retour à la liste depuis le monde de test (id déposé dans auth.db).
                long retour = Ajouts.Mondes.Mondes.CompteDuRetour(token);
                if (retour > 0)
                {
                    ClientLaunchRegistry.RegisterToken(retour, token);
                    Console.WriteLine($"[Serveur de connexion] Retour du monde de test : compte {retour}.");
                    return retour;
                }
                Console.WriteLine("[Serveur de connexion] Le jeton présenté ne correspond à aucun compte.");
            }

            // Never fall back to another launcher's account: an unidentified socket is rejected.
            return 0;
        }

        /// <summary>
        /// Builds the authentication response from the servers in the database and the account's
        /// real characters, each one hanging off its own server.
        /// </summary>
        private static byte[] BuildAuthenticationAccepted(long accountId, string lang)
        {
            var account = DatabaseManager.GetAccountById(accountId);
            string nickname = account?.Nickname ?? "Astresang";

            // Astresang (étape D1b-04) : le monde de test, pour le staff et les bêta-testeurs seulement,
            // et l'état de chaque monde.
            var servers = Ajouts.Mondes.Mondes.Liste(accountId, DatabaseManager.GetServers());
            var characters = DatabaseManager.GetCharactersByAccountId(accountId);

            byte[] message = ConnectionProtocol.BuildAuthenticationAccepted(
                lang,
                accountId,
                nickname,
                BuildAccountTag(accountId),
                Subscription.EndDateFor(accountId),
                servers,
                characters,
                id => Ajouts.Mondes.Mondes.EtatAffiche(accountId, id));

            Console.WriteLine($"[Serveur de connexion] Compte {accountId} ({nickname}) : " +
                              $"{servers.Count} serveur(s), {characters.Count} personnage(s).");
            foreach (var server in servers)
            {
                int onThisServer = 0;
                foreach (var c in characters)
                {
                    if (c.ServerId == server.Id) onThisServer++;
                }
                Console.WriteLine($"    serveur {server.Id} ({server.Name}) : {onThisServer} personnage(s)");
            }

            return message;
        }

        /// <summary>
        /// Tag shown next to the nickname in the UI. It is derived from the account id so that
        /// it stays stable across sessions.
        /// </summary>
        private static string BuildAccountTag(long accountId) => (accountId % 10000).ToString("D4");

        /// <summary>
        /// Fin del abono: dentro de un año, contado desde ahora.
        /// </summary>
        /// <remarks>
        /// El formato ya se había arreglado una vez y el síntoma seguía ahí, y este comentario
        /// contaba media historia. La media buena: si el cliente NO PUEDE LEER esta fecha, trata la
        /// cuenta como si no tuviera abono, y una cuenta sin abono tiene UN SOLO hueco de personaje
        /// —de ahí el botón de crear apagado diciendo que ya está lleno, con un personaje—. Aquella
        /// vez el motivo era la Z; el servidor real manda desplazamiento numérico, 25 caracteres,
        /// "####-##-##T##:##:##+##:##".
        ///
        /// La otra media es el AÑO, que se quedó en 2099 y no se puede leer tampoco:
        ///
        ///   2026-09-06  de la captura real   1.788.645.600 s   cabe
        ///   2099-01-01  la nuestra           4.070.901.600 s   SE PASA
        ///   límite de un entero de 32 bits   2.147.483.647 s = 19 de enero de 2038
        ///
        /// O sea el efecto 2038 de toda la vida. Todas las fechas de abono de las capturas caen a
        /// unos ocho días vista, o son el centinela "1970-01-01T00:00Z" de la cuenta sin abono;
        /// ninguna se acerca a 2038.
        ///
        /// Un año desde ahora, y no una constante: está lejos de cualquier sesión, lejos del 2038
        /// y no hay que acordarse de tocarla. Se ha comprobado en nuestro propio registro que el
        /// número de huecos que mandamos NO es lo que apaga el botón —a las 10:50 salió con cien
        /// huecos y cero personajes y el cliente dejó crear uno; con uno ya creado sigue apagado
        /// tanto con cien como con cinco—, así que lo que decide es el abono.
        ///
        /// Queda una inferencia y se dice: que el 2099 no se pueda leer está medido, que ESO sea
        /// lo que apaga el botón no lo demuestra ninguna captura. Lo demuestra probarlo.
        /// </remarks>
        /// <remarks>
        /// Moved to <see cref="Subscription"/>: the launcher answers the same question over Thrift
        /// and the two have to agree. See that file for why the Z at the end of the launcher's copy
        /// mattered.
        /// </remarks>


        /// <summary>
        /// Una trama, en crudo, al registro de tráfico.
        ///
        /// Esto es lo que más veces se llama de todo el servidor: dos veces por trama, una por
        /// sentido. Y hacía lo más caro que se puede hacer por llamada —abrir el fichero,
        /// escribir, cerrarlo— más un Directory.Exists de propina, porque la ruta se resolvía
        /// entera cada vez. Ahora va por LogFile, que se queda con el manejador abierto.
        ///
        /// Se puede apagar del todo poniendo ASTRESANG_SIN_REGISTRO_DE_TRAFICO=1 en el entorno. Por
        /// omisión sigue encendido: es la herramienta con la que se saca el protocolo, y apagarla
        /// por sorpresa sería quitarle a alguien lo que estaba usando.
        /// </summary>
        private static readonly bool SeRegistraElTrafico =
            Environment.GetEnvironmentVariable("ASTRESANG_SIN_REGISTRO_DE_TRAFICO") != "1";

        /// <summary>El sentido con el que se apunta lo que manda el cliente ya en el juego.</summary>
        internal const string DelClienteEnJuego = "GAME_C->S";

        public static void LogTraffic(string direction, byte[] data, int length)
        {
            if (!SeRegistraElTrafico) return;

            // The session token goes past here in the clear, in both directions, and this file is
            // kept for as long as the disk allows. Scrub masks the 32 hex characters it is made of
            // and leaves every other byte alone -- see TrafficRedaction for why it is done on the
            // bytes rather than on the two strings below.
            byte[] shown = Diagnostics.TrafficRedaction.Scrub(data, length);
            // A client message nobody knows can carry a code too (étape D1b-123): its texts are masked.
            if (direction == DelClienteEnJuego) shown = Diagnostics.TrafficRedaction.MasquerSiInconnu(shown, length);

            string hex = BitConverter.ToString(shown, 0, length);
            string str = Encoding.UTF8.GetString(shown, 0, length).Replace("\r", "\\r").Replace("\n", "\\n");
            LogFile.Traffic.Write(
                $"[{DateTime.Now:HH:mm:ss.fff}] {direction} ({length} bytes)\nHex: {hex}\nStr: {str}\n" +
                "--------------------------------------------------\n");
        }
    }
}
