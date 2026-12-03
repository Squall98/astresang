using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// « Positionne la boussole » (effet 1162, étape D1b-260) : Boussoles de Mériana 14978-14991, Racines reverdies 18309-18396,
    /// Troisièmes yeux 20222-20411, Marques spirituelles 31868-31877, Fleurs de Lointemporal 15921-15924, Recette du savon géant
    /// 15827. DiceSide = un identifiant de la table MapReferences du client (carte, case ; datos\objets_usage.json, comme le 826).
    /// Comme l'officiel : la boussole et le repère de la carte du monde montrent cette carte ; l'objet ne part pas (ceux qui ont
    /// aussi un 193 ou un 209 sur eux-mêmes « se redonnent », le solde reste nul).
    /// </summary>
    /// <remarks>
    /// Le message est <c>lsd</c> (CompassUpdateEvent du client, déjà servi par le « suivre ce membre » de D1b-31) : f2 le type
    /// (énumération <c>lrw</c>, 0 = simple), f4 les coordonnées { f1 x, f2 y } de la carte visée.
    /// </remarks>
    internal sealed class EffetBoussole : IDeclareEffetsUsage
    {
        public const int PositionneBoussole = 1162;
        public const int TypeSimple = 0;

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(PositionneBoussole, "positionne la boussole",
                (e, etat, t) => Prevoir(e, DonneesUsage.Reference),
                AppliquerAsync);
        }

        /// <summary>Référence connue : la boussole se positionne et l'objet reste ; inconnue : rien, il reste aussi.</summary>
        internal static Prevision Prevoir(Equipment.ItemEffect e, Func<int, (long Carte, int Case)?> reference)
            => reference((int)e.DiceSide) is null ? Prevision.Rien(MessageJeu.PasLesConditions) : new Prevision(1, Garde: true);

        /// <summary>lsd : la boussole simple vers les coordonnées (x, y).</summary>
        internal static byte[] Boussole(int x, int y)
            => Pb.New().Var(2, TypeSimple).Msg(4, Pb.New().VarIfNotZero(1, x).VarIfNotZero(2, y)).Build();

        private static async Task AppliquerAsync(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            if (c.Session == null || DonneesUsage.Reference((int)e.DiceSide) is not (long carte, int _)) return;
            if (!MapManager.Maps.TryGetValue(carte, out var m))
            {
                Console.WriteLine($"[Objets] Boussole : la carte {carte} (référence {e.DiceSide}) n'est pas dans le monde.");
                return;
            }
            await c.Session.SendAsync(ConnectionProtocol.Push(Ajouts.Social.SuiviGroupe.Boussole, Boussole(m.PosX, m.PosY)));
            Console.WriteLine($"[Objets] Boussole : référence {e.DiceSide}, carte {carte} [{m.PosX},{m.PosY}].");
        }
    }
}

