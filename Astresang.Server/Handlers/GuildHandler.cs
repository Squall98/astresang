using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Guilde;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// El gremio: crearlo, mostrarlo y abandonarlo. La base sobre la que irán la tienda, el cofre
    /// y las raids.
    ///
    /// Medido en las 12 capturas de Gremio/. Al crear (jjg) el servidor real contesta con el
    /// gremio al que ahora perteneces (jgw), sus rangos (jco), su cabecera (jhh) y tu ficha de
    /// miembro (jgu); al abrir la ventana repite jco, jgu y jhh; al salir (jho) confirma con khj.
    /// Lo que aún no se toca -candidaturas, permisos, contribuciones- se deja dicho.
    /// </summary>
    /// <remarks>
    /// Étape D1b-122 : les droits des rangs sont appliqués (<see cref="PlaceDansLaGuilde"/>) et les
    /// boutons du jeu reliés ; la suite de cette classe est dans
    /// <c>Astresang/Guilde/GuildHandler.Boutons.cs</c>.
    /// </remarks>
    public static partial class GuildHandler
    {
        /// <summary>La gremialogema, el objeto que se gasta al fundar. «Gremialogema» en el catálogo del cliente.</summary>
        public const int GuildalogemTemplate = 1575;

        /// <summary>
        /// El Templo de los Gremios y su altar, donde empieza la fundación.
        /// </summary>
        /// <remarks>
        /// Medido en la captura de fundar «Astresang»: el jugador pulsa el elemento 480310 del mapa
        /// 106169344 -«The Guild Temple», al norte del pueblo de Amakna, casilla 326 en los datos
        /// del mapa-, el servidor contesta iwn con la habilidad 184 y un jjc vacío, y el cliente
        /// abre su editor de nombre y emblema. Sin ese jjc el editor no se abre nunca, que es lo
        /// que llevó a escribir el comando.
        /// </remarks>
        public const long FoundingMap = 106169344;
        public const int FoundingAltar = 480310;
        public const int FoundingSkill = 184;
        public const int FoundingType = -1;

        // El emblema con el que funda el COMANDO, que no tiene editor: el de la captura de «Astresang».
        // Por el altar el emblema lo elige el jugador y esto no se usa.
        private const int DefaultEmblemSymbol = 165;
        private const int DefaultEmblemSymbolColor = 8;
        private const int DefaultEmblemBackground = 16744448;
        private const int DefaultEmblemSymbolRgb = 9476018;

        private static async Task WriteAsync(NetworkStream stream, byte[] frame)
            => await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, frame);

        /// <summary>
        /// El altar del templo: se ha pulsado, y se le abre al jugador el editor de fundación.
        /// </summary>
        /// <remarks>
        /// Se abre aunque no lleve gremialogema ni pueda fundar: la captura no enseña qué hace el
        /// servidor real en ese caso, y lo que sí enseña es que la gremialogema se gasta en el jjg,
        /// no aquí. Quien no la tenga se enterará al firmar, que es donde se comprueba.
        /// </remarks>
        public static async Task OpenFoundingAsync(NetworkStream stream, int elementId, int skillId)
        {
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Iwn,
                ConnectionProtocol.BuildElementInUse(elementId, skillId, SessionContext.State.CharacterId)));
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jjc, System.Array.Empty<byte>()));
            Console.WriteLine($"[Guilde] {SessionContext.State.CharacterName} ouvre l'éditeur de création.");
        }

        /// <summary>
        /// Crear un gremio (jjg): f1 el emblema {símbolo, color símbolo, fondo, color fondo}, f2
        /// el nombre, tal como los deja el editor. Pasa por <see cref="FoundAsync"/>.
        /// </summary>
        public static async Task CreateAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jjg = ConnectionProtocol.ReadPayload(frame, Op.Jjg);
            if (jjg == null) return;

            string name = "";
            int symbol = 0, symbolColor = 0, background = 0, symbolRgb = 0;
            foreach (var field in ProtoMessage.Parse(jjg).Fields)
            {
                if (field.FieldNumber == 2 && field.WireType == 2)
                {
                    name = System.Text.Encoding.UTF8.GetString(field.BytesValue);
                }
                else if (field.FieldNumber == 1 && field.WireType == 2)
                {
                    foreach (var e in ProtoMessage.Parse(field.BytesValue).Fields)
                    {
                        if (e.WireType != 0) continue;
                        if (e.FieldNumber == 1) symbol = (int)e.VarIntValue;
                        else if (e.FieldNumber == 2) symbolColor = (int)e.VarIntValue;
                        else if (e.FieldNumber == 3) background = (int)e.VarIntValue;
                        else if (e.FieldNumber == 5) symbolRgb = (int)e.VarIntValue;
                    }
                }
            }

            string fallo = await FoundAsync(stream, SessionContext.State.CharacterId, name,
                                            symbol, symbolColor, background, symbolRgb);
            if (fallo != null)
            {
                // Le refus de l'éditeur (étape D1b-122) : jhq { f1 pourquoi }, lu dans le client (fft.begw) ;
                // il rouvre l'éditeur et dit sa phrase. La ligne d'information garde la phrase précise.
                Console.WriteLine($"[Guilde] Création de « {name} » refusée : {fallo}.");
                await WriteAsync(stream, ConnectionProtocol.Push(Op.Jhq, GuildProtocol.BuildCreationRefused(CreationRefusal(fallo))));
                await WriteAsync(stream, ConnectionProtocol.Push(Op.Lqn,
                    ConnectionProtocol.BuildNotice(CommandTexts.Get(fallo, name))));
            }
        }

        internal static int CreationRefusal(string key) => key switch
        {
            "guild.create.invalidname" => GuildProtocol.CreationInvalidName,
            "guild.create.hasguild" => GuildProtocol.CreationAlreadyInGuild,
            "guild.create.exists" => GuildProtocol.CreationNameTaken,
            "guild.create.nogem" => GuildProtocol.CreationRequirementUnmet,
            _ => GuildProtocol.CreationFailed,
        };

        /// <summary>
        /// Funda por el comando, sin editor: el mismo camino con el emblema de la captura.
        /// Devuelve la clave del mensaje de error, o null si se ha creado.
        /// </summary>
        public static Task<string> CreateFromCommandAsync(NetworkStream stream, long founderCharacterId, string name)
            => FoundAsync(stream, founderCharacterId, name, DefaultEmblemSymbol, DefaultEmblemSymbolColor,
                          DefaultEmblemBackground, DefaultEmblemSymbolRgb);

        /// <summary>
        /// La fundación, una sola para el editor y para el comando: se comprueba todo, se gasta
        /// la gremialogema, se guarda el gremio y se le manda al fundador lo suyo.
        /// </summary>
        /// <remarks>
        /// Lo que sale después del jjg, en el orden de la captura: ium (la gremialogema que se
        /// va), jjs, jhq, jco, jgw, khi, jgu, jhh y un jsn que redibuja al fundador ya con el
        /// nombre del gremio debajo del suyo. El ium lo manda Equipment.TakeAsync, que es lo que
        /// quita el objeto; el iun de los pods que va detrás en la captura no se manda, que la
        /// gremialogema no pesa nada aquí; y el khi, con su 97 sin significado, tampoco.
        ///
        /// La gremialogema se gasta la ÚLTIMA, cuando todo lo demás ha pasado: una fundación que
        /// falle por el nombre no puede dejar al jugador sin la piedra.
        /// </remarks>
        private static async Task<string> FoundAsync(NetworkStream stream, long founderCharacterId, string name,
                                                     int symbol, int symbolColor, int background, int symbolRgb)
        {
            if (founderCharacterId == 0) return "guild.create.nocharacter";
            if (GuildStore.GuildOf(founderCharacterId) != null) return "guild.create.hasguild";

            name = (name ?? "").Trim();
            if (!IsValidGuildName(name)) return "guild.create.invalidname";
            if (GuildStore.ByName(name) != null) return "guild.create.exists";
            // Étape D1b-212 (n° 11) : la gemme se règle (guilde.creation_gemme, guilde.creation_gemme_objet).
            if (Ajouts.Guilde.ReglagesGuilde.CreationAvecGemme())
            {
                int gemme = Ajouts.Guilde.ReglagesGuilde.GemmeDeCreation();
                if (Equipment.HowMany(gemme) < 1) return "guild.create.nogem";
                if (!await Equipment.TakeAsync(stream, gemme, 1)) return "guild.create.nogem";
            }

            var guild = GuildStore.Create(founderCharacterId, name, symbol, symbolColor, background, symbolRgb);

            // jjs, jhq, jco, jgw, khi, jgu, jhh: el orden de la captura.
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jjs, System.Array.Empty<byte>()));
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jhq, System.Array.Empty<byte>()));
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jco, GuildProtocol.BuildDefaultRanks()));
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jgw,
                GuildProtocol.BuildGuildJoined(guild, GuildStore.RankOf(founderCharacterId))));
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Khi, GuildProtocol.BuildGoneNotice()));
            var members = GuildStore.Members(guild.Id);
            foreach (var frame in MemberFrames(members)) await WriteAsync(stream, frame);
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jhh, Ajouts.XpGuilde.ServiceXpGuilde.Entete(guild, members.Count)));

            var character = DatabaseManager.GetCharacterById(founderCharacterId);
            if (character != null)
            {
                await WriteAsync(stream, ConnectionProtocol.Push(Op.Jsn, ConnectionProtocol.BuildActorRefreshed(
                    character, SessionContext.State.CellId, SessionContext.State.Orientation,
                    SessionContext.Current.AccountId)));
            }

            // Étape D1b-91 : le maximum de pods change avec la guilde (bonus de son niveau, réglable dès le 1).
            await PodsPersonnage.EnvoyerAsync(founderCharacterId);

            Console.WriteLine($"[Guilde] {SessionContext.State.CharacterName} fonde « {name} » " +
                              "et dépense sa guildalogemme.");
            return null;
        }

        /// <summary>
        /// Lo que se admite como nombre de gremio.
        /// </summary>
        /// <remarks>
        /// NO está medido: la captura sólo funda «Astresang». Por el altar el nombre lo filtra el
        /// editor del propio cliente antes de mandarlo; esto es lo que se le pide a un nombre
        /// escrito a mano por el comando, y es la regla que trajo la PR #43.
        /// </remarks>
        internal static bool IsValidGuildName(string name)
        {
            if (name.Length < 3 || name.Length > 30) return false;
            foreach (char character in name)
            {
                if (!char.IsLetterOrDigit(character) && character != ' ' &&
                    character != '-' && character != '\'')
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Le manda a un personaje todo lo de su gremio: rangos, pertenencia, la lista de miembros y
        /// la cabecera. Al ENTRAR en el gremio.
        /// </summary>
        /// <remarks>
        /// Étape D1b-122, lu dans le client : les rangs (jco) AVANT l'appartenance (jgw), qui cherche le
        /// rang du joueur dans la liste déjà reçue (fft.begi) ; et les rangs de la guilde, pas le modèle.
        /// Le jgw affiche « vous avez rejoint la guilde » : il ne part qu'à l'entrée.
        /// </remarks>
        public static async Task SendGuildToOwnerAsync(NetworkStream stream, GuildStore.Guild guild, long characterId)
        {
            foreach (var frame in JoinFrames(guild, characterId))
                await WriteAsync(stream, frame);
        }

        private static List<byte[]> JoinFrames(GuildStore.Guild guild, long characterId)
        {
            var frames = new List<byte[]>
            {
                ConnectionProtocol.Push(Op.Jco, GuildProtocol.BuildRanks(GuildStore.Ranks(guild.Id))),
                ConnectionProtocol.Push(Op.Jgw, GuildProtocol.BuildGuildJoined(guild, GuildStore.RankOf(characterId))),
                // khi 97 : l'attitude « Étendard de Guilde », comme à la fondation ; le départ la retire (khj 97).
                ConnectionProtocol.Push(Op.Khi, GuildProtocol.BuildGoneNotice()),
            };
            var members = GuildStore.Members(guild.Id);
            frames.AddRange(MemberFrames(members));
            frames.Add(Header(guild, members.Count));
            // Étape D1b-221 : l'onglet Maisons de la fenêtre de guilde (jjs, les maisons partagées avec elle).
            if (Ajouts.Maisons.ReglagesMaisons.EstActif())
                frames.Add(ConnectionProtocol.Push(Op.Jjs, Ajouts.Maisons.Maisons.ListeDeLaGuilde(guild.Id)));
            return frames;
        }

        /// <summary>La tête de la fenêtre, avec la barre d'XP et les kamas de guilde à jour.</summary>
        private static byte[] Header(GuildStore.Guild guild, int members)
            => ConnectionProtocol.Push(Op.Jhh, Ajouts.XpGuilde.ServiceXpGuilde.Entete(GuildStore.ById(guild.Id) ?? guild, members));

        /// <summary>
        /// La lista de miembros: UN jgu con todos, porque el cliente sustituye su lista con cada uno
        /// (étape D1b-122; antes iba uno por miembro y sólo se veía el último).
        /// </summary>
        public static List<byte[]> MemberFrames(List<GuildStore.Member> members)
        {
            var entries = new List<(GuildStore.Member, string, int, long, int, int, int, bool)>();
            foreach (var member in members)
            {
                var character = DatabaseManager.GetCharacterById(member.CharacterId);
                if (character == null) continue;
                entries.Add((member, character.Name, character.Level, character.AccountId,
                             character.Breed, Achievements.PointsOf(member.CharacterId),
                             GuildStore.ContributedBy(member.CharacterId),
                             SessionRegistry.FindByCharacterVisible(member.CharacterId) != null));
            }
            var fuera = new List<byte[]>();
            if (entries.Count > 0) fuera.Add(ConnectionProtocol.Push(Op.Jgu, GuildProtocol.BuildMemberList(entries)));
            return fuera;
        }

        /// <summary>
        /// Abrir la ventana de gremio (jml / jii). El cliente la pide con una ráfaga de mensajes
        /// vacíos; el servidor real responde con los rangos, los miembros y la cabecera -sin el jgw,
        /// que diría otra vez «has entrado en el gremio»-. Si el personaje no tiene gremio, no hay
        /// nada que mandar.
        /// </summary>
        public static async Task OpenWindowAsync(NetworkStream stream, byte[] frame)
        {
            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jco, GuildProtocol.BuildRanks(GuildStore.Ranks(guild.Id))));
            var members = GuildStore.Members(guild.Id);
            foreach (var one in MemberFrames(members)) await WriteAsync(stream, one);
            await WriteAsync(stream, Header(guild, members.Count));
            if (Place(guild.Id, who)?.A(DroitsGuilde.GererLesEntrees) == true)
            {
                await WriteAsync(stream, ConnectionProtocol.Push(GuildProtocol.ApplicationsWaiting,
                    GuildProtocol.BuildApplicationsWaiting(GuildStore.Applications(guild.Id).Count)));
            }
        }

        /// <summary>El f2 del jiy que pide la ficha del anuario.</summary>
        public const int ProfileTab = 4;

        /// <summary>
        /// Una pestaña de la ventana (jiy). Con f2 = 4 se contesta la ficha del anuario (jci),
        /// que es el único par de la apertura medido suelto -dos veces en la captura de fundar
        /// «Astresang»-; sin f2, las contribuciones que quedan (jla), que es lo que ocupa su sitio en
        /// la ráfaga de apertura: cinco peticiones, cinco respuestas, y ésa es la que queda.
        /// </summary>
        public static async Task TabAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jiy = ConnectionProtocol.ReadPayload(frame, Op.Jiy);
            if (jiy == null) return;

            long tab = 0;
            foreach (var field in ProtoMessage.Parse(jiy).Fields)
            {
                if (field.FieldNumber == 2 && field.WireType == 0) tab = field.VarIntValue;
            }

            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;

            if (tab == ProfileTab)
            {
                await WriteAsync(stream, ConnectionProtocol.Push(Op.Jci, ProfileOf(guild)));
            }
            else if (tab == 0)
            {
                await WriteAsync(stream, ConnectionProtocol.Push(Op.Jla,
                    GuildProtocol.BuildContributionsLeft(GuildStore.ContributionsLeft(who))));
            }
        }

        /// <summary>La ficha del anuario de un gremio, con el nombre de su jefe puesto.</summary>
        private static byte[] ProfileOf(GuildStore.Guild guild)
        {
            var leader = GuildStore.LeaderOf(guild.Id);
            string leaderName = leader == null ? "" : DatabaseManager.GetCharacterById(leader.CharacterId)?.Name ?? "";
            return GuildProtocol.BuildProfile(guild, GuildStore.ProfileOf(guild.Id), leaderName);
        }

        /// <summary>El jfp de la apertura: se contesta con el jff de un gremio nuevo.</summary>
        public static async Task BenefitsAsync(NetworkStream stream, byte[] frame)
        {
            long who = SessionContext.State.CharacterId;
            if (who == 0 || GuildStore.GuildOf(who) == null) return;
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jff, GuildProtocol.BuildNoBenefits()));
        }

        // ─── Los rangos ─────────────────────────────────────────────────────────

        /// <summary>Abrir la gestión de rangos (jcs): el jco con los del gremio.</summary>
        public static async Task RanksAsync(NetworkStream stream, byte[] frame)
        {
            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;
            await SendRanksAsync(stream, guild);
        }

        private static async Task SendRanksAsync(NetworkStream stream, GuildStore.Guild guild)
        {
            foreach (var frame in RankFrames(guild, SessionContext.State.Language))
                await WriteAsync(stream, frame);
        }

        private static byte[][] RankFrames(GuildStore.Guild guild, string language) => new[]
        {
            ConnectionProtocol.Push(Op.Jco, GuildProtocol.BuildRanks(GuildStore.Ranks(guild.Id))),
            // Los derechos del cofre se muestran por pestaña con su nombre (GuildRightsAndRanksUI.OnMultiTabStorage, D1b-17).
            ConnectionProtocol.Push(Ajouts.CoffreGuilde.ProtocoleCoffreGuilde.Onglets,
                Ajouts.CoffreGuilde.ProtocoleCoffreGuilde.ListeOnglets(Ajouts.CoffreGuilde.CoffreGuilde.OngletsDe(
                    guild.Id, Ajouts.CoffreGuilde.ReglagesCoffreGuilde.Onglets(), language))),
        };

        /// <summary>
        /// Les rangs changés, chez chaque membre connecté, tout de suite (étape D1b-122, INV-318) : le jeu
        /// de chacun recalcule les droits de son propre rang en recevant le jco (fft.bege).
        /// </summary>
        private static async Task RanksChangedAsync(GuildStore.Guild guild)
        {
            foreach (var member in GuildStore.Members(guild.Id))
            {
                var session = SessionRegistry.FindByCharacter(member.CharacterId);
                if (session == null) continue;
                foreach (var frame in RankFrames(guild, session.State.Language)) await SafeSendAsync(session, frame);
            }
        }

        /// <summary>La place de ce personnage dans cette guilde, lue en base à chaque geste, ou null.</summary>
        private static PlaceDansLaGuilde Place(long guildId, long who)
        {
            var member = GuildStore.MemberOf(who);
            if (member == null || member.GuildId != guildId) return null;
            return new PlaceDansLaGuilde(who, member.Rank, GuildStore.Ranks(guildId));
        }

        /// <summary>
        /// Editar un rango (jct): el rango entero como lo deja el editor, y el jco de vuelta.
        /// </summary>
        /// <remarks>
        /// Medido dos veces en «muchas acciones»: renombrar el rango 1 a «Tesorero» con su f4
        /// vacío -y el servidor le deja el icono 116 que tenía- y renombrar el 2 a «Test rango».
        /// Étape D1b-122 : le droit « gérer les rangs » vaut pour les rangs inférieurs au sien.
        /// </remarks>
        public static async Task EditRankAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jct = ConnectionProtocol.ReadPayload(frame, Op.Jct);
            if (jct == null) return;
            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;

            var inner = ProtoMessage.Parse(jct).Fields.Find(f => f.FieldNumber == 1 && f.WireType == 2);
            if (inner == null) return;

            string name = null;
            byte[] rights = null;
            bool? flag = null;
            int icon = 0, order = -1, id = 0;
            foreach (var field in ProtoMessage.Parse(inner.BytesValue).Fields)
            {
                switch (field.FieldNumber)
                {
                    case 2 when field.WireType == 2: name = System.Text.Encoding.UTF8.GetString(field.BytesValue); break;
                    case 3 when field.WireType == 2:
                        flag = false;
                        rights = System.Array.Empty<byte>();
                        foreach (var right in ProtoMessage.Parse(field.BytesValue).Fields)
                        {
                            if (right.FieldNumber == 1 && right.WireType == 0) flag = right.VarIntValue != 0;
                            else if (right.FieldNumber == 3 && right.WireType == 2) rights = right.BytesValue;
                        }
                        break;
                    case 4 when field.WireType == 2:
                        foreach (var look in ProtoMessage.Parse(field.BytesValue).Fields)
                        {
                            if (look.FieldNumber == 2 && look.WireType == 0) icon = (int)look.VarIntValue;
                            else if (look.FieldNumber == 3 && look.WireType == 0) order = (int)look.VarIntValue;
                        }
                        break;
                    case 5 when field.WireType == 0: id = (int)field.VarIntValue; break;
                }
            }

            var ranks = GuildStore.Ranks(guild.Id);
            var rank = ranks.Find(r => r.Id == id);
            var place = Place(guild.Id, who);
            if (rank == null || place == null) return;

            bool renamed = name != null && name != rank.Name;
            bool sameRights = rights == null || Ajouts.CoffreGuilde.DroitsCoffre.Lire(rights)
                .SetEquals(Ajouts.CoffreGuilde.DroitsCoffre.Lire(rank.Rights));
            if (!place.PeutModifier(id) || (!sameRights && !place.PeutChangerLesDroits(id, rank.Rights, rights)))
            {
                await RefuseAsync(stream, "sans_droit", $"modifier le rang {id} de « {guild.Name} »");
                await SendRanksAsync(stream, guild);
                return;
            }
            if (renamed && !IsValidRankName(name))
            {
                await RefuseAsync(stream, "rang_refuse", $"renommer le rang {id}");
                await SendRanksAsync(stream, guild);
                return;
            }

            if (renamed) rank.Name = name;
            if (rights != null) rank.Rights = rights;
            if (flag.HasValue) rank.Flag = flag.Value;
            if (icon != 0) rank.Icon = icon;
            if (order >= 0 && id != GuildStore.RankLeader && id != GuildStore.RankNewcomer) rank.Order = place.Borner(order);
            GuildStore.SaveRank(rank);

            await RanksChangedAsync(guild);
            Console.WriteLine($"[Guilde] Rang {id} de « {guild.Name} » modifié : « {rank.Name} ».");
        }

        internal static bool IsValidRankName(string name)
            => !string.IsNullOrWhiteSpace(name) && name.Length <= ReglagesGuilde.NomDeRangMax() && !name.Any(char.IsControl);

        /// <summary>Los permisos de un rango (jck): f1 la lista tal cual, f2 el rango. La marca se queda.</summary>
        public static async Task SetRightsAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jck = ConnectionProtocol.ReadPayload(frame, Op.Jck);
            if (jck == null) return;
            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;

            byte[] rights = System.Array.Empty<byte>();
            int id = 0;
            foreach (var field in ProtoMessage.Parse(jck).Fields)
            {
                if (field.FieldNumber == 1 && field.WireType == 2) rights = field.BytesValue;
                else if (field.FieldNumber == 2 && field.WireType == 0) id = (int)field.VarIntValue;
            }

            var rank = GuildStore.Ranks(guild.Id).Find(r => r.Id == id);
            var place = Place(guild.Id, who);
            if (rank == null || place == null) return;
            if (!place.PeutChangerLesDroits(id, rank.Rights, rights))
            {
                await RefuseAsync(stream, "sans_droit", $"changer les droits du rang {id}");
                await SendRanksAsync(stream, guild);
                return;
            }
            rank.Rights = rights;
            GuildStore.SaveRank(rank);

            await RanksChangedAsync(guild);
            Console.WriteLine($"[Guilde] Droits du rang {id} de « {guild.Name} » changés par {who}.");
        }

        /// <summary>Crear un rango (jcv): f1 el orden, f4 el nombre, f5 el icono.</summary>
        public static async Task CreateRankAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jcv = ConnectionProtocol.ReadPayload(frame, Op.Jcv);
            if (jcv == null) return;
            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;

            int order = 0, icon = 0;
            string name = "";
            foreach (var field in ProtoMessage.Parse(jcv).Fields)
            {
                if (field.FieldNumber == 1 && field.WireType == 0) order = (int)field.VarIntValue;
                else if (field.FieldNumber == 4 && field.WireType == 2) name = System.Text.Encoding.UTF8.GetString(field.BytesValue);
                else if (field.FieldNumber == 5 && field.WireType == 0) icon = (int)field.VarIntValue;
            }

            var place = Place(guild.Id, who);
            if (place == null) return;
            if (!place.A(DroitsGuilde.GererLesRangs))
            {
                await RefuseAsync(stream, "sans_droit", "créer un rang");
                return;
            }
            if (!IsValidRankName(name) || GuildStore.Ranks(guild.Id).Count >= ReglagesGuilde.RangsMax())
            {
                await RefuseAsync(stream, "rang_refuse", "créer un rang");
                return;
            }

            var created = GuildStore.CreateRank(guild.Id, name, icon, place.Borner(order));
            await RanksChangedAsync(guild);
            Console.WriteLine($"[Guilde] Rang {created.Id} « {created.Name} » créé dans « {guild.Name} ».");
        }

        /// <summary>
        /// El rango de un miembro, por el comando (el botón es el jgv, <see cref="AssignRankAsync"/>).
        /// Devuelve la clave del error, o null si se ha cambiado.
        /// </summary>
        public static async Task<string> SetMemberRankAsync(long actorCharacterId, string targetName, int rankId)
        {
            var guild = GuildStore.GuildOf(actorCharacterId);
            if (guild == null) return "guild.noguild";
            var place = Place(guild.Id, actorCharacterId);
            if (place == null || !place.A(DroitsGuilde.AttribuerLesRangs)) return "guild.rank.notleader";
            if (GuildStore.Ranks(guild.Id).Find(r => r.Id == rankId) == null) return "guild.rank.norank";

            var target = MemberNamed(guild.Id, targetName);
            if (target == null) return "guild.kick.notmember";
            if (target.CharacterId == actorCharacterId) return "guild.rank.self";
            if (!place.PeutAttribuer(target, rankId)) return "guild.rank.notleader";

            return await ChangeRankAsync(guild, actorCharacterId, target, rankId) ? null : "guild.rank.notleader";
        }

        private static GuildStore.Member MemberNamed(long guildId, string name)
        {
            foreach (var member in GuildStore.Members(guildId))
            {
                var character = DatabaseManager.GetCharacterById(member.CharacterId);
                if (character != null && string.Equals(character.Name, name, System.StringComparison.OrdinalIgnoreCase))
                    return member;
            }
            return null;
        }

        // ─── La nota, el diario y el anuario ────────────────────────────────────

        /// <summary>La entrada de un miembro puesta al día (jgz), con todo lo que se sabe de él.</summary>
        private static byte[] MemberUpdated(GuildStore.Member member, DatabaseManager.DbCharacter character)
            => GuildProtocol.BuildMemberUpdated(member, character.Name, character.Level, character.AccountId,
                                                character.Breed, Achievements.PointsOf(member.CharacterId),
                                                GuildStore.ContributedBy(member.CharacterId),
                                                SessionRegistry.FindByCharacterVisible(member.CharacterId) != null);

        /// <summary>Una trama para todos los del gremio que estén conectados.</summary>
        private static async Task TellEveryoneAsync(GuildStore.Guild guild, byte[] frame)
        {
            foreach (var member in GuildStore.Members(guild.Id))
            {
                var session = SessionRegistry.FindByCharacter(member.CharacterId);
                if (session != null) await SafeSendAsync(session, frame);
            }
        }

        /// <summary>
        /// La nota de un miembro (jjj): f1 el texto, f3 el personaje. Medido en «muchas
        /// acciones»: «hola» sobre el propio jefe, y de vuelta su entrada entera con la nota y
        /// la hora en el f7.f8.
        /// </summary>
        public static async Task NoteAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jjj = ConnectionProtocol.ReadPayload(frame, Op.Jjj);
            if (jjj == null) return;
            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;

            string note = "";
            long target = 0;
            foreach (var field in ProtoMessage.Parse(jjj).Fields)
            {
                if (field.FieldNumber == 1 && field.WireType == 2) note = System.Text.Encoding.UTF8.GetString(field.BytesValue);
                else if (field.FieldNumber == 3 && field.WireType == 0) target = field.VarIntValue;
            }

            var member = GuildStore.MemberOf(target);
            if (member == null || member.GuildId != guild.Id) return;
            // Officiel : la sienne, toujours ; celle d'un autre avec le droit des notes (étape D1b-122).
            if (Place(guild.Id, who)?.PeutNoter(target) != true)
            {
                await RefuseAsync(stream, "sans_droit", $"changer la note de {target}");
                return;
            }
            note = Shorten(note, ReglagesGuilde.NoteMax());
            var character = DatabaseManager.GetCharacterById(target);
            if (character == null) return;

            var updated = GuildStore.SetNote(target, note, System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await TellEveryoneAsync(guild, ConnectionProtocol.Push(Op.Jgz, MemberUpdated(updated, character)));
        }

        /// <summary>El diario (jim → jil).</summary>
        public static async Task LogAsync(NetworkStream stream, byte[] frame)
        {
            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jil, GuildProtocol.BuildLog(
                GuildStore.LogOf(guild.Id), Ajouts.CoffreGuilde.CoffreGuilde.JournalPour(guild.Id, who))));
        }

        /// <summary>
        /// Escribir la ficha del anuario (jcc): se guarda como llega y se devuelve el jci con la
        /// hora y el jefe puestos. Medido en la captura de fundar «Astresang» y otra vez en la de
        /// contribuir, con la misma ficha.
        /// </summary>
        public static async Task SetProfileAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jcc = ConnectionProtocol.ReadPayload(frame, Op.Jcc);
            if (jcc == null) return;
            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;
            if (Place(guild.Id, who)?.A(DroitsGuilde.GererLeRecrutement) != true)
            {
                await RefuseAsync(stream, "sans_droit", "écrire la fiche de recrutement");
                return;
            }

            var body = ProtoMessage.Parse(jcc).Fields.Find(f => f.FieldNumber == 2 && f.WireType == 2);
            if (body == null) return;

            var profile = new GuildStore.Profile { GuildId = guild.Id, WhenMs = System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            foreach (var field in ProtoMessage.Parse(body.BytesValue).Fields)
            {
                switch (field.FieldNumber)
                {
                    case 2 when field.WireType == 2: profile.Description = System.Text.Encoding.UTF8.GetString(field.BytesValue); break;
                    case 3 when field.WireType == 0: profile.MinLevel = (int)field.VarIntValue; break;
                    case 4 when field.WireType == 2: profile.Tags = field.BytesValue; break;
                    case 5 when field.WireType == 0: profile.F5 = (int)field.VarIntValue; break;
                    case 6 when field.WireType == 2: profile.F6 = field.BytesValue; break;
                    case 9 when field.WireType == 0: profile.MaxLevel = (int)field.VarIntValue; break;
                    case 13 when field.WireType == 2: profile.Title = System.Text.Encoding.UTF8.GetString(field.BytesValue); break;
                }
            }

            GuildStore.SaveProfile(profile);
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jci, ProfileOf(guild)));
            Console.WriteLine($"[Guilde] Fiche de « {guild.Name} » écrite : « {profile.Title} ».");
        }

        /// <summary>
        /// Buscar en el anuario (jjm): el acuse vacío (jme) y la lista de gremios (jiv).
        /// </summary>
        /// <remarks>
        /// Los filtros del jjm -niveles, actividades- no se aplican: con los gremios que hay en un
        /// servidor de estas dimensiones, la lista entera es la respuesta útil. Van todos los que
        /// tienen ficha escrita y también los que no, con la vacía.
        /// </remarks>
        public static async Task SearchAsync(NetworkStream stream, byte[] frame)
        {
            var entries = new List<GuildProtocol.DirectoryEntry>();
            foreach (var guild in GuildStore.AllGuilds())
            {
                var leader = GuildStore.LeaderOf(guild.Id);
                var leaderCharacter = leader == null ? null : DatabaseManager.GetCharacterById(leader.CharacterId);
                entries.Add(new GuildProtocol.DirectoryEntry
                {
                    Guild = guild,
                    Profile = GuildStore.ProfileOf(guild.Id),
                    LeaderId = leader?.CharacterId ?? 0,
                    LeaderName = leaderCharacter?.Name ?? "",
                    Members = GuildStore.Members(guild.Id).Count,
                });
            }

            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jme, System.Array.Empty<byte>()));
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jiv, GuildProtocol.BuildDirectory(entries)));
        }

        /// <summary>
        /// Sacar a un miembro (jho): f1 el personaje. Uno mismo, se va y se confirma con khj, que es
        /// como el cliente vacía la ventana (medido en «salir de mi gremio») ; otro, se le expulsa.
        /// </summary>
        /// <remarks>
        /// Étape D1b-122 : le bouton « exclure » de la liste des membres envoie CE message, avec le
        /// membre visé (GuildMembersUI.OnConfirmPopup → ffr.bees, REA). Le f1 n'était pas lu : exclure
        /// faisait partir celui qui cliquait.
        ///
        /// Como en el oficial (étape D1a-44): el jefe no se va mientras quede alguien; primero
        /// pasa el puesto. Solo en su gremio, irse lo disuelve (GuildStore.Leave).
        /// </remarks>
        public static async Task LeaveAsync(NetworkStream stream, byte[] frame)
        {
            long who = SessionContext.State.CharacterId;
            byte[] jho = ConnectionProtocol.ReadPayload(frame, Op.Jho);
            long target = jho == null ? 0 : FieldValue(jho, 1);

            if (target != 0 && target != who)
            {
                var guild = who == 0 ? null : GuildStore.GuildOf(who);
                if (guild == null) return;
                var member = GuildStore.MemberOf(target);
                if (member == null || member.GuildId != guild.Id)
                {
                    await RefuseAsync(stream, "pas_membre", $"exclure {target}");
                    return;
                }
                if (Place(guild.Id, who)?.PeutExclure(member) != true)
                {
                    await RefuseAsync(stream, "sans_droit", $"exclure {target} de « {guild.Name} »");
                    return;
                }
                await KickMemberAsync(guild, who, member);
                return;
            }

            if (!PuedeIrse(who))
            {
                await RefuseAsync(stream, "meneur_reste", "partir en restant maître de guilde");
                return;
            }
            await LeaveAsync(stream, who);
        }

        internal static bool PuedeIrse(long who)
        {
            var guild = GuildStore.GuildOf(who);
            if (guild == null) return true;
            return GuildStore.RankOf(who) != GuildStore.RankLeader || GuildStore.Members(guild.Id).Count <= 1;
        }

        /// <summary>Salir, venga del jho o del comando.</summary>
        public static async Task LeaveAsync(NetworkStream stream, long who)
        {
            if (who == 0) return;
            var guild = GuildStore.GuildOf(who);
            if (GuildStore.Leave(who) == null) return;

            await CloseChestAsync(who, guild?.Id ?? 0);
            await GoneAsync(stream, who);
            await ShowOnMapAsync(who, self: false);
            // Étape D1b-91 : sans guilde, plus de bonus de pods ; le nouveau maximum part tout de suite
            // (aussi quand partir dissout la guilde : GuildStore.Leave le fait pour le dernier membre).
            await PodsPersonnage.EnvoyerAsync(who);
            if (guild != null) await RefreshEveryoneAsync(guild, who);
            Console.WriteLine($"[Guilde] {SessionContext.State.CharacterName} quitte « {guild?.Name} ».");
        }

        /// <summary>
        /// Lo que recibe quien se queda sin gremio, salga o lo echen: la captura «salir de mi
        /// gremio» tras el jho es khj {f1: 97}, jhc vacío y un jsn que lo redibuja ya sin el
        /// nombre del gremio debajo del suyo. Se manda por la sesión que se pase, que puede no
        /// ser la que ha hablado: al expulsado se le avisa desde la sesión del que expulsa.
        /// </summary>
        private static async Task GoneAsync(NetworkStream stream, long characterId)
        {
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Khj, GuildProtocol.BuildGoneNotice()));
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jhc, System.Array.Empty<byte>()));
            // Étape D1b-221 : plus de guilde, plus de maisons de guilde (onglet Maisons vidé).
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jjs, System.Array.Empty<byte>()));

            var session = SessionRegistry.FindByCharacter(characterId);
            var character = DatabaseManager.GetCharacterById(characterId);
            if (session != null && character != null)
            {
                await WriteAsync(stream, ConnectionProtocol.Push(Op.Jsn, ConnectionProtocol.BuildActorRefreshed(
                    character, session.State.CellId, session.State.Orientation, session.AccountId)));
            }
        }

        /// <summary>
        /// Expulsar a un miembro por el comando (el botón es el jho). Devuelve la clave del mensaje de
        /// error, o null si ha salido.
        /// </summary>
        /// <remarks>
        /// Lo medido es cómo queda cada uno: el expulsado recibe lo mismo que quien sale por su pie
        /// -khj, jhc y su jsn sin gremio-, y a los demás se les pone al día la lista y la cabecera.
        ///
        /// Étape D1b-122 : exclut qui a le droit « Exclure un membre », et seulement plus bas que soi ;
        /// pas soi-même : pour partir il y a le jho.
        /// </remarks>
        public static async Task<string> KickAsync(long kickerCharacterId, string targetName)
        {
            var guild = GuildStore.GuildOf(kickerCharacterId);
            if (guild == null) return "guild.noguild";
            var place = Place(guild.Id, kickerCharacterId);
            if (place == null || !place.A(DroitsGuilde.Exclure)) return "guild.kick.notleader";

            var target = MemberNamed(guild.Id, targetName);
            if (target == null) return "guild.kick.notmember";
            if (target.CharacterId == kickerCharacterId) return "guild.kick.self";
            if (!place.PeutExclure(target)) return "guild.kick.notleader";

            await KickMemberAsync(guild, kickerCharacterId, target);
            return null;
        }

        private static async Task KickMemberAsync(GuildStore.Guild guild, long by, GuildStore.Member target)
        {
            if (GuildStore.Leave(target.CharacterId) == null) return;
            await CloseChestAsync(target.CharacterId, guild.Id);

            var kicked = SessionRegistry.FindByCharacter(target.CharacterId);
            if (kicked != null)
            {
                using (SessionContext.Push(kicked))
                {
                    await GoneAsync(kicked.Stream, target.CharacterId);
                }
                await SafeSendAsync(kicked, Notice(TextesGuilde.Get(kicked.State.Language, "vous_etes_exclu", guild.Name)));
                await PodsPersonnage.EnvoyerAsync(kicked);   // étape D1b-91 : son maximum sans le bonus de guilde
                await ShowOnMapAsync(target.CharacterId, self: false);
            }

            await RefreshEveryoneAsync(guild);

            string name = NameOf(target.CharacterId);
            var kicker = SessionRegistry.FindByCharacter(by);
            if (kicker != null) await SafeSendAsync(kicker, Notice(TextesGuilde.Get(kicker.State.Language, "membre_exclu", name)));
            Console.WriteLine($"[Guilde] {name} ({target.CharacterId}) exclu de « {guild.Name} » par {by}.");
        }

        /// <summary>
        /// Le pone al día la ventana a todos los del gremio que estén conectados: la lista de
        /// miembros y la cabecera con cuántos son. Es lo que hace falta cuando entra o sale uno.
        /// </summary>
        private static async Task RefreshEveryoneAsync(GuildStore.Guild guild, long exceptCharacter = 0)
        {
            var members = GuildStore.Members(guild.Id);
            var frames = MemberFrames(members);
            byte[] header = Header(guild, members.Count);

            foreach (var member in members)
            {
                if (member.CharacterId == exceptCharacter) continue;
                var session = SessionRegistry.FindByCharacter(member.CharacterId);
                if (session == null) continue;
                foreach (var frame in frames) await SafeSendAsync(session, frame);
                await SafeSendAsync(session, header);
            }
        }

        // ─── La tienda del gremio ───────────────────────────────────────────────

        /// <summary>
        /// Abrir la tienda (jki) y contestar con sus cinco oráculos (jkh), con el precio ya
        /// multiplicado por las cuentas del gremio.
        /// </summary>
        public static async Task OpenShopAsync(NetworkStream stream, byte[] frame)
        {
            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jkh, GuildProtocol.BuildShop(AccountsIn(guild))));
        }

        /// <summary>
        /// Las cuentas distintas que tiene el gremio, que es por lo que se multiplica el precio:
        /// cuatro cuentas, precios por cuatro. Dos personajes de la misma cuenta cuentan una vez.
        /// </summary>
        private static int AccountsIn(GuildStore.Guild guild)
        {
            var cuentas = new HashSet<long>();
            foreach (var member in GuildStore.Members(guild.Id))
            {
                var character = DatabaseManager.GetCharacterById(member.CharacterId);
                if (character != null) cuentas.Add(character.AccountId);
            }
            return cuentas.Count < 1 ? 1 : cuentas.Count;
        }

        /// <summary>
        /// Comprar un oráculo (jkw): si llegan los kamas de gremio se apunta y se contesta con el
        /// acuse, los kamas que quedan y lo que falta por activar; si no llegan, el acuse VACÍO,
        /// que es lo que manda el servidor real cuando lo rechaza.
        /// </summary>
        public static async Task BuyOracleAsync(NetworkStream stream, byte[] frame)
        {
            if (Ajouts.Commun.RoutesAncienneChaine.RefuserSiCoupee(Op.Jkw)) return;   // D1b-129b : hors de l'aiguillage
            byte[] jkw = ConnectionProtocol.ReadPayload(frame, Op.Jkw);
            if (jkw == null) return;
            int oracle = (int)FieldValue(jkw, 1);

            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null || GuildOracles.Of(oracle) == null
                || Place(guild.Id, who)?.A(DroitsGuilde.GererLesAchats) != true)   // étape D1b-122 : « Gérer les achats »
            {
                await WriteAsync(stream, ConnectionProtocol.Push(Op.Jkj, GuildProtocol.BuildShopRefused()));
                return;
            }

            int price = GuildOracles.PriceFor(oracle, AccountsIn(guild));
            if (!GuildStore.SpendGuildKamas(guild.Id, price))
            {
                await WriteAsync(stream, ConnectionProtocol.Push(Op.Jkj, GuildProtocol.BuildShopRefused()));
                return;
            }

            var deadline = DateTimeOffset.UtcNow.AddHours(GuildOracles.HoursToActivate);
            GuildStore.BuyOracle(guild.Id, oracle, deadline);
            long left = GuildStore.GuildOf(who).GuildKamas;

            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jkj, GuildProtocol.BuildShopBought(oracle)));
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jia, GuildProtocol.BuildGuildKamas(left)));
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jkv,
                GuildProtocol.BuildPendingOracle(oracle, GuildStore.OracleDeadline(guild.Id, oracle))));
        }

        /// <summary>
        /// Activar un oráculo comprado (jky): el acuse y la alteración, que dura dos horas. Sólo
        /// si el gremio lo tiene comprado y el plazo no se ha pasado.
        /// </summary>
        public static async Task ActivateOracleAsync(NetworkStream stream, byte[] frame)
        {
            if (Ajouts.Commun.RoutesAncienneChaine.RefuserSiCoupee(Op.Jky)) return;   // D1b-129b : hors de l'aiguillage
            byte[] jky = ConnectionProtocol.ReadPayload(frame, Op.Jky);
            if (jky == null) return;
            int oracle = (int)FieldValue(jky, 1);

            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            var catalogue = GuildOracles.Of(oracle);
            if (guild == null || catalogue == null) return;

            // Étape D1b-287 : une fois par membre, notée, et posée par le magasin des altérations (lzs, bonus, fin).
            string refus = await GuildOracles.ActivateAsync(guild.Id, who, oracle, GuildStore.OracleDeadline(guild.Id, oracle),
                DateTimeOffset.UtcNow, () => WriteAsync(stream, ConnectionProtocol.Push(Op.Jkx, GuildProtocol.BuildOracleActivated(oracle))));
            if (refus != null)
                Console.WriteLine($"[Alterations] Oracle {oracle} de la guilde {guild.Id} non activé pour {who} : {refus}.");
        }

        // ─── Contribuir ─────────────────────────────────────────────────────────

        /// <summary>
        /// Contribuir (jlb): diez mil kamas del personaje por diez de gremio, cinco veces por
        /// semana como mucho. Se contesta con la contribución hecha, los kamas del gremio y los
        /// del personaje.
        /// </summary>
        public static async Task ContributeAsync(NetworkStream stream, byte[] frame)
        {
            if (Ajouts.Commun.RoutesAncienneChaine.RefuserSiCoupee(Op.Jlb)) return;   // D1b-129b : hors de l'aiguillage
            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;
            if (GameState.Kamas < GuildStore.ContributionKamas) return;

            int left = GuildStore.Contribute(who, guild.Id, out long solde, out long soldeGuilde);
            if (left < 0) return;
            GameState.Kamas = solde;

            // El orden de la captura: ivf, jgz, (ivj), jia, (iun, khd), jle.
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Ivf,
                ConnectionProtocol.BuildKamas(GameState.Kamas)));
            var me = GuildStore.MemberOf(who);
            var myself = DatabaseManager.GetCharacterById(who);
            if (me != null && myself != null)
            {
                await TellEveryoneAsync(guild, ConnectionProtocol.Push(Op.Jgz, MemberUpdated(me, myself)));
            }
            byte[] kamas = ConnectionProtocol.Push(Op.Jia, GuildProtocol.BuildGuildKamas(soldeGuilde));
            await WriteAsync(stream, kamas);
            foreach (var member in GuildStore.Members(guild.Id))
            {
                if (member.CharacterId == who) continue;
                var other = SessionRegistry.FindByCharacter(member.CharacterId);
                if (other != null) await SafeSendAsync(other, kamas);
            }
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jle,
                GuildProtocol.BuildContribution(GuildStore.ContributionKamas, left)));
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jla, GuildProtocol.BuildContributionsLeft(left)));
        }

        // ─── Candidaturas ───────────────────────────────────────────────────────

        /// <summary>Lo que hace falta de cada candidato para armar su bloque.</summary>
        private static List<(GuildStore.Application, string, int, long, string, string)> Detailed(
            IEnumerable<GuildStore.Application> applications)
        {
            var fuera = new List<(GuildStore.Application, string, int, long, string, string)>();
            foreach (var application in applications)
            {
                var character = DatabaseManager.GetCharacterById(application.CharacterId);
                if (character == null) continue;
                fuera.Add((application, character.Name, character.Level, character.AccountId, character.Name, ""));
            }
            return fuera;
        }

        /// <summary>La pestaña de candidaturas (jlx/jml → jmf).</summary>
        public static async Task ApplicationsAsync(NetworkStream stream, byte[] frame)
        {
            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;
            byte[] jlx = ConnectionProtocol.ReadPayload(frame, Op.Jlx);
            int tab = jlx == null ? ApplicationsTab : (int)FieldValue(jlx, 1);
            // Les messages des candidats ne se montrent qu'à qui les traite (étape D1b-122).
            var applications = Place(guild.Id, who)?.A(DroitsGuilde.GererLesEntrees) == true
                ? GuildStore.Applications(guild.Id)
                : new List<GuildStore.Application>();
            await WriteAsync(stream, ConnectionProtocol.Push(Op.Jmf,
                GuildProtocol.BuildApplications(tab, Detailed(applications))));
        }

        /// <summary>La pestaña que pide el cliente al abrir las candidaturas, medida en la captura.</summary>
        public const int ApplicationsTab = 8;

        /// <summary>
        /// Responder a una candidatura (jlt { f1 sí, f2 el personaje }): los botones de aceptar y de
        /// rechazar de la ventana de candidaturas.
        /// </summary>
        /// <remarks>
        /// Étape D1b-122 : lu dans le client (GuildApplicationsUI.ReplyToApplication → ffr.been). Le
        /// serveur y voyait « montrer une candidature » et renvoyait la candidature sans rien en faire.
        /// Le jly { f1 1 } de la capture qui le suit est « candidature retirée, par f3 ».
        /// </remarks>
        public static async Task ApplicationDetailAsync(NetworkStream stream, byte[] frame)
        {
            byte[] jlt = ConnectionProtocol.ReadPayload(frame, Op.Jlt);
            if (jlt == null) return;
            bool accepts = FieldValue(jlt, 1) == 1;
            long applicant = FieldValue(jlt, 2);

            long who = SessionContext.State.CharacterId;
            var guild = who == 0 ? null : GuildStore.GuildOf(who);
            if (guild == null) return;
            if (Place(guild.Id, who)?.A(DroitsGuilde.GererLesEntrees) != true)
            {
                await RefuseAsync(stream, "sans_droit", "répondre à une candidature");
                return;
            }

            var application = GuildStore.ApplicationOf(guild.Id, applicant);
            if (application == null) return;

            if (accepts)
            {
                await AcceptApplicationAsync(stream, guild, who, application);
                return;
            }

            if (!GuildStore.DropApplication(application)) return;
            await ApplicationChangedAsync(guild, GuildProtocol.ApplicationRemoved, application, who);
            await TellApplicantAsync(applicant, guild, accepted: false);
            Console.WriteLine($"[Guilde] Candidature de {applicant} refusée dans « {guild.Name} » par {who}.");
        }

        /// <summary>
        /// Aceptar una candidatura: el candidato entra de rango 4, esté o no conectado, y al que
        /// entra se le manda su gremio entero.
        /// </summary>
        public static async Task AcceptApplicationAsync(NetworkStream stream, GuildStore.Guild guild, long by,
                                                        GuildStore.Application application)
        {
            long applicant = application.CharacterId;
            string name = NameOf(applicant);
            var result = GuildStore.TryJoin(applicant, guild.Id, ReglagesGuilde.MembresMax(), name, application);
            if (result == GuildStore.JoinResult.ApplicationChanged) return;
            if (result == GuildStore.JoinResult.Full)
            {
                await RefuseAsync(stream, "guilde_pleine", "accepter une candidature", ReglagesGuilde.MembresMax());
                return;
            }
            if (result != GuildStore.JoinResult.Joined)
            {
                if (GuildStore.DropApplication(application))
                    await ApplicationChangedAsync(guild, GuildProtocol.ApplicationRemoved, application, by);
                await RefuseAsync(stream, "cible_deja_en_guilde", "accepter une candidature", name);
                return;
            }

            await ApplicationChangedAsync(guild, GuildProtocol.ApplicationRemoved, application, by);
            await TellApplicantAsync(applicant, guild, accepted: true);
            await WelcomeAsync(guild, applicant);
            await PodsPersonnage.EnvoyerAsync(applicant);   // étape D1b-91 : bonus de pods de sa nouvelle guilde
            await RefreshEveryoneAsync(guild, applicant);
            Console.WriteLine($"[Guilde] {name} ({applicant}) entre dans « {guild.Name} » par candidature.");
        }

        /// <summary>
        /// Le jjn de <c>GameNodeProxy</c>. Étape D1b-122 : c'est « Inviter dans ma guilde » du clic droit
        /// sur un joueur, pas « accepter une candidature » (qui est le jlt).
        /// </summary>
        public static Task AcceptApplicationAsync(NetworkStream stream, byte[] frame) => InviteFromMenuAsync(stream, frame);

        // ─── Invitaciones ───────────────────────────────────────────────────────

        /// <summary>
        /// Invitar a alguien por el comando; el botón es el jjn (<see cref="InviteFromMenuAsync"/>).
        /// Devuelve la clave del mensaje, o null si ha salido.
        /// </summary>
        public static async Task<string> InviteAsync(long inviterCharacterId, string targetName)
        {
            var guild = GuildStore.GuildOf(inviterCharacterId);
            if (guild == null) return "guild.invite.noguild";

            var target = SessionRegistry.FindByNameVisible(targetName); // étape DP-41 : un MJ invisible n'est pas là
            if (target == null) return "guild.invite.notfound";
            if (GuildStore.GuildOf(target.CharacterId) != null) return "guild.invite.hasguild";

            var inviter = SessionRegistry.FindByCharacter(inviterCharacterId);
            if (inviter == null) return "guild.invite.notfound";
            string refusal = await InviteCoreAsync(guild, inviter, target);
            if (refusal == null) return null;

            // La phrase juste part d'ici ; le catalogue des commandes (socle) n'a que ces clés.
            await SafeSendAsync(inviter, Notice(refusal));
            return "usage.guild";
        }

        /// <summary>
        /// La respuesta a la invitación (jiz): vacío la rechaza, f1 = 1 la acepta. Medido en la
        /// captura de recibirla, donde al aceptar llegan el gremio entero y el jij.
        /// </summary>
        /// <remarks>
        /// Étape D1b-122 : le même jiz vide vient aussi de celui qui a invité, quand il annule ; un
        /// refus ou une annulation referme l'attente des deux côtés (jij 2, jin 2).
        /// </remarks>
        public static async Task AnswerInvitationAsync(NetworkStream stream, byte[] frame)
        {
            long who = SessionContext.State.CharacterId;
            if (who == 0) return;
            byte[] jiz = ConnectionProtocol.ReadPayload(frame, Op.Jiz);
            bool accepts = jiz != null && FieldValue(jiz, 1) == 1;

            if (!_invitations.TryRemove(who, out var invitation))
            {
                if (!accepts) await CancelInvitationsFromAsync(who);
                return;
            }
            if (!accepts)
            {
                await EndInvitationAsync(who, invitation, GuildProtocol.StatusCancelled);
                return;
            }

            string refusal = null;
            object[] values = System.Array.Empty<object>();
            if (invitation.Expired || Place(invitation.GuildId, invitation.Inviter)?.A(DroitsGuilde.GererLesEntrees) != true)
                refusal = "invitation_perimee";
            else
            {
                switch (GuildStore.TryJoin(who, invitation.GuildId, ReglagesGuilde.MembresMax(), NameOf(who)))
                {
                    case GuildStore.JoinResult.AlreadyInGuild: refusal = "deja_une_guilde"; break;
                    case GuildStore.JoinResult.NoGuild: refusal = "guilde_introuvable"; break;
                    case GuildStore.JoinResult.Full:
                        refusal = "guilde_pleine";
                        values = new object[] { ReglagesGuilde.MembresMax() };
                        break;
                }
            }
            if (refusal != null)
            {
                await EndInvitationAsync(who, invitation, GuildProtocol.StatusCancelled);
                await RefuseAsync(stream, refusal, "accepter une invitation", values);
                return;
            }

            var guild = GuildStore.GuildOf(who);
            if (guild == null) return;

            await SendGuildToOwnerAsync(stream, guild, who);
            await EndInvitationAsync(who, invitation, GuildProtocol.StatusJoined);
            await PodsPersonnage.EnvoyerAsync(who);   // étape D1b-91 : bonus de pods de sa nouvelle guilde
            await ShowOnMapAsync(who, self: true);
            await RefreshEveryoneAsync(guild, who);
            Console.WriteLine($"[Guilde] {NameOf(who)} ({who}) entre dans « {guild.Name} » sur invitation de {invitation.Inviter}.");
        }

        /// <summary>
        /// Echar una candidatura por el comando ; le bouton est le jlw
        /// (<see cref="SubmitApplicationAsync"/>).
        /// </summary>
        public static async Task<string> ApplyAsync(long characterId, string guildName, string message)
        {
            if (GuildStore.GuildOf(characterId) != null) return "guild.apply.hasguild";
            var guild = GuildStore.ByName(guildName);
            if (guild == null) return "guild.apply.notfound";
            await ApplyCoreAsync(characterId, guild, message);
            return null;
        }

        /// <summary>El primer varint de un campo, o cero.</summary>
        private static long FieldValue(byte[] payload, int number)
        {
            foreach (var field in ProtoMessage.Parse(payload).Fields)
            {
                if (field.FieldNumber == number && field.WireType == 0) return field.VarIntValue;
            }
            return 0;
        }
    }
}
