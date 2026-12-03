using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.OuvertureDuServeur
{
    /// <summary>
    /// Les réglages de l'ouverture (étape DP-17) [2.11, 2.5] : l'état du serveur (fermé, bêta fermée, bêta
    /// ouverte, ouvert), le plafond de joueurs, le message montré à qui est refusé, et les pseudos réservés
    /// (PA-OUVERTURE-09). Ce sont des réglages comme les autres : historique, retour arrière, journal du staff.
    /// </summary>
    internal sealed class ReglagesOuverture : IDeclareReglages
    {
        public const string Module = "Ouverture";

        public const string Etat = "ouverture.etat";
        public const string Plafond = "ouverture.plafond";
        public const string FileAttente = "ouverture.file_attente";
        public const string FileGarde = "ouverture.file_garde_minutes";
        public const string Message = "ouverture.message";
        public const string PseudosReserves = "ouverture.pseudos_reserves";

        public const string Ferme = "ferme";
        public const string BetaFermee = "beta_fermee";
        public const string BetaOuverte = "beta_ouverte";
        public const string Ouvert = "ouvert";

        /// <summary>Le plus long message accepté.</summary>
        public const int TopeMessage = 300;

        public IEnumerable<Reglage> Declarer()
        {
            // « ouvert » au départ : rien ne change pour les serveurs qui tournent déjà (essais, bot) ; le
            // fondateur passe en « bêta fermée » dans le panel le jour où il invite les bêta-testeurs.
            yield return Reglage.UnParmi(Etat, Module,
                "Qui peut entrer en jeu : fermé (le staff seul), bêta fermée (le staff et la liste blanche), " +
                "bêta ouverte (tout le monde, c'est encore la bêta), ouvert (tout le monde).",
                Ouvert, Ferme, BetaFermee, BetaOuverte, Ouvert);
            yield return Reglage.Nombre(Plafond, Module,
                "Nombre de joueurs en jeu au plus (le staff passe toujours). 0 : pas de plafond.", 0, 0, 100_000);
            yield return Reglage.OuiNon(FileAttente, Module,
                "File d'attente quand le plafond est atteint : premier arrivé, premier servi ; le launcher dit au joueur sa place " +
                "(« Vous êtes 3/5 dans la file d'attente »). Non : le joueur est simplement refusé (« serveur complet »).",
                true);
            yield return Reglage.Nombre(FileGarde, Module,
                "File d'attente : minutes pendant lesquelles une place est gardée sans que le joueur redemande " +
                "(et pendant lesquelles celui dont c'est le tour peut entrer).", 3, 1, 60);
            yield return Reglage.Texte(Message, Module,
                "Message ajouté au refus quand le serveur est fermé ou en maintenance (ex. « Retour vers 18 h. »). Vide : rien.", "") with
            {
                Verifier = v => v.Trim().Length <= TopeMessage ? v.Trim() : null,
                Attendu = $"un texte de {TopeMessage} caractères au plus",
            };
            yield return Reglage.Texte(PseudosReserves, Module,
                "Noms de personnages réservés : un par ligne ou séparés par des virgules ; « Nom:login » le garde pour ce compte. " +
                "Personne d'autre ne peut le prendre (le staff si).", "") with
            {
                Verifier = OuvertureDuServeur.PseudosReserves.Normaliser,
                Attendu = "des noms de 2 à 20 lettres (tiret permis), suivis si besoin de « :login »",
            };
        }
    }
}
