using Astresang.Launcher;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Astresang.Protocol;

namespace Astresang.Server.Network
{
    /// <summary>
    /// Session tickets shared between the connection server and the game server.
    ///
    /// The client makes two separate connections: on the first one it authenticates and picks a
    /// server, and gets a ticket back; on the second one it presents that ticket to say who it is,
    /// which server it selected and which language it uses. Without this registry there is no way
    /// to know which account the second connection belongs to, and the character list would end up
    /// being the same one for everybody.
    ///
    /// The ticket is single-use and expires, so that it cannot work as a permanent key.
    /// </summary>
    public static class SessionRegistry
    {
        /// <summary>Grace period for the client to close one connection and open the next one.</summary>
        private static readonly TimeSpan Expiration = TimeSpan.FromMinutes(5);

        public sealed class Ticket
        {
            public string Value { get; init; } = "";
            public long AccountId { get; init; }
            public int ServerId { get; init; }
            public string Language { get; init; } = "fr";
            public DateTime Created { get; init; }
        }

        private static readonly ConcurrentDictionary<string, Ticket> _tickets
            = new ConcurrentDictionary<string, Ticket>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<Guid, GameSession> _sessions
            = new ConcurrentDictionary<Guid, GameSession>();

        public static int ConnectedCount => _sessions.Count;

        /// <summary>Les sessions de cette adresse qui n'ont pas encore présenté de ticket (étape D1b-141b).</summary>
        public static int SansTicketDepuis(string adresse)
            => _sessions.Values.Count(s => !s.IsAuthenticated && s.State.ClientIp == adresse);

        private static readonly object SessionGate = new object();

        public static bool Register(GameSession session)
        {
            lock (SessionGate)
            {
                // La capacidad del SERVIDOR, que no tiene nada que ver con cuántos clientes abre una
                // persona. Aquí ponía el tope del lanzador multicuenta -ocho- y por eso el servidor
                // entero rechazaba la novena conexión, viniera del ordenador que viniera.
                if (_sessions.Count >= Contract.ClientesEnTotal) return false;
                return _sessions.TryAdd(session.Id, session);
            }
        }

        /// <summary>Se va del servidor: se le quita también lo que dejó pendiente.</summary>
        /// <remarks>
        /// El desafío ofrecido y el sitio en la cola del koliseo sobreviven al socket porque viven
        /// en tablas estáticas. Sin esta limpieza, quien cierra el cliente esperando partida deja
        /// un hueco fantasma que el emparejamiento cuenta como jugador, y el desafío que ofreció
        /// bloquea al otro para siempre.
        /// </remarks>
        public static bool Unregister(GameSession session)
        {
            long yo = session.State.CharacterId;
            if (yo != 0)
            {
                Managers.Duels.ForgetThoseOf(yo);
                Managers.KoliseoQueue.Leave(yo);
            }
            return _sessions.TryRemove(session.Id, out _);
        }

        /// <summary>
        /// Si esta cuenta tiene ahora mismo una sesion de juego conectada.
        /// </summary>
        /// <remarks>
        /// La usa el barrido de lanzamientos para no soltarle la cuenta a alguien que esta
        /// jugando. Es la senal buena: mira lo que hay conectado AHORA, no si alguna vez lo
        /// estuvo. Cuidado con darle otro uso -esto dice "hay socket", no "esta en el mundo".
        /// </remarks>
        public static bool HasConnected(long accountId)
        {
            if (accountId <= 0) return false;

            foreach (var pair in _sessions)
            {
                if (pair.Value.AccountId == accountId) return true;
            }

            return false;
        }

        public static bool TryGet(Guid sessionId, out GameSession? session)
            => _sessions.TryGetValue(sessionId, out session);

        /// <summary>Every session with a character in the world, whatever the map.</summary>
        public static IReadOnlyList<GameSession> InWorld()
            => _sessions.Values.Where(s => s.IsInWorld && s.CharacterId != 0).ToList();

        public static GameSession? FindByCharacter(long characterId)
            => _sessions.Values.FirstOrDefault(s => s.CharacterId == characterId);

        /// <summary>
        /// El personaje conectado que se llama asi. Hace falta para los susurros: el cliente
        /// manda el NOMBRE, no el identificador.
        ///
        /// Se busca primero por el nombre exacto, sin distinguir mayusculas. Si no aparece, se
        /// vuelve a buscar sin la decoracion: los nombres de esta base son del tipo
        /// [#KEKA-BRON#], y quien escribe a mano pone "keka-bron" o "kekabron". Comparar solo
        /// letras y numeros evita que un susurro se pierda por un corchete.
        /// </summary>
        public static GameSession? FindByName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;

