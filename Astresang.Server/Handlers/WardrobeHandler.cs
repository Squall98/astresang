using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// La ventana de apariencia: el título y el ornamento.
    ///
    /// Funciona por BORRADOR. Nada de lo que se toca ahí dentro se aplica hasta que se pulsa
    /// Guardar, y eso se ve en el protocolo:
    ///
    ///   cliente  lze { f1: título }    o vacío para quitárselo   → servidor lxa { f2: 1 }
    ///   cliente  lwm { f2: ornamento } o vacío para quitárselo   → servidor lyv { f1: 1 }
    ///   cliente  lxs (vacío, el botón Guardar)                   → servidor hid, hif, jsn, lxc
    ///                                                              y de vuelta lyu { f1: 1 }
    ///
    /// Ojo con los campos, que no coinciden: el título viaja en el f1 del lze y el ornamento en el
    /// f2 del lwm. Y los dos aceptan el mensaje VACÍO, que es "ninguno" —no un cero dentro—.
    ///
    /// Los tres acuses van en el campo raíz 3, que es el de respuesta, repitiendo el identificador
    /// de la petición.
    /// </summary>
    public static class WardrobeHandler
    {
        private static void EnsureDraft()
        {
            if (SessionContext.State.IsWardrobeDraftLoaded) return;
            var draft = Wardrobe.Of(Astresang.Server.Network.SessionContext.State.CharacterId);
            SessionContext.State.WardrobeDraftTitle = draft.Title;
            SessionContext.State.WardrobeDraftOrnament = draft.Ornament;
            SessionContext.State.IsWardrobeDraftLoaded = true;
        }

        /// <summary>El cliente elige un título en la ventana. Solo toca el borrador.</summary>
        public static async Task ChooseTitleAsync(NetworkStream stream, byte[] frame)
        {
            EnsureDraft();

            byte[]? lze = ConnectionProtocol.ReadPayload(frame, Op.Lze);
            int title = Wardrobe.None;
            if (lze != null)
            {
                foreach (var f in ProtoMessage.Parse(lze).Fields)
                {
                    if (f.FieldNumber == 1 && f.WireType == 0) title = (int)f.VarIntValue;
                }
            }

            if (!Titles.HasTitle(title))
            {
                Console.WriteLine($"[Apparences] Le titre {title} n'est pas dans le catalogue.");
                return;
            }

            SessionContext.State.WardrobeDraftTitle = title;
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Answer(Op.Lxa, Pb.New().Var(2, 1).Build(),
                                          ConnectionProtocol.RequestId(frame)));
        }

        /// <summary>Lo mismo con el ornamento, que viaja en el f2.</summary>
        public static async Task ChooseOrnamentAsync(NetworkStream stream, byte[] frame)
        {
            EnsureDraft();

            byte[]? lwm = ConnectionProtocol.ReadPayload(frame, Op.Lwm);
            int ornament = Wardrobe.None;
            if (lwm != null)
            {
                foreach (var f in ProtoMessage.Parse(lwm).Fields)
                {
                    if (f.FieldNumber == 2 && f.WireType == 0) ornament = (int)f.VarIntValue;
                }
            }

            if (!Titles.HasOrnament(ornament))
            {
                Console.WriteLine($"[Apparences] L'ornement {ornament} n'est pas dans le catalogue.");
                return;
            }

            SessionContext.State.WardrobeDraftOrnament = ornament;
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Answer(Op.Lyv, Pb.New().Var(1, 1).Build(),
                                          ConnectionProtocol.RequestId(frame)));
        }

        /// <summary>El botón Guardar. Aquí es donde el borrador se convierte en lo puesto.</summary>
        public static async Task SaveAsync(NetworkStream stream, byte[] frame, long accountId)
        {
            EnsureDraft();

            long who = Astresang.Server.Network.SessionContext.State.CharacterId;
            Wardrobe.SaveTitle(who, SessionContext.State.WardrobeDraftTitle);
            Wardrobe.SaveOrnament(who, SessionContext.State.WardrobeDraftOrnament);

            // D1b-05 : ce qui est sauvegardé va aussi dans la tenue portée, et le reste de la carte
            // voit le nouvel aspect (avant, seul le joueur le voyait).
            await Ajouts.Tenues.ServiceTenues.ApresSauvegardeAsync(stream, frame, accountId);

            await AnnounceAsync(stream, accountId);
            await DiffuserAspectAsync(accountId);

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Answer(Op.Lyu, Pb.New().Var(1, 1).Build(),
                                          ConnectionProtocol.RequestId(frame)));

            Console.WriteLine($"[Apparences] Enregistré : titre {SessionContext.State.WardrobeDraftTitle}, " +
                              $"ornement {SessionContext.State.WardrobeDraftOrnament}.");
        }

        /// <summary>
        /// Lo que se le cuenta al cliente cuando algo cambia: el título, el ornamento y el actor
        /// entero, que es lo que hace que el nombre se repinte con su marco.
        /// </summary>
        public static async Task AnnounceAsync(NetworkStream stream, long accountId)
        {
            var (title, ornament) = Wardrobe.Of(Astresang.Server.Network.SessionContext.State.CharacterId);

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Hid, ConnectionProtocol.BuildTitleUpdated(title)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Hif, ConnectionProtocol.BuildOrnamentUpdated(ornament)));

            var character = DatabaseManager.GetCharacterById(Astresang.Server.Network.SessionContext.State.CharacterId);
            if (character == null) return;

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Jsn, ConnectionProtocol.BuildActorRefreshed(
                    character, Astresang.Server.Network.SessionContext.State.CellId, Astresang.Server.Network.SessionContext.State.Orientation, accountId)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lxc, ConnectionProtocol.BuildLookChanged(character)));
        }

        /// <summary>
        /// Le nouvel aspect pour les AUTRES joueurs de la carte (étape D1b-05) : le même jsn que celui
        /// qui annonce un personnage qui arrive, avec l'aspect à jour. Sans lui, une tenue sauvegardée
        /// ou portée ne se voyait que chez soi jusqu'au prochain changement de carte.
        /// </summary>
        public static async Task DiffuserAspectAsync(long accountId)
        {
            var etat = SessionContext.State;
            var character = DatabaseManager.GetCharacterById(etat.CharacterId);
            if (character == null || etat.FightId != 0) return;
            int vus = await SessionRegistry.BroadcastToMapAsync(etat.MapId,
                ConnectionProtocol.Push(Op.Jsn, ConnectionProtocol.BuildActorRefreshed(
                    character, etat.CellId, etat.Orientation, accountId)),
                exceptSessionId: SessionContext.Actual?.Id, fightId: 0);
            // Ce que les autres ont reçu, pour le prouver sans regarder leur écran (étape D1b-233).
            Console.WriteLine($"[Apparences] Aspect de {character.Name} diffusé à {vus} joueur(s) de la carte {etat.MapId}, tête {character.HeadId}.");
        }

        /// <summary>Todo lo que uno tiene, que se manda una vez al entrar al mundo.</summary>
        public static async Task SendOwnedAsync(NetworkStream stream, long accountId)
        {
            // D1b-133 : avant d'annoncer ce qui est porté, ôter ce qui n'est pas possédé.
            Ajouts.Tenues.ServiceTenues.OterNonPossedes(SessionContext.State.CharacterId);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Hhy, ConnectionProtocol.BuildTitlesOwned(
                    Titles.All, Titles.AllOrnaments)));

            // Los conjuntos del vestuario. Sin esto la ventana de cosméticos suena pero no llega a
            // dibujarse: el cliente no tiene ningún conjunto que enseñar y se cae.
            var character = DatabaseManager.GetCharacterById(Astresang.Server.Network.SessionContext.State.CharacterId);
            if (character != null)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Lyt, ConnectionProtocol.BuildOutfits(character)));
            }

            await AnnounceAsync(stream, accountId);

            Console.WriteLine($"[Apparences] Proposés : {Titles.All.Count} titres et " +
                              $"{Titles.AllOrnaments.Count} ornements.");
        }
    }
}
