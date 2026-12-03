using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Decouvertes
{
    /// <summary>
    /// Les titres et ornements gagnés (étape D1b-39) : retenus par <see cref="Decouvertes"/>, puis la
    /// liste de ce que le joueur possède (hhy) lui est renvoyée tout de suite, pour qu'il puisse
    /// porter son nouveau titre sans se reconnecter.
    ///
    /// Sources branchées : les récompenses de succès (<see cref="Achievements"/>, au moment où le
    /// joueur les réclame, et en rattrapage à l'entrée pour les succès déjà réclamés avant cette
    /// étape). Les récompenses des étapes de quête passent aussi par <see cref="DonnerAsync"/>.
    /// </summary>
    public static class GainsTitres
    {
        /// <summary>
        /// Retient les titres et ornements gagnés ; s'il y a du neuf et un flux, renvoie la liste
        /// possédée. Rend le nombre de nouveautés.
        /// </summary>
        public static async Task<int> DonnerAsync(NetworkStream? flux, long personnage,
            IEnumerable<int> titres, IEnumerable<int> ornements, string source)
        {
            int n = Retenir(personnage, titres, ornements, source);
            if (n > 0 && flux != null) await EnvoyerPossedesAsync(flux);
            return n;
        }

        /// <summary>La même chose sans rien envoyer (rattrapage avant l'envoi de l'entrée dans le monde).</summary>
        public static int Retenir(long personnage, IEnumerable<int> titres, IEnumerable<int> ornements, string source)
        {
            if (personnage == 0) return 0;
            var t = Decouvertes.Ajouter(personnage, Genre.Titre, Valides(titres, Titles.Catalogue));
            var o = Decouvertes.Ajouter(personnage, Genre.Ornement, Valides(ornements, Titles.CatalogueOrnements));
            if (t.Count + o.Count > 0)
            {
                Console.WriteLine($"[Découvertes] {source} : " +
                                  (t.Count > 0 ? $"titre(s) {string.Join(", ", t)} " : "") +
                                  (o.Count > 0 ? $"ornement(s) {string.Join(", ", o)} " : "") +
                                  $"gagné(s) par le personnage {personnage}.");
            }
            return t.Count + o.Count;
        }

        /// <summary>Renvoie au client la liste des titres et ornements possédés (hhy).</summary>
        public static Task EnvoyerPossedesAsync(NetworkStream flux)
            => Astresang.Protocol.NetworkMessage.WriteFrameAsync(flux,
                ConnectionProtocol.Push(Op.Hhy, ConnectionProtocol.BuildTitlesOwned(Titles.All, Titles.AllOrnaments)));

        /// <summary>
        /// Ne garde que les ids du catalogue du client (un id inconnu du client ne s'afficherait pas,
        /// et resterait en base pour rien). Catalogue absent : on garde tout ce qui est positif.
        /// </summary>
        private static IEnumerable<long> Valides(IEnumerable<int> ids, IReadOnlyList<long> catalogue)
        {
            var connus = catalogue.Count > 0 ? new HashSet<long>(catalogue) : null;
            return ids.Select(i => (long)i).Where(i => i > 0 && (connus == null || connus.Contains(i))).Distinct().ToList();
        }
    }
}
