using Astresang.Launcher;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;

namespace Astresang.Server.Network
{
    /// <summary>
    /// Associates one launcher invocation with one account through Zaap and the connection server.
    /// Every lookup uses a client-owned value, so concurrent clients cannot overwrite one another.
    /// </summary>
    public static class ClientLaunchRegistry
    {
        /// <summary>
        /// Clientes que puede tener abiertos a la vez UNA misma dirección. Ocho, que es lo que cabe
        /// en un grupo de Dofus. NO es la capacidad del servidor: esa es Contract.ClientesEnTotal.
        /// </summary>
        public const int MaximumClients = Astresang.Launcher.Contract.ClientesPorIp;

        /// <summary>
        /// L'heure du registre (DP-38) : celle du système, sauf dans un test qui avance le temps pour prouver
        /// qu'un ticket de 60 s périmé est refusé. Propre au fil du test qui la pose (<see cref="AsyncLocal{T}"/>) :
        /// les autres tests, et les requêtes HTTP servies ailleurs, gardent l'heure du système. Jamais posée par le serveur.
        /// </summary>
        internal static readonly AsyncLocal<Func<DateTime>?> HorlogeDeTest = new();

        private static DateTime Horloge() => HorlogeDeTest.Value?.Invoke() ?? DateTime.UtcNow;

        public sealed class Launch
        {
            public int InstanceId { get; init; }
            public long AccountId { get; init; }
            public string Hash { get; init; } = "";
            public string LauncherToken { get; init; } = "";

            /// <summary>
            /// El idioma con el que arranca este cliente. Por defecto el del lanzador, que es
            /// español salvo que se cambie: aquí ponía "fr" a pelo.
            /// </summary>
            public string Language { get; init; } = "fr";

            /// <summary>Desde dónde se lanzó. Agrupa los clientes de una misma persona.</summary>
            public string Ip { get; init; } = "";

            /// <summary>
            /// L'empreinte du PC (étape DL-14) : celle que la session du launcher garde (<c>SessionLue.Appareil</c>,
            /// déjà passée au HMAC), posée au moment du ticket. Le code PIN la lit pour se souvenir de ce PC
            /// (<c>Comptes/Pin/PinEnJeu.cs</c>). Vide : ancien chemin du launcher, le PIN ne vaut que pour la connexion.
            /// Le monocompte compare aussi les PC par elle : « 1 compte en jeu par PC » [RF.11, DL-13].
            /// </summary>
            public string Appareil { get; init; } = "";
            public DateTime CreatedAtUtc { get; init; }

            /// <summary>
            /// La ultima vez que este lanzamiento dio senales de vida.
            /// </summary>
            /// <remarks>
            /// No es lo mismo que CreatedAtUtc y esa diferencia es todo el arreglo. Antes el
            /// barrido se saltaba cualquier lanzamiento que tuviera entrada en ByGameSession, y
            /// esa entrada la pone el handshake de Thrift y no la quita nadie: un cliente que se
            /// moria DESPUES del handshake -y con el lanzador cerrado tambien- dejaba la cuenta
            /// marcada como ocupada hasta reiniciar el servidor, y Register rechazaba todos los
            /// intentos siguientes con "cuenta-ya-abierta".
            ///
            /// Tener entrada ahi prueba que ALGUNA VEZ conecto, no que siga estando. Esto prueba
            /// lo segundo: se toca cada vez que alguien resuelve su sesion de juego, que es lo que
            /// hace un cliente vivo una y otra vez.
            /// </remarks>
            public DateTime LastSeenUtc { get; set; }

            /// <summary>
            /// Ticket de jeu (DP-15, décision B2) : le hash ne vaut qu'une fois, jusqu'à cette heure.
            /// Null pour l'ancien chemin du launcher, qui garde son comportement.
            /// </summary>
            public DateTime? TicketExpireUtc { get; init; }

            /// <summary>Le ticket a déjà servi : un deuxième <c>connect</c> avec le même hash est refusé.</summary>
            public bool TicketUtilise { get; set; }

