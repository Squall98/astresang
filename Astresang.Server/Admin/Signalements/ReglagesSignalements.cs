using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.SignalementsDuJeu
{
    /// <summary>
    /// Les réglages des signalements (étape DP-22, cahier 5.7 et 10.2). Valeurs de départ : celles du cahier
    /// (3 par jour, S5.68) ; le reste est une valeur prudente, réglable dans le panel.
    /// </summary>
    internal sealed class ReglagesSignalements : IDeclareReglages
    {
        public const string Module = "Signalements";

        public const string ParJour = "signalements.par_jour";
        public const string MessagesJoints = "signalements.messages_joints";
        public const string MessagesHeures = "signalements.messages_heures";
        public const string ReculMinimum = "signalements.fiabilite_recul";
        public const string SeuilPeuFiable = "signalements.fiabilite_seuil";
        public const string Alerte = "signalements.alerte";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(ParJour, Module,
                "Combien de signalements un compte peut envoyer en 24 heures (jeu, site et Discord ensemble).", 3, 1, 50);
            yield return Reglage.Nombre(MessagesJoints, Module,
                "Combien de derniers messages du chat sont joints au signalement (ceux de celui qui signale et du joueur signalé).", 20, 0, 200);
            yield return Reglage.Nombre(MessagesHeures, Module,
                "Les messages joints remontent au plus à combien d'heures.", 24, 1, 168);
            yield return Reglage.Nombre(ReculMinimum, Module,
                "Score de fiabilité : à partir de combien de signalements jugés le score s'affiche (avant, « pas assez de recul »).", 3, 1, 100);
            yield return Reglage.Nombre(SeuilPeuFiable, Module,
                "Score de fiabilité (en %) sous lequel celui qui signale est marqué « peu fiable » dans le panel. Rien d'automatique : c'est une indication pour le staff.",
                30, 0, 100);
            yield return Reglage.OuiNon(Alerte, Module,
                "Prévenir le staff à chaque signalement (alerte du panel et du salon Discord du staff, comme les autres alertes).", true);
        }
    }
}
