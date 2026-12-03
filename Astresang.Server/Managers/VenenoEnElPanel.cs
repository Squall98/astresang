using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Whether a poison armed at the cast is shown on the effects panel at once (D1a-62): one jxm
    /// with its trigger, sent by <c>FightHandler.AnunciarElVenenoArmadoAsync</c>. Off: nothing is
    /// sent before the first tick, as before.
    /// </summary>
    internal static class VenenoEnElPanel
    {
        public const string Reglage = "combat.poison_au_panneau";

        public static bool Activo
        {
            get
            {
                try { return ReglagesServeur.Booleen(Reglage); }
                catch { return true; }
            }
        }
    }

    internal sealed class ReglagesVenenoEnElPanel : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(VenenoEnElPanel.Reglage, "Combat",
                "Un poison posé (début ou fin de tour) s'affiche tout de suite au panneau des effets de sa cible, " +
                "avec son icône. Éteint : rien n'est envoyé avant le premier tir (ancien comportement).", true);
        }
    }
}