            var exacto = _sessions.Values.FirstOrDefault(
                s => string.Equals(s.State.CharacterName, name, StringComparison.OrdinalIgnoreCase));
            if (exacto != null) return exacto;

            // Astresang (étape DP-20) : le nom montré du staff porte sa marque (« [MJ] Nom ») ; qui répond à son
            // message privé écrit ce nom-là. Un nom de personnage ne peut pas commencer par un crochet.
            string sinMarca = Admin.StaffDuJeu.StaffEnJeu.SansMarque(name);
            if (sinMarca.Length > 0 && sinMarca != name) return FindByName(sinMarca);

            string buscado = Desnudo(name);
            if (buscado.Length == 0) return null;
            return _sessions.Values.FirstOrDefault(
                s => Desnudo(s.State.CharacterName) == buscado);
        }

        // ─── Astresang (étape DP-41) : ce que les joueurs voient hors de la carte ──────────────────────────

        /// <summary>
        /// Si cette session se montre dans ce que les joueurs voient hors de la carte (liste d'amis, membres de guilde en
        /// ligne, annuaire des artisans, invitation par le nom) : non pour un membre du staff invisible (DP-20).
        /// </summary>
        public static bool VueHorsCarte(GameSession? session)
            => session != null && !Admin.StaffDuJeu.StaffEnJeu.CacheHorsCarte(session.AccountId);

        /// <summary><see cref="FindByCharacter"/> pour ce qu'un joueur voit : un membre du staff invisible n'est pas en ligne.</summary>
        public static GameSession? FindByCharacterVisible(long characterId)
            => FindByCharacter(characterId) is { } s && VueHorsCarte(s) ? s : null;

        /// <summary><see cref="FindByName"/> pour ce qu'un joueur vise par le nom : un membre du staff invisible n'est pas là.</summary>
        public static GameSession? FindByNameVisible(string name)
            => FindByName(name) is { } s && VueHorsCarte(s) ? s : null;

        /// <summary>Solo las letras y los numeros, en minuscula: [#KEKA-BRON#] -> kekabron.</summary>
        private static string Desnudo(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            var limpio = new System.Text.StringBuilder(name.Length);
            foreach (char c in name)
            {
                if (char.IsLetterOrDigit(c)) limpio.Append(char.ToLowerInvariant(c));
            }
            return limpio.ToString();
        }

        /// <summary>Returns a stable snapshot; callers never enumerate a mutable registry.</summary>
        public static IReadOnlyList<GameSession> OnMap(long mapId)
            => _sessions.Values
                .Where(s => s.IsInWorld && s.MapId == mapId)
                .ToArray();

        /// <summary>
        /// Whether somebody standing on the map should hear what was sent to it.
        /// </summary>
        /// <remarks>
        /// Its own method because it is the whole of the rule and it is easy to write backwards.
        /// A null sender means "the map should hear this", which is right for anything the world
        /// itself says. A number means "only the people in that fight", where 0 is the crowd
        /// walking around outside -- and 0 has to work the same as any other value, or a fighter
        /// would be shouting at the passers-by.
        /// </remarks>
        public static bool Hears(long targetFightId, long? senderFightId)
            => !senderFightId.HasValue || targetFightId == senderFightId.Value;

