using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Comptes
{
    /// <summary>Les réglages des comptes, à un instant donné : le service les relit à chaque demande.</summary>
    public sealed record ReglesComptes
    {
        public string Inscriptions { get; init; } = "ouvertes";
        public IReadOnlyList<string> ListeInscriptions { get; init; } = Array.Empty<string>();
        public bool CodeEmailActif { get; init; } = true;
        public bool CodeChaqueIp { get; init; }
        public int CodeMinutes { get; init; } = 15;
        public int CodeEssais { get; init; } = 3;
        public int EmailsParHeure { get; init; } = 10;
        public int InactifJours { get; init; } = 183;
        public int TotpEssais { get; init; } = 5;
        public bool CaptchaActif { get; init; } = true;
        public bool DeuxFaStaff { get; init; } = true;
        public bool VpnBloque { get; init; } = true;
        public int SessionSiteJours { get; init; } = 30;
        public int SessionNavigateurHeures { get; init; } = 12;
        public int SessionPanelMinutes { get; init; } = 30;
        public int LienMotDePasseMinutes { get; init; } = 30;
        public int LienVerificationHeures { get; init; } = 48;
        public int LienAnnulationJours { get; init; } = 7;
        public int DelaiSensibleHeures { get; init; } = 24;
        public int GelMinutes { get; init; } = 60;
        public string AdresseSite { get; init; } = "https://127.0.0.1:8891";
        public IReadOnlyList<string> ModulesCoupes { get; init; } = Array.Empty<string>();
        /// <summary>L'invitation du Discord (D1b-311) : la même que le bouton du launcher (<c>vitrine.lien_discord</c>), vide = cachée.</summary>
        public string LienDiscord { get; init; } = "";

        /// <summary>Le compte du fondateur et ses garde-fous [S2.16]. 0 : pas de garde (tests, outils).</summary>
        public long CompteFondateur { get; init; }
        public IReadOnlyList<string> IpsFondateur { get; init; } = Array.Empty<string>();
        public int DeuxFaRedemandeeMinutes { get; init; } = 30;
        public int AppareilHabituelJours { get; init; } = 7;

        /// <summary>Le launcher (DP-15) : jeton mémorisé, jeton du staff, ticket de jeu, ancien chemin.</summary>
        public int LauncherJours { get; init; } = 30;
        public int LauncherStaffHeures { get; init; } = 12;
        public int TicketSecondes { get; init; } = 60;
        public bool LauncherAncienChemin { get; init; } = false;
    }

    /// <summary>
    /// Les réglages déclarés au panel. Les chiffres que le cahier laissait ouverts (MA.32) ont une
    /// valeur prudente ici, listée dans le bilan de DP-07, et se changent sans toucher au code.
    /// </summary>
    internal sealed class ReglagesComptes : IDeclareReglages
    {
        public const string Inscriptions = "comptes.inscriptions";
        public const string ListeInscriptions = "comptes.inscriptions_liste";
        public const string CreationLauncher = "comptes.creation_launcher";
        /// <summary>Plus déclaré depuis D1b-224 (L7) : la durée du launcher est celle du site (<see cref="SessionSiteJours"/>).</summary>
        public const string LauncherJours = "comptes.launcher_jours";
        public const string LauncherStaffHeures = "comptes.launcher_staff_heures";
        public const string TicketSecondes = "comptes.ticket_jeu_secondes";
        public const string LauncherAncienChemin = "comptes.launcher_ancien_chemin";
        public const string CodeEmailActif = "comptes.code_email";
        public const string CodeChaqueIp = "comptes.code_chaque_ip";
        public const string CodeMinutes = "comptes.code_email_minutes";
        public const string CodeEssais = "comptes.code_email_essais";
        public const string EmailsParHeure = "comptes.emails_par_heure";
        public const string InactifJours = "comptes.inactif_jours";
        public const string TotpEssais = "comptes.totp_essais";
        public const string CaptchaActif = "comptes.captcha";
        public const string DeuxFaStaff = "comptes.2fa_staff_obligatoire";
        public const string VpnBloque = "comptes.vpn_bloque_site";
        public const string SessionSiteJours = "comptes.session_site_jours";
        public const string SessionNavigateurHeures = "comptes.session_navigateur_heures";
        public const string SessionPanelMinutes = "comptes.session_panel_minutes";
        public const string LienMotDePasseMinutes = "comptes.lien_mot_de_passe_minutes";
        public const string LienVerificationHeures = "comptes.lien_verification_heures";
        public const string LienAnnulationJours = "comptes.lien_annulation_jours";
        public const string DelaiSensibleHeures = "restrictions.delai_sensible_heures";
        public const string GelMinutes = "restrictions.gel_minutes";
        public const string AvisEntree = "restrictions.avis_entree";
        public const string AdresseSite = "comptes.adresse_site";
        public const string ModulesCoupes = "site.modules_coupes";
        public const string Expediteur = "comptes.expediteur";
        public const string SansPoints = "comptes.email_domaines_sans_points";
        public const string SansPlus = "comptes.email_retirer_plus";

        // Lus par les étapes qui s'en servent ; déclarés ici pour que les chiffres de départ existent (MA.32). securite.gros_transfert_* : lus par DP-27 (Admin/JournalActions). suspects.* : lus par DP-26 (Admin/Suspects).
        public const string GrosTransfertKamas = "securite.gros_transfert_kamas";
        public const string GrosTransfertPourcent = "securite.gros_transfert_pourcent";
        public const string PointsCommun = "suspects.points_groupe_ou_combat";
        public const string PointsEchanges = "suspects.points_echanges";
        public const string PointsAlternees = "suspects.points_connexions_alternees";
        public const string PointsEmpreinte = "suspects.points_empreinte_vue";
        public const string PointsIp = "suspects.points_ip_vue";
        public const string PointsVpn = "suspects.points_vpn";
        public const string PointsDeuxiemeCompte = "suspects.points_deuxieme_compte";
        public const string SeuilOrange = "suspects.seuil_orange";
        public const string SeuilRouge = "suspects.seuil_rouge";

        public IEnumerable<Reglage> Declarer()
        {
            const string module = "Comptes";
            yield return Reglage.UnParmi(Inscriptions, module,
                "Les inscriptions sur le site : ouvertes, fermées, ou seulement pour les adresses de la liste.",
                "ouvertes", "ouvertes", "fermees", "liste");
            yield return Reglage.Texte(ListeInscriptions, module,
                "Les adresses autorisées quand les inscriptions sont « sur liste », séparées par des virgules.", "");
            yield return Reglage.OuiNon(CreationLauncher, module,
                "Laisser le launcher créer un compte (ancien chemin, sans email ; ancienne fenêtre). Le site est le seul endroit prévu. Oui au départ en développement, non en production.", true) with
            {
                DefautEnProduction = "false",
                Dangereux = v => v == "true",
                PourquoiDangereux = "un compte créé par le launcher n'a ni email vérifié, ni captcha",
            };
            // D1b-224 (L7) : plus de durée à part pour le launcher ; « rester connecté » dure comptes.session_site_jours partout.
            yield return Reglage.Nombre(LauncherStaffHeures, module,
                "Heures de validité de la connexion du launcher pour le staff (jamais mémorisée : la 2FA est redemandée ensuite).", 12, 1, 72);
            yield return Reglage.Nombre(TicketSecondes, module,
                "Secondes pendant lesquelles le ticket de jeu donné au launcher est valable (usage unique, lié au PC).", 60, 10, 300);
            yield return Reglage.OuiNon(LauncherAncienChemin, module,
                "Laisser l'ancienne fenêtre du launcher entrer par l'ancien chemin (mot de passe seul, sans code nouveau PC ni 2FA). Le nouveau chemin est /api/lanceur/. Oui au départ en développement, non en production.", true) with
            {
                DefautEnProduction = "false",
                Dangereux = v => v == "true",
                PourquoiDangereux = "l'ancien chemin du launcher ouvre le jeu sans code « nouveau PC » ni double authentification",
            };
            yield return Reglage.OuiNon(CodeEmailActif, module,
                "Demander un code par email sur un nouveau PC (coupable en développement seulement).", true) with
            {
                Dangereux = v => v == "false",
                PourquoiDangereux = "sans code, un mot de passe volé suffit à entrer depuis n'importe quel PC",
            };
            yield return Reglage.OuiNon(CodeChaqueIp, module,
                "Demander aussi le code à chaque nouvelle IP, même si le pays et l'opérateur ne changent pas.", false);
            yield return Reglage.Nombre(CodeMinutes, module, "Minutes de validité du code par email.", 15, 1, 120);
            yield return Reglage.Nombre(CodeEssais, module, "Essais pour un code par email.", 3, 1, 20);
            yield return Reglage.Nombre(EmailsParHeure, module,
                "Emails de code ou de lien envoyés au plus, par heure et par compte (au-delà, on n'envoie plus rien).", 10, 1, 100);
            yield return Reglage.Nombre(InactifJours, module,
                "Jours sans connexion après lesquels le code est redemandé, même sur un PC connu.", 183, 1, 3650);
            yield return Reglage.Nombre(TotpEssais, module,
                "Essais pour le code de l'application à la connexion, avant de redemander le mot de passe.", 5, 1, 20);
            yield return Reglage.OuiNon(CaptchaActif, module,
                "Demander le captcha après 3 échecs (sans effet tant qu'aucun fournisseur n'est branché).", true) with
            {
                Dangereux = v => v == "false",
                PourquoiDangereux = "sans captcha, un robot essaie les mots de passe à son rythme",
            };
            yield return Reglage.OuiNon(DeuxFaStaff, module,
                "Double authentification obligatoire pour entrer dans le panel.", true) with
            {
                Dangereux = v => v == "false",
                PourquoiDangereux = "le panel s'ouvrirait avec un simple mot de passe",
            };
            yield return Reglage.OuiNon(VpnBloque, module,
                "Refuser sur le site les VPN et les hébergeurs, sauf pour les comptes qui ont la case.", true);
            yield return Reglage.Nombre(SessionSiteJours, module,
                "Durée de « Rester connecté », la même pour le site et pour le compte gardé par le launcher sur un PC (repoussée à chaque connexion), en jours.", 30, 1, 365);
            yield return Reglage.Nombre(SessionNavigateurHeures, module,
                "Durée maximale d'une session du site sans « Rester connecté » (le navigateur l'oublie en se fermant).", 12, 1, 72);
            yield return Reglage.Nombre(SessionPanelMinutes, module,
                "Minutes sans rien faire après lesquelles le panel redemande la connexion.", 30, 5, 720);
            yield return Reglage.Nombre(LienMotDePasseMinutes, module, "Validité du lien « mot de passe oublié », en minutes.", 30, 5, 1440);
            yield return Reglage.Nombre(LienVerificationHeures, module, "Validité du lien de vérification de l'adresse, en heures.", 48, 1, 720);
            yield return Reglage.Nombre(LienAnnulationJours, module,
                "Validité du lien « annuler » envoyé à l'ancienne adresse, et de « Ce n'est pas moi », en jours.", 7, 1, 90);
            yield return Reglage.Texte(AdresseSite, module, "L'adresse du site dans les liens des emails.", "https://127.0.0.1:8891");
            yield return Reglage.Texte(ModulesCoupes, "Site",
                "Les modules du site coupés, séparés par des virgules : ils sortent du menu et leur page répond « introuvable » (départ D1b-237 : registre et encyclopédie, pages vides).", "registre,encyclopedie");
            yield return Reglage.Texte(Expediteur, module, "L'adresse d'envoi des emails.", "no-reply@localhost");
            yield return Reglage.Texte(SansPoints, module,
                "Les fournisseurs chez qui « jean.dupont » et « jeandupont » sont la même boîte, séparés par des virgules.",
                "gmail.com,googlemail.com") with { PriseEffet = PriseEffet.AuRedemarrage };
            yield return Reglage.OuiNon(SansPlus, module,
                "Considérer « jean+jeu@ » et « jean@ » comme la même adresse.", true) with { PriseEffet = PriseEffet.AuRedemarrage };

            const string modRestrictions = "Restrictions";
            yield return Reglage.Nombre(DelaiSensibleHeures, modRestrictions,
                "Heures sans échange ni HDV après un changement d'email ou de mot de passe non confirmé par la 2FA.", 24, 0, 720);
            yield return Reglage.Nombre(GelMinutes, modRestrictions,
                "Minutes de gel des actions à risque après 3 codes faux.", 60, 1, 10080);
            yield return Reglage.OuiNon(AvisEntree, modRestrictions,
                "À l'entrée en jeu, montrer au joueur les restrictions de son compte (gel, délai, muet) et le rappel de .motif.", true);

            const string modSecurite = "Sécurité";
            yield return Reglage.Nombre(GrosTransfertKamas, modSecurite,
                "Kamas à partir desquels un transfert déclenche l'alerte « gros transfert ».", 5_000_000, 1, 1_000_000_000_000);
            yield return Reglage.Nombre(GrosTransfertPourcent, modSecurite,
                "Part de la fortune (en %) à partir de laquelle un transfert déclenche la même alerte.", 25, 1, 100);

            const string modSuspects = "Comptes suspects";
            foreach (var (cle, texte, points) in new[]
            {
                (PointsCommun, "un groupe ou un combat en commun", 5L),
                (PointsEchanges, "des échanges entre les comptes", 10L),
                (PointsAlternees, "des connexions qui se relaient", 15L),
                (PointsEmpreinte, "une empreinte de PC déjà vue sur un autre compte", 25L),
                (PointsIp, "une IP déjà vue sur un autre compte", 10L),
                (PointsVpn, "un VPN ou un hébergeur", 10L),
                (PointsDeuxiemeCompte, "une tentative de deuxième compte sur le même PC", 30L),
            })
            {
                yield return Reglage.Nombre(cle, modSuspects, $"Points de suspicion pour {texte}.", points, 0, 1000);
            }
            yield return Reglage.Nombre(SeuilOrange, modSuspects, "Points à partir desquels le badge passe à l'orange.", 30, 1, 10000);
            yield return Reglage.Nombre(SeuilRouge, modSuspects, "Points à partir desquels le badge passe au rouge (alerte du staff).", 60, 1, 10000);
        }

        /// <summary>Les règles du moment, lues dans le service des réglages.</summary>
        public static ReglesComptes Actuelles() => new()
        {
            Inscriptions = ReglagesServeur.Valeur(Inscriptions),
            ListeInscriptions = ReglagesServeur.Valeur(ListeInscriptions)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            CodeEmailActif = ReglagesServeur.Booleen(CodeEmailActif),
            CodeChaqueIp = ReglagesServeur.Booleen(CodeChaqueIp),
            CodeMinutes = (int)ReglagesServeur.Entier(CodeMinutes),
            CodeEssais = (int)ReglagesServeur.Entier(CodeEssais),
            EmailsParHeure = (int)ReglagesServeur.Entier(EmailsParHeure),
            InactifJours = (int)ReglagesServeur.Entier(InactifJours),
            TotpEssais = (int)ReglagesServeur.Entier(TotpEssais),
            CaptchaActif = ReglagesServeur.Booleen(CaptchaActif),
            DeuxFaStaff = ReglagesServeur.Booleen(DeuxFaStaff),
            VpnBloque = ReglagesServeur.Booleen(VpnBloque),
            SessionSiteJours = (int)ReglagesServeur.Entier(SessionSiteJours),
            SessionNavigateurHeures = (int)ReglagesServeur.Entier(SessionNavigateurHeures),
            SessionPanelMinutes = (int)ReglagesServeur.Entier(SessionPanelMinutes),
            LienMotDePasseMinutes = (int)ReglagesServeur.Entier(LienMotDePasseMinutes),
            LienVerificationHeures = (int)ReglagesServeur.Entier(LienVerificationHeures),
            LienAnnulationJours = (int)ReglagesServeur.Entier(LienAnnulationJours),
            DelaiSensibleHeures = (int)ReglagesServeur.Entier(DelaiSensibleHeures),
            GelMinutes = (int)ReglagesServeur.Entier(GelMinutes),
            AdresseSite = ReglagesServeur.Valeur(AdresseSite),
            ModulesCoupes = ReglagesServeur.Valeur(ModulesCoupes)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            LienDiscord = Network.Vitrine.LiensDuServeur().Discord,
            CompteFondateur = ReglagesServeur.Entier(Admin.JournalDuStaff.ReglagesJournalStaff.Fondateur),
            IpsFondateur = ReglagesServeur.Valeur(Admin.Droits.ReglagesDroits.IpsFondateur)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            DeuxFaRedemandeeMinutes = (int)ReglagesServeur.Entier(Admin.Droits.ReglagesDroits.DeuxFaMinutes),
            AppareilHabituelJours = (int)ReglagesServeur.Entier(Admin.Droits.ReglagesDroits.AppareilHabituelJours),
            LauncherJours = (int)ReglagesServeur.Entier(SessionSiteJours), // D1b-224 (L7) : une seule durée
            LauncherStaffHeures = (int)ReglagesServeur.Entier(LauncherStaffHeures),
            TicketSecondes = (int)ReglagesServeur.Entier(TicketSecondes),
            LauncherAncienChemin = ReglagesServeur.Booleen(LauncherAncienChemin),
        };
    }
}