            /// <summary>
            /// Connexions Zaap (Thrift) encore ouvertes par ce jeu (D1b-41). Le jeu garde la sienne
            /// tant qu'il tourne : tant qu'elle est ouverte, le lancement n'est jamais oublié, même
            /// après 5 min sans signe de vie (écran de choix du serveur, puis le chat qui demande son
            /// jeton : « ZaapError … Internal error » avant). Le système ferme la connexion quand le
            /// jeu se ferme ou plante : le balayage reprend alors la main.
            /// </summary>
            internal int connexionsZaap;
            public int ConnexionsZaap => Volatile.Read(ref connexionsZaap);
        }

        /// <summary>Une connexion Zaap vient d'ouvrir ce lancement (<c>connect</c> réussi).</summary>
        public static void ConnexionZaapOuverte(Launch launch)
        {
            Interlocked.Increment(ref launch.connexionsZaap);
            launch.LastSeenUtc = Horloge();
        }

        /// <summary>Cette connexion Zaap s'est fermée : le jeu est parti, ou il a rouvert une autre connexion.</summary>
        public static void ConnexionZaapFermee(Launch launch)
        {
            if (Interlocked.Decrement(ref launch.connexionsZaap) < 0)
                Interlocked.Exchange(ref launch.connexionsZaap, 0);
            launch.LastSeenUtc = Horloge();
        }

        private static readonly ConcurrentDictionary<string, Launch> ByHash =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, Launch> ByGameSession =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, long> Tokens =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<long, Launch> ByAccount = new();
        private static readonly object RegistrationGate = new();
        private static int _nextInstanceId;

        public static Launch Register(long accountId, string launcherToken, string hash, string language,
                                      string ip = "")
            => Register(accountId, launcherToken, hash, language, ip, null);

        /// <summary>
        /// Un lancement par ticket (DP-15) : le hash ne sert qu'une fois, dans le délai. Un ticket
        /// précédent de ce compte, périmé sans avoir servi, est oublié d'abord : sinon le joueur qui
        /// relance attendrait cinq minutes le nettoyage.
        /// </summary>
        public static Launch RegisterTicket(long accountId, string hash, string language, string ip, TimeSpan validite)
            => Register(accountId, "", hash, language, ip, Horloge() + validite);

        /// <summary>
        /// Un ticket avec le PC (DL-13) : <paramref name="controle"/> juge le nouveau lancement contre ceux qui sont déjà là
        /// (le monocompte), <b>dans le verrou</b> de l'inscription : deux tickets demandés en même temps ne passent pas tous
        /// les deux. Il rend l'exception à lever (le refus), ou null pour continuer. Les tickets d'autres comptes périmés sans
        /// avoir servi ne lui sont pas montrés : ils ne tiennent plus de place.
        /// </summary>
        public static Launch RegisterTicket(long accountId, string hash, string language, string ip, TimeSpan validite,
                                            string appareil, Func<IReadOnlyList<Launch>, Exception?>? controle)
            => Register(accountId, "", hash, language, ip, Horloge() + validite, appareil, controle);

        /// <summary>Le même ticket, avec l'empreinte du PC qui l'a demandé (DL-14 : le code PIN s'en souvient).</summary>
        public static Launch RegisterTicket(long accountId, string hash, string language, string ip, TimeSpan validite, string appareil)
            => Register(accountId, "", hash, language, ip, Horloge() + validite, appareil);

