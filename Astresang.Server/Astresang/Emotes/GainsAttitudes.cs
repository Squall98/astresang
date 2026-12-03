using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Emotes
{
    /// <summary>
    /// Donner une attitude (étape D1b-32) : la retenir pour de bon (<see cref="Attitudes"/>), puis la
    /// dire au jeu (khi : il l'ajoute à la fenêtre « Attitudes » et écrit « Vous connaissez une nouvelle
    /// attitude : … » dans le chat).
    ///
    /// Sources branchées : les succès (rattrapage à l'entrée en jeu, et en direct par l'appel ci-dessous
    /// depuis <c>Achievements.PayAsync</c>), les objets (effet 10 « Attitude »), la salle secrète du
    /// Théâtre de Dramak (Jongler). Une autre étape (frise des actions, quêtes, boutique) appelle
    /// <see cref="DonnerAsync(NetworkStream?, long, IEnumerable{int}, string)"/> ou <see cref="DonnerAsync(GameSession, IEnumerable{int}, string)"/>.
    /// </summary>
    public static class GainsAttitudes
    {
        /// <summary>
        /// Retient les attitudes et, s'il y a un flux, annonce chacune nouvelle au joueur. Rend le
        /// nombre de nouveautés. Appel prévu pour les succès :
        /// <c>await Ajouts.Emotes.GainsAttitudes.DonnerAsync(stream, SessionContext.State.CharacterId, reward.Emotes, $"succès {achievementId}");</c>
        /// </summary>
        public static async Task<int> DonnerAsync(NetworkStream? flux, long personnage, IEnumerable<int> attitudes, string source)
        {
            var nouvelles = Attitudes.Ajouter(personnage, attitudes ?? Array.Empty<int>(), source);
            if (flux != null)
                foreach (int id in nouvelles)
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(flux,
                        ConnectionProtocol.Push(ProtocoleEmotes.Ajout, ProtocoleEmotes.ConstruireAjout(id)));
            return nouvelles.Count;
        }

        /// <summary>La même chose depuis une session (hors du fil du message du joueur).</summary>
        public static async Task<int> DonnerAsync(GameSession session, IEnumerable<int> attitudes, string source)
        {
            if (session == null) return 0;
            var nouvelles = Attitudes.Ajouter(session.CharacterId, attitudes ?? Array.Empty<int>(), source);
            foreach (int id in nouvelles)
                await session.SendAsync(ConnectionProtocol.Push(ProtocoleEmotes.Ajout, ProtocoleEmotes.ConstruireAjout(id)));
            return nouvelles.Count;
        }

        /// <summary>Retenir sans rien envoyer (rattrapage avant la liste de l'entrée en jeu).</summary>
        public static int Retenir(long personnage, IEnumerable<int> attitudes, string source)
            => Attitudes.Ajouter(personnage, attitudes ?? Array.Empty<int>(), source).Count;
    }
}
