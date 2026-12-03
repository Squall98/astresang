using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Étape D1b-305 : les montres du Xélorium, « Montre en avance » 15910 (effet 1177) et « Montre en retard » 15909
    /// (effet 1178), sans destination dans les données du client. Elles font passer d'une époque du Xélorium à la
    /// suivante (Chemins d'hier 836 → Jour présent 837 → Lendemains incertains 838) ou à la précédente, sur la même
    /// carte et la même case ; elles ne s'usent pas (supposée (web)).
    /// </summary>
    /// <remarks>
    /// Lu dans le client (MapPositions) : la même carte d'une époque à l'autre est décalée de 262 144 dans son numéro
    /// (2^18 : 144966916 en 836, 144704772 en 837, 144442628 en 838) et de 5 rangs vers le haut. L'avance retire
    /// 262 144, le retard l'ajoute ; la carte d'arrivée doit exister dans le monde et être dans l'époque attendue.
    /// Hors des trois époques, ou sans carte jumelle : « Vous ne remplissez pas les conditions », la montre reste.
    /// </remarks>
    internal sealed class EffetMontres : IDeclareEffetsUsage
    {
        public const int Avance = 1177, Retard = 1178;
        internal const long Decalage = 262_144;
        internal static readonly int[] Epoques = { 836, 837, 838 };

        /// <summary>La carte du joueur et la sous-zone d'une carte ; remplacés dans les tests.</summary>
        internal static Func<long> CarteDuJoueur { get; set; } = () => SessionContext.State.MapId;
        internal static Func<long, int?> SousZone { get; set; } = carte => MapManager.GetMapInfo(carte)?.SubAreaId;

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(Avance, "montre en avance : époque suivante du Xélorium (garde la montre)",
                (e, _, _) => Prevoir(+1), (c, e, n) => Appliquer(c, n));
            yield return new EffetUsage(Retard, "montre en retard : époque précédente du Xélorium (garde la montre)",
                (e, _, _) => Prevoir(-1), (c, e, n) => Appliquer(c, n));
        }

        /// <summary>La carte jumelle dans l'époque voisine (sens +1 : avance, -1 : retard), ou 0.</summary>
        internal static long Jumelle(long carte, int sens)
        {
            if (SousZone(carte) is not int ici) return 0;
            int rang = Array.IndexOf(Epoques, ici);
            if (rang < 0 || rang + sens < 0 || rang + sens >= Epoques.Length) return 0;
            long cible = carte - sens * Decalage;
            return SousZone(cible) == Epoques[rang + sens] ? cible : 0;
        }

        private static Prevision Prevoir(int sens)
        {
            long cible = Jumelle(CarteDuJoueur(), sens);
            return cible > 0 ? new Prevision(cible, Garde: true) : Prevision.Rien(MessageJeu.PasLesConditions);
        }

        private static Task Appliquer(ContexteUsage c, long cible)
        {
            var joueur = SessionContext.State;
            int cellule = MapManager.GetNearestWalkableCell(cible, joueur.CellId);
            Console.WriteLine($"[Objets] Montre {c.Objet.Template} : carte {joueur.MapId} -> {cible}, case {cellule} (la montre reste).");
            c.Teleportation = (cible, cellule);
            return Task.CompletedTask;
        }
    }
}
