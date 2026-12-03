using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.Entree
{
    /// <summary>
    /// Les réglages de l'entrée en jeu (étape DP-32) [3.7, A13] : le message d'accueil montré à chaque entrée
    /// en jeu (PA-ACCUEIL-01), et la ligne « Dernière connexion : …, ville ». Ce sont des réglages comme les
    /// autres : panel, historique, retour arrière. Ils prennent effet tout de suite (à la prochaine entrée en jeu).
    /// </summary>
    internal sealed class ReglagesEntree : IDeclareReglages
    {
        public const string Module = "Entrée en jeu";

        public const string Message = "accueil.message";
        public const string DerniereConnexion = "accueil.derniere_connexion";

        /// <summary>Le plus long message d'accueil accepté.</summary>
        public const int TopeMessage = 1000;

        /// <summary>Le message de départ : court, sans nom de serveur (il peut changer de nom).</summary>
        public const string MessageDeDepart = "Bienvenue ! Bon jeu à toutes et à tous.";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Texte(Message, Module,
                "Message d'accueil montré dans le chat à chaque entrée en jeu (à la place de celui du jeu officiel). " +
                "Vide : aucun message.", MessageDeDepart) with
            {
                Verifier = v => v.Trim().Length <= TopeMessage ? v.Trim() : null,
                Attendu = $"un texte de {TopeMessage} caractères au plus",
            };
            yield return Reglage.OuiNon(DerniereConnexion, Module,
                "À l'entrée en jeu, rappeler la connexion précédente au compte : « Dernière connexion : hier à 21 h 04, Lyon » " +
                "(la ville vient de l'adresse IP, jamais montrée).", true);
            // DP-46 : rangé avec les autres réglages de la file (module « Ouverture » du panel, DP-17 et DP-39).
            yield return Reglage.Nombre(FileRelance, OuvertureDuServeur.ReglagesOuverture.Module,
                "File d'attente : toutes les combien de secondes le launcher redemande tout seul sa place (route de suivi). " +
                "Toujours plus court que la garde de la place.", RelanceDeDepart, 5, 300);
        }

        /// <summary>La relance du launcher dans la file (DP-46).</summary>
        public const string FileRelance = "ouverture.file_relance_secondes";

        /// <summary>20 s : assez vite pour ne pas perdre son tour (réservé au moins 1 min), sans charger le serveur.</summary>
        public const int RelanceDeDepart = 20;
    }
}