        private static Launch Register(long accountId, string launcherToken, string hash, string language,
                                       string ip, DateTime? ticketExpire, string appareil = "",
                                       Func<IReadOnlyList<Launch>, Exception?>? controle = null)
        {
            if (accountId <= 0) throw new ArgumentOutOfRangeException(nameof(accountId));
            if (string.IsNullOrWhiteSpace(hash)) throw new ArgumentException("A launch hash is required.", nameof(hash));

            string deDonde = string.IsNullOrWhiteSpace(ip) ? Contract.LocalIp : ip.Trim();

            lock (RegistrationGate)
            {
                if (ByAccount.TryGetValue(accountId, out var ancien) && ancien.TicketExpireUtc is DateTime fin
                    && !ancien.TicketUtilise && Horloge() >= fin)
                    Remove(ancien);

                // Los dos rechazos viajan como CÓDIGO, no como frase.
                //
                // Estaban en francés escrito a pelo; luego pasaron por el catálogo de textos del
                // lanzador, y eso dejaba a un trozo de servidor leyendo las preferencias de idioma
                // del usuario en %APPDATA%. Un servidor no traduce: dice qué ha pasado y quien
                // tenga una ventana delante decide en qué idioma se lo cuenta a la persona.
                if (ByAccount.ContainsKey(accountId))
                    throw new InvalidOperationException(Contract.MotivoCuentaYaAbierta);

                // El tope de ocho es POR DIRECCIÓN, no del servidor entero.
                //
                // Contaba ByAccount.Count, o sea todos los clientes de todo el mundo: con el
                // servidor en una máquina y los jugadores en otras, el noveno cliente del servidor
                // se rechazaba aunque fuera el primero de esa persona. El ocho viene del grupo de
                // Dofus y es de una persona, no del servidor.
                int suyos = 0;
                foreach (var otro in ByAccount.Values)
                {
                    if (string.Equals(otro.Ip, deDonde, StringComparison.OrdinalIgnoreCase)) suyos++;
                }
                if (suyos >= Contract.ClientesPorIp)
                    throw new InvalidOperationException(Contract.MotivoTopeDeClientes);

                // Le monocompte (DL-13) : jugé ici, dans le verrou, contre les lancements encore vivants.
                if (controle != null)
                {
                    var ahora = Horloge();
                    var vivos = new List<Launch>();
                    foreach (var otro in ByAccount.Values)
                        if (!(otro.TicketExpireUtc is DateTime f && !otro.TicketUtilise && ahora >= f)) vivos.Add(otro);
                    if (controle(vivos) is { } rechazo) throw rechazo;
                }

                var launch = new Launch
                {
                    InstanceId = Interlocked.Increment(ref _nextInstanceId),
                    AccountId = accountId,
                    Hash = hash,
                    LauncherToken = launcherToken ?? "",
                    Language = string.IsNullOrWhiteSpace(language) ? "fr" : language,
                    Ip = deDonde,
                    CreatedAtUtc = Horloge(),
                    LastSeenUtc = Horloge(),
                    TicketExpireUtc = ticketExpire,
                    Appareil = appareil?.Trim() ?? "",
                };
                ByHash[hash] = launch;
                ByAccount[accountId] = launch;
                RegisterToken(accountId, launcherToken);
                return launch;
            }
        }

        public static bool TryConnect(int instanceId, string hash, out string gameSession)
        {
            gameSession = "";
            if (string.IsNullOrWhiteSpace(hash) || !ByHash.TryGetValue(hash, out var launch)) return false;
            if (launch.InstanceId != instanceId) return false;
            if (launch.TicketExpireUtc is DateTime fin)
            {
                lock (launch)
                {
                    // Usage unique et délai (B2) : un ticket périmé libère le compte, un ticket déjà servi est refusé.
                    if (launch.TicketUtilise) return false;
                    if (Horloge() >= fin)
                    {
                        Remove(launch);
                        Console.WriteLine($"[Lancements] Ticket du compte {launch.AccountId} expiré : refusé.");
                        return false;
                    }
                    launch.TicketUtilise = true;
                }
            }

            gameSession = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            ByGameSession[gameSession] = launch;
            launch.LastSeenUtc = Horloge();
            return true;
        }

        public static bool TryGetByGameSession(string gameSession, out Launch? launch)
        {
            if (string.IsNullOrWhiteSpace(gameSession))
            {
                launch = null;
                return false;
            }
            if (!ByGameSession.TryGetValue(gameSession, out launch)) return false;

            // Senal de vida. Un cliente vivo pasa por aqui una y otra vez -cada vez que hay que
            // resolver de quien es esta sesion-, y uno muerto no vuelve nunca.
            if (launch != null) launch.LastSeenUtc = Horloge();
            return true;
        }

        public static void RegisterToken(long accountId, string? token)
        {
            if (accountId > 0 && !string.IsNullOrWhiteSpace(token)) Tokens[token] = accountId;
        }

