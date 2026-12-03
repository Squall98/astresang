using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// « Fée à tête chercheuse d'archimonstres » (effet 4031, objet 32183, étape D1b-304). Supposée (web) : elle débusque
    /// l'archimonstre le plus proche dans la zone où l'on est ; s'il y en a un, un message le dit et un repère se pose
    /// sur la carte ; sinon un message le dit, et la fée est perdue dans les deux cas.
    /// </summary>
    /// <remarks>
    /// Ici : les archimonstres posés en ce moment (<see cref="Archimonsters.Standing"/>) dont la carte est dans la
    /// sous-zone du joueur ; le plus proche en coordonnées du monde. Le repère est la boussole simple (lsd, comme
    /// <see cref="EffetBoussole"/>). DiceSide 78 de l'effet n'est pas lu (sens inconnu, noté au bilan).
    /// </remarks>
    internal sealed class EffetFeeArchimonstre : IDeclareEffetsUsage
    {
        public const int ChercheArchimonstre = 4031;

        /// <summary>Pour les tests : les archimonstres posés (null : ceux du serveur).</summary>
        internal static Func<IEnumerable<(int Rare, long MapId)>>? PosesPourTests;

        /// <summary>Pour les tests : les cartes (null : celles du serveur).</summary>
        internal static Func<long, MapInfo?>? CartePourTests;

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(ChercheArchimonstre, "cherche l'archimonstre le plus proche",
                (e, etat, t) => new Prevision(1), AppliquerAsync);
        }

        private static MapInfo? Carte(long id)
            => CartePourTests != null ? CartePourTests(id) : MapManager.Maps.TryGetValue(id, out var m) ? m : null;

        /// <summary>L'archimonstre posé le plus proche dans la sous-zone de la carte <paramref name="ici"/>, ou null.</summary>
        internal static (int Rare, MapInfo Carte)? LePlusProche(long ici)
        {
            var moi = Carte(ici);
            if (moi == null) return null;
            var poses = PosesPourTests?.Invoke() ?? Archimonsters.Standing();
            (int, MapInfo)? meilleur = null;
            int distance = int.MaxValue;
            foreach (var (rare, mapId) in poses)
            {
                var m = Carte(mapId);
                if (m == null || m.SubAreaId != moi.SubAreaId) continue;
                int d = Math.Abs(m.PosX - moi.PosX) + Math.Abs(m.PosY - moi.PosY);
                if (d < distance) { distance = d; meilleur = (rare, m); }
            }
            return meilleur;
        }

        private static async Task AppliquerAsync(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            long ici = SessionContext.State.MapId;
            string? langue = c.Session?.State.Language;
            var trouve = LePlusProche(ici);
            if (trouve is not (int rare, MapInfo carte))
            {
                Console.WriteLine($"[Objets] Fée à archimonstres : aucun dans la sous-zone de la carte {ici}.");
                c.Avis.Add(new AvisUsage("fee:rien", 1, 0, 0, (_, _, _) => TextesObjets.Get(langue, TextesObjets.FeeRien)));
                return;
            }
            Console.WriteLine($"[Objets] Fée à archimonstres : {rare} sur la carte {carte.MapId} [{carte.PosX},{carte.PosY}].");
            c.Avis.Add(new AvisUsage("fee:" + rare, 1, carte.PosX, carte.PosY,
                (_, x, y) => TextesObjets.Get(langue, TextesObjets.FeeTrouve, x, y)));
            if (c.Session != null)
                await c.Session.SendAsync(ConnectionProtocol.Push(Ajouts.Social.SuiviGroupe.Boussole,
                    EffetBoussole.Boussole(carte.PosX, carte.PosY)));
        }
    }
}
