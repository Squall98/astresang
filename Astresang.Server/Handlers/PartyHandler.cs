using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Los grupos: invitar, aceptar, rechazar, salirse y ceder el mando.
    ///
    /// ─── El baile, medido en las seis capturas ──────────────────────────────────────────────
    ///
    /// Con los dos puntos de vista, que es lo que hacía falta: en unas capturas graba quien
    /// invita y en otras el invitado, y los mensajes no son los mismos.
    ///
    ///   invitar    C→S ime { nombre }        →  S→C ing (el grupo, contigo solo) + imf
    ///   te invitan                              S→C ijz { yo, quién, plazas, grupo, nombre }
    ///   detalles   C→S imd { grupo }         →  S→C ilb   (NO implementado: el botón
    ///                                                      «Detalles» de la ventanita no
    ///                                                      contesta nada todavía)
    ///   aceptar    C→S ijx { grupo }         →  S→C ing (el grupo entero)
    ///                                           y al que invitó: ink + lqn 1663
    ///   rechazar   C→S iki { grupo }         →  a ti ilo; al que invitó iko + imy
    ///   salir      C→S inh { grupo }         →  S→C ils { grupo }
    ///   ceder      C→S ima { quién, grupo }  →  S→C imk (vacío) + ilx { quién, grupo }
    ///   echar      C→S ili { grupo, quién }  →  al echado ils; ver <see cref="KickAsync"/>
    ///
    /// El <c>ili</c> es el único que no sale de las capturas sino del cliente en marcha: en las
    /// 34 carpetas no hay ni una vez que alguien expulse a nadie.
    ///
    /// Dos cosas que despistan y conviene tener presentes. Se invita por NOMBRE y se acepta por
    /// ID DE GRUPO: el ime lleva «Uber-Black» en texto y el ijx lleva 71272. Y el grupo se crea
    /// AL INVITAR, antes de que el otro conteste, por eso el ing con un solo miembro llega
    /// enseguida; si el otro dice que no, se deshace solo.
    ///
    /// El cambio de jefe NO reenvía el grupo: manda un ilx de once bytes. Se comprobó comparando
    /// la ficha del mismo grupo antes y después, y lo único que cambia es su campo 4.
    ///
    /// ─── Por qué no se formaba el grupo ─────────────────────────────────────────────────────
    ///
    /// La primera versión mandaba una hoja de miembro con el nombre, el nivel y la raza y nada
    /// más. La invitación salía y el aceptar viajaba, pero en pantalla no aparecía el grupo, y
    /// además el que invitaba ya no podía invitar a nadie más: el servidor daba el grupo por
    /// hecho y el cliente no. Faltaba el ASPECTO, que es con lo que dibuja el retrato de cada
    /// miembro. Ahora la hoja va entera; ver <see cref="MemberSheet"/>.
    /// </summary>
    public static class PartyHandler
    {
        // ─── Invitar ────────────────────────────────────────────────────────────

        public static async Task InviteAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? ime = ConnectionProtocol.ReadPayload(payload, Op.Ime);
            if (ime == null) return;

            string target = NameIn(ime);
            if (target.Length == 0) return;

            long meId = SessionContext.State.CharacterId;
            string meName = SessionContext.State.CharacterName;

            if (string.Equals(target, meName, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"[Groupe] {meName} essaie de s'inviter lui-même.");
                return;
            }

            var guest = SessionRegistry.FindByNameVisible(target); // étape DP-41 : un MJ invisible n'est pas là
            if (guest == null)
            {
                Console.WriteLine($"[Groupe] {meName} invite « {target} », qui n'est pas connecté.");
                return;
            }
            if (await Ajouts.Social.ServiceSocial.RefuseLInvitationAsync(stream, guest)) return; // étape D1b-31 : ignoré ou bloqué

            if (Parties.IsInParty(guest.State.CharacterId))
            {
                Console.WriteLine($"[Groupe] {guest.State.CharacterName} est déjà dans un groupe.");
                return;
            }

            // El grupo se crea al invitar, no al aceptar: es lo que hace el servidor real.
            var party = Parties.Of(meId);
            bool nuevo = party == null;
            party ??= Parties.Create(meId);

            if (!Parties.Invite(party, guest.State.CharacterId, meId))
            {
                Console.WriteLine($"[Groupe] Impossible d'inviter {guest.State.CharacterName}.");
                if (nuevo) Parties.Dissolve(party);
                return;
            }

            if (nuevo)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ing, BuildParty(party)));
            }

            // Y el invitado, en la lista de quien invita, con el letrero de que está pendiente.
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Imf, BuildPending(guest.State.CharacterId, meId, party.Id)));

            await guest.SendAsync(ConnectionProtocol.Push(Op.Ijz,
                ConnectionProtocol.BuildPartyInvitation(guest.State.CharacterId, meId, meName,
                                                        party.Id, Parties.MaxMembers)));

            Console.WriteLine($"[Groupe] {meName} invite {guest.State.CharacterName} " +
                              $"dans le groupe {party.Id}.");
        }

        // ─── Aceptar ────────────────────────────────────────────────────────────

        public static async Task AcceptAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? ijx = ConnectionProtocol.ReadPayload(payload, Op.Ijx);
            if (ijx == null) return;

            int partyId = (int)VarField(ijx, 1);
            var party = Parties.Get(partyId);
            long meId = SessionContext.State.CharacterId;
            if (party == null || !Parties.Accept(party, meId))
            {
                Console.WriteLine($"[Groupe] Acceptation sans invitation : groupe {partyId}.");
                return;
            }
            // Groupe rejoint, pour le score des comptes suspects (DP-26) : qui rejoint, quel groupe, le compte du chef.
            ActivityJournal.Current.Write("groupe.rejoint", SessionContext.Current.AccountId, meId,
                new { groupe = party.Id, chef = party.LeaderId, chefCompte = DatabaseManager.GetCharacterById(party.LeaderId)?.AccountId ?? 0 });

            // A quien acepta, el grupo entero.
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ing, BuildParty(party)));

            // Y a los demás, sólo el que entra: el grupo entero no se reenvía.
            string meName = SessionContext.State.CharacterName;
            byte[] entra = ConnectionProtocol.Push(Op.Ink,
                Pb.New().Var(1, party.Id).Msg(2, BuildMember(meId)).Build());

            foreach (long otro in Parties.MembersOf(party))
            {
                if (otro == meId) continue;
                var sesion = SessionRegistry.FindByCharacter(otro);
                if (sesion == null) continue;

                await sesion.SendAsync(entra);
            }

            // Comme le serveur officiel, celui qui entre suit le chef : la flèche vers lui sur la carte, et le
            // chef lit « {0} suit ton déplacement » (le lqn 1663 des captures, envoyé avant à tout le groupe).
            await Ajouts.Social.SuiviGroupe.CommencerAsync(SessionContext.Current, party.LeaderId, party.Id); // étape D1b-31
            await Ajouts.CombatsGroupe.RejoindreAutomatique.AnnoncerEntreeAsync(meId); // étape D1b-246

            Console.WriteLine($"[Groupe] {meName} entre dans le groupe {party.Id} " +
                              $"({Parties.MembersOf(party).Count} membres).");
        }

        // ─── Rechazar ───────────────────────────────────────────────────────────

        public static async Task RefuseAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? iki = ConnectionProtocol.ReadPayload(payload, Op.Iki);
            if (iki == null) return;

            int partyId = (int)VarField(iki, 2);
            var party = Parties.Get(partyId);
            long meId = SessionContext.State.CharacterId;
            if (party == null) return;

            long hostId = Parties.Refuse(party, meId);
            if (hostId == 0) return;

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ilo,
                    ConnectionProtocol.BuildInvitationClosed(partyId, hostId)));

            // Al que invitó: quítale de la lista. Y si el grupo se queda con uno, se deshace —los
            // dos mensajes llegan pegados en el servidor real, en el mismo segmento.
            var host = SessionRegistry.FindByCharacter(hostId);
            if (host != null)
            {
                await host.SendAsync(ConnectionProtocol.Push(Op.Iko,
                    ConnectionProtocol.BuildInvitationWithdrawn(meId, partyId)));

                if (Parties.MembersOf(party).Count <= 1)
                {
                    await host.SendAsync(ConnectionProtocol.Push(Op.Imy,
                        ConnectionProtocol.BuildPartyDissolved(partyId)));
                    Parties.Dissolve(party);
                }
            }

            Console.WriteLine($"[Groupe] {SessionContext.State.CharacterName} refuse le groupe {partyId}.");
        }

        // ─── Salirse ────────────────────────────────────────────────────────────

        public static async Task LeaveAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? inh = ConnectionProtocol.ReadPayload(payload, Op.Inh);
            if (inh == null) return;

            int partyId = (int)VarField(inh, 2);
            var party = Parties.Get(partyId);
            long meId = SessionContext.State.CharacterId;
            if (party == null) return;

            var salida = Parties.Leave(party, meId);

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ils, ConnectionProtocol.BuildPartyLeft(partyId)));

            await AnnounceGoneAsync(party, partyId, salida);

            Console.WriteLine($"[Groupe] {SessionContext.State.CharacterName} quitte le groupe " +
                              $"{partyId}{(salida.Dissolved ? ", qui est dissous" : "")}.");
        }

        // ─── Expulsar ───────────────────────────────────────────────────────────

        /// <summary>
        /// Echar a alguien del grupo. El cliente lo pide con
        ///
        ///   ili { f1: el grupo, f2: a quién }
        ///
        /// que es lo único de todo esto que está medido del cliente de verdad: no hay ninguna
        /// captura en la que se expulse a nadie, ni siquiera entre las 34 carpetas.
        ///
        /// Por eso al que se queda dentro NO se le manda un mensaje propio de «a fulano lo han
        /// echado». Existe —el cliente tiene su manejador para el <c>inc</c>—, pero su forma no
        /// está medida y el .proto se equivoca de numeración lo bastante a menudo como para no
        /// fiarse. Se manda el grupo entero, que sí está medido y dice la verdad.
        ///
        /// Con dos personas, que es el caso normal, ni se plantea: el grupo se queda con uno y se
        /// deshace, y el <c>imy</c> de deshacerlo sí está medido.
        /// </summary>
        public static async Task KickAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? ili = ConnectionProtocol.ReadPayload(payload, Op.Ili);
            if (ili == null) return;

            int partyId = (int)VarField(ili, 1);
            long quien = VarField(ili, 2);
            var party = Parties.Get(partyId);
            if (party == null || quien == 0) return;

            long meId = SessionContext.State.CharacterId;
            string meName = SessionContext.State.CharacterName;

            // Sólo el jefe echa, y para irse uno mismo está el inh.
            if (party.LeaderId != meId)
            {
                Console.WriteLine($"[Groupe] {meName} essaie d'exclure du groupe {partyId} sans en être le chef.");
                return;
            }
            if (quien == meId) return;

            // Si todavía no había contestado a la invitación, no se le echa: se le retira.
            long host = Parties.Refuse(party, quien);
            if (host != 0)
            {
                await WithdrawAsync(stream, party, partyId, quien, host);
                Console.WriteLine($"[Groupe] {meName} retire l'invitation de {quien} au groupe {partyId}.");
                return;
            }

            if (!Parties.MembersOf(party).Contains(quien)) return;

            var salida = Parties.Leave(party, quien);

            var echado = SessionRegistry.FindByCharacter(quien);
            if (echado != null)
            {
                await echado.SendAsync(ConnectionProtocol.Push(Op.Ils,
                    ConnectionProtocol.BuildPartyLeft(partyId)));
            }

            await AnnounceGoneAsync(party, partyId, salida);

            Console.WriteLine($"[Groupe] {meName} exclut " +
                              $"{echado?.State.CharacterName ?? quien.ToString()} du groupe " +
                              $"{partyId}{(salida.Dissolved ? ", qui est dissous" : "")}.");
        }

        /// <summary>
        /// Retirar una invitación que aún no se había contestado. Es lo mismo que manda el
        /// servidor real cuando el invitado dice que no, pero al revés: aquí lo corta quien
        /// invitó.
        /// </summary>
        private static async Task WithdrawAsync(NetworkStream stream, Managers.Parties.Party party,
                                                int partyId, long guestId, long hostId)
        {
            var guest = SessionRegistry.FindByCharacter(guestId);
            if (guest != null)
            {
                await guest.SendAsync(ConnectionProtocol.Push(Op.Ilo,
                    ConnectionProtocol.BuildInvitationClosed(partyId, hostId)));
            }

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iko,
                    ConnectionProtocol.BuildInvitationWithdrawn(guestId, partyId)));

            if (Parties.MembersOf(party).Count <= 1)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Imy, ConnectionProtocol.BuildPartyDissolved(partyId)));
                Parties.Dissolve(party);
            }
        }

        /// <summary>
        /// A los que se quedan: o el grupo se ha deshecho, o hay jefe nuevo y una lista nueva.
        ///
        /// Lo usan los tres caminos por los que alguien deja de estar —irse, que le echen y
        /// desconectarse— porque lo que ve el resto es lo mismo en los tres.
        /// </summary>
        private static async Task AnnounceGoneAsync(
            Managers.Parties.Party party, int partyId,
            (IReadOnlyList<long> Remaining, bool Dissolved, long NewLeader) salida)
        {
            foreach (long otro in salida.Remaining)
            {
                var sesion = SessionRegistry.FindByCharacter(otro);
                if (sesion == null) continue;

                if (salida.Dissolved)
                {
                    await sesion.SendAsync(ConnectionProtocol.Push(Op.Imy,
                        ConnectionProtocol.BuildPartyDissolved(partyId)));
                    continue;
                }

                // Si el que se iba mandaba, el mando pasa al siguiente que entró: un grupo sin
                // jefe no lo entiende el cliente.
                if (salida.NewLeader != 0)
                {
                    await sesion.SendAsync(ConnectionProtocol.Push(Op.Ilx,
                        ConnectionProtocol.BuildPartyLeader(salida.NewLeader, partyId)));
                }
                await sesion.SendAsync(ConnectionProtocol.Push(Op.Ing, BuildParty(party)));
            }
        }

        // ─── Ceder el mando ─────────────────────────────────────────────────────

        public static async Task PromoteAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? ima = ConnectionProtocol.ReadPayload(payload, Op.Ima);
            if (ima == null) return;

            long nuevo = VarField(ima, 1);
            int partyId = (int)VarField(ima, 3);
            var party = Parties.Get(partyId);
            if (party == null || party.LeaderId != SessionContext.State.CharacterId) return;
            if (!Parties.Promote(party, nuevo)) return;

            // El imk va vacío del todo: ni siquiera lleva carga.
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Imk));

            foreach (long quien in Parties.MembersOf(party))
            {
                var sesion = SessionRegistry.FindByCharacter(quien);
                if (sesion == null) continue;
                await sesion.SendAsync(ConnectionProtocol.Push(Op.Ilx,
                    ConnectionProtocol.BuildPartyLeader(nuevo, partyId)));
            }

            Console.WriteLine($"[Groupe] Le groupe {partyId} a maintenant pour chef {nuevo}.");
        }

        /// <summary>Alguien se ha desconectado: sale del grupo sin decir nada.</summary>
        public static async Task DisconnectedAsync(long characterId)
        {
            var party = Parties.Of(characterId);
            if (party == null) return;

            int partyId = party.Id;
            await AnnounceGoneAsync(party, partyId, Parties.Leave(party, characterId));
        }

        // ─── Grouper depuis le serveur (étape D1b-21, recherche de donjon) ──────

        /// <summary>
        /// Met ces personnages dans un même groupe, comme s'ils avaient accepté une invitation : le
        /// groupe déjà formé de l'un d'eux s'il y en a un (la file n'en prend qu'un par groupe trouvé),
        /// sinon un nouveau autour du premier. Celui qui était dans un autre groupe le quitte d'abord.
        /// Chacun reçoit le groupe entier, les autres seulement le nouveau venu (le même chemin
        /// qu'une invitation acceptée).
        /// </summary>
        public static async Task<Managers.Parties.Party?> FormerAsync(IReadOnlyList<long> ids)
        {
            if (ids.Count < 2) return null;

            Managers.Parties.Party? party = null;
            foreach (long id in ids)
            {
                var p = Parties.Of(id);
                if (p != null && Parties.IsInParty(id)) { party = p; break; }
            }

            if (party == null)
            {
                var autre = Parties.Of(ids[0]);
                if (autre != null) Parties.Refuse(autre, ids[0]);
                party = Parties.Create(ids[0]);
                var chef = SessionRegistry.FindByCharacter(ids[0]);
                if (chef != null) await chef.SendAsync(ConnectionProtocol.Push(Op.Ing, BuildParty(party)));
            }

            foreach (long id in ids)
            {
                if (Parties.MembersOf(party).Contains(id)) continue;

                var ancien = Parties.Of(id);
                if (ancien != null && ancien.Id != party.Id)
                {
                    if (Parties.IsInParty(id))
                    {
                        int ancienId = ancien.Id;
                        await AnnounceGoneAsync(ancien, ancienId, Parties.Leave(ancien, id));
                        var lui = SessionRegistry.FindByCharacter(id);
                        if (lui != null)
                            await lui.SendAsync(ConnectionProtocol.Push(Op.Imy, ConnectionProtocol.BuildPartyDissolved(ancienId)));
                    }
                    else Parties.Refuse(ancien, id);
                }

                if (!Parties.Invite(party, id, party.LeaderId) || !Parties.Accept(party, id))
                {
                    Console.WriteLine($"[Groupe] {id} n'a pas pu entrer dans le groupe {party.Id} (recherche de donjon).");
                    continue;
                }

                var sesion = SessionRegistry.FindByCharacter(id);
                if (sesion != null) await sesion.SendAsync(ConnectionProtocol.Push(Op.Ing, BuildParty(party)));

                byte[] entra = ConnectionProtocol.Push(Op.Ink, Pb.New().Var(1, party.Id).Msg(2, BuildMember(id)).Build());
                foreach (long otro in Parties.MembersOf(party))
                {
                    if (otro == id) continue;
                    var s = SessionRegistry.FindByCharacter(otro);
                    if (s != null) await s.SendAsync(entra);
                }
                await Ajouts.CombatsGroupe.RejoindreAutomatique.AnnoncerEntreeAsync(id); // étape D1b-246
                Console.WriteLine($"[Groupe] {id} entre dans le groupe {party.Id} par la recherche de donjon " +
                                  $"({Parties.MembersOf(party).Count} membres).");
            }

            return party;
        }

        // ─── Piezas ─────────────────────────────────────────────────────────────

        /// <summary>
        /// El grupo entero (ing): { f1 (repetido): miembro, f4: el jefe, f5: 1, f6: 1,
        /// f7: el grupo, f10: plazas }.
        ///
        /// El orden en que van los miembros da igual: el cliente los pinta de arriba abajo
        /// ordenados por iniciativa, no por como lleguen.
        /// </summary>
        private static byte[] BuildParty(Managers.Parties.Party party)
        {
            var ing = Pb.New();
            foreach (long quien in Parties.MembersOf(party)) ing.Msg(1, BuildMember(quien));

            return ing
                .Var(4, party.LeaderId)
                .Var(5, 1)
                .Var(6, 1)
                .Var(7, party.Id)
                .Var(10, Parties.MaxMembers)
                .Build();
        }

        /// <summary>Un miembro: { f1: su hoja, f2: su id }. Igual dentro del ing que del ink.</summary>
        private static Pb BuildMember(long characterId)
            => Pb.New().Bytes(1, MemberSheet(characterId)).Var(2, characterId);

        /// <summary>
        /// La hoja de un miembro. Es la MISMA que la de la lista de personajes —nombre, nivel,
        /// sexo, aspecto y raza— más lo que el grupo añade:
        ///
        ///   f2: nombre   f3: nivel
        ///   f4 { f2 { f1: lo del grupo, f3: sexo }, f6: el aspecto, f7: la raza }
        ///
        /// y lo del grupo, que se mete en el mismo hueco donde iba el sexo:
        ///
        ///   f2 { f1: 1 }
        ///   f4 { f1: mapa, f2: x, f4: subzona, f5: y }
        ///   f7 { f1: 5, f3: prospección, f4: vida, f6: vida máxima }
        ///   f8: iniciativa
        ///
        /// La posición está COMPROBADA contra la base: los cuatro mapas que salen en las capturas
        /// —130286592, 217056262, 212600322 y 88212757— dan en MapPositions exactamente las x, las
        /// y y las subzonas que llevan los mensajes, hasta la última cifra. Las coordenadas
        /// negativas viajan en complemento a dos de 64 bits, no en zigzag.
        ///
        /// ─── Esto es lo que faltaba ─────────────────────────────────────────────────────────
        ///
        /// La hoja que se mandaba antes llevaba nombre, nivel y raza y nada más. Sin el aspecto el
        /// cliente no tiene con qué dibujar el retrato del miembro, y el grupo no llegaba a
        /// formarse: la invitación salía, el aceptar viajaba, el servidor daba el grupo por hecho
        /// —y por eso ya no dejaba invitar a nadie más— pero en pantalla no aparecía nada.
        /// </summary>
        private static byte[] MemberSheet(long characterId)
        {
            var character = DatabaseManager.GetCharacterById(characterId);
            if (character == null) return Array.Empty<byte>();

            var session = SessionRegistry.FindByCharacter(characterId);

            // El bloque del sexo es el mismo hueco donde el grupo mete lo suyo: el sexo en su f3
            // y lo del grupo en su f1.
            var enElGrupo = Pb.New();
            if (session != null) enElGrupo.Bytes(1, PartyInfo(session));
            enElGrupo.VarIfNotZero(3, character.Sex);

            var traits = Pb.New()
                .Msg(2, enElGrupo)
                .Bytes(6, BreedLookTable.BuildLook(
                    character.Breed, character.Sex, character.HeadId, null, character.Id))
                .VarIfNotZero(7, character.Breed);

            return Pb.New()
                .Str(2, character.Name)
                .VarIfNotZero(3, session?.State.CharacterLevel ?? character.Level)
                .Msg(4, traits)
                .Build();
        }

        /// <summary>
        /// El invitado que todavía no ha contestado, para la lista de quien invita (imf):
        ///
        ///   f2: el grupo
        ///   f3 { f1: su aspecto, f2: su nombre, f3: su id, f5: quien invita, f6 { f1: 1 }, f8: su raza }
        ///
        /// El aspecto que va aquí es el MISMO que luego lleva su hoja al entrar: en la captura del
        /// que invita, los bytes del imf y los del ink son idénticos.
        /// </summary>
        private static byte[] BuildPending(long guestId, long hostId, int partyId)
        {
            var character = DatabaseManager.GetCharacterById(guestId);
            if (character == null) return Pb.New().Var(2, partyId).Build();

            return Pb.New()
                .Var(2, partyId)
                .Msg(3, Pb.New()
                    .Bytes(1, BreedLookTable.BuildLook(
                        character.Breed, character.Sex, character.HeadId, null, character.Id))
                    .Str(2, character.Name)
                    .Var(3, guestId)
                    .Var(5, hostId)
                    .Msg(6, Pb.New().Var(1, 1))
                    .VarIfNotZero(8, character.Breed))
                .Build();
        }

        /// <summary>
        /// El f1 del bloque de vida, que vale 5 en las cuatro fichas capturadas —dos personajes
        /// distintos, tres capturas— y no cambia con el nivel ni con la raza. No sabemos qué es,
        /// así que va el número que manda el juego: dejarlo fuera no es lo mismo que mandarlo.
        /// </summary>
        private const int UnknownLifeF1 = 5;

        /// <summary>
        /// Lo que el grupo añade a la hoja: dónde está, cuánta vida tiene y con qué iniciativa.
        ///
        /// La vida, la prospección y la iniciativa son las DEL MIEMBRO, no las de quien pregunta,
        /// así que se calculan dentro de su sesión. Vida y vida máxima van iguales porque fuera de
        /// combate el emulador no lleva la cuenta de la que le falta a nadie; en las cuatro fichas
        /// capturadas también salen iguales.
        ///
        /// Hay un quinto campo, el f5, que vale 2, 3 o 4 y no cambia para un mismo personaje entre
        /// capturas. No se ha podido averiguar qué es —no es la raza, ni el nivel, ni el mapa— así
        /// que no se manda: mejor el cero de proto3 que un número inventado.
        /// </summary>
        private static byte[] PartyInfo(GameSession session)
        {
            var state = session.State;
            var map = MapManager.GetMapInfo(state.MapId);

            int life, initiative, prospecting;
            using (SessionContext.Push(session))
            {
                life = StatsHandler.GetPlayerMaxHp();
                initiative = StatsHandler.GetPlayerInitiative();
                prospecting = StatsHandler.GetPlayerProspecting();
            }

            var info = Pb.New().Msg(2, Pb.New().Var(1, 1));

            if (map != null)
            {
                info.Msg(4, Pb.New()
                    .Var(1, state.MapId)
                    .VarIfNotZero(2, map.PosX)
                    .VarIfNotZero(4, map.SubAreaId)
                    .VarIfNotZero(5, map.PosY));
            }

            return info
                .Msg(7, Pb.New()
                    .Var(1, UnknownLifeF1)
                    .VarIfNotZero(3, prospecting)
                    .VarIfNotZero(4, life)
                    .VarIfNotZero(6, life))
                .VarIfNotZero(8, initiative)
                .Build();
        }

        /// <summary>El nombre que lleva un ime: va en f1.f4.f1, tres capas dentro.</summary>
        private static string NameIn(byte[] ime)
        {
            foreach (var uno in ProtoMessage.Parse(ime).Fields)
            {
                if (uno.FieldNumber != 1 || uno.WireType != 2) continue;
                foreach (var cuatro in ProtoMessage.Parse(uno.BytesValue).Fields)
                {
                    if (cuatro.FieldNumber != 4 || cuatro.WireType != 2) continue;
                    foreach (var nombre in ProtoMessage.Parse(cuatro.BytesValue).Fields)
                    {
                        if (nombre.FieldNumber != 1 || nombre.WireType != 2) continue;
                        try
                        {
                            return System.Text.Encoding.UTF8.GetString(nombre.BytesValue);
                        }
                        catch (Exception) { return ""; }
                    }
                }
            }
            return "";
        }

        private static long VarField(byte[] payload, int number)
        {
            foreach (var field in ProtoMessage.Parse(payload).Fields)
            {
                if (field.FieldNumber == number && field.WireType == 0) return field.VarIntValue;
            }
            return 0;
        }
    }
}
