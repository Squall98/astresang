using System;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Deleting a character, and making the client believe it.
    /// </summary>
    /// <remarks>
    /// Measured end to end in "crear personaje - borrar personaje.pcapng", which records one
    /// deletion. The client asks three times and the real server answers with five frames:
    ///
    /// <code>
    ///   C-&gt;S  kwa  10de82c08e8a02                       f2: the character id
    ///   C-&gt;S  kvu  08&lt;id&gt; 1220 "9cdab917cc3d5a4a33..."  f1: the id, f2: 32 hex characters
    ///   C-&gt;S  kvh  (empty)
    ///
    ///   S-&gt;C  kvn  0a06 "Vos-Xx"                        f1: the name of what is gone
    ///   S-&gt;C  kqp kqp kqp  kvi  jtg                     the list again
    ///   S-&gt;C  kvm  (empty)
    /// </code>
    ///
    /// Three requests, three answers, and getting that split wrong is visible: with all three
    /// replies hung off the kvu, clicking the bin did nothing at all, because the confirmation
    /// popup is waiting for the kvn that answers the kwa.
    ///
    /// <code>
    ///   kwa  -&gt;  kvn                    the name, and the popup opens
    ///   kvu  -&gt;  kqp kqp kqp  kvi  jtg  deleted, and here is the list again
    ///   kvh  -&gt;  kvm                    closed
    /// </code>
    ///
    /// The list goes back framed rather than as a bare kvi, for the same reason it does after a
    /// creation: the client replaces what it holds only when the whole set arrives. Sending the
    /// kvi alone after a creation is what once put the PREVIOUS character into the world.
    ///
    /// About those 32 hex characters. In the game a deletion is confirmed by typing something --
    /// the character's name, or the secret answer on the account -- and the client sends it hashed.
    /// This server stores no secret, so there is nothing to compare it against and it is not
    /// checked. What protects a character is that the id has to belong to the account on this
    /// session, which is enforced inside the transaction in
    /// <see cref="DatabaseManager.DeleteCharacter"/> rather than here. That is a real difference
    /// from the real server and it is written down: someone who can already log into the account
    /// can delete its characters without knowing the answer.
    /// </remarks>
    public static class CharacterDeletionHandler
    {
        /// <summary>
        /// The kwa: the player clicked the bin. Answers with the name, which opens the popup.
        /// </summary>
        /// <remarks>
        /// Nothing is deleted here and nothing is remembered either. The kvu that follows carries
        /// the id again, so there is no half-finished deletion held between the two, and no state
        /// for another socket to walk into. The one thing kept (DL-14) is the permission given by the right PIN: one
        /// deletion, of this character, on this connection, for a short while (<c>Comptes/Pin/PinEnJeu.cs</c>).
        /// </remarks>
        public static async Task<bool> AskAsync(NetworkStream stream, byte[] framePayload,
                                                long accountId, int serverId)
        {
            long characterId = ReadCharacterId(framePayload);
            if (characterId <= 0 || accountId <= 0)
            {
                Console.WriteLine($"[Personnages] Demande de suppression sans id ou sans compte " +
                                  $"(personnage {characterId}, compte {accountId}).");
                return false;
            }

            // DP-34: an account under the one-hour freeze deletes nothing. The popup never opens and
            // the player reads why, in their language.
            if (await Comptes.RestrictionsEnJeu.RefuserAsync(stream, accountId,
                    Admin.ActionControlee.SupprimerPersonnage, SessionContext.State.Language))
                return false;

            // DL-14: deleting a character ALWAYS asks for the PIN (RF.14), even when it is remembered on this PC. Fixed after
            // the DL-17 run: the house-code window (kia) does not exist on this screen (the client only listens to it in
            // the world), so the PIN is typed in the deletion popup itself, as its "secret question" (kvn f2, f3 = true).
            var question = Comptes.Pin.PinEnJeu.PreparerSuppression(SessionContext.Actual, accountId, characterId);
            return await OpenPopupAsync(stream, characterId, accountId, serverId, question);
        }

        /// <summary>
        /// The kvn: the name of the character, which opens the confirmation popup, and (DL-14) the PIN question with an
        /// answer field when one is asked. Only for a character of this account.
        /// </summary>
        private static async Task<bool> OpenPopupAsync(NetworkStream stream, long characterId, long accountId, int serverId,
                                                       Comptes.Pin.PinEnJeu.QuestionSuppression? question = null)
        {
            // Straight off the list of the account itself, so a character that is not on it has no
            // name to give back and the popup never opens.
            var owned = DatabaseManager.GetCharactersByAccountId(accountId, serverId);
            var target = owned.FirstOrDefault(character => character.Id == characterId);

            if (target == null)
            {
                Console.WriteLine($"[Personnages] Le personnage {characterId} n'est pas du compte {accountId}.");
                return false;
            }

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConfirmationFrame(target.Name, question?.Texte));

            Console.WriteLine($"[Personnages] Confirmation de suppression pour {target.Name} ({characterId}).");
            return true;
        }

        /// <summary>
        /// The kvn frame: f1 the name; with a question (DL-14, the PIN), f2 the question and f3 true, which makes the
        /// client show it with an answer field (its fields go straight to the popup: ecv.drx).
        /// </summary>
        internal static byte[] ConfirmationFrame(string name, string? question)
        {
            var kvn = Pb.New().Str(1, name);
            if (!string.IsNullOrEmpty(question)) kvn = kvn.Str(2, question).Var(3, 1);
            return ConnectionProtocol.Push(Op.Kvn, kvn.Build());
        }

        /// <summary>The kvh: the client is done with the popup. The kvm closes it.</summary>
        public static Task CloseAsync(NetworkStream stream)
            => Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kvm));

        /// <summary>
        /// The kvu: confirmed. Deletes, then sends the list as it now stands.
        /// </summary>
        public static async Task<bool> DeleteAsync(NetworkStream stream, byte[] framePayload,
                                                   long accountId, int serverId)
        {
            long characterId = ReadCharacterId(framePayload);

            // DL-14 (seen in game, DL-17b): after the server reopens the popup (PIN to confirm, wrong PIN), the client sends
            // the kvu without the id. The character whose PIN window is open on this connection is the one meant.
            if (characterId <= 0) characterId = Comptes.Pin.PinEnJeu.SuppressionEnAttente(SessionContext.Actual);

            if (characterId <= 0)
            {
                Console.WriteLine("[Personnages] La suppression ne contenait pas d'id de personnage.");
                return false;
            }

            // Same guard as the selection, and for the same reason: the id comes off the wire. A
            // socket that has not presented its ticket arrives here with account zero, and zero
            // must delete nothing rather than fall through to a lookup that ignores the account.
            if (accountId <= 0)
            {
                Console.WriteLine($"[Personnages] Suppression sans compte résolu (personnage " +
                                  $"{characterId}). Le ticket n'a pas été présenté.");
                return false;
            }

            // DP-34: checked again here, because a kvu can arrive without its kwa.
            if (await Comptes.RestrictionsEnJeu.RefuserAsync(stream, accountId,
                    Admin.ActionControlee.SupprimerPersonnage, SessionContext.State.Language))
                return false;

            // DL-14: and the PIN, typed in the popup for THIS character (kvu f2 carries its hash). Refused: the list goes
            // back unchanged and the popup opens again with the reason (wrong PIN, confirm it…): the only text the
            // player can read on this screen.
            var verdict = await Comptes.Pin.PinEnJeu.ConfirmerSuppressionAsync(SessionContext.Actual, accountId, characterId,
                ReadAnswerHash(framePayload));
            if (!verdict.Permise)
            {
                Console.WriteLine($"[Personnages] Suppression de {characterId} refusée : code PIN.");
                var unchanged = DatabaseManager.GetCharactersByAccountId(accountId, serverId);
                foreach (byte[] frame in ConnectionProtocol.CharacterListFrames(unchanged))
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, frame);
                if (verdict.Redemander != null)
                    await OpenPopupAsync(stream, characterId, accountId, serverId, verdict.Redemander);
                return false;
            }

            // DP-27 : le personnage tel qu'il était (sa ligne et ses objets) part dans la frise des actions, pour pouvoir l'annuler.
            string? instantane = Admin.JournalDesActions.JournalActions.InstantanePersonnage(characterId);
            string name = DatabaseManager.DeleteCharacter(characterId, accountId);
            if (name.Length == 0)
            {
                Console.WriteLine($"[Personnages] Le personnage {characterId} n'a pas été supprimé.");
                return false;
            }
            Admin.JournalDesActions.JournalActions.PersonnageSupprime(accountId, characterId, name, instantane);

            var characters = DatabaseManager.GetCharactersByAccountId(accountId, serverId);
            foreach (byte[] frame in ConnectionProtocol.CharacterListFrames(characters))
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, frame);

            Console.WriteLine($"[Personnages] Supprimé {name} ({characterId}). Il en reste " +
                              $"{characters.Count} sur le serveur {serverId}.");
            return true;
        }

        /// <summary>The kvu f2: the hash the client makes of the answer typed in the popup (DL-14: of the PIN).</summary>
        internal static string ReadAnswerHash(byte[] framePayload)
        {
            try
            {
                byte[]? deletion = ConnectionProtocol.ReadPayload(framePayload, Op.Kvu);
                if (deletion == null || deletion.Length == 0) return "";
                var field = ProtoMessage.Parse(deletion).Fields.FirstOrDefault(f => f.FieldNumber == 2 && f.WireType == 2);
                return field?.BytesValue is { } b ? System.Text.Encoding.UTF8.GetString(b) : "";
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[-] Erreur de lecture de la réponse de suppression : {ex.Message}");
                return "";
            }
        }

        /// <summary>
        /// The character id out of a kvu, or out of the kwa that comes just before it.
        /// </summary>
        /// <remarks>
        /// Two messages carry the same id in different fields -- field 1 in the kvu, field 2 in the
        /// kwa -- so both are read here rather than assuming the client always gets as far as the
        /// kvu.
        /// </remarks>
        internal static long ReadCharacterId(byte[] framePayload)
        {
            try
            {
                byte[]? deletion = ConnectionProtocol.ReadPayload(framePayload, Op.Kvu);
                int idField = 1;

                if (deletion == null)
                {
                    deletion = ConnectionProtocol.ReadPayload(framePayload, Op.Kwa);
                    idField = 2;
                }

                if (deletion == null || deletion.Length == 0) return 0;

                var message = ProtoMessage.Parse(deletion);
                return message.Fields.FirstOrDefault(
                    field => field.FieldNumber == idField && field.WireType == 0)?.VarIntValue ?? 0;
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[-] Erreur de lecture de l'id à supprimer : {ex.Message}");
                return 0;
            }
        }
    }
}
