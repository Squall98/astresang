using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Google.Protobuf;
using Astresang.Server.Admin.ChatDuJeu;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Handles all chat message logic:
    /// - Receiving chat messages (kqn) from the client
    /// - Building and sending chat broadcast packets (kqp)
    /// </summary>
    public static class ChatHandler
    {
        public static async Task HandleChatMessage(NetworkStream stream, byte[] payload,
                                                   long accountId = 0)
        {
            Console.WriteLine("[Nœud de jeu] Reçu un message de chat (kqn)");
            byte[]? inner   = NetworkEnvelope.ExtractMessagePayload(payload, "type.ankama.com/kqn");
            string? msgText = ExtractStringField(inner, 3);

            if (!string.IsNullOrEmpty(msgText))
            {
                // Un comando NO se publica: se atiende y ahí se acaba, sin eco. Si se dejara caer
                // al eco, un ".kamas 10000" saldría escrito en la pestaña donde se escribió y lo
                // vería todo el mundo. Solo se traga los que existen; una línea que empiece por
                // punto y no sea ninguno sigue su camino como cualquier otra.
                if (await CommandHandler.TryHandleAsync(stream, msgText, channel: 0, accountId: accountId))
                {
                    return;
                }

                // Muet, gelé, flood, lien, mot interdit (étape DP-19) : la ligne ne part pas, ou masquée.
                var verdict = await ExaminerAsync(stream, accountId, msgText, CanauxChat.General);
                if (!verdict.Passe) return;
                msgText = verdict.Texte;
                // Étape D1b-288 : un personnage transformé (effet 146) parle autrement.
                msgText = Ajouts.Transformations.ServiceTransformations.Paroles(GameState.CharacterId, msgText);

                Console.WriteLine($"[Chat] {GameState.CharacterName} : {msgText}");
                // La marque du staff (« [MJ] ») devant son nom, posée par le serveur (étape DP-20).
                byte[] echoPacket = BuildChatBroadcastPacket(msgText,
                    Admin.StaffDuJeu.StaffEnJeu.NomQuiParle(accountId, GameState.CharacterName), channel: 0);
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, echoPacket);

                // Y a los demás, que de eso va un chat.
                //
                // Esto sólo se hacía eco: el mensaje volvía a quien lo escribía y ahí se acababa,
                // así que dos jugadores en el mismo mapa hablaban cada uno con su propia pantalla.
                // Se llamaba «broadcast» sin serlo, de cuando el servidor atendía a uno solo.
                //
                // El canal general de Dofus es el del MAPA: lo oye quien está delante, no el
                // servidor entero. El paquete es el mismo para todos —lleva dentro el id y el
                // nombre de quien habla—, así que se manda tal cual.
                // Con el combate de quien habla: dos peleas en el mismo mapa comparten arena -una
                // por mapa de superficie, que es como sale de los datos del juego- asi que sin esto
                // el canal del mapa cruzaba las dos y cada grupo leia al otro.
                int oidos = await SessionRegistry.BroadcastToMapAsync(
                    SessionContext.State.MapId, echoPacket, SessionContext.Current.Id,
                    SessionContext.State.FightId, pourTous: true);
                Console.WriteLine($"[Chat] Distribué à {oidos} autre(s) joueur(s) sur la carte " +
                                  $"{SessionContext.State.MapId}.");
            }
        }

        /// <summary>
        /// Une ligne de canal (<c>ktm { f2 texte, f3 canal }</c>), le chat de tous les jours. Avant
        /// l'étape DP-19, ce code vivait dans <c>GameNodeProxy</c> ; il est ici pour qu'une ligne passe
        /// par un seul endroit : les commandes du staff d'abord (jamais publiées), puis le contrôle du
        /// chat (<see cref="ServiceChat"/>), puis l'écho et la diffusion.
        ///
        /// Qui entend quoi : le canal général (0) est celui de la CARTE, dans le combat de celui qui
        /// parle (étape D1a-44 : deux combats partagent l'arène) ; les canaux du serveur entier
        /// (réglage <c>chat.canaux_serveur</c>, au départ 5 commerce et 6 recrutement) vont à tous
        /// les personnages en jeu ; équipe, guilde et groupe vont à leurs membres en jeu (étape D1b-30,
        /// <c>Astresang/Canaux/CanauxDuJeu</c>) ; les autres ne reviennent qu'à celui qui parle.
        /// </summary>
        public static async Task HandleChannelMessageAsync(NetworkStream stream, byte[] payload, long accountId)
        {
            byte[]? ktm = ConnectionProtocol.ReadPayload(payload, Op.Ktm);
            if (ktm == null) return;

            string text = "";
            int channel = 0;
            foreach (var f in ProtoMessage.Parse(ktm).Fields)
            {
                if (f.FieldNumber == 2 && f.WireType == 2) text = Encoding.UTF8.GetString(f.BytesValue);
                else if (f.FieldNumber == 3 && f.WireType == 0) channel = (int)f.VarIntValue;
            }
            if (text.Length == 0) return;

            // Los comandos de administración se escriben por aquí, por cualquier canal, y NO se
            // publican: si el manejador los reconoce, la línea se queda en el servidor.
            if (await CommandHandler.TryHandleAsync(stream, text, channel, accountId)) return;

            // Équipe, guilde, alliance, groupe (étape D1b-30) : qui l'entend, avant le contrôle du
            // chat : une ligne qui ne peut aller nulle part (pas de guilde, pas en combat…) n'est ni
            // comptée par l'anti-flood ni notée comme envoyée ; le joueur lit pourquoi.
            Ajouts.Canaux.CanauxDuJeu.Destination? fermes = null;
            if (Ajouts.Canaux.CanauxDuJeu.EstFerme(channel))
            {
                fermes = DestinatairesFermes(channel);
                if (!fermes.Part)
                {
                    Console.WriteLine($"[Chat] canal {channel} de {GameState.CharacterName} : personne ({fermes.Refus}).");
                    string pourquoi = Ajouts.Canaux.CanauxDuJeu.Texte(fermes.Refus, SessionContext.State.Language);
                    if (pourquoi.Length > 0)
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                            ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(pourquoi)));
                    return;
                }
            }

            var verdict = await ExaminerAsync(stream, accountId, text, channel);
            if (!verdict.Passe) return;
            text = verdict.Texte;
            // Étape D1b-288 : un personnage transformé (effet 146) parle autrement.
            text = Ajouts.Transformations.ServiceTransformations.Paroles(GameState.CharacterId, text);

            byte[] linea = ConnectionProtocol.Push(Op.Kti,
                ConnectionProtocol.BuildChatLine(Admin.StaffDuJeu.StaffEnJeu.NomQuiParle(accountId, GameState.CharacterName),
                    GameState.CharacterId, accountId, text, channel));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, linea);

            int oidos = 0;
            if (channel == CanauxChat.General)
            {
                // Un membre du staff invisible s'entend quand même : sa marque reste quand il parle (V.10, DP-20).
                oidos = await SessionRegistry.BroadcastToMapAsync(
                    SessionContext.State.MapId, linea, SessionContext.Current.Id, SessionContext.State.FightId, pourTous: true);
            }
            else if (CanauxDuServeur().Contains(channel))
            {
                oidos = await ATodosAsync(linea, SessionContext.Current.Id, channel);
            }
            else if (fermes != null)
            {
                oidos = await AuxPersonnagesAsync(linea, fermes.Personnages, SessionContext.Current.Id);
            }
            Console.WriteLine($"[Chat] canal {channel} : {text}" + (oidos > 0 ? $"   (entendu par {oidos} autre(s))" : ""));
        }

        /// <summary>Les canaux entendus par tout le serveur ; sans réglage lisible : commerce et recrutement.</summary>
        private static System.Collections.Generic.HashSet<int> CanauxDuServeur()
        {
            try { return ReglagesChat.Canaux(Reglages.ReglagesServeur.Valeur(ReglagesChat.CanauxServeur)); }
            catch (Exception) { return new System.Collections.Generic.HashSet<int> { CanauxChat.Commerce, CanauxChat.Recrutement }; }
        }

        /// <summary>
        /// Les membres qui entendent une ligne d'équipe, de guilde ou de groupe. Une panne (base du
        /// monde) ne fait pas tomber le chat : la ligne ne revient qu'à celui qui parle, comme avant.
        /// </summary>
        private static Ajouts.Canaux.CanauxDuJeu.Destination DestinatairesFermes(int channel)
        {
            try
            {
                return Ajouts.Canaux.CanauxDuJeu.Destinataires(channel, SessionContext.State.CharacterId,
                                                                  Ajouts.Canaux.SourceCanauxServeur.Instance);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Chat] Membres du canal {channel} illisibles : {ex.Message}");
                return new Ajouts.Canaux.CanauxDuJeu.Destination(Ajouts.Canaux.CanauxDuJeu.Refus.Aucun, Array.Empty<long>());
            }
        }

        /// <summary>À ces personnages, s'ils sont en jeu, sauf la session de celui qui parle.</summary>
        private static async Task<int> AuxPersonnagesAsync(byte[] packet, System.Collections.Generic.IReadOnlyList<long> personnages, Guid except)
        {
            int llega = 0;
            foreach (long id in personnages)
            {
                var s = SessionRegistry.FindByCharacter(id);
                if (s == null || s.Id == except || !s.IsInWorld) continue;
                try
                {
                    await s.SendAsync(packet);
                    llega++;
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Chat] Envoi à {s.Id} échoué : {ex.Message}");
                }
            }
            return llega;
        }

        /// <summary>
        /// À tous les personnages en jeu, sauf celui qui parle et ceux qui ont coupé ce canal dans leurs
        /// options (message <c>ktn</c>, étape D1b-72 : <see cref="Astresang.Canaux.OngletsChat.Entend"/>).
        /// </summary>
        private static async Task<int> ATodosAsync(byte[] packet, Guid except, int channel)
        {
            int llega = 0, coupes = 0;
            foreach (var s in SessionRegistry.InWorld())
            {
                if (s.Id == except) continue;
                if (!Ajouts.Canaux.OngletsChat.Entend(s, channel)) { coupes++; continue; }
                try
                {
                    await s.SendAsync(packet);
                    llega++;
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Chat] Envoi à {s.Id} échoué : {ex.Message}");
                }
            }
            if (coupes > 0) Console.WriteLine($"[Chat] canal {channel} : pas envoyée à {coupes} joueur(s) qui l'ont coupé (ktn).");
            return llega;
        }

        /// <summary>
        /// Le contrôle du chat pour la session en cours ; si la ligne ne part pas, le joueur lit pourquoi
        /// (un message d'information du jeu, que lui seul voit).
        /// </summary>
        internal static async Task<VerdictChat> ExaminerAsync(NetworkStream stream, long accountId, string text, int channel,
                                                            long cible = 0, string cibleNom = "")
        {
            var etat = SessionContext.State;
            var verdict = ServiceChat.Examiner(new MessageChat(accountId, etat.CharacterId, etat.CharacterName ?? "", channel, text,
                etat.Language, etat.MapId, cible, cibleNom));
            if (!verdict.Passe)
            {
                Console.WriteLine($"[Chat] Ligne de {etat.CharacterName} refusée ({verdict.Etat}), canal {channel}.");
                if (verdict.AuJoueur.Length > 0)
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                        ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(verdict.AuJoueur)));
            }
            return verdict;
        }

        /// <summary>Builds a kqp (ChatServerMessage) broadcast packet.</summary>
        public static byte[] BuildChatBroadcastPacket(string messageText, string senderName, int channel = 0)
        {
            using var ms = new MemoryStream();
            var output = new CodedOutputStream(ms);

            long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            output.WriteTag((uint)((4  << 3) | 0)); // Field 4:  timestamp
            output.WriteInt64(timestamp);

            output.WriteTag((uint)((7  << 3) | 0)); // Field 7:  actor ID
            output.WriteInt64(GameState.CharacterId);

            output.WriteTag((uint)((8  << 3) | 0)); // Field 8:  channel
            output.WriteInt32(channel);

            output.WriteTag((uint)((9  << 3) | 2)); // Field 9:  message text
            output.WriteString(messageText);

            output.WriteTag((uint)((10 << 3) | 2)); // Field 10: sender name
            output.WriteString(senderName);

            output.Flush();
            return NetworkEnvelope.BuildGameNodePacket(Op.Uri(Op.Kqp), ms.ToArray());
        }

        // ─── Helpers ────────────────────────────────────────────────────────────────

        /// <summary>
        /// Reads a length-delimited (wire type 2) string field from a raw Protobuf payload.
        /// Returns null if the field is absent or the payload is null.
        /// </summary>
        private static string? ExtractStringField(byte[]? payload, int targetFieldNum)
        {
            if (payload == null) return null;
            try
            {
                int pos = 0;
                while (pos < payload.Length)
                {
                    uint tag      = NetworkEnvelope.ReadVarInt(payload, ref pos);
                    int  wireType = (int)(tag & 7);
                    int  fieldNum = (int)(tag >> 3);

                    if (fieldNum == targetFieldNum && wireType == 2)
                    {
                        int len = (int)NetworkEnvelope.ReadVarInt(payload, ref pos);
                        if (pos + len <= payload.Length)
                            return Encoding.UTF8.GetString(payload, pos, len);
                    }
                    else
                    {
                        NetworkEnvelope.SkipField(payload, wireType, ref pos);
                    }
                }
            }
            catch { }
            return null;
        }
    }
}
