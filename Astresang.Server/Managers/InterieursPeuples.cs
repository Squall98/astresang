using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Étape D1b-261b (DV.194) : les cartes intérieures d'une sous-zone qui n'a <b>aucune carte extérieure</b>
    /// gardent les groupes que la table <c>MapMobs</c> leur donne.
    ///
    /// Le veto des intérieurs (<see cref="MobSpawnManager"/>) vide les maisons, banques et boutiques ; il vidait
    /// aussi cinq sous-zones entières, toutes « intérieures » : le Territoire souterrain des Porcos (779,
    /// 27 groupes sur 9 cartes), le Défi du Chalœil (854) et trois salles d'expédition (1060, 1066, 1069).
    /// Mesuré sur la base (D1b-261b) : aucune maison, aucun PNJ, aucun zaap sur ces cartes.
    ///
    /// Seules les cartes qui ont des groupes dans la table sont rouvertes : une carte intérieure sans groupe
    /// reste interdite, pour qu'un groupe écrit à la main dans une sous-zone de maisons ne fasse pas naître
    /// des monstres au vol dans les maisons voisines. Les zaaps restent toujours interdits.
    /// </summary>
    internal sealed class InterieursPeuples : IDeclareReglages
    {
        internal const string Cle = "monstres.interieurs_sans_exterieur";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Cle, "Monde",
                "Monstres sur les cartes intérieures d'une sous-zone sans aucune carte extérieure (Territoire " +
                "souterrain des Porcos, Défi du Chalœil, salles d'expédition). Maisons, banques, boutiques et zaaps " +
                "restent sans monstre. Pris en compte au démarrage.",
                true);
        }

        /// <summary>Une carte, telle que <c>MapPositions</c> la décrit.</summary>
        internal readonly record struct Carte(long MapId, int? SousZone, bool Exterieure);

        /// <summary>
        /// Les cartes intérieures à rouvrir : intérieures, d'une sous-zone connue sans aucune carte extérieure,
        /// et avec au moins un groupe dans la table.
        /// </summary>
        internal static HashSet<long> ARouvrir(IEnumerable<Carte> cartes, ISet<long> avecGroupes)
        {
            var liste = new List<Carte>(cartes);
            var avecExterieur = new HashSet<int>();
            foreach (var c in liste)
                if (c.Exterieure && c.SousZone is int sz) avecExterieur.Add(sz);

            var rouvertes = new HashSet<long>();
            foreach (var c in liste)
            {
                if (c.Exterieure || c.SousZone is not int sz) continue;
                if (avecExterieur.Contains(sz)) continue;
                if (avecGroupes.Contains(c.MapId)) rouvertes.Add(c.MapId);
            }
            return rouvertes;
        }
    }
}
