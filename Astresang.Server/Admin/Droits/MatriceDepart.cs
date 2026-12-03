using System.Collections.Generic;
using System.Linq;

namespace Astresang.Server.Admin.Droits
{
    /// <summary>Un droit du staff, tel que la liste validée le décrit.</summary>
    /// <param name="Masque">Une lettre par rôle de départ, dans l'ordre de <see cref="MatriceDepart.Roles"/> : X = coché.</param>
    public sealed record DroitDepart(string Id, string Categorie, string Nom, string Description, string Masque,
                                     bool DoubleValidation, bool FondateurSeul);

    /// <summary>Un rôle de départ [S2.21].</summary>
    /// <param name="Niveau">Le niveau de 1 à 5 que voient le launcher et le mod : ils ne connaissent que lui.</param>
    /// <param name="Rang">Sa place dans le staff : on n'agit que sur un rang plus bas [S2.23].</param>
    public sealed record RoleDepart(string Cle, string Nom, int Niveau, int Rang, bool HorsStaff);

    /// <summary>
    /// La matrice de départ, validée par le fondateur le 25/10/2026 : les 68 droits et leurs cases pour
    /// les 7 rôles. Elle remplit la base au premier démarrage ; ensuite, c'est la page du panel qui
    /// décide. Elle sert aussi telle quelle quand la base des rôles n'est pas branchée (outils, tests).
    /// </summary>
    public static class MatriceDepart
    {
        public const string Fondateur = "fondateur";

        public static readonly IReadOnlyList<RoleDepart> Roles = new RoleDepart[]
        {
            new(Fondateur, "Fondateur", 5, 100, false),
            new("admin", "Administrateur", 5, 80, false),
            new("chef_modo", "Chef modo", 4, 60, false),
            new("modo", "Modo", 2, 40, false),
            new("animateur", "Animateur", 3, 30, false),
            new("support", "Support", 2, 20, false),
            new("beta_testeur", "Bêta-testeur", 1, 5, true),
        };

