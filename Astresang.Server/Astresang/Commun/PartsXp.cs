using System;
using Astresang.Server.Handlers;

namespace Astresang.Server.Ajouts.Commun
{
    /// <summary>
    /// Les parts de l'XP de combat qu'un personnage donne (à sa guilde, D1b-33 ; à son familier,
    /// D1b-10) : une seule règle pour toutes, prise dans <see cref="FightEvents.AlRepartir"/>.
    /// </summary>
    /// <remarks>
    /// <para>Chaque part se calcule sur <see cref="Reparto.ExperienciaDelMotor"/> : le gain tel que le
    /// registre des taux l'a fait (taux du serveur, bonus, défis, groupe, malus), une seule fois.
    /// Aucune part n'est repassée dans le registre, et aucune n'est la part d'une part : donner 10 % à
    /// sa guilde et 30 % à son familier retire 40 % du gain, quel que soit l'ordre des accroches.</para>
    /// <para>On ne prend jamais plus que ce qui reste au personnage : si les parts dépassent 100 %,
    /// la dernière servie reçoit ce qui reste.</para>
    /// </remarks>
    internal static class PartsXp
    {
        /// <summary>Le gain sur lequel toutes les parts se calculent.</summary>
        internal static long Base(Reparto reparto) => Math.Max(0, reparto.ExperienciaDelMotor);

        /// <summary>La part de <paramref name="pourcent"/> % du gain, bornée à ce qui reste.</summary>
        internal static long Part(long baseXp, long reste, int pourcent)
        {
            if (baseXp <= 0 || reste <= 0 || pourcent <= 0) return 0;
            return Math.Min(baseXp * Math.Min(pourcent, 100) / 100, reste);
        }
    }
}
