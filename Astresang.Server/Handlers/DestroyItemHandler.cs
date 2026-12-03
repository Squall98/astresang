using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Destruir un objeto del inventario: botón derecho, destruir, aceptar.
    ///
    ///   cliente  iuw { f2 { f2: uid, f3: cuántos } }
    ///
    /// El cliente no quita nada por su cuenta: manda la petición y espera. Sin respuesta, el objeto
    /// se queda en su sitio, que es lo que pasaba —el iuw llevaba tiempo saliendo en el registro de
    /// mensajes sin atender.
    ///
    /// La respuesta es la misma que cuando un objeto se va de la bolsa por cualquier otro motivo:
    ///
    ///   ium { f1: uid }   se va          o   ivj { uid, total }, si solo baja la cantidad (D1b-99)
    ///   iun               el peso, que ahora es menor
    /// </summary>
    public static class DestroyItemHandler
    {
        /// <summary>
        /// La pila tras destruir una parte: su total en ivj. Antes iba en iua, y el cliente SUMA la cantidad
        /// de un iua a la casilla que ya ve (D1b-99, chasse aux iua : destruir 3 de 10 mostraba 17).
        /// </summary>
        internal static byte[] LoQueQueda(long uid, int queda) => Astresang.Server.Ajouts.Objets.PilesAffichees.Total(uid, queda);

        public static async Task DestroyAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? iuw = ConnectionProtocol.ReadPayload(payload, Op.Iuw);
            if (iuw == null) return;

            long uid = 0;
            int quantity = 0;

            // Va envuelto: f2 { f2: uid, f3: cuántos }.
            foreach (var field in ProtoMessage.Parse(iuw).Fields)
            {
                if (field.FieldNumber != 2 || field.WireType != 2) continue;
                foreach (var inner in ProtoMessage.Parse(field.BytesValue).Fields)
                {
                    if (inner.WireType != 0) continue;
                    if (inner.FieldNumber == 2) uid = inner.VarIntValue;
                    else if (inner.FieldNumber == 3) quantity = (int)inner.VarIntValue;
                }
            }
            if (uid == 0) return;

            // DP-34 : un compte sous gel d'une heure ne détruit rien ; l'objet reste et le joueur lit le motif.
            var sesion = Astresang.Server.Network.SessionContext.Current;
            if (await Astresang.Server.Comptes.RestrictionsEnJeu.RefuserAsync(stream, sesion.AccountId,
                    Astresang.Server.Admin.ActionControlee.JeterDetruire, sesion.State.Language))
                return;

            var item = Equipment.ByUid(uid);
            if (item == null)
            {
                Console.WriteLine($"[Inventaire] Destruction demandée de {uid}, qui n'est pas à nous.");
                return;
            }

            // DL-14 : détruire demande le code PIN (S1.5) ; après le bon PIN, la destruction reprend toute seule.
            if (!await Astresang.Server.Comptes.Pin.PinEnJeu.ExigerAsync(SessionContext.Actual,
                    Astresang.Server.Admin.ActionControlee.JeterDetruire, () => DestroyAsync(stream, payload)))
                return;

            int destruye = quantity <= 0 || quantity >= item.Quantity ? item.Quantity : quantity;
            bool entero = destruye >= item.Quantity;
            bool puesto = Equipment.IsWorn(item.Position);

            // DP-27 : la frise des actions garde ce qui est détruit (modèle et effets lus avant), pour pouvoir l'annuler.
            long personnage = Astresang.Server.Network.SessionContext.State.CharacterId;
            var avant = Astresang.Server.Admin.JournalDesActions.JournalActions.ObjetDuSac(personnage, uid);

            if (!DatabaseManager.DestroyCharacterItem(personnage, uid, destruye)) return;
            Equipment.Remove(uid, destruye);
            Astresang.Server.Admin.JournalDesActions.JournalActions.Noter(
                Astresang.Server.Admin.JournalDesActions.GenresAction.Detruit, sesion.AccountId, personnage,
                uid, avant?.Gid ?? item.Template, destruye, avant?.Effets);

            if (entero)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(uid)));
            }
            else
            {
                // Sigue habiendo: se manda otra vez con la cantidad nueva.
                var queda = HavenBagStore.FromInventory(Astresang.Server.Network.SessionContext.State.CharacterId, uid);
                if (queda != null)
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, LoQueQueda(uid, queda.Quantity));
            }

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iun,
                    ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max())));

            // Un objeto puesto que se destruye se lleva lo que daba (étape D1a-44): Equipment.Remove
            // ya lo quitó de la caché del combate; falta la ficha.
            if (puesto && entero)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
            }

            Console.WriteLine($"[Inventaire] Détruit {destruye} de {uid}" +
                              (entero ? " (entier)." : "."));
        }
    }
}
