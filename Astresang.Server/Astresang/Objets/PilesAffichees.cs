using System.Collections.Generic;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Ce que le jeu reçoit quand une pile du sac change (D1b-99, chasse aux <c>iua</c> du 21/11).
    /// </summary>
    /// <remarks>
    /// <c>iua</c> sur un uid déjà affiché AJOUTE sa quantité à la case (D1b-17 : 37 − 10 affichait 64 ;
    /// D1b-99 : 10 − 1 mis en vente affichait 19). Le reste ou le total d'une pile déjà affichée part donc
    /// en <c>ivj</c> (sa quantité, qui remplace), ou en <c>ium</c> si elle est vide ; <c>iua</c> reste pour
    /// une ligne neuve (l'objet entier). Seule forme pour tout le serveur : HDV, percepteurs, butin, coffre du
    /// havre-sac, destruction, objets pris par une quête.
    /// </remarks>
    public static class PilesAffichees
    {
        /// <summary>Une pile déjà affichée dont la quantité change : <c>ivj</c> avec son total, <c>ium</c> s'il ne reste rien.</summary>
        public static byte[] Total(long uid, int total)
            => total > 0
                ? ConnectionProtocol.Push(Op.Ivj, ConnectionProtocol.BuildItemQuantity(uid, total))
                : ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(uid));

        /// <summary>
        /// Un objet arrivé dans le sac, avec la quantité de sa ligne en base : <c>iua</c> (l'objet entier) si la
        /// ligne est neuve pour le jeu, sinon le total de la pile déjà affichée (<see cref="Total"/>).
        /// </summary>
        public static byte[] Arrivee(HavenBagStore.StoredItem objet, bool dejaAffichee)
            => dejaAffichee
                ? Total(objet.Uid, objet.Quantity)
                : ConnectionProtocol.Push(Op.Iua, ConnectionProtocol.BuildItemArrived(3, objet));

        /// <summary>
        /// Après <c>DatabaseManager.AddItemsToInventory</c> (butin d'un combat, récolte d'un percepteur), qui rend chaque
        /// ligne touchée avec la quantité qu'elle a maintenant : le sac en mémoire (<see cref="Equipment"/>, ce que le jeu
        /// affiche) suit la base, et chaque ligne a son message. Une ligne que le sac avait déjà est une pile qui grandit.
        /// </summary>
        public static List<byte[]> Suivre(IEnumerable<PlayerItem> lignes)
        {
            var messages = new List<byte[]>();
            foreach (var ligne in lignes)
            {
                bool deja = Equipment.ByUid(ligne.Uid) != null;
                string effets = ligne.RawEffects ?? "[]";
                Equipment.Remove(ligne.Uid, int.MaxValue);
                Equipment.Add(ligne.Uid, ligne.ItemId, ligne.Quantity, Equipment.Bag, effets);
                messages.Add(Arrivee(new HavenBagStore.StoredItem
                {
                    Uid = ligne.Uid, Gid = ligne.ItemId, Quantity = ligne.Quantity, Effects = effets,
                }, deja));
            }
            return messages;
        }
    }
}
