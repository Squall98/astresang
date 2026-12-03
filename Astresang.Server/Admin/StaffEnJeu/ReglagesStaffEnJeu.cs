using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.StaffDuJeu
{
    /// <summary>
    /// Les réglages du staff en jeu (étape DP-20) [V.10, S7.14, F2, 2.9] : la marque posée devant le nom du staff
    /// quand il parle, et les noms de personnages interdits (liste, passe-droits, ressemblance avec le staff).
    /// Ce sont des réglages comme les autres : historique, retour arrière, journal du staff ; la page
    /// « Noms interdits » du panel les écrit.
    /// </summary>
    internal sealed class ReglagesStaffEnJeu : IDeclareReglages
    {
        public const string Module = "Staff en jeu";

        public const string MarqueActive = "staff.marque_active";
        public const string Marque = "staff.marque";
        public const string MarqueCouleur = "staff.marque_couleur";

        private static readonly System.Text.RegularExpressions.Regex Couleur =
            new(@"^#([0-9A-Fa-f]{3}|[0-9A-Fa-f]{6})$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>« #E8A33D » ou « #FA3 » (en majuscules), vide pour « sans couleur », null si ce n'est pas une couleur.</summary>
        public static string? CouleurValide(string? v)
        {
            string c = (v ?? "").Trim();
            if (c.Length == 0) return "";
            return Couleur.IsMatch(c) ? c.ToUpperInvariant() : null;
        }

        public const string Interdits = "noms.interdits";
        public const string PasseDroits = "noms.passe_droits";
        public const string RessemblanceStaff = "noms.ressemblance_staff";
        public const string FiltreChat = "noms.filtre_chat";
        public const string FormeDuJeu = "noms.forme_du_jeu";
        public const string PseudoDuCompte = "noms.pseudo_compte";

        /// <summary>
        /// La liste de départ : les mots qui font passer un joueur pour le staff ou pour l'équipe du jeu.
        /// Les insultes viennent en plus de la liste du filtre du chat (<see cref="FiltreChat"/>).
        /// </summary>
        public const string InterditsDeDepart =
            "admin\nadministrateur\nadministrator\nmodo\nmoderateur\nmoderator\nmj\ngm\ngamemaster\nmaitredujeu\n" +
            "staff\nsupport\nfondateur\nanimateur\nhelper\nassistance\nankama\nastresang\nofficiel\nserveur\nsysteme";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(MarqueActive, Module,
                "Le staff porte sa marque devant son nom quand il parle (chat de la carte, canaux, messages privés). " +
                "Elle est posée par le serveur : un joueur ne peut pas l'écrire dans son nom.", true);
            yield return Reglage.Texte(Marque, Module,
                "La marque du staff, devant son nom (ex. « [MJ] »). Entre 2 et 40 caractères, sans < > , ni guillemet : le jeu " +
                "glisse le nom dans un lien (essayé le 08/11/2026 : une couleur <color=…> casse le lien et s'affiche en clair).", "[MJ]") with
            {
                Verifier = v => v.Trim().Length is >= 2 and <= 40 && v.IndexOfAny(new[] { '<', '>', ',', '"' }) < 0 ? v.Trim() : null,
                Attendu = "un texte de 2 à 40 caractères, sans < > , ni guillemet",
            };
            yield return Reglage.Texte(MarqueCouleur, Module,
                "La couleur de la marque du staff dans le chat (ex. « #E8A33D »), posée par le mod du jeu à l'affichage (le nom " +
                "envoyé reste sans couleur). Vide : sans couleur. À allumer après l'essai en jeu (ESSAIS-BETA, DP-41).", "") with
            {
                Verifier = CouleurValide,
                Attendu = "une couleur « #RRGGBB » ou « #RGB », ou rien",
            };
            yield return Reglage.Texte(Interdits, Module,
                "Noms de personnages interdits : un mot par ligne. Majuscules, accents et chiffres déguisés ne comptent pas " +
                "(« M0d0 » = « modo ») ; un mot de 4 lettres ou plus est refusé aussi au milieu d'un nom.", InterditsDeDepart) with
            {
                Verifier = NomsInterdits.NormaliserMots,
                Attendu = "des mots de lettres, un par ligne",
            };
            yield return Reglage.Texte(PasseDroits, Module,
                "Passe-droits : « Nom:login », un par ligne. Ce compte peut prendre ce nom malgré la liste (ex. un modérateur " +
                "qui s'appelle « Modo »).", "") with
            {
                Verifier = NomsInterdits.NormaliserPasseDroits,
                Attendu = "des lignes « Nom:login »",
            };
            yield return Reglage.OuiNon(RessemblanceStaff, Module,
                "Refuser un nom qui ressemble à celui d'un membre du staff (son pseudo ou un de ses personnages ; une lettre " +
                "d'écart ou un chiffre déguisé suffisent).", true);
            yield return Reglage.OuiNon(FiltreChat, Module,
                "Refuser aussi les noms qui contiennent un mot du filtre du chat (insultes, propos haineux).", true);
            yield return Reglage.OuiNon(PseudoDuCompte, Module,
                "Les mêmes règles pour le pseudo d'un compte qu'on crée (noms réservés, mots interdits, ressemblance avec le " +
                "staff), sans la forme des noms du jeu. Les comptes déjà créés ne changent pas.", true);
            yield return Reglage.OuiNon(FormeDuJeu, Module,
                "Le serveur revérifie la forme d'un nom comme le jeu (majuscule, lettres sans accent, deux tirets au plus) : " +
                "un jeu modifié ne peut pas créer « [MJ]Bob ».", true);
        }
    }
}