        /// <summary>Sends one packet to every connected character on a map.</summary>
        /// <remarks>
        /// <paramref name="fightId"/> is how two fights standing on one map are told apart, and it
        /// matters because they genuinely do stand on one map: ResolveArenaMapId gives every
        /// roleplay map a single arena, so both groups end up with the same MapId. Passing the
        /// sender's fight -- 0 when they are not fighting -- keeps map chat inside the fight it was
        /// said in. Left out, nothing is filtered, which is right for anything the whole map should
        /// hear and wrong for anything said by a person.
        /// </remarks>
        /// <param name="pourTous">
        /// Astresang (étape DP-20) : vrai pour une ligne de chat, que toute la carte entend même dite par un membre
        /// du staff invisible (sa marque reste quand il parle). Faux : ce qui parle d'un acteur caché à certains
        /// (son arrivée, sa marche, son départ) ne leur est pas envoyé (<see cref="SansLesAveugles"/>).
        /// </param>
        public static async Task<int> BroadcastToMapAsync(long mapId, byte[] packet,
                                                           Guid? exceptSessionId = null,
                                                           long? fightId = null,
                                                           bool pourTous = false)
        {
            var targets = OnMap(mapId)
                .Where(s => !exceptSessionId.HasValue || s.Id != exceptSessionId.Value)
                .Where(s => Hears(s.State.FightId, fightId))
                .ToArray();
            if (!pourTous) targets = SansLesAveugles(targets, packet, exceptSessionId);

            var results = await Task.WhenAll(targets.Select(async target =>
            {
                try
                {
                    await target.SendAsync(packet);
                    return true;
                }
                catch (Exception ex)
                {
                    Unregister(target);
                    Program.LogDebug($"[Sessions] Échec de l'envoi à {target.Id} : {ex.Message}");
                    return false;
                }
            }));
            return results.Count(delivered => delivered);
        }

        /// <summary>
        /// Astresang (étape DP-20) : retire des destinataires ceux qui ne voient pas l'acteur dont parle le paquet.
        ///
        /// L'acteur, c'est celui qui agit : la session en cours (il marche, change d'apparence, arrive) ou celle qu'on
        /// exclut (il s'en va, il ferme le jeu). Le paquet « parle de lui » s'il porte son numéro de personnage, comme
        /// toutes les annonces d'acteur (<c>jsn</c>, <c>jsd</c>, la marche, <c>joo</c>). Ce qu'il fait apparaître
        /// d'autre (un groupe de monstres posé par commande, un percepteur) ne porte pas son numéro et part à tous.
        /// Rien ne change tant que personne n'est caché à personne : la règle « qui voit qui » du socle
        /// (<see cref="Astresang.Commun.Accroches.Voit"/>) dit oui pour tout le monde.
        /// </summary>
        internal static GameSession[] SansLesAveugles(GameSession[] cibles, byte[] paquet, Guid? auteur)
        {
            if (cibles.Length == 0) return cibles;
            GameSession? actuel = SessionContext.Actual;
            GameSession? exclu = auteur.HasValue && _sessions.TryGetValue(auteur.Value, out var e) ? e : null;
            foreach (var acteur in ReferenceEquals(actuel, exclu) ? new[] { actuel } : new[] { actuel, exclu })
            {
                if (acteur == null || acteur.CharacterId <= 0) continue;
                if (cibles.All(c => Ajouts.Commun.Accroches.Voit(c.CharacterId, acteur))) continue;
                if (!ParleDe(paquet, acteur.CharacterId)) continue;
                cibles = cibles.Where(c => Ajouts.Commun.Accroches.Voit(c.CharacterId, acteur)).ToArray();
            }
            return cibles;
        }

        /// <summary>Si le paquet porte ce numéro (en varint, comme protobuf l'écrit).</summary>
        internal static bool ParleDe(byte[] paquet, long numero)
        {
            if (paquet == null || numero <= 0) return false;
            Span<byte> v = stackalloc byte[10];
            int n = 0;
            ulong x = (ulong)numero;
            do
            {
                byte b = (byte)(x & 0x7F);
                x >>= 7;
                if (x != 0) b |= 0x80;
                v[n++] = b;
            } while (x != 0);
            return paquet.AsSpan().IndexOf(v[..n]) >= 0;
        }