        /// <summary>« Déconnecter partout » : plus aucun jeton en mémoire pour ce compte (DP-07).</summary>
        public static void OublierCompte(long accountId)
        {
            foreach (var pair in Tokens)
                if (pair.Value == accountId) Tokens.TryRemove(pair.Key, out _);
            if (ByAccount.TryGetValue(accountId, out var launch)) Remove(launch);
        }

        public static long ResolveToken(string? token)
        {
            if (string.IsNullOrWhiteSpace(token)) return 0;
            if (Tokens.TryGetValue(token, out long accountId)) return accountId;

            // La sesión del lanzador primero: el token de juego se lo rota el cliente cada vez que
            // arranca, así que el que el lanzador guardó de la vez anterior sólo sigue estando en
            // su columna.
            long suya = DatabaseManager.GetAccountIdByLauncherToken(token);
            if (suya != 0) return suya;

            long juego = DatabaseManager.GetAccountIdByToken(token);
            if (juego != 0) return juego;

            // Se dice CUÁL se ha presentado y dónde se ha buscado, porque «no coincide con ninguna
            // cuenta» a secas no distingue las tres razones por las que puede pasar —que el token
            // sea de otro arranque, que la columna se haya sobrescrito, o que el cliente esté
            // mandando otra cosa— y sin distinguirlas no hay por dónde tirar. Enmascarado: es una
            // credencial viva y el registro se queda en disco.
            Console.WriteLine($"[Lancements] Jeton {Censura.Valor(token)} inconnu : il n'est ni parmi " +
                              $"les {Tokens.Count} de ce démarrage, ni dans LauncherToken, ni dans GameToken.");
            return 0;
        }

        /// <summary>
        /// The launch this account is running, if it still has one.
        /// </summary>
        /// <remarks>
        /// Added for the language: the launcher is the only party that knows which --langCode the
        /// client was started with, and it puts it here. Everything downstream that wants to answer
        /// a player in their own language has to come through this, because the authentication
        /// request does not carry it.
        /// </remarks>
        public static bool TryGetByAccount(long accountId, out Launch? launch)
            => ByAccount.TryGetValue(accountId, out launch);

        public static bool IsActive(long accountId) => ByAccount.ContainsKey(accountId);
        public static int ActiveCount => ByAccount.Count;

        public static void Remove(Launch launch)
        {
            ByHash.TryRemove(launch.Hash, out _);
            ByAccount.TryRemove(launch.AccountId, out _);
            foreach (var pair in ByGameSession)
            {
                if (ReferenceEquals(pair.Value, launch)) ByGameSession.TryRemove(pair.Key, out _);
            }
        }

        /// <summary>
        /// Olvida todos los lanzamientos. Del banco de pruebas: en el servidor nadie debe llamarla,
        /// porque le soltaria la cuenta a todo el que este jugando.
        /// </summary>
        internal static void ForgetEverything()
        {
            ByHash.Clear();
            ByAccount.Clear();
            ByGameSession.Clear();
            Tokens.Clear();
        }

        /// <summary>
        /// Quita el lanzamiento de una cuenta sin tener el objeto delante.
        ///
        /// Hace falta desde que el lanzador es otro proceso: el que ve morir el proceso del cliente
        /// es él, y por el cable sólo puede mandar el número de la cuenta.
        /// </summary>
        public static void RemoveByAccount(long accountId)
        {
            if (ByAccount.TryGetValue(accountId, out var launch)) Remove(launch);
        }

        /// <summary>Las cuentas que tienen un cliente abierto ahora mismo.</summary>
        public static IReadOnlyCollection<long> ActiveAccounts => ByAccount.Keys.ToArray();