        public static readonly IReadOnlyList<DroitDepart> Droits = new DroitDepart[]
        {
            // Accès et observation
            new("panel.acceder", "Accès et observation", "Ouvrir le panel",
                "Ouvrir les pages autorisées au compte staff.",
                "XXXXXX.", false, false),
            new("joueurs.consulter", "Accès et observation", "Consulter les joueurs",
                "Consulter les fiches des personnages et les joueurs connectés.",
                "XXXXXX.", false, false),
            new("cartes.consulter", "Accès et observation", "Consulter les cartes",
                "Lire les cartes, leurs cellules et les lieux accessibles.",
                "XXXXXX.", false, false),
            new("combats.observer", "Accès et observation", "Observer un combat",
                "Observer un combat en respectant les restrictions de présence du staff.",
                "XXXXX..", false, false),
            new("journaux.lire", "Accès et observation", "Lire les journaux",
                "Lire les journaux autorisés sans pouvoir modifier le journal du staff.",
                "XXX....", false, false),
            new("messages.lire_prives", "Accès et observation", "Lire les messages privés",
                "Lire les messages privés avec une trace de chaque consultation.",
                "XXX....", false, false),
            // Communication et discrétion
            new("messages.envoyer", "Communication et discrétion", "Envoyer un message privé",
                "Envoyer un message du staff à un joueur.",
                "XXXXXX.", false, false),
            new("annonces.diffuser", "Communication et discrétion", "Diffuser une annonce",
                "Envoyer une annonce aux joueurs.",
                "XXX.X..", false, false),
            new("staff.invisible", "Communication et discrétion", "Se rendre invisible",
                "Masquer sa présence en conservant la marque MJ lorsque le compte parle.",
                "XXXX...", false, false),
            new("staff.bloquer_mp", "Communication et discrétion", "Bloquer ses messages privés",
                "Refuser les messages privés reçus sur son compte staff.",
                "XXXXX..", false, false),
            // Comptes et sanctions
            new("comptes.consulter", "Comptes et sanctions", "Consulter les comptes",
                "Lire les informations administratives et les notes des comptes.",
                "XXXX.X.", false, false),
            new("comptes.modifier", "Comptes et sanctions", "Gérer les comptes",
                "Créer un compte ou modifier ses informations et ses notes.",
                "XX.....", false, false),
            new("comptes.securite", "Comptes et sanctions", "Récupérer un compte",
                "Réinitialiser un mot de passe après vérification du propriétaire.",
                "XX.....", true, false),
            new("comptes.retirer_2fa", "Comptes et sanctions", "Retirer la 2FA",
                "Retirer la 2FA après vérification du propriétaire avec trace et notification.",
                "XX.....", true, false),
            new("comptes.supprimer", "Comptes et sanctions", "Supprimer un compte",
                "Demander la suppression avec trente jours de délai et conserver les données de bannissement.",
                "XX.....", true, false),
            new("comptes.expulser", "Comptes et sanctions", "Expulser un joueur",
                "Déconnecter un personnage ou toutes les sessions de son compte.",
                "XXXX...", false, false),
            new("sanctions.appliquer", "Comptes et sanctions", "Appliquer un malus",
                "Appliquer ou lever une sanction de parole ou de progression.",
                "XXXX...", false, false),
            new("comptes.bannir", "Comptes et sanctions", "Bannir ou débannir un compte",
                "Appliquer ou lever un bannissement avec motif et durée.",
                "XXX....", false, false),
            new("comptes.bannir_masse", "Comptes et sanctions", "Bannir en masse",
                "Appliquer ou lever un bannissement sur une sélection de comptes.",
                "XX.....", true, false),
            new("reseau.bannir", "Comptes et sanctions", "Bannir une IP ou un appareil",
                "Bloquer ou débloquer une IP du jeu et du site ou un appareil.",
                "XXX....", true, false),
            new("ia.trancher", "Comptes et sanctions", "Trancher une mise en attente de l'IA",
                "Lever ou confirmer une mise en attente après lecture du dossier.",
                "XXXX...", false, false),
            new("contestations.analyser", "Comptes et sanctions", "Analyser une contestation",
                "Examiner les preuves et répondre à une contestation.",
                "XXX....", false, false),
            // Exceptions et rôles
            new("exceptions.multicompte", "Exceptions et rôles", "Autoriser le multicompte",
                "Modifier cette exception sur un compte ou en masse avec justification journalisée.",
                "XXX....", true, false),
            new("exceptions.vpn", "Exceptions et rôles", "Autoriser un VPN",
                "Modifier cette exception sur un compte ou en masse avec justification journalisée.",
                "XXX....", true, false),
            new("exceptions.code_ip", "Exceptions et rôles", "Régler le code à chaque IP",
                "Modifier sur un compte l'exception au code demandé à chaque nouvelle IP.",
                "XXX....", false, false),
            new("exceptions.email", "Exceptions et rôles", "Autoriser une exception d'email",
                "Modifier sur un compte l'exception à un email par compte.",
                "XXX....", false, false),
            new("foyers.declarer", "Exceptions et rôles", "Déclarer un foyer",
                "Associer les codes d'appareil des membres d'un foyer.",
                "XXX..X.", false, false),
            new("roles.gerer", "Exceptions et rôles", "Créer et régler les rôles",
                "Créer, copier et régler les rôles inférieurs avec les seuls droits déjà détenus.",
                "X......", true, true),
            new("roles.attribuer", "Exceptions et rôles", "Attribuer un rôle",
                "Attribuer un rôle inférieur sans accorder un droit que l'on ne détient pas.",
                "XX.....", true, false),
            new("beta.gerer", "Exceptions et rôles", "Gérer la liste blanche",
                "Ajouter ou retirer un accès bêta et son rôle hors staff.",
                "XX.....", false, false),
            new("beta.tester", "Exceptions et rôles", "Utiliser les outils du monde de test",
                "Utiliser les aides de test uniquement dans le monde de test autorisé.",
                "XX....X", false, false),
            // Personnages et objets
            new("deplacements.soi", "Personnages et objets", "Se téléporter",
                "Rejoindre un joueur ou un lieu avec son propre personnage staff.",
                "XXXXXX.", false, false),
            new("deplacements.joueur", "Personnages et objets", "Téléporter un joueur",
                "Déplacer un autre joueur en lui indiquant le motif.",
                "XXXXXX.", false, false),
            new("soins.hors_combat", "Personnages et objets", "Soigner hors combat",
                "Restaurer la vie de soi-même ou d'un joueur hors combat.",
                "XXXXXX.", false, false),
            new("soins.combat", "Personnages et objets", "Soigner en combat ou en masse",
                "Restaurer la vie pendant un combat ou pour tous les joueurs.",
                "XXX....", false, false),
            new("objets.donner_courant", "Personnages et objets", "Donner un objet courant",
                "Donner seulement un objet de la liste des objets courants autorisés.",
                "XXX.X..", false, false),
            new("objets.donner_rare", "Personnages et objets", "Donner un objet rare ou spécial",
                "Donner un objet hors liste courante, un lot ou une récompense spéciale.",
                "XX.....", true, false),
            new("objets.modifier", "Personnages et objets", "Modifier et forger un objet",
                "Changer les effets, la quantité ou la position d'un objet.",
                "XX.....", true, false),
            new("objets.supprimer", "Personnages et objets", "Retirer des objets",
                "Retirer un objet ou vider un inventaire après confirmation.",
                "XX.....", true, false),
            new("monnaies.donner", "Personnages et objets", "Donner une petite somme",
                "Donner une somme dans la limite validée pour chaque monnaie.",
                "XXX.X..", false, false),
            new("monnaies.grosse_somme", "Personnages et objets", "Fixer un solde ou donner une grosse somme",
                "Fixer un solde, dépasser le petit plafond ou donner de la monnaie en masse.",
                "XX.....", true, false),
            new("progression.modifier", "Personnages et objets", "Modifier la progression",
                "Changer niveau, expérience, caractéristiques ou métier d'un joueur.",
                "XX.....", false, false),
            new("sorts.modifier", "Personnages et objets", "Modifier les sorts",
                "Apprendre, oublier ou réinitialiser les sorts d'un personnage.",
                "XX.....", false, false),
            new("apparence.modifier", "Personnages et objets", "Modifier l'apparence",
                "Changer classe, sexe, apparence, titre ou ornement d'un personnage.",
                "XX.....", false, false),
            new("personnages.reinitialiser", "Personnages et objets", "Réinitialiser ou supprimer un personnage",
                "Réparer, remettre à zéro ou supprimer un personnage après confirmation.",
                "XX.....", true, false),
            new("familiers.modifier", "Personnages et objets", "Modifier familiers et montures",
                "Régler la progression et les propriétés des familiers et montures.",
                "XX.....", false, false),
            // Monde et combats
            new("combats.gagner", "Monde et combats", "Faire gagner un combat",
                "Terminer un combat en donnant la victoire à une équipe.",
                "XXX....", false, false),
            new("combats.annuler", "Monde et combats", "Annuler un combat",
                "Terminer un combat sans récompense ni pénalité.",
                "XXXX...", false, false),
            new("monstres.poser", "Monde et combats", "Poser des monstres",
                "Faire apparaître un groupe de monstres sur place.",
                "XX..X..", false, false),
            new("monstres.repeupler", "Monde et combats", "Vider ou repeupler des cartes",
                "Retirer ou recréer les groupes de monstres d'une carte ou du monde.",
                "XX.....", true, false),
            new("pnj.modifier", "Monde et combats", "Placer les PNJ et les passages",
                "Poser, déplacer ou retirer les PNJ et régler leurs passages.",
                "XX.....", false, false),
            new("quetes.modifier", "Monde et combats", "Modifier une quête ou une reprise",
                "Donner, réinitialiser ou forcer une progression de quête ou de donjon.",
                "XX.....", false, false),
            new("alteres.modifier", "Monde et combats", "Donner et régler les Altérés",
                "Donner un Altéré normal ou Kroma et régler ses IV, niveau, talents et sort d'éveil.",
                "XX.....", true, false),
            new("profils.gerer", "Monde et combats", "Gérer les profils de test",
                "Enregistrer ou appliquer un profil sur un compte de test autorisé.",
                "XX.....", false, false),
            // Administration du serveur
            new("console.executer", "Administration du serveur", "Utiliser la console de commandes",
                "Lancer une commande autorisée avec les droits propres de son auteur.",
                "XXX....", false, false),
            new("console.diagnostic", "Administration du serveur", "Utiliser les diagnostics techniques",
                "Utiliser les diagnostics locaux du client ou du serveur en développement.",
                "XX.....", false, false),
            new("serveur.piloter", "Administration du serveur", "Piloter le serveur",
                "Démarrer, arrêter, redémarrer ou recharger les données du serveur.",
                "XX.....", true, false),
            new("serveur.regler", "Administration du serveur", "Régler le serveur",
                "Ouvrir les réglages et changer leur valeur avec une nouvelle authentification.",
                "X......", false, true),
            new("base.lire", "Administration du serveur", "Lire la base de données",
                "Ouvrir les pages SQL en lecture depuis une IP du Fondateur.",
                "X......", false, true),
            new("base.ecrire", "Administration du serveur", "Écrire dans la base et régler l'interrupteur",
                "Écrire en développement ou bêta si l'interrupteur le permet et régler cet interrupteur.",
                "X......", true, true),
            new("sauvegardes.gerer", "Administration du serveur", "Gérer les sauvegardes",
                "Sauvegarder ou restaurer depuis les pages réservées aux IP du Fondateur.",
                "X......", true, true),
            new("evenements.gerer", "Administration du serveur", "Gérer les événements courants",
                "Programmer, lancer ou arrêter un événement courant autorisé.",
                "XXX.X..", false, false),
            new("evenements.invasion_rare", "Administration du serveur", "Lancer une invasion épique ou légendaire",
                "Lancer manuellement une invasion d'espèce épique ou légendaire.",
                "X......", false, true),
            new("evenements.emissaire", "Administration du serveur", "Faire venir l'Émissaire",
                "Déclencher manuellement la venue de l'Émissaire.",
                "X......", false, true),
            // Suivi et publication
            new("bugs.gerer", "Suivi et publication", "Gérer les bugs",
                "Consulter les dossiers internes, trier les bugs et changer leur statut.",
                "XXXX.X.", false, false),
            new("actualites.publier", "Suivi et publication", "Publier une actualité ou un patchlog",
                "Écrire une note une fois et la publier sur les supports prévus.",
                "XX..X..", false, false),
            new("restaurations.annuler", "Suivi et publication", "Restaurer les actions d'un compte",
                "Annuler une action ou une période compromise après aperçu des conséquences.",
                "XX.....", true, false),
            new("discord.gerer", "Suivi et publication", "Gérer les modules Discord",
                "Administrer les modules du bot sans pouvoir attribuer le rôle modérateur.",
                "XX.....", false, false),
        };

