using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Combat
{
    /// <summary>
    /// Ce que le serveur attend du jeu entre deux tours (étape D1b-111).
    /// </summary>
    /// <remarks>
    /// Avant chaque tour, le serveur demande au jeu « prêt ? » (jxh) et attend sa réponse (jwz), que le jeu
    /// n'envoie qu'une fois tout ce qui précède joué à l'écran. À la Mémoire d'Orukam (combat #1021, D1a-82),
    /// le jeu n'a jamais répondu à la ronde 3 : le combat restait figé pour toujours, sans tour suivant ni fin
    /// de délai, jusqu'au <c>.annuler</c> du staff. Le vrai serveur n'attend pas un joueur lent sans fin :
    /// passé un délai, il ouvre le tour suivant quand même. C'est ce que fait <see cref="DelaiSecondes"/>.
    ///
    /// <see cref="ActivationSansSequence"/> : quand un sort active les glyphes ou les runes posés (effets 2023
    /// et 1026, le Roi Imagami d'Orukam), le déclenchement sur chacun part dans le lancer en cours, sans la
    /// séquence « glyphe » ouverte au nom de celui qui est dessus : cette séquence-là, le vrai serveur ne
    /// l'ouvre qu'au début du tour de celui qui est sur le glyphe (ou quand il y entre).
    /// </remarks>
    internal sealed class ReglagesAttenteDuTour : IDeclareReglages
    {
        public const string Module = "Combats";

        public const string Delai = "combat.confirmation_tour.delai_s";
        public const string Activation = "combat.glyphe_active.sans_sequence";

        /// <summary>Valeur de départ : large devant les animations d'un long tour, courte devant un combat figé.</summary>
        public const long DelaiDeDepart = 30;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(Delai, Module,
                "Secondes que le serveur attend la réponse du jeu (« prêt ») avant d'ouvrir le tour suivant quand même " +
                "(0 : attendre sans fin, comme avant D1b-111).",
                DelaiDeDepart, 0, 600);

            yield return Reglage.OuiNon(Activation, Module,
                "Quand un sort active les glyphes ou les runes posés (effets 2023, 1026), le déclenchement sur chacun part " +
                "dans le lancer en cours, sans séquence « glyphe » ouverte au nom de celui qui est dessus.",
                true);
        }
    }

    /// <summary>Lecture des réglages de <see cref="ReglagesAttenteDuTour"/>.</summary>
    public static class AttenteDuTour
    {
        /// <summary>Le délai d'attente du « prêt » du jeu, en secondes ; 0 = sans fin.</summary>
        public static int DelaiSecondes => (int)ReglagesServeur.Entier(ReglagesAttenteDuTour.Delai);

        /// <summary>Un glyphe activé par un sort part-il sans sa propre séquence ?</summary>
        public static bool ActivationSansSequence => ReglagesServeur.Booleen(ReglagesAttenteDuTour.Activation);
    }
}
