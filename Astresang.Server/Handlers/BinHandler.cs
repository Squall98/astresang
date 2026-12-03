using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Abrir una papelera.
    ///
    /// Medido de la captura de la que hay delante del banco de Bonta, y es el mismo baile que el
    /// cofre del merkasako:
    ///
    ///   cliente  iwo { f1: habilidad, f2: elemento }   ha clicado la papelera
    ///   servidor iwn                                   el elemento está en uso
    ///   servidor kci                                   se abre el almacén
    ///   servidor iwb { lista de objetos }              lo que hay dentro
    ///
    /// Lo que hay dentro, meter y sacar: <see cref="Astresang.Poubelles.ServicePoubelles"/>
    /// (étape D1b-129), con un almacén propio por papelera. Antes abría vacía y tirar no hacía nada.
    /// </summary>
    public static class BinHandler
    {
        public static async Task OpenAsync(NetworkStream stream, int elementId, int skillId)
        {
            // DL-14 : une poubelle sert à jeter, qui demande le code PIN (S1.5). Demandé à l'ouverture, puis mémorisé ;
            // après le bon PIN, la poubelle s'ouvre toute seule.
            if (!await Astresang.Server.Comptes.Pin.PinEnJeu.ExigerAsync(SessionContext.Actual,
                    Astresang.Server.Admin.ActionControlee.JeterDetruire, () => OpenAsync(stream, elementId, skillId)))
                return;

            var dedans = Ajouts.Poubelles.ServicePoubelles.Ouvrir(SessionContext.Current, elementId);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwn, ConnectionProtocol.BuildElementInUse(
                    elementId, skillId, SessionContext.State.CharacterId)));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kci, ConnectionProtocol.BuildStorageOpened()));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwb, ConnectionProtocol.BuildStorageContent(dedans)));

            SessionContext.State.IsBinOpen = true;
            Console.WriteLine($"[Poubelles] Poubelle {elementId} de la carte {SessionContext.State.MapId} ouverte : {dedans.Count} objet(s).");
        }

        public static bool IsOpen => SessionContext.State.IsBinOpen;

        /// <summary>
        /// La X de la papelera (étape D1a-44). Sin esto el kla caía en el cierre del zaap, que
        /// manda kld (fin de diálogo) en vez de khd (almacén cerrado), y la ventana se quedaba.
        /// </summary>
        public static async Task CloseAsync(NetworkStream stream)
        {
            SessionContext.State.IsBinOpen = false;
            Ajouts.Poubelles.ServicePoubelles.Fermer(SessionContext.Current);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Khd, ConnectionProtocol.BuildStorageClosed()));
            Console.WriteLine("[Poubelles] Fermée.");
        }
    }
}