        /// <summary>
        /// Suelta los lanzamientos que se quedaron colgados: los que se registraron hace rato y
        /// nunca llegaron a conectar al servidor de juego.
        ///
        /// Sin esto, un cliente que arranca y muere antes de llegar al 5555 —o un lanzador que se
        /// cierra en mal momento— deja la cuenta marcada como ocupada para siempre, y Register la
        /// rechaza cada vez. El CreatedAtUtc llevaba puesto desde el principio y no lo leía nadie.
        /// </summary>
        public static int SoltarLosCaducados(TimeSpan cuanto)
        {
            int soltados = 0;
            var ahora = Horloge();
            foreach (var pair in ByAccount)
            {
                var launch = pair.Value;

                // Desde la ultima senal, no desde que se anoto. El de antes era "si tiene entrada
                // en ByGameSession no se toca", y esa entrada la pone el handshake y no la quita
                // nadie: un cliente que se moria despues del handshake dejaba la cuenta ocupada
                // hasta reiniciar el servidor.
                //
                // Y NO se suelta al cerrarse un socket, que es la otra forma de arreglar esto y
                // abre dos agujeros: volver a la pantalla de personajes cierra el socket de juego
                // -es la flecha de atras, no salir- asi que soltar ahi permite relanzar la misma
                // cuenta con el cliente anterior todavia vivo, tantas veces como se quiera, y de
                // paso el recuento por IP nunca pasa de uno y el tope de ocho deja de existir.
                var visto = launch.LastSeenUtc == default ? launch.CreatedAtUtc : launch.LastSeenUtc;
                if (ahora - visto < cuanto) continue;

                // Y la senal que de verdad zanja: hay un socket de esa cuenta conectado ahora
                // mismo. Hace falta ADEMAS de la marca de tiempo porque un jugador quieto puede
                // pasarse los cinco minutos sin que nadie resuelva su sesion, y soltarle el
                // lanzamiento le dejaria la cuenta libre para que la abriera otro cliente con el
                // suyo todavia jugando.
                if (SessionRegistry.HasConnected(launch.AccountId)) continue;

                // Le jeu tient encore sa connexion Zaap : il est ouvert, même s'il ne dit rien
                // (écran de choix du serveur). On garde le lancement tant que le jeu est là (D1b-41).
                if (launch.ConnexionsZaap > 0) continue;

                Remove(launch);
                soltados++;
                Console.WriteLine($"[Lancements] Le compte {launch.AccountId} est depuis " +
                                  $"{(ahora - visto).TotalMinutes:0} min sans signe de vie. Il est libéré.");
            }
            return soltados;
        }

        /// <summary>Regression guard for the exact failure mode of the old active-account field.</summary>
        internal static void AssertTwoClientsAreIsolated()
        {
            string hashA = Guid.NewGuid().ToString("N");
            string hashB = Guid.NewGuid().ToString("N");
            var launchA = Register(101, "", hashA, "fr");
            var launchB = Register(202, "", hashB, "en");
            try
            {
                if (!TryConnect(launchA.InstanceId, hashA, out string sessionA) ||
                    !TryConnect(launchB.InstanceId, hashB, out string sessionB) ||
                    sessionA == sessionB ||
                    !TryGetByGameSession(sessionA, out var resolvedA) || resolvedA?.AccountId != 101 ||
                    !TryGetByGameSession(sessionB, out var resolvedB) || resolvedB?.AccountId != 202 ||
                    TryConnect(launchA.InstanceId, hashB, out _))
                {
                    throw new InvalidOperationException("Multi-account launch sessions are not isolated.");
                }
            }
            finally
            {
                Remove(launchA);
                Remove(launchB);
            }
        }

        internal static void AssertEightClientLimit()
        {
            var launches = new List<Launch>();
            try
            {
                // Los ocho desde la MISMA direccion, que es lo que agrupa a una persona.
                const string mismaCasa = "10.0.0.7";
                for (int i = 0; i < Contract.ClientesPorIp; i++)
                    launches.Add(Register(1000 + i, "", Guid.NewGuid().ToString("N"), "fr", mismaCasa));

                bool rejected = false;
                try { Register(9999, "", Guid.NewGuid().ToString("N"), "fr", mismaCasa); }
                catch (InvalidOperationException) { rejected = true; }
                if (!rejected) throw new InvalidOperationException("The ninth game client was not rejected.");

                // Pero desde OTRA direccion si entra: el tope es de una persona, no del servidor.
                // Cuando eran la misma constante, este noveno cliente se rechazaba tambien, y con
                // el servidor en otra maquina eso dejaba el mundo en ocho jugadores como mucho.
                var deFuera = Register(8888, "", Guid.NewGuid().ToString("N"), "fr", "10.0.0.99");
                launches.Add(deFuera);
            }
            finally
            {
                foreach (var launch in launches) Remove(launch);
            }
        }
    }
}
