using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// L'ancienne demande de déplacement d'un objet (isi, 3.6.4.3), que le client 3.6.10.11 n'envoie pas
    /// (il envoie iuk) mais qu'un client modifié peut envoyer.
    /// </summary>
    /// <remarks>
    /// Étape D1b-134 : elle avait son propre chemin, sans aucun contrôle (emplacement, niveau, conditions,
    /// combat, un objet par emplacement) : tout un sac s'équipait dans la même case et ses bonus
    /// s'additionnaient en combat. Elle passe maintenant par <see cref="EquipmentHandler"/>, comme le iuk.
    /// </remarks>
    public static class InventoryHandler
    {
        public static async Task HandleItemMovementRequest(NetworkStream stream, byte[] payload)
        {
            byte[]? inner = NetworkEnvelope.ExtractMessagePayload(payload, Op.Uri(Op.Isi));
            if (inner == null) return;

            // f1 l'objet, f2 combien, f3 où (absent : 0, l'amulette).
            long uid = 0;
            int position = 0;
            foreach (var champ in ProtoMessage.Parse(inner).Fields)
            {
                if (champ.WireType != 0) continue;
                if (champ.FieldNumber == 1) uid = champ.VarIntValue;
                else if (champ.FieldNumber == 3) position = (int)champ.VarIntValue;
            }
            if (uid == 0) return;
            await EquipmentHandler.MoveItemAsync(stream, uid, position, SessionContext.Current.AccountId);
        }
    }
}
