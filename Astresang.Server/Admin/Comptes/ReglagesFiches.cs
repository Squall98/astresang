using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.ComptesDeJeu
{
    /// <summary>
    /// Les réglages des comptes de jeu (étape DP-11) : la limite de personnages [VJ.10] et le délai
    /// de la suppression d'un compte [S7.16].
    /// </summary>
    internal sealed class ReglagesFiches : IDeclareReglages
    {
        public const string MaxPersonnages = "personnages.max_par_compte";
        public const string JoursSuppression = "comptes.suppression_jours";

        /// <summary>
        /// Cinq au départ, comme l'officiel (DV.200, D1b-261a ; huit avant, MA.24). Le client en accepte plus
        /// de cinq (VJ.10, prouvé en jeu) ; au-delà de 20, rien n'a été essayé.
        /// </summary>
        public const int MaxPersonnagesDepart = 5;
        public const int MaxPersonnagesPlafond = 20;

        public IEnumerable<Reglage> Declarer()
        {
            const string module = "Comptes de jeu";
            yield return Reglage.Nombre(MaxPersonnages, module,
                "Nombre de personnages qu'un compte peut avoir sur le serveur. Le jeu le montre sur l'écran des personnages ; " +
                "baisser ce nombre ne supprime personne, il empêche seulement d'en créer d'autres.",
                MaxPersonnagesDepart, 1, MaxPersonnagesPlafond);
            yield return Reglage.Nombre(JoursSuppression, module,
                "Jours entre la demande de suppression d'un compte et son effacement : le temps de changer d'avis.",
                30, 1, 365);
        }
    }

    /// <summary>
    /// La limite de personnages par compte [VJ.10] : lue par la création (refus du 1 de trop) et par
    /// la trame de la liste des serveurs (les places que le jeu affiche).
    /// </summary>
    public static class LimitePersonnages
    {
        /// <summary>Le motif du refus que le jeu connaît : <c>kvb { f2: 3 }</c>, « trop de personnages ».</summary>
        public const int MotifTropDePersonnages = 3;

        public static int Max => (int)ReglagesServeur.Entier(ReglagesFiches.MaxPersonnages);

        /// <summary>Vrai si un compte qui a déjà <paramref name="existants"/> personnages ne peut pas en créer un de plus.</summary>
        public static bool Atteinte(int existants, int max) => existants >= max;
    }
}
