using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// El cofre del merkasako.
    ///
    /// Leído de la captura del cofre de una casa, que usa el mismo protocolo:
    ///
    ///   cliente  iwo { f1: uid de habilidad, f2: elemento }    ha clicado el cofre
    ///   servidor iwn { f1:1, f2: elemento, f4: 104, f5: quién }
    ///   servidor kci { f1: 100, f3: 4 }                        el cofre se abre
    ///   servidor iwb { f1 (rep): lo que hay dentro }
    ///
    ///   cliente  kcr { f1: cuántos, f2: uid }                  mover un objeto
    ///   servidor iua / itd  el objeto que llega    itc / ium  el que se va    iun  el peso
    ///
    ///   cliente  kla        servidor khd { f3: 11 }            cerrar
    ///
    /// La dirección del movimiento no viaja en el kcr: se deduce de dónde esté el objeto ahora. Si
    /// lo tiene el inventario, entra al cofre; si lo tiene el cofre, sale a la bolsa. Es lo que hace
    /// el juego, y es lo único que puede ser: el cliente manda el mismo mensaje en los dos sentidos.
    ///
    /// El f1 es la cantidad, y llega como -1 cuando se arrastra la pila entera.
    /// </summary>
    public static class ChestHandler
    {
        /// <summary>El cofre que está abierto, para no atender un kcr con el cofre cerrado.</summary>
        public static bool IsOpen => SessionContext.State.IsChestOpen;

        /// <summary>¿El elemento que ha clicado es el cofre de este mapa?</summary>
        public static bool IsChest(long mapId, int elementId)
        {
            var chest = Merkasako.ChestOf(mapId);
            return chest.Id != 0 && chest.Id == elementId;
        }

        public static Task OpenAsync(NetworkStream stream, int elementId)
            => OpenAsync(stream, elementId, Merkasako.ChestSkill);

        public static async Task OpenAsync(NetworkStream stream, int elementId, int skillId)
        {
            SessionContext.State.IsChestOpen = true;

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwn, ConnectionProtocol.BuildElementInUse(
                    elementId, skillId, Astresang.Server.Network.SessionContext.State.CharacterId)));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kci, ConnectionProtocol.BuildStorageOpened()));

            var content = HavenBagStore.ChestOf(Astresang.Server.Network.SessionContext.State.CharacterId);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwb, ConnectionProtocol.BuildStorageContent(content)));

            Console.WriteLine($"[Coffre] Ouvert : {content.Count} objet(s) dedans.");
        }

        public static async Task CloseAsync(NetworkStream stream)
        {
            SessionContext.State.IsChestOpen = false;
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Khd, ConnectionProtocol.BuildStorageClosed()));
        }

        public static async Task MoveAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? kcr = ConnectionProtocol.ReadPayload(payload, Op.Kcr);
            if (kcr == null || !SessionContext.State.IsChestOpen) return;

            long uid = 0;
            int quantity = 0;
            foreach (var field in ProtoMessage.Parse(kcr).Fields)
            {
                if (field.WireType != 0) continue;
                // El -1 viaja como el varint más grande que hay; significa "toda la pila".
                if (field.FieldNumber == 1)
                    quantity = field.VarIntValue < 0 || field.VarIntValue > int.MaxValue
                        ? 0 : (int)field.VarIntValue;
                else if (field.FieldNumber == 2) uid = field.VarIntValue;
            }
            if (uid == 0) return;

            long who = Astresang.Server.Network.SessionContext.State.CharacterId;
            bool enElCofre = HavenBagStore.Holds(who, uid);

            if (enElCofre)
            {
                if (!HavenBagStore.TakeOut(who, uid, quantity, out long destino)) return;
                await AnnounceAsync(stream, uid, destino, haciaElCofre: false);
            }
            else
            {
                bool llevaPuesto = Managers.Equipment.ByUid(uid) is { } suyo && Managers.Equipment.IsWorn(suyo.Position);
                if (!HavenBagStore.PutIn(who, uid, quantity, out long destino)) return;
                await AnnounceAsync(stream, uid, destino, haciaElCofre: true);

                // Lo que se llevaba puesto deja de dar lo suyo (étape D1a-44): la ficha se rehace
                // ya, no en la siguiente entrada al juego.
                if (llevaPuesto)
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                        ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
            }

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iun,
                    ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max())));
        }

        /// <summary>
        /// Los cuatro mensajes del trasiego, y cuál es cuál.
        ///
        /// Se ven emparejados en la captura del cofre de una casa: van en grupos de tres, y los dos
        /// grupos son <c>iua, itc, iun</c> y <c>itd, ium, iun</c>. Cada grupo es UN movimiento, así
        /// que el que llega y el que se va de cada grupo son los dos extremos del mismo viaje:
        ///
        ///   itc  se va del cofre        iua  llega a la bolsa      (sacar)
        ///   ium  se va de la bolsa      itd  llega al cofre        (meter)
        ///
        /// Los tenía cruzados, y por eso el objeto desaparecía del sitio del que salía pero no
        /// aparecía en el que entraba hasta cerrar y volver a abrir. Y por eso el premio de la
        /// lotería tampoco se veía llegar al inventario.
        ///
        /// El que llega va con todo —plantilla, efectos, cantidad—; el que se va, solo con su
        /// identificador.
        /// </summary>
        public const string ArrivesInBag = Op.Iua;
        public const string ArrivesInChest = Op.Itd;

        /// <summary>El campo donde va el objeto en cada uno: f3 en el iua, f1 en el itd.</summary>
        public static int FieldOf(string opcode) => opcode == ArrivesInBag ? 3 : 1;

        /// <summary>
        /// Lo que ve el cliente de un movimiento. Si la pila se partió (étape D1a-44), la parte
        /// movida llega con su uid nuevo y la que se queda se vuelve a mandar con su cantidad
        /// nueva, en vez del «se va» que la borraba de la pantalla hasta reabrir el cofre.
        /// </summary>
        /// <summary>
        /// La parte de una pila partida que se queda donde estaba. En la bolsa (meter una parte en el cofre),
        /// su total en ivj: un iua sobre una casilla que ya se ve SUMA su cantidad (D1b-99, chasse aux iua :
        /// 10 − 4 mostraba 16). En el cofre (sacar una parte), el itd de siempre.
        /// </summary>
        internal static byte[] LoQueQueda(bool haciaElCofre, HavenBagStore.StoredItem resto)
            => haciaElCofre
                ? Astresang.Server.Ajouts.Objets.PilesAffichees.Total(resto.Uid, resto.Quantity)
                : ConnectionProtocol.Push(ArrivesInChest, ConnectionProtocol.BuildItemArrived(FieldOf(ArrivesInChest), resto));

        private static async Task AnnounceAsync(NetworkStream stream, long uid, long destino, bool haciaElCofre)
        {
            long who = Astresang.Server.Network.SessionContext.State.CharacterId;
            string llega = haciaElCofre ? ArrivesInChest : ArrivesInBag;
            string seVa = haciaElCofre ? Op.Ium : Op.Itc;

            var movido = haciaElCofre ? EnElCofre(who, destino) : HavenBagStore.FromInventory(who, destino);
            if (movido != null)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(llega,
                        ConnectionProtocol.BuildItemArrived(FieldOf(llega), movido)));
            }

            var resto = destino == uid ? null
                      : haciaElCofre ? HavenBagStore.FromInventory(who, uid) : EnElCofre(who, uid);
            if (resto != null)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, LoQueQueda(haciaElCofre, resto));
            }
            else
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(seVa, ConnectionProtocol.BuildItemGone(uid)));
            }

            Console.WriteLine($"[Coffre] L'objet {uid} " + (haciaElCofre ? "entre dans le coffre" : "sort du coffre") +
                              (destino == uid ? "." : $" en partie (nouvel uid {destino})."));
        }

        private static HavenBagStore.StoredItem? EnElCofre(long who, long uid)
        {
            foreach (var item in HavenBagStore.ChestOf(who))
            {
                if (item.Uid == uid) return item;
            }
            return null;
        }
    }
}
