using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Astresang.Server.Reglages;
using Astresang.World.Fights;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// WHICH "I WAS HIT" TRIGGER A BLOW FIRES, by where it comes from (D1a-59, the D / DG / DT
    /// question of D1a-26 and D1a-29).
    ///
    /// The data says it: the rows that wait on every kind of damage list the kinds one by one --
    /// "D|DTB|DTE" (8 rows), "D|PD|DTB|DTE" (29), "D|DG|DT|DTB|DTE|DV" (12), "D|DV|DTE|DTB|PD|X|DT|DG"
    /// (10) -- and 15 rows wait on "DT" alone, 8 on "DG" alone. So "D" is the blow of a spell or a
    /// weapon; a poison's blow is "DTB" or "DTE", a glyph's "DG", a trap's "DT", a collision's "PD".
    /// The engine fired "D" on all of them, and never fired "DG" nor "DT": a "D" row went off on
    /// a poison tick (and twice on an invulnerable target, where the poison guard was already
    /// reset), on a glyph and on a trap, and the DG/DT rows never did.
    ///
    /// <c>combat.d_tous_les_degats</c> turned on gives back the old reading: "D" on every blow.
    /// </summary>
    internal static class DisparadoresDelGolpe
    {
        public const string ReglageDTodos = "combat.d_tous_les_degats";

        /// <summary>The bearer takes the damage of a glyph (DG), of a trap (DT).</summary>
        public const string DanoDeGlifo = "DG";
        public const string DanoDeTrampa = "DT";

        // Whether the glyph going off right now is a trap: one that goes off when stepped on, and
        // is spent by it. Set by FireOneGlyphAsync around its blows.
        private static readonly ConditionalWeakTable<FightInstance, StrongBox<int>> TrampaEnCurso = new();

        /// <summary>Marks (or unmarks) the glyph going off in this fight as a trap; returns what was there.</summary>
        public static bool MarcarTrampa(FightInstance combate, bool trampa)
        {
            var caja = TrampaEnCurso.GetOrCreateValue(combate);
            bool antes = caja.Value != 0;
            caja.Value = trampa ? 1 : 0;
            return antes;
        }

        public static bool EsTrampa(FightInstance combate)
            => combate != null && TrampaEnCurso.TryGetValue(combate, out var caja) && caja.Value != 0;

        /// <summary>Whether "D" also reads poisons, glyphs and traps (the old reading). Off by default.</summary>
        public static bool DLeeTodo
        {
            get
            {
                try { return ReglagesServeur.Booleen(ReglageDTodos); }
                catch { return false; }
            }
        }

        /// <summary>
        /// The "I was hit" triggers of a blow, by where it came from. <paramref name="deTurno"/> is
        /// the poison's own DTB/DTE when it is one (already fired by the caller, so not here).
        /// </summary>
        public static IReadOnlyList<string> AlRecibir(DamageSource origen, string deTurno, bool trampa, bool dLeeTodo)
        {
            var lista = new List<string>(2);
            bool esVeneno = deTurno != null;
            bool esGlifo = !esVeneno && origen == DamageSource.Glyph;
            if (dLeeTodo || (!esVeneno && !esGlifo)) lista.Add(EffectEngine.AlRecibirDano);
            if (esGlifo) lista.Add(trampa ? DanoDeTrampa : DanoDeGlifo);
            return lista;
        }
    }

    /// <summary>The setting that gives back the old reading of "D".</summary>
    internal sealed class ReglagesDisparadoresDelGolpe : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(DisparadoresDelGolpe.ReglageDTodos, "Combat",
                "Les effets « quand il subit des dommages » (D) partent aussi sur un poison, un glyphe ou un piège " +
                "(ancien comportement). Éteint : comme les données du jeu, un poison déclenche DTB/DTE, un glyphe DG, " +
                "un piège DT.", false);
        }
    }
}
