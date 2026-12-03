using System;
using System.Collections.Generic;

namespace Astresang.Server.Ajouts.Alignements
{
    /// <summary>
    /// Les cartes où l'agression entre joueurs est permise (étape D1b-276), lues dans le client 3.6.10.11 :
    /// <c>MapInformationData.allowAggression</c> = bit <c>CapabilityAllowAggression</c> (2) de <c>m_flags</c>
    /// (enum <c>MapInformationFlags</c> de la carte du client). C'est la même donnée que le client lit pour griser
    /// l'interrupteur JcJ et proposer « Agresser » (<c>PlayerMenuMaker.AllowAggression</c>).
    /// Une carte absente du client (carte maison) est interdite.
    /// </summary>
    internal static partial class CartesAgression
    {
        private static readonly Lazy<HashSet<long>> Ensemble = new(Decoder);

        internal static int Nombre => Ensemble.Value.Count;

        /// <summary>Remplace la liste du client dans les tests ; null rend celle du client.</summary>
        internal static Func<long, bool>? Remplacement { get; set; }

        internal static bool Permise(long carte)
            => Remplacement?.Invoke(carte) ?? Ensemble.Value.Contains(carte);

        private static HashSet<long> Decoder()
        {
            var octets = Convert.FromBase64String(Permises);
            var cartes = new HashSet<long>(NombreDuClient);
            long courant = 0;
            int i = 0;
            while (i < octets.Length)
            {
                long ecart = 0;
                int decalage = 0;
                byte b;
                do
                {
                    b = octets[i++];
                    ecart |= (long)(b & 0x7F) << decalage;
                    decalage += 7;
                } while ((b & 0x80) != 0 && i < octets.Length);
                courant += ecart;
                cartes.Add(courant);
            }
            return cartes;
        }
    }
}
