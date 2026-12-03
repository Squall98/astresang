using System;
using System.Collections.Generic;
using Astresang.World.Combat;
using Astresang.World.Fights;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// The life a flat vitality row moves (125 / 153 on characteristic 11: "+1000 vitalidad", a
    /// vitality percentage announced flat), on and off, as on the official server (D1a-59):
    /// going on, the maximum AND the life of the moment move by its points; coming off, both move
    /// back, never below 1 -- a fallen bonus takes its life away, it does not kill.
    ///
    /// And it comes off WHICHEVER WAY IT COMES OFF. Only the turn sweep gave anything back: a row
    /// taken away by the death of whoever put it, a dispel (132), a 406, leaving an aura or the end
    /// of a wait left the maximum raised for the rest of the fight -- the Sacerdotisa rhoarim dead,
    /// her allies kept her +1000 for good.
    ///
    /// Life only LENT to a row (1048 and 1047 with a duration, Pinsecte's « pour 1 tour ») follows the same
    /// rule since D1b-120: it came back at the sweep alone, and a dispelled row kept it for good.
    ///
    /// D1a-29 had the maximum alone move (the life only capped), to stop the "monsters left on 1
    /// life" of D1a-35; moving both ways keeps that fixed: a bonus that comes and goes untouched
    /// leaves the life where it was.
    /// </summary>
    internal static class VidaDeLosEmbrujos
    {
        /// <summary>The vitality characteristic, as the rows carry it.</summary>
        public const int Vitalidad = 11;

        /// <summary>Whether this row moved its bearer's maximum life when it went on.</summary>
        public static bool MovioLaVida(Buff fila)
            => fila != null
               && fila.EffectId is EffectSupport.VitalityFlatBonus or EffectSupport.VitalityFlatMalus
               && fila.Caracteristica == Vitalidad
               && fila.Cuanto != 0;

        /// <summary>Whether this row holds life lent for its duration (1048, 1047).</summary>
        public static bool GuardaVidaPrestada(Buff fila)
            => fila != null && !fila.Pendiente && fila.Cuanto > 0
               && (fila.EffectId == EffectEngine.QuitaPorcentajeDeVida || fila.EffectId == EffectSupport.LifeMalus);

        /// <summary>A row going on: the maximum and the life of the moment move by its points (at least 1 left).</summary>
        public static void Poner(Fighter sobre, int puntos, IEnumerable<Buff> relevados = null)
        {
            if (sobre == null) return;
            long diferencia = puntos;
            if (relevados != null)
                foreach (var relevado in relevados)
                    if (MovioLaVida(relevado)) diferencia -= relevado.Cuanto;
            sobre.AjustarVidaDeEmbrujos(diferencia);
        }

        /// <summary>
        /// Gives back what one fallen row moved or held. True when the life changed (the caller then
        /// refreshes the sheet).
        /// </summary>
        public static bool Devolver(Fighter quien, Buff caido)
        {
            if (quien == null) return false;
            if (GuardaVidaPrestada(caido))
            {
                if (quien.CurrentHP <= 0) return false;
                quien.CurrentHP = (int)Math.Min(quien.MaxHP, (long)quien.CurrentHP + caido.Cuanto);
                Program.LogDebug($"[Combat] {quien.Id} récupère {caido.Cuanto} de vie : fin de l'effet {caido.EffectId} " +
                                 $"du sort {caido.HechizoOrigen}.");
                return true;
            }
            if (!MovioLaVida(caido)) return false;
            int antes = quien.MaxHP;
            quien.AjustarVidaDeEmbrujos(-(long)caido.Cuanto);
            Program.LogDebug($"[Combat] {quien.Id} perd la vitalité {caido.Cuanto:+#;-#;0} du sort " +
                             $"{caido.HechizoOrigen} : vie max {antes} -> {quien.MaxHP}, reste à " +
                             $"{quien.CurrentHP}/{quien.MaxHP}.");
            return true;
        }

        /// <summary>
        /// Gives back what each of these fallen rows moved; how many did. <paramref name="prestadaDevuelta"/> is
        /// the lent life really won back, after the cap: what the game is told (D1b-120, relecture croisée).
        /// </summary>
        public static int Devolver(Fighter quien, IEnumerable<Buff> caidos, out int prestadaDevuelta)
        {
            prestadaDevuelta = 0;
            if (quien == null || caidos == null) return 0;
            int movidos = 0;
            foreach (var caido in caidos)
            {
                int antes = quien.CurrentHP;
                if (!Devolver(quien, caido)) continue;
                movidos++;
                if (GuardaVidaPrestada(caido)) prestadaDevuelta += Math.Max(0, quien.CurrentHP - antes);
            }
            return movidos;
        }

        /// <summary>Gives back what each of these fallen rows moved; how many did.</summary>
        public static int Devolver(Fighter quien, IEnumerable<Buff> caidos)
        {
            if (quien == null || caidos == null) return 0;
            int movidos = 0;
            foreach (var caido in caidos)
                if (Devolver(quien, caido)) movidos++;
            return movidos;
        }
    }
}
