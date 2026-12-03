using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Fées d'artifice (étape D1b-257) : effet 237 « lance un feu d'artifice », DiceSide = le sort du feu (1802, 1810 à 1814,
    /// 1841, 1850 à 1853, 28523), Value = son grade. Comme l'officiel : l'objet part, le feu se joue sur la case du joueur,
    /// vu de toute la carte (hors combat).
    /// </summary>
    /// <remarks>
    /// Le message du jeu qui joue un sort hors combat (SpellAnimEvent de Dofus 3) est <c>hpt</c> : f1 le sort, f2 son grade,
    /// f3 la direction (énumération à 8 valeurs, <c>lbo</c>), f4 non utilisé ici, f5 la case, f6 le lanceur. Trouvé le 29/11
    /// par sa forme (le seul message libre avec une direction, un int64 et quatre int32), puis 24 ordres de champs essayés en
    /// jeu : seul celui-ci fait monter et éclater le feu (vidéo <c>developpement\D1b-257-…\essais\artifice\</c>).
    /// </remarks>
    internal sealed class EffetArtifice : IDeclareEffetsUsage
    {
        public const int LanceArtifice = 237;
        public const string MessageSortHorsCombat = "hpt";
        /// <summary>Direction donnée au feu (1 : bas-droite).</summary>
        public const int Direction = 1;

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(LanceArtifice, "fée d'artifice : feu d'artifice sur la carte",
                (e, etat, t) => e.DiceSide > 0 ? new Prevision(1) : Prevision.Rien(MessageJeu.PasLesConditions),
                AppliquerAsync);
        }

        /// <summary>hpt : le sort <paramref name="sort"/> de grade <paramref name="grade"/> joué par <paramref name="lanceur"/> sur une case.</summary>
        internal static byte[] SortSurCase(long lanceur, int caseCible, int sort, int grade, int direction = Direction)
            => Pb.New().Var(1, sort).Var(2, grade).Var(3, direction).Var(5, caseCible).Var(6, lanceur).Build();

        private static async Task AppliquerAsync(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            if (c.Session == null) return;
            var s = c.Session;
            byte[] corps = SortSurCase(s.CharacterId, s.State.CellId, (int)e.DiceSide, Math.Max(1, (int)e.Value));
            int vus = await SessionRegistry.BroadcastToMapAsync(s.MapId, ConnectionProtocol.Push(MessageSortHorsCombat, corps),
                                                                fightId: 0, pourTous: true);
            Console.WriteLine($"[Objets] Feu d'artifice : sort {e.DiceSide} grade {e.Value}, case {s.State.CellId}, carte {s.MapId}, vu par {vus} joueur(s).");
        }
    }
}
