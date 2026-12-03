using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// « Sauvegarder » sur un zaap (compétence 44 du jeu, étape D1a-20) : c'est là que revient un
    /// joueur vaincu hors donjon. Le texte est celui du jeu : « Position sauvegardée. » (message 6).
    /// </summary>
    public static class PointDeSauvegarde
    {
        /// <summary>La compétence « Sauvegarder », à côté du 114 « Utiliser » de chaque zaap.</summary>
        public const int Skill = 44;

        public static async Task SauvegarderAsync(NetworkStream stream, Interactives.Element zaap, int skillId)
        {
            var moi = SessionContext.State;
            moi.CarteSauvegarde = moi.MapId;
            moi.CaseSauvegarde = MapManager.GetNearestWalkableCell(moi.MapId, zaap.Cell);
            DatabaseManager.SaveCurrentCharacter();

            // Utilisé puis libéré, comme un passage (TeleportHandler) : le jeu attend la fin de l'action.
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwn, ConnectionProtocol.BuildElementInUse(zaap.Id, skillId, moi.CharacterId)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwi, ConnectionProtocol.BuildInteractiveUseEnded(zaap.Id, skillId)));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lqn,
                    ConnectionProtocol.BuildInfoMessage(InfoMessages.Info, InfoMessages.PositionSaved)));

            Console.WriteLine($"[Sauvegarde] {moi.CharacterName} : point de sauvegarde sur la carte {moi.MapId}.");
        }
    }
}
