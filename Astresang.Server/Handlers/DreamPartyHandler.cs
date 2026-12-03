using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Les Songes infinis à plusieurs et leur classement (étape D1b-285).
    /// </summary>
    /// <remarks>
    /// Tout est lu dans le client 3.6.10.11 (pas de capture d'un rêve à plusieurs) :
    ///
    /// <code>
    ///   C-&gt;S  iwt { }              « Inviter le groupe » (InfiniteDreamTrackingUi.InviteGroup)
    ///   S-&gt;C  iyd { f1, f2 }       l'invitation chez chaque membre : popup + notification BREACH_INVITATION
    ///   C-&gt;S  ixk { f1: vrai }     sa réponse (ffl.becn ; ffl.becm et la croix envoient faux)
    ///   S-&gt;C  izg (f5 : rêveurs) + jru vers la salle du rêve
    ///
    ///   C-&gt;S  iql { f1 } | iqk { f1, f2: nom }   puis iqq { f3 }   l'onglet « Songes infinis » du classement
    ///   S-&gt;C  iqj (lignes) | iqm (recherche)      puis iqr { f2: la ligne du joueur }
    /// </code>
    ///
    /// Le rêve reste celui de son propriétaire : un invité y entre (<see cref="Dreams.De"/> le lui donne), en
    /// partage les points, les salles et les bonus, et suit le propriétaire de salle en salle. Seul le
    /// propriétaire ouvre les portes (InfoMessage 623) et lance la tempête. Les bribes de la Fin du rêve vont à
    /// chaque rêveur (InfoMessage 1709 : « Un songe auquel vous avez participé… »). Quatre rêveurs au plus
    /// (InfoMessage 585).
    /// </remarks>
    public static class DreamPartyHandler
    {
        public const string OpInviteGroup = "iwt";
        public const string OpInvitation = "iyd";
        public const string OpAnswer = "ixk";
        public const string OpLadderAsk = "iql";
        public const string OpLadderSearch = "iqk";
        public const string OpLadderMine = "iqq";
        public const string OpLadderList = "iqj";
        public const string OpLadderFound = "iqm";
        public const string OpLadderPlayer = "iqr";

        // Les InfoMessages du client (type 1), textes 770865 à 824526.
        /// <summary>« {0} vous invite dans le puits des Songes, mais vous êtes trop occupé pour ça... »</summary>
        public const int InvitedButBusy = 580;
        /// <summary>« {0} vous invite dans le puits des Songes, mais une autre invitation est déjà en attente. »</summary>
        public const int InvitedButAnotherPending = 582;
        /// <summary>« Vous ne pouvez pas entrer dans le puits des songes, trois autres aventuriers y ont déjà été invités. »</summary>
        public const int DreamFull = 585;
        /// <summary>« {0} vous invite dans le puits des Songes, mais il vous est impossible d'accepter en cours de combat. »</summary>
        public const int InvitedButFighting = 593;
        /// <summary>« Seul le propriétaire du songe peut déverrouiller une salle. »</summary>
        public const int OnlyTheOwnerUnlocks = 623;

        /// <summary>Le compte à rebours envoyé avec l'invitation (f2 de l'iyd, supposé en secondes).</summary>
        public static int InvitationSeconds => (int)Dreams.DureeInvitation.TotalSeconds;

        // ═══════════════════════════════════════════════════════════════════
        //  Les rêveurs
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>Les rêveurs d'un rêve, pour le f5 de l'izg : le propriétaire puis ses invités.</summary>
        internal static List<DreamProtocol.Dreamer> DreamersOf(Dreams.Sueno sueno)
        {
            var list = new List<DreamProtocol.Dreamer>();
            foreach (long id in Dreams.SonadoresDe(sueno.CharacterId))
            {
                if (id == sueno.CharacterId) { list.Add(new DreamProtocol.Dreamer(id, sueno.Nombre, sueno.Breed)); continue; }
                var s = SessionRegistry.FindByCharacter(id);
                list.Add(new DreamProtocol.Dreamer(id, s?.State.CharacterName ?? "", s?.State.Breed ?? 0));
            }
            return list;
        }

        /// <summary>Les sessions des membres du groupe de ce personnage, lui exclu.</summary>
        private static IEnumerable<GameSession> PartyMates(long perso)
        {
            var party = Parties.Of(perso);
            if (party == null || !Parties.IsInParty(perso)) yield break;
            foreach (long id in Parties.MembersOf(party).Distinct())
                if (id != perso && SessionRegistry.FindByCharacter(id) is { } s) yield return s;
        }

        /// <summary>Vrai si les deux sont dans le même groupe.</summary>
        internal static bool SameParty(long a, long b)
        {
            var party = Parties.Of(a);
            return party != null && Parties.IsInParty(a) && Parties.MembersOf(party).Contains(b);
        }

        private static Task SendAsync(GameSession s, byte[] frame)
            => s.Stream != null ? Astresang.Protocol.NetworkMessage.WriteFrameAsync(s.Stream, frame) : s.SendAsync(frame);

        private static byte[] Info(int id, params string[] p)
            => ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildInfoMessage(InfoMessages.Warning, id, p));

        // ═══════════════════════════════════════════════════════════════════
        //  Inviter, répondre
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>
        /// Invite les membres du groupe du propriétaire : au début du rêve (« le chef entre dans le Puits, les
        /// autres reçoivent une invitation ») et par « Inviter le groupe » (iwt). Rend le nombre d'invitations parties.
        /// </summary>
        public static async Task<int> InviteThePartyAsync(Dreams.Sueno sueno, string why)
        {
            int sent = 0;
            foreach (var mate in PartyMates(sueno.CharacterId).ToList())
            {
                long id = mate.CharacterId;
                if (id <= 0 || Dreams.DuenoDe(id) == sueno.CharacterId) continue;   // déjà dans ce rêve
                try
                {
                    if (mate.State.FightId != 0)
                    {
                        await SendAsync(mate, Info(InvitedButFighting, sueno.Nombre));
                        Console.WriteLine($"[Songes] Invitation de {sueno.CharacterId} à {id} refusée : en combat.");
                        continue;
                    }
                    var refus = Dreams.Invitar(sueno.CharacterId, id);
                    switch (refus)
                    {
                        case Dreams.RefusInvitation.Aucun:
                            await SendAsync(mate, ConnectionProtocol.Push(OpInvitation,
                                DreamProtocol.BuildInvitation(sueno.Nombre, InvitationSeconds)));
                            sent++;
                            Console.WriteLine($"[Songes] Invitation de {sueno.Nombre} ({sueno.CharacterId}) à {mate.State.CharacterName} " +
                                              $"({id}) dans son rêve ({why}).");
                            break;
                        case Dreams.RefusInvitation.DejaInvite:
                            await SendAsync(mate, Info(InvitedButAnotherPending, sueno.Nombre));
                            Console.WriteLine($"[Songes] Invitation de {sueno.CharacterId} à {id} refusée : une autre attend.");
                            break;
                        case Dreams.RefusInvitation.DejaDansUnReve:
                            await SendAsync(mate, Info(InvitedButBusy, sueno.Nombre));
                            Console.WriteLine($"[Songes] Invitation de {sueno.CharacterId} à {id} refusée : déjà dans un rêve.");
                            break;
                        case Dreams.RefusInvitation.Complet:
                            Console.WriteLine($"[Songes] Invitation de {sueno.CharacterId} à {id} refusée : rêve complet.");
                            break;
                        default:
                            Console.WriteLine($"[Songes] Invitation de {sueno.CharacterId} à {id} refusée : {refus}.");
                            break;
                    }
                }
                catch (Exception ex) { Console.WriteLine($"[Songes] Invitation à {id} non envoyée : {ex.Message}"); }
            }
            if (sent == 0) Console.WriteLine($"[Songes] {sueno.CharacterId} ({why}) : aucun membre du groupe à inviter.");
            return sent;
        }

        /// <summary>iwt : « Inviter le groupe », depuis le suivi du rêve. Seul le propriétaire invite.</summary>
        public static async Task InviteGroupAsync(ContexteMessage c)
        {
            long yo = c.Session.CharacterId;
            var sueno = Dreams.Propio(yo);
            if (sueno == null || Dreams.EsHuesped(yo))
            {
                Console.WriteLine($"[Songes] {yo} veut inviter son groupe mais n'a pas de rêve à lui.");
                return;
            }
            await InviteThePartyAsync(sueno, "inviter le groupe");
        }

        /// <summary>ixk : la réponse du membre invité. Oui : il entre dans la salle où est le rêve.</summary>
        public static async Task AnswerAsync(ContexteMessage c)
        {
            byte[]? ixk = ConnectionProtocol.ReadPayload(c.Payload, OpAnswer);
            bool accept = ixk != null && DreamProtocol.ReadInvitationAnswer(ixk) == true;
            var stream = c.Stream ?? c.Session.Stream;
            long yo = c.Session.CharacterId;
            long invitedBy = Dreams.InvitacionDe(yo);

            if (accept && c.Session.State.FightId != 0)
            {
                Dreams.Responder(yo, false);
                await c.EnvoyerAsync(Info(InvitedButFighting, Dreams.Propio(invitedBy)?.Nombre ?? ""));
                Console.WriteLine($"[Songes] {yo} accepte l'invitation de {invitedBy} en combat : refusé.");
                return;
            }
            if (accept && invitedBy != 0 && Dreams.SonadoresDe(invitedBy).Count >= Dreams.MaxReveurs)
            {
                Dreams.Responder(yo, false);
                await c.EnvoyerAsync(Info(DreamFull));
                Console.WriteLine($"[Songes] {yo} ne peut pas entrer dans le rêve de {invitedBy} : quatre rêveurs déjà.");
                return;
            }

            // Où il était : là où il reviendra en sortant.
            long map = c.Session.State.MapId;
            int cell = c.Session.State.CellId;
            long dueno = Dreams.Responder(yo, accept);
            if (dueno == 0)
            {
                Console.WriteLine($"[Songes] {yo} {(accept ? "accepte une invitation qui n'est plus" : "refuse l'invitation")} " +
                                  $"de {invitedBy}.");
                return;
            }
            if (!Dreams.IsDreamMap(map) && map != DreamHandler.PlanoAstral) Dreams.RecordarDeDondeViene(yo, map, cell);
            else if (map == DreamHandler.PlanoAstral && Dreams.DeDondeViene(yo).Mapa == 0) Dreams.RecordarDeDondeViene(yo, map, cell);

            var sueno = Dreams.Propio(dueno)!;
            Console.WriteLine($"[Songes] {c.Session.State.CharacterName} ({yo}) rejoint le rêve de {sueno.Nombre} ({dueno}) " +
                              $"dans la salle {sueno.Actual} : {Dreams.SonadoresDe(dueno).Count} rêveur(s).");
            if (stream != null) await DreamHandler.SeguirAsync(stream, sueno);
            await RefreshAllAsync(dueno, except: yo);
        }

        // ═══════════════════════════════════════════════════════════════════
        //  Suivre, sortir, prévenir
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>
        /// Le propriétaire a changé de salle : chaque invité le suit, dans sa propre session. Un invité qui n'est
        /// plus dans son groupe en est exclu (sortie du rêve) ; un invité en combat ou déconnecté suivra plus tard.
        /// </summary>
        public static async Task<int> FollowAsync(Dreams.Sueno sueno)
        {
            int moved = 0;
            foreach (long guest in Dreams.HuespedesDe(sueno.CharacterId))
            {
                var s = SessionRegistry.FindByCharacter(guest);
                if (s == null || s.Stream == null) continue;
                try
                {
                    using (SessionContext.Push(s))
                    {
                        if (!SameParty(sueno.CharacterId, guest))
                        {
                            await SendOutAsync(s.Stream, guest, sueno, "exclu : n'est plus dans le groupe");
                            continue;
                        }
                        if (s.State.FightId != 0) continue;
                        await DreamHandler.SeguirAsync(s.Stream, sueno);
                        moved++;
                    }
                }
                catch (Exception ex) { Console.WriteLine($"[Songes] {guest} n'a pas suivi le rêve : {ex.Message}"); }
            }
            return moved;
        }

        /// <summary>
        /// Un invité quitte le rêve (sortie, exclusion) : il n'en est plus, revient d'où il venait, et l'interface du
        /// rêve se ferme. À appeler dans la session de l'invité.
        /// </summary>
        public static async Task SendOutAsync(NetworkStream stream, long guest, Dreams.Sueno sueno, string why)
        {
            Dreams.Despedir(guest);
            var (map, cell) = Dreams.DeDondeViene(guest);
            if (map == 0 || Dreams.IsDreamMap(map)) { map = DreamHandler.PlanoAstral; cell = 0; }
            await TeleportHandler.ToMapAsync(stream, map, cell);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Ixg));
            DreamHandler.MarkLeft();
            Console.WriteLine($"[Songes] {guest} quitte le rêve de {sueno.CharacterId} ({why}) : vers la carte {map}.");
            await RefreshAllAsync(sueno.CharacterId, except: guest);
        }

        /// <summary>
        /// Le rêve est fini pendant qu'un invité n'était pas dans le combat qui l'a fini : il sort, dans sa session.
        /// Lancé à part (la fin du combat ne laisse pas attendre).
        /// </summary>
        internal static void SendOutLater(long guest, Dreams.Sueno sueno, string why)
        {
            var s = SessionRegistry.FindByCharacter(guest);
            if (s?.Stream == null) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    using (SessionContext.Push(s))
                    {
                        var (map, cell) = Dreams.DeDondeViene(guest);
                        if (map == 0 || Dreams.IsDreamMap(map)) { map = DreamHandler.PlanoAstral; cell = 0; }
                        await TeleportHandler.ToMapAsync(s.Stream, map, cell);
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(s.Stream, ConnectionProtocol.Push(Op.Ixg));
                        DreamHandler.MarkLeft();
                        await DreamHandler.SendPendingAsync(s.Stream, guest);
                        Console.WriteLine($"[Songes] {guest} sort du rêve de {sueno.CharacterId} ({why}) : vers la carte {map}.");
                    }
                }
                catch (Exception ex) { Console.WriteLine($"[Songes] {guest} n'a pas pu sortir du rêve : {ex.Message}"); }
            });
        }

        /// <summary>Renvoie l'état du rêve (avec ses rêveurs) à chacun de ses rêveurs qui y est.</summary>
        public static async Task RefreshAllAsync(long dueno, long except = 0)
        {
            var sueno = Dreams.Propio(dueno);
            if (sueno == null) return;
            foreach (long id in Dreams.SonadoresDe(dueno))
            {
                if (id == except) continue;
                var s = SessionRegistry.FindByCharacter(id);
                if (s?.Stream == null || !Dreams.IsDreamMap(s.State.MapId) || s.State.FightId != 0) continue;
                try
                {
                    using (SessionContext.Push(s))
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(s.Stream,
                            ConnectionProtocol.Push(Op.Izg, DreamHandler.StateOf(sueno)));
                }
                catch (Exception ex) { Program.LogDebug($"[Songes] État non envoyé à {id} : {ex.Message}"); }
            }
        }

        // ═══════════════════════════════════════════════════════════════════
        //  Le classement
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>iql : la liste du classement (sans nom cherché).</summary>
        public static async Task LadderAsync(ContexteMessage c)
        {
            var lines = DreamLadder.Top();
            await c.EnvoyerAsync(ConnectionProtocol.Answer(OpLadderList, DreamProtocol.BuildLadderList(lines),
                                                          ConnectionProtocol.RequestId(c.Payload)));
            Console.WriteLine($"[Songes] Classement envoyé à {c.Session.CharacterId} : {lines.Count} ligne(s).");
        }

        /// <summary>iqk : une recherche par nom.</summary>
        public static async Task LadderSearchAsync(ContexteMessage c)
        {
            byte[]? iqk = ConnectionProtocol.ReadPayload(c.Payload, OpLadderSearch);
            string name = iqk == null ? "" : DreamProtocol.ReadLadderSearch(iqk) ?? "";
            var lines = DreamLadder.Search(name);
            await c.EnvoyerAsync(ConnectionProtocol.Answer(OpLadderFound, DreamProtocol.BuildLadderSearch(lines),
                                                          ConnectionProtocol.RequestId(c.Payload)));
            Console.WriteLine($"[Songes] Classement : recherche « {name} » pour {c.Session.CharacterId}, {lines.Count} ligne(s).");
        }

        /// <summary>iqq : la ligne du joueur, épinglée.</summary>
        public static async Task LadderMineAsync(ContexteMessage c)
        {
            var mine = DreamLadder.Of(c.Session.CharacterId);
            await c.EnvoyerAsync(ConnectionProtocol.Answer(OpLadderPlayer, DreamProtocol.BuildLadderPlayer(mine),
                                                          ConnectionProtocol.RequestId(c.Payload)));
            Console.WriteLine(mine == null
                ? $"[Songes] Classement : {c.Session.CharacterId} n'y est pas encore."
                : $"[Songes] Classement : {c.Session.CharacterId} est {mine.Rank}e (intensité {mine.Intensity}, vague {mine.Wave}, tour {mine.Turn}).");
        }

        /// <summary>
        /// Note au classement les rêveurs de cette Fin du rêve qui étaient dans le combat : intensité, vagues
        /// vaincues, tour global atteint.
        /// </summary>
        internal static int RecordLadder(Astresang.World.Fights.FightInstance fight, Dreams.Sueno sueno, int waves)
        {
            int n = 0;
            var inFight = fight.Azul.Where(f => !f.IsMonster && f.Invocador == 0).Select(f => f.Id).ToHashSet();
            foreach (long id in Dreams.SonadoresDe(sueno.CharacterId))
            {
                if (!inFight.Contains(id)) continue;
                var (name, breed, sex, level) = WhoIs(id);
                if (string.IsNullOrEmpty(name)) continue;                 // pas un personnage (combattants des tests)
                if (DreamLadder.Record(new DreamLadder.Entry(id, name, breed, sex, level, sueno.Dificultad, waves,
                                                             fight.RoundNumber, DateTime.UtcNow))) n++;
            }
            return n;
        }

        private static (string Name, int Breed, int Sex, int Level) WhoIs(long id)
        {
            var s = SessionRegistry.FindByCharacter(id);
            if (s != null && s.State.CharacterId == id)
                return (s.State.CharacterName, s.State.Breed, s.State.Sex, s.State.CharacterLevel);
            try
            {
                using var c = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT Name, Breed, Sex, Level FROM Characters WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                if (r.Read()) return (r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3));
            }
            catch { }
            return ("", 0, 0, 1);
        }
    }

    /// <summary>Les routes des Songes à plusieurs et du classement (D1b-285).</summary>
    internal sealed class RoutesSongesAPlusieurs : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(DreamPartyHandler.OpInviteGroup,
                "songes : inviter le groupe dans son rêve (InfiniteDreamTrackingUi.InviteGroup)",
                DreamPartyHandler.InviteGroupAsync);
            yield return new RouteMessage(DreamPartyHandler.OpAnswer,
                "songes : réponse à une invitation dans un rêve (popup BREACH_INVITATION)",
                DreamPartyHandler.AnswerAsync);
            yield return new RouteMessage(DreamPartyHandler.OpLadderAsk,
                "songes : liste du classement (LadderDream)", DreamPartyHandler.LadderAsync);
            yield return new RouteMessage(DreamPartyHandler.OpLadderSearch,
                "songes : recherche par nom dans le classement", DreamPartyHandler.LadderSearchAsync);
            yield return new RouteMessage(DreamPartyHandler.OpLadderMine,
                "songes : sa propre ligne du classement", DreamPartyHandler.LadderMineAsync);
        }
    }
}
