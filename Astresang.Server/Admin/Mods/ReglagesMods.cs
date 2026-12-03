using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.ModsDuJeu
{
    /// <summary>
    /// Les réglages du contrôle du jeu (étape DP-30) [B6, S8.13, S8.22] : la liste des mods autorisés, la liste des
    /// mods et fichiers interdits, et la façon de recevoir les signaux du launcher. Ce sont des réglages comme les
    /// autres (historique, retour arrière, journal du staff) ; la page « Mods autorisés et fichiers interdits » du
    /// panel les écrit. Le launcher les lit par <c>/api/lanceur/v1/controle/listes</c> (DL-12).
    /// </summary>
    internal sealed class ReglagesMods : IDeclareReglages
    {
        public const string Module = "Contrôle du jeu";

        public const string ModsAutorises = "controle.mods_autorises";
        public const string FichiersInterdits = "controle.fichiers_interdits";
        public const string Alertes = "controle.alertes";
        public const string MinutesDoublon = "controle.minutes_doublon";
        public const string SignauxParJour = "controle.signaux_par_jour";

        /// <summary>
        /// Vide au départ, sauf le mod du serveur [S8.22] : <c>Astresang.dll</c> (le projet AstresangFix, qui se compile
        /// sous ce nom) et le journal du client <c>AstresangJournal.dll</c> (D1a-03).
        /// </summary>
        public const string ModsDeDepart =
            "Astresang # le mod du serveur (projet AstresangFix)\n" +
            "AstresangJournal # le journal du client (D1a-03)";

        /// <summary>
        /// Quelques outils connus pour lire ou changer un jeu Unity depuis son dossier : un départ prudent, à compléter
        /// par le staff. Jamais un fichier du jeu ni de MelonLoader (<c>version.dll</c> est le chargeur de MelonLoader).
        /// </summary>
        public const string InterditsDeDepart =
            "UnityExplorer*.dll # explorateur de jeu Unity (lit et change le jeu en direct)\n" +
            "*.CT # table de Cheat Engine\n" +
            "speedhack*.dll # accélérateur de Cheat Engine";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Texte(ModsAutorises, Module,
                "Mods autorisés : un nom de DLL par ligne (sans « .dll »), avec « :empreinte » (SHA-256) pour n'accepter " +
                "qu'une version précise, et « # commentaire » si besoin. Un mod absent de la liste : le jeu ne se lance " +
                "pas, le joueur lit pourquoi, une note va sur la fiche du compte (aucune sanction automatique).", ModsDeDepart) with
            {
                Verifier = ListesControle.NormaliserMods,
                Attendu = "un nom de DLL par ligne (lettres, chiffres, . _ -), « :empreinte » de 64 caractères hexadécimaux en option",
            };
            yield return Reglage.Texte(FichiersInterdits, Module,
                "Mods et fichiers interdits dans le dossier du jeu : un nom par ligne, « * » et « ? » permis (ex. " +
                "« UnityExplorer*.dll »), « :empreinte » en option, « # commentaire » si besoin. Un fichier trouvé : " +
                "invisible pour le joueur, badge « suspect » et note pour le staff, rien d'automatique.", InterditsDeDepart) with
            {
                Verifier = ListesControle.NormaliserInterdits,
                Attendu = "un nom de fichier par ligne (« * » et « ? » permis), « :empreinte » en option",
            };
            yield return Reglage.OuiNon(Alertes, Module,
                "Un signal du launcher (mod inconnu, outil détecté, fichier interdit ou modifié) part aussi dans les " +
                "alertes du staff (panel et Discord, selon leurs interrupteurs).", true);
            yield return Reglage.Nombre(MinutesDoublon, Module,
                "Un même signal (même compte, même sorte, même fichier) n'est noté qu'une fois dans ce délai, en minutes.",
                10, 0, 1440);
            yield return Reglage.Nombre(SignauxParJour, Module,
                "Au plus ce nombre de signaux notés par compte et par jour (un launcher bricolé ne remplit pas la base).",
                50, 1, 1000);
        }
    }
}