        /// <summary>
        /// La mudanza de un personaje, contada a los dos mapas: al que deja, que se ha ido (jsd);
        /// al que llega, que ha llegado (jsn).
        ///
        /// Hacía falta UNA sola pieza porque los caminos por los que un personaje cambia de mapa
        /// son cuatro —el borde, el zaap, el .teleport y el mando de mapa— y cada uno avisaba a su
        /// manera: el del borde mandaba el jsd al mapa viejo y nada al nuevo; el del zaap no
        /// mandaba ninguno de los dos, sólo sacaba al personaje de su propia pantalla. De ahí lo
        /// que se veía jugando: quien llegaba por el zaap veía a los que ya estaban —su lista de
        /// actores se la trae entera— pero ellos a él no lo veían hasta recargar el mapa. Y al
        /// revés igual: quien se iba por el zaap se quedaba de fantasma en la pantalla del otro.
        ///
        /// El aviso de llegada es el mismo jsn que ya se manda al entrar al mundo, así que el
        /// cliente no distingue entre «acaba de conectarse» y «acaba de llegar»: dibuja al actor.
        ///
        /// Se llama DESPUÉS de mover el estado de la sesión al mapa nuevo, que es lo que decide a
        /// quién le llega cada cosa: el que se muda ya no está en el mapa viejo y sí en el nuevo,
        /// y en los dos casos se le excluye a él mismo, que de sus propios movimientos ya se
        /// entera por otro lado.
        /// </summary>
        public static async Task<(int seVa, int llega)> AnunciarMudanzaAsync(GameSession quien,
                                                                            long mapaQueDeja,
                                                                            int? porDonde = null)
        {
            if (quien == null || !quien.IsInWorld || quien.CharacterId <= 0) return (0, 0);

            int seVa = 0;
            if (mapaQueDeja > 0 && mapaQueDeja != quien.MapId)
            {
                seVa = await BroadcastToMapAsync(mapaQueDeja,
                    ConnectionProtocol.BuildActorLeft(quien.CharacterId, porDonde), quien.Id);
            }

            var ficha = DatabaseManager.GetCharacterById(quien.CharacterId);
            if (ficha == null) return (seVa, 0);

            int llega = await BroadcastToMapAsync(quien.MapId,
                ConnectionProtocol.Push(Op.Jsn, ConnectionProtocol.BuildActorRefreshed(
                    ficha, quien.State.CellId, quien.State.Orientation, quien.AccountId)),
                quien.Id);

            if (seVa > 0 || llega > 0)
            {
                Program.LogDebug($"[Déménagement] {ficha.Name} : {mapaQueDeja} -> {quien.MapId}. " +
                                 $"Prévenus : {seVa} qu'il quitte et {llega} qu'il retrouve.");
            }
            return (seVa, llega);
        }

        /// <summary>Creates a new ticket for a specific account, server and client language.</summary>
        /// <param name="ailleurs">
        /// Astresang (étape D1b-04) : le monde choisi tourne dans un autre processus (le monde de
        /// test). Le ticket va alors dans auth.db, que les deux mondes partagent, et PAS en mémoire :
        /// présenté ici, il ne ferait pas entrer dans ce monde-ci.
        /// </param>
        public static Ticket Issue(long accountId, int serverId, string language = "fr", bool ailleurs = false)
        {
            Purge();

            string normalized = (language ?? "").Trim().ToLowerInvariant() switch
            {
                "en" => "en",
                "es" => "es",
                _ => "fr",
            };

            var ticket = new Ticket
            {
                Value = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
                AccountId = accountId,
                ServerId = serverId,
                Language = normalized,
                Created = DateTime.UtcNow
            };
            if (ailleurs) Ajouts.Mondes.TicketsPartages.Deposer(ticket);
            else _tickets[ticket.Value] = ticket;
            return ticket;
        }

        /// <summary>
        /// Redeems a ticket. Returns null if it does not exist or if it has expired.
        /// It is consumed on use: a ticket is not good for two connections.
        /// </summary>
        public static Ticket? Redeem(string value)
        {
            Purge();
            if (string.IsNullOrWhiteSpace(value)) return null;
            // Pas en mémoire : dans le monde de test, un ticket donné par l'officiel (étape D1b-04),
            // pour ce monde-ci seulement. L'officiel ne lit jamais auth.db ici : rien ne lui y est destiné.
            if (!_tickets.TryRemove(value.Trim(), out var ticket))
                return Ajouts.Mondes.Mondes.EstMondeTest
                    ? Ajouts.Mondes.TicketsPartages.Prendre(value, Ajouts.Mondes.Mondes.IdDeCeMonde, Expiration)
                    : null;
            if (DateTime.UtcNow - ticket.Created > Expiration) return null;
            return ticket;
        }

        /// <summary>Regression guard: the second socket keeps the language chosen on the first.</summary>
        internal static void AssertLanguageFollowsTicket()
        {
            var issued = Issue(1, 1, "fr");
            var redeemed = Redeem(issued.Value);
            if (redeemed == null || redeemed.Language != "fr")
                throw new InvalidOperationException("The session ticket lost the client language.");
        }

        private static void Purge()
        {
            DateTime now = DateTime.UtcNow;
            foreach (var pair in _tickets)
            {
                if (now - pair.Value.Created > Expiration)
                {
                    _tickets.TryRemove(pair.Key, out _);
                }
            }
        }
    }
}
