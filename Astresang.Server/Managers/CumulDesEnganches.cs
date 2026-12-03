using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// HOW MANY CASTS OF A MONSTER SPELL LIVE TOGETHER ON ITS TARGET (D1a-62).
    ///
    /// A monster spell's triggered rows (a poison under TB, a hooked blow) are armed on the target
    /// as a hook. The spell level's <c>maxStack</c> says how many casts may pile up: Picadura (325)
    /// says 4, so a monster casting it every turn poisons up to four times a turn, as on the real
    /// server. This server refreshed the one hook instead (measured by D1a-58: 1, 1, 1, 1 ticks),
    /// weaker than the official game.
    ///
    /// <c>combat.cumul_poisons_monstres</c> turned off gives back the old behaviour: one hook,
    /// refreshed at each cast.
    /// </summary>
    internal static class CumulDesEnganches
    {
        public const string Reglage = "combat.cumul_poisons_monstres";

        /// <summary>Whether the casts pile up to maxStack. On by default.</summary>
        public static bool Actif
        {
            get
            {
                try { return ReglagesServeur.Booleen(Reglage); }
                catch { return true; }
            }
        }

        /// <summary>
        /// The cap for these rows of one cast: the highest maxStack they carry (-1: no limit),
        /// or 0 -- refresh, the old way -- when the setting is off or no row writes one.
        /// </summary>
        public static int Tope(IEnumerable<SpellEffect> filas)
        {
            if (!Actif) return 0;
            int tope = 0;
            foreach (var fila in filas)
            {
                if (fila == null) continue;
                if (fila.MaxStack < 0) return -1;
                if (fila.MaxStack > tope) tope = fila.MaxStack;
            }
            return tope;
        }
    }

    /// <summary>The setting that gives back the old refresh of a monster spell recast.</summary>
    internal sealed class ReglagesCumulDesEnganches : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(CumulDesEnganches.Reglage, "Combat",
                "Les poisons (et autres effets différés) d'un sort de monstre lancé plusieurs fois sur la même cible " +
                "se cumulent jusqu'à la limite du sort (maxStack, ex. Piqûre : 4), comme sur l'officiel. " +
                "Éteint : un nouveau lancer rafraîchit le précédent sans cumuler (ancien comportement).", true);
        }
    }
}
