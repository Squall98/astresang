using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.World.Maps;

namespace Astresang.World.Fights
{
    /// <summary>
    /// Tackle, the sums alone. Leaving a cell next to enemies keeps a share of the AP and MP in
    /// hand: (dodge + 2) / (2 x (tackle + 2)) per enemy in contact, multiplied together; at 100%
    /// or more nothing is lost. Kept at 0 MP, the fighter stays where he is. D1a-26.
    ///
    /// D1a-68, from Ankama's devblog "tacle déterministe": a total tackle needs a tackle of at
    /// least MP x (dodge + 2) - 2 -- 70 against 6 MP and 10 dodge, where 0.5 MP would be kept.
    /// So the points LOST are rounded to the nearest, half up (6 x 11/12 = 5.5 -> 6 lost), not
    /// the points kept (0.5 -> 1 kept, which let him walk a cell). And an enemy who could not
    /// tackle him alone (his share 1 or more) does not help him get away from the others: each
    /// share is capped at 1 before the product (switchable, <paramref name="plafonner"/>).
    ///
    /// D1b-131, read in the client 3.6.10.11 itself (fjc.bfpz, the share; fiw.bfoa, the preview of
    /// a path): the cap is the client's, which multiplies only the shares under 1; the sums are in
    /// single precision, the loss is that share of what is left, plus a half, cut to an integer;
    /// and a path pays it again at every cell it leaves, it does not stop at the first one.
    /// </summary>
    public static class Placaje
    {
        /// <summary>Characteristic 78, dodge; 79, tackle (the numbers of the client's sheet).</summary>
        public const int Huida = 78;
        public const int Bloqueo = 79;

        /// <summary>What leaving a cell costs.</summary>
        public readonly record struct Perdida(int PA, int PM)
        {
            public bool Alguna => PA > 0 || PM > 0;
        }

        /// <summary>The share kept: 1 or more means no tackle at all.</summary>
        public static double Conservado(int huida, IEnumerable<int> bloqueos, bool plafonner = true)
        {
            float parte = 1f;
            foreach (int bloqueo in bloqueos)
            {
                // The client's own order of the sums: a float quotient, then the half of it.
                float deEste = (Math.Max(0, huida) + 2f) / (Math.Max(0, bloqueo) + 2f) * 0.5f;
                parte *= plafonner ? Math.Min(1f, deEste) : deEste;
            }
            return parte;
        }

        /// <summary>The points lost by whoever holds <paramref name="pa"/> and <paramref name="pm"/>.</summary>
        public static Perdida Calcular(int pa, int pm, int huida, IEnumerable<int> bloqueos, bool plafonner = true)
        {
            double parte = Conservado(huida, bloqueos, plafonner);
            if (parte >= 1) return default;
            return new Perdida(Pierde(pa, (float)parte), Pierde(pm, (float)parte));
        }

        /// <summary>The points lost: the share that goes, rounded to the nearest, half up (devblog, client).</summary>
        private static int Pierde(int puntos, float parte)
        {
            int tiene = Math.Max(0, puntos);
            // Single precision on purpose: 6 x 11/12 is 5.5 there, and the preview says 6 lost.
            float seVa = tiene * (1f - parte);
            return Math.Clamp((int)(seVa + 0.5), 0, tiene);
        }

        /// <summary>
        /// The enemies in contact with a cell who can tackle: alive, on the board, on the other
        /// side. <paramref name="puede"/> says the rest (states, the template's flag).
        /// </summary>
        public static List<Fighter> Quienes(FightInstance combate, Fighter quien, int celda, Func<Fighter, bool> puede)
            => combate.Todos
                .Where(f => f != null && f != quien && f.IsAlive && f.TeamId != quien.TeamId && !f.EstaCargado
                            && MapGeometry.Distance(celda, f.CellId) == 1 && puede(f))
                .ToList();

        /// <summary>
        /// How much of a path is walked in one go once out of its first cell: up to the first cell
        /// where the enemies around would tackle him, and no further than his MP. The rest of the
        /// path goes on from there, once that tackle is paid (D1b-131).
        /// </summary>
        public static int PasosHastaElPlacaje(IReadOnlyList<int> camino, int pm, Func<int, bool> placaAqui)
        {
            int pasos = 0;
            for (int i = 1; i < camino.Count && pasos < pm; i++)
            {
                pasos++;
                if (placaAqui(camino[i])) break;
            }
            return pasos;
        }
    }
}