        /// <summary>
        /// Les actions très graves : la 2FA est redemandée, au plus une fois par période [S2.16, cahier 5.2].
        /// Non décidées dans le cahier (5.15) : proposition de départ, réglable sur la page du panel.
        /// </summary>
        public static readonly IReadOnlySet<string> TresGraves = new HashSet<string>
        {
            "base.lire", "base.ecrire", "roles.gerer", "roles.attribuer", "sauvegardes.gerer", "serveur.regler",
            "comptes.supprimer", "comptes.retirer_2fa", "comptes.bannir_masse",
        };

        /// <summary>Le rôle de départ d'un ancien niveau de compte, tant qu'on ne lui en a pas donné un : null pour un joueur.</summary>
        public static RoleDepart? DuNiveau(int niveau) => niveau switch
        {
            >= 5 => Roles.First(r => r.Cle == "admin"),
            4 => Roles.First(r => r.Cle == "chef_modo"),
            3 => Roles.First(r => r.Cle == "animateur"),
            2 => Roles.First(r => r.Cle == "modo"),
            _ => null,
        };

        /// <summary>Si la case de ce droit est cochée pour ce rôle de départ.</summary>
        public static bool Coche(DroitDepart droit, RoleDepart role)
        {
            for (int i = 0; i < Roles.Count; i++)
                if (Roles[i].Cle == role.Cle) return droit.Masque[i] == 'X';
            return false;
        }
    }
}
