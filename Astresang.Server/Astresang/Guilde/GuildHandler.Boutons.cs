using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Guilde;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Les boutons de la fenêtre de guilde et du clic droit (étape D1b-122). Chaque message a été lu dans le
    /// client 3.6.10.11 : qui le crée, quel champ il remplit (<c>developpement/D1b-122-…/essais/rea*/</c>,
    /// <c>docs/guilde.md</c>). Le reste de la classe est dans <c>Handlers/GuildHandler.cs</c>.
    /// </summary>
    public static partial class GuildHandler
    {
        // ─── Petits outils ──────────────────────────────────────────────────────────────────────

        private static byte[] Notice(string text) => ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(text));

        private static async Task SafeSendAsync(GameSession session, byte[] frame)
        {
            try { await session.SendAsync(frame); }
            catch (Exception ex) { Console.WriteLine($"[Guilde] Envoi à {session.CharacterId} raté : {ex.Message}"); }
        }

        /// <summary>Un refus : sa phrase au joueur, une ligne au journal.</summary>
        private static async Task RefuseAsync(NetworkStream stream, string key, string what, params object[] values)
        {
            Console.WriteLine($"[Guilde] {SessionContext.State.CharacterName} : refusé ({key}) — {what}.");
            await WriteAsync(stream, Notice(TextesGuilde.Get(SessionContext.State.Language, key, values)));
        }

        private static string NameOf(long characterId)
        {
            string name = SessionRegistry.FindByCharacter(characterId)?.State.CharacterName;
            if (!string.IsNullOrEmpty(name)) return name;
            return DatabaseManager.GetCharacterById(characterId)?.Name ?? "";
        }

        /// <summary>Un texte de joueur, sans caractère de contrôle et pas plus long que permis.</summary>
        internal static string Shorten(string text, int most)
        {
            string clean = new string((text ?? "").Where(c => !char.IsControl(c) || c == '\n').ToArray());
            if (clean.Length <= most) return clean;
            int cut = most;
            if (cut > 0 && char.IsHighSurrogate(clean[cut - 1])) cut--;
            return clean.Substring(0, cut);
        }

        /// <summary>Parti ou exclu avec le coffre ouvert : la fenêtre se ferme tout de suite.</summary>
        private static async Task CloseChestAsync(long characterId, long guildId)
        {
            var session = SessionRegistry.FindByCharacter(characterId);
            if (session == null || guildId <= 0) return;
            try { await Ajouts.CoffreGuilde.CoffreGuilde.MembrePartiAsync(session, guildId); }
            catch (Exception ex) { Console.WriteLine($"[Guilde] Coffre de {characterId} non fermé : {ex.Message}"); }
        }

        /// <summary>
        /// Le nom de la guilde sous celui du personnage, pour ceux de sa carte (jsn) ; pour lui aussi si
        /// <paramref name="self"/>.
        /// </summary>
        private static async Task ShowOnMapAsync(long characterId, bool self)
        {
            var session = SessionRegistry.FindByCharacter(characterId);
            if (session == null || !session.IsInWorld || session.State.FightId != 0) return;
            var character = DatabaseManager.GetCharacterById(characterId);
            if (character == null) return;
            byte[] actor;
            using (SessionContext.Push(session))
            {
                actor = ConnectionProtocol.Push(Op.Jsn, ConnectionProtocol.BuildActorRefreshed(
                    character, session.State.CellId, session.State.Orientation, session.AccountId));
            }
            await SessionRegistry.BroadcastToMapAsync(session.State.MapId, actor, self ? null : session.Id);
        }

        /// <summary>La guilde entière à qui vient d'y entrer sans être celui qui a cliqué.</summary>
        private static async Task WelcomeAsync(GuildStore.Guild guild, long characterId)
        {
            var session = SessionRegistry.FindByCharacter(characterId);
            if (session == null) return;
            foreach (var frame in JoinFrames(guild, characterId)) await SafeSendAsync(session, frame);
            await SafeSendAsync(session, ConnectionProtocol.Push(Op.Jij, GuildProtocol.BuildJoinDone()));
            await ShowOnMapAsync(characterId, self: true);
        }

        // ─── Inviter ────────────────────────────────────────────────────────────────────────────

        internal sealed record Invitation(long GuildId, long Inviter, DateTime Until)
        {
            public bool Expired => DateTime.UtcNow > Until;
        }

        /// <summary>L'invité → son invitation en attente.</summary>
        private static readonly ConcurrentDictionary<long, Invitation> _invitations = new();

        /// <summary>« Inviter dans ma guilde » du clic droit sur un joueur (jjn { f2 personnage }).</summary>
        public static async Task InviteFromMenuAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jjn = ConnectionProtocol.ReadPayload(frame, Op.Jjn);
            if (jjn == null) return;
            long targetId = FieldValue(jjn, 2);

            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null)
            {
                await RefuseAsync(stream, "sans_guilde", "inviter");
                return;
            }
            var target = SessionRegistry.FindByCharacterVisible(targetId);
            if (target == null || targetId == who)
            {
                await RefuseAsync(stream, "cible_absente", $"inviter {targetId}");
                return;
            }
            string refusal = await InviteCoreAsync(guild, SessionContext.Current, target);
            if (refusal != null) await WriteAsync(stream, Notice(refusal));
        }

        /// <summary>Le geste d'inviter ; rend la phrase d'un refus, ou null si l'invitation est partie.</summary>
        private static async Task<string> InviteCoreAsync(GuildStore.Guild guild, GameSession inviter, GameSession target)
        {
            string language = inviter.State.Language;
            long by = inviter.CharacterId, to = target.CharacterId;

            string Refuse(string key, params object[] values)
            {
                Console.WriteLine($"[Guilde] {NameOf(by)} : invitation de {to} refusée ({key}).");
                return TextesGuilde.Get(language, key, values);
            }

            if (Place(guild.Id, by)?.A(DroitsGuilde.GererLesEntrees) != true) return Refuse("sans_droit");
            if (GuildStore.GuildOf(to) != null) return Refuse("cible_deja_en_guilde", NameOf(to));
            int most = ReglagesGuilde.MembresMax();
            if (GuildStore.Members(guild.Id).Count >= most) return Refuse("guilde_pleine", most);

            foreach (var pair in _invitations.Where(p => p.Value.Expired).ToList())
            {
                if (_invitations.TryRemove(pair)) await EndInvitationAsync(pair.Key, pair.Value, GuildProtocol.StatusCancelled);
            }
            if (_invitations.Values.Any(i => i.Inviter == by)) return Refuse("invitation_en_cours");
            var invitation = new Invitation(guild.Id, by, DateTime.UtcNow + ReglagesGuilde.DureeInvitation());
            if (!_invitations.TryAdd(to, invitation)) return Refuse("invitation_en_cours");

            // L'invité : le jiq mesuré. Celui qui invite : jin 1, qui ouvre chez lui « invitation envoyée »
            // (mesuré dans la capture de l'officiel).
            await SafeSendAsync(target, ConnectionProtocol.Push(Op.Jiq, GuildProtocol.BuildInvitation(guild, NameOf(by))));
            await SafeSendAsync(inviter, ConnectionProtocol.Push(Op.Jin,
                GuildProtocol.BuildApplicationStatus(NameOf(to), to, GuildProtocol.StatusAccepted)));
            Console.WriteLine($"[Guilde] {NameOf(by)} invite {NameOf(to)} ({to}) dans « {guild.Name} ».");
            return null;
        }

        /// <summary>L'attente se referme des deux côtés : entré (3), ou refusé / annulé (2).</summary>
        private static async Task EndInvitationAsync(long invited, Invitation invitation, int status)
        {
            var target = SessionRegistry.FindByCharacter(invited);
            if (target != null) await SafeSendAsync(target, ConnectionProtocol.Push(Op.Jij, GuildProtocol.BuildJoinStatus(status)));
            var inviter = SessionRegistry.FindByCharacter(invitation.Inviter);
            if (inviter != null)
            {
                await SafeSendAsync(inviter, ConnectionProtocol.Push(Op.Jin,
                    GuildProtocol.BuildApplicationStatus(NameOf(invited), invited, status)));
            }
        }

        private static async Task CancelInvitationsFromAsync(long inviter)
        {
            foreach (var pair in _invitations.Where(p => p.Value.Inviter == inviter).ToList())
            {
                if (!_invitations.TryRemove(pair)) continue;
                await EndInvitationAsync(pair.Key, pair.Value, GuildProtocol.StatusCancelled);
                Console.WriteLine($"[Guilde] Invitation de {pair.Key} annulée par {inviter}.");
            }
        }

        // ─── Rangs ──────────────────────────────────────────────────────────────────────────────

        /// <summary>Le rang d'un membre, depuis sa fiche (jgv { f2 personnage, f4 rang }).</summary>
        public static async Task AssignRankAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jgv = ConnectionProtocol.ReadPayload(frame, GuildProtocol.AssignRank);
            if (jgv == null) return;
            long targetId = FieldValue(jgv, 2);
            int rank = (int)FieldValue(jgv, 4);

            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;
            var target = GuildStore.MemberOf(targetId);
            if (target == null || target.GuildId != guild.Id)
            {
                await RefuseAsync(stream, "pas_membre", $"changer le rang de {targetId}");
                return;
            }
            if (Place(guild.Id, who)?.PeutAttribuer(target, rank) != true)
            {
                await RefuseAsync(stream, "sans_droit", $"donner le rang {rank} à {targetId}");
                return;
            }
            if (!await ChangeRankAsync(guild, who, target, rank))
                await RefuseAsync(stream, "sans_droit", $"donner le rang {rank} à {targetId}");
        }

        /// <summary>
        /// Le changement lui-même, et ce que chacun reçoit : le jgz met à jour la ligne du membre, et chez
        /// lui ses propres droits tout de suite (fft.beha), sans se reconnecter (INV-318).
        /// </summary>
        private static async Task<bool> ChangeRankAsync(GuildStore.Guild guild, long by, GuildStore.Member target, int rank)
        {
            if (!GuildStore.TryAssignRank(guild.Id, by, target, rank)) return false;
            var changed = new List<long> { target.CharacterId };
            if (rank == GuildStore.RankLeader) changed.Add(by);

            foreach (long id in changed)
            {
                var member = GuildStore.MemberOf(id);
                var character = DatabaseManager.GetCharacterById(id);
                if (member == null || character == null) continue;
                await TellEveryoneAsync(guild, ConnectionProtocol.Push(Op.Jgz, MemberUpdated(member, character)));
            }

            foreach (long id in changed)
            {
                var session = SessionRegistry.FindByCharacter(id);
                if (session == null) continue;
                // Les rangs après le jgz : le jeu recalcule les boutons et les onglets du coffre.
                foreach (var frame in RankFrames(guild, session.State.Language)) await SafeSendAsync(session, frame);
                try { await Ajouts.CoffreGuilde.CoffreGuilde.DroitsChangesAsync(session, guild.Id); }
                catch (Exception ex) { Console.WriteLine($"[Guilde] Coffre de {id} non remis à jour : {ex.Message}"); }
            }

            if (rank == GuildStore.RankLeader)
            {
                string name = NameOf(target.CharacterId);
                foreach (var member in GuildStore.Members(guild.Id))
                {
                    var session = SessionRegistry.FindByCharacter(member.CharacterId);
                    if (session != null)
                        await SafeSendAsync(session, Notice(TextesGuilde.Get(session.State.Language, "nouveau_meneur", name, guild.Name)));
                }
            }
            Console.WriteLine($"[Guilde] {NameOf(target.CharacterId)} ({target.CharacterId}) passe au rang {rank} dans « {guild.Name} », par {by}.");
            return true;
        }

        /// <summary>Supprimer un rang (jcn { f1 rang, f2 celui que prennent ses membres }).</summary>
        public static async Task DeleteRankAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jcn = ConnectionProtocol.ReadPayload(frame, GuildProtocol.DeleteRank);
            if (jcn == null) return;
            int rank = (int)FieldValue(jcn, 1), replacement = (int)FieldValue(jcn, 2);

            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;
            var place = Place(guild.Id, who);
            if (place == null || !place.A(DroitsGuilde.GererLesRangs) || !place.AuDessus(rank) || !place.AuDessus(replacement))
            {
                await RefuseAsync(stream, "sans_droit", $"supprimer le rang {rank}");
                return;
            }

            var moved = GuildStore.Members(guild.Id).Where(m => m.Rank == rank).Select(m => m.CharacterId).ToList();
            if (!GuildStore.DeleteRank(guild.Id, rank, replacement))
            {
                await RefuseAsync(stream, "rang_refuse", $"supprimer le rang {rank}");
                return;
            }

            await RanksChangedAsync(guild);
            foreach (long id in moved)
            {
                var member = GuildStore.MemberOf(id);
                var character = DatabaseManager.GetCharacterById(id);
                if (member == null || character == null) continue;
                await TellEveryoneAsync(guild, ConnectionProtocol.Push(Op.Jgz, MemberUpdated(member, character)));
            }
            Console.WriteLine($"[Guilde] Rang {rank} de « {guild.Name} » supprimé : {moved.Count} membre(s) au rang {replacement}.");
        }

        /// <summary>Monter ou descendre des rangs (jcu { f1 rangs, chacun avec son ordre f4.f3 }).</summary>
        public static async Task ReorderRanksAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jcu = ConnectionProtocol.ReadPayload(frame, GuildProtocol.ReorderRanks);
            if (jcu == null) return;
            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;

            var asked = new List<(int Id, long Order)>();
            foreach (var field in ProtoMessage.Parse(jcu).Fields)
            {
                if (field.FieldNumber != 1 || field.WireType != 2) continue;
                int id = (int)FieldValue(field.BytesValue, 5);
                long order = 0;
                var look = ProtoMessage.Parse(field.BytesValue).Fields.Find(f => f.FieldNumber == 4 && f.WireType == 2);
                if (look != null) order = FieldValue(look.BytesValue, 3);
                asked.Add((id, order));
            }
            var sequence = asked.OrderBy(r => r.Order).Select(r => r.Id).ToList();

            if (Place(guild.Id, who)?.PeutReordonner(sequence) != true)
            {
                await RefuseAsync(stream, "sans_droit", "ranger les rangs");
                await SendRanksAsync(stream, guild);
                return;
            }
            GuildStore.ReorderRanks(guild.Id, sequence);
            await RanksChangedAsync(guild);
            Console.WriteLine($"[Guilde] Rangs de « {guild.Name} » rangés : {string.Join(", ", sequence)}.");
        }

        // ─── Postuler ───────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// « Postuler » (jlw) : f11 le texte, f13 la guilde. Les dix autres chaînes décrivent le poste du
        /// joueur : elles ne sont ni lues, ni gardées.
        /// </summary>
        public static async Task SubmitApplicationAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jlw = ConnectionProtocol.ReadPayload(frame, GuildProtocol.SubmitApplication);
            if (jlw == null) return;
            await ApplyFromWindowAsync(stream, FieldValue(jlw, 13), FieldText(jlw, 11));
        }

        /// <summary>Changer sa candidature (jmo { f2 guilde, f3 texte }).</summary>
        public static async Task UpdateApplicationAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jmo = ConnectionProtocol.ReadPayload(frame, GuildProtocol.UpdateApplication);
            if (jmo == null) return;
            long guildId = FieldValue(jmo, 2);
            if (guildId == 0) guildId = GuildStore.ApplicationsBy(SessionContext.State.CharacterId).FirstOrDefault()?.GuildId ?? 0;
            await ApplyFromWindowAsync(stream, guildId, FieldText(jmo, 3));
        }

        private static async Task ApplyFromWindowAsync(NetworkStream stream, long guildId, string text)
        {
            long who = SessionContext.State.CharacterId;
            if (who == 0) return;
            if (GuildStore.GuildOf(who) != null)
            {
                await RefuseAsync(stream, "deja_une_guilde", "postuler");
                return;
            }
            var guild = GuildStore.ById(guildId);
            if (guild == null)
            {
                await RefuseAsync(stream, "guilde_introuvable", $"postuler à {guildId}");
                return;
            }
            await ApplyCoreAsync(who, guild, text);
            await WriteAsync(stream, Notice(TextesGuilde.Get(SessionContext.State.Language, "candidature_envoyee", guild.Name)));
        }

        /// <summary>Une candidature à la fois, comme la fenêtre du jeu : la nouvelle retire l'ancienne.</summary>
        private static async Task ApplyCoreAsync(long characterId, GuildStore.Guild guild, string message)
        {
            var before = GuildStore.ApplicationsBy(characterId);
            foreach (var old in before.Where(a => a.GuildId != guild.Id))
            {
                GuildStore.DropApplication(old.GuildId, characterId);
                var other = GuildStore.ById(old.GuildId);
                if (other != null) await ApplicationChangedAsync(other, GuildProtocol.ApplicationRemoved, old, characterId);
            }
            bool update = before.Any(a => a.GuildId == guild.Id);

            var application = GuildStore.Apply(characterId, guild.Id, Shorten(message, ReglagesGuilde.CandidatureMax()));
            string name = NameOf(characterId);

            if (!update)
            {
                byte[] aviso = ConnectionProtocol.Push(Op.Jma, GuildProtocol.BuildApplicationArrived(characterId, name));
                foreach (var session in Recruiters(guild.Id)) await SafeSendAsync(session, aviso);
            }
            await ApplicationChangedAsync(guild, update ? GuildProtocol.ApplicationUpdated : GuildProtocol.ApplicationAdded,
                                          application, characterId);

            var applicant = SessionRegistry.FindByCharacter(characterId);
            if (applicant != null) await SendMyApplicationAsync(applicant, guild, application);
            Console.WriteLine($"[Guilde] {name} ({characterId}) {(update ? "change sa candidature pour" : "postule à")} « {guild.Name} ».");
        }

        /// <summary>Retirer sa candidature (jlv, sans champ rempli).</summary>
        public static async Task CancelApplicationAsync(NetworkStream stream, byte[] frame)
        {
            long who = SessionContext.State.CharacterId;
            if (who == 0) return;
            foreach (var application in GuildStore.ApplicationsBy(who))
            {
                if (!GuildStore.DropApplication(application)) continue;
                var guild = GuildStore.ById(application.GuildId);
                if (guild != null) await ApplicationChangedAsync(guild, GuildProtocol.ApplicationRemoved, application, who);
            }
            await WriteAsync(stream, ConnectionProtocol.Push(GuildProtocol.ApplicationCancelled, GuildProtocol.BuildApplicationCancelled()));
        }

        /// <summary>« Ma candidature ? » (jlu, à l'ouverture de l'annuaire).</summary>
        public static async Task MyApplicationAsync(NetworkStream stream, byte[] frame)
        {
            long who = SessionContext.State.CharacterId;
            var application = who == 0 ? null : GuildStore.ApplicationsBy(who).FirstOrDefault();
            var guild = application == null ? null : GuildStore.ById(application.GuildId);
            if (guild == null)
            {
                await WriteAsync(stream, ConnectionProtocol.Push(Op.Jme, Array.Empty<byte>()));
                return;
            }
            await SendMyApplicationAsync(SessionContext.Current, guild, application);
        }

        private static async Task SendMyApplicationAsync(GameSession session, GuildStore.Guild guild, GuildStore.Application application)
        {
            var character = DatabaseManager.GetCharacterById(application.CharacterId);
            string name = NameOf(application.CharacterId);
            await SafeSendAsync(session, ConnectionProtocol.Push(Op.Jme, GuildProtocol.BuildMyApplication(
                guild, application, name, character?.Level ?? 1, session.AccountId, name, "")));
        }

        /// <summary>Les membres connectés qui traitent les candidatures.</summary>
        private static List<GameSession> Recruiters(long guildId)
        {
            var ranks = GuildStore.Ranks(guildId);
            var found = new List<GameSession>();
            foreach (var member in GuildStore.Members(guildId))
            {
                if (!new PlaceDansLaGuilde(member.CharacterId, member.Rank, ranks).A(DroitsGuilde.GererLesEntrees)) continue;
                var session = SessionRegistry.FindByCharacter(member.CharacterId);
                if (session != null) found.Add(session);
            }
            return found;
        }

        /// <summary>La liste des candidatures et la pastille, en direct chez ceux qui les traitent.</summary>
        private static async Task ApplicationChangedAsync(GuildStore.Guild guild, int change, GuildStore.Application application, long by)
        {
            var character = DatabaseManager.GetCharacterById(application.CharacterId);
            string name = NameOf(application.CharacterId);
            byte[] changed = ConnectionProtocol.Push(Op.Jly, GuildProtocol.BuildApplicationChanged(
                change, application, name, character?.Level ?? 1, character?.AccountId ?? 0, name, "", by));
            byte[] waiting = ConnectionProtocol.Push(GuildProtocol.ApplicationsWaiting,
                GuildProtocol.BuildApplicationsWaiting(GuildStore.Applications(guild.Id).Count));
            foreach (var session in Recruiters(guild.Id))
            {
                await SafeSendAsync(session, changed);
                await SafeSendAsync(session, waiting);
            }
        }

        private static async Task TellApplicantAsync(long applicant, GuildStore.Guild guild, bool accepted)
        {
            var session = SessionRegistry.FindByCharacter(applicant);
            if (session != null)
                await SafeSendAsync(session, ConnectionProtocol.Push(GuildProtocol.ApplicationAnswered,
                    GuildProtocol.BuildApplicationAnswered(guild, accepted)));
        }

        private static string FieldText(byte[] payload, int number)
        {
            foreach (var field in ProtoMessage.Parse(payload).Fields)
            {
                if (field.FieldNumber == number && field.WireType == 2) return System.Text.Encoding.UTF8.GetString(field.BytesValue);
            }
            return "";
        }

        // ─── Entrer dans le monde, en sortir ────────────────────────────────────────────────────

        /// <summary>
        /// Après le bloc d'entrée du jeu (étape D1b-122) : les vrais rangs, l'appartenance sans annonce
        /// (jhe), les membres et la tête. Le bloc d'entrée envoie les rangs du modèle, après l'appartenance :
        /// le jeu ne connaissait alors aucun droit du joueur jusqu'à l'ouverture de la fenêtre de guilde.
        /// </summary>
        internal static async Task EnteredWorldAsync(GameSession session)
        {
            long who = session.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;

            await SafeSendAsync(session, ConnectionProtocol.Push(Op.Jco, GuildProtocol.BuildRanks(GuildStore.Ranks(guild.Id))));
            await SafeSendAsync(session, ConnectionProtocol.Push(Op.Jhe,
                GuildProtocol.BuildActorGuild(guild, GuildStore.RankOf(who), GuildStore.ContributedBy(who))));
            var members = GuildStore.Members(guild.Id);
            foreach (var frame in MemberFrames(members)) await SafeSendAsync(session, frame);
            await SafeSendAsync(session, Header(guild, members.Count));
            if (Place(guild.Id, who)?.A(DroitsGuilde.GererLesEntrees) == true)
            {
                await SafeSendAsync(session, ConnectionProtocol.Push(GuildProtocol.ApplicationsWaiting,
                    GuildProtocol.BuildApplicationsWaiting(GuildStore.Applications(guild.Id).Count)));
            }
            await PresenceChangedAsync(guild, who, SessionRegistry.FindByCharacterVisible(who) != null);
            Console.WriteLine($"[Guilde] Rangs et membres de « {guild.Name} » envoyés à {who} à son entrée.");
        }

        /// <summary>Parti du jeu : plus d'invitation en attente, et « hors ligne » chez les autres.</summary>
        internal static async Task LeftWorldAsync(long who)
        {
            if (who == 0 || SessionRegistry.FindByCharacter(who) is { IsInWorld: true }) return;
            if (_invitations.TryRemove(who, out var invitation))
                await EndInvitationAsync(who, invitation, GuildProtocol.StatusCancelled);
            await CancelInvitationsFromAsync(who);
            var guild = GuildStore.GuildOf(who);
            if (guild != null) await PresenceChangedAsync(guild, who, online: false);
        }

        private static async Task PresenceChangedAsync(GuildStore.Guild guild, long who, bool online)
        {
            var member = GuildStore.MemberOf(who);
            var character = DatabaseManager.GetCharacterById(who);
            if (member == null || character == null) return;
            byte[] update = ConnectionProtocol.Push(Op.Jgz, GuildProtocol.BuildMemberUpdated(
                member, character.Name, character.Level, character.AccountId, character.Breed,
                Achievements.PointsOf(who), GuildStore.ContributedBy(who), online));
            foreach (var other in GuildStore.Members(guild.Id))
            {
                if (other.CharacterId == who) continue;
                var session = SessionRegistry.FindByCharacter(other.CharacterId);
                if (session != null) await SafeSendAsync(session, update);
            }
        }
    }
}
