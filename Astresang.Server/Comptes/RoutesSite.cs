using System;
using System.Net;
using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Comptes
{
    /// <summary>
    /// Les routes du site vers le serveur : <c>/site/v1/…</c>, sur le même écouteur que l'API
    /// d'administration et derrière la même clé de service. Le site donne l'IP du joueur
    /// (<c>X-Astresang-Ip</c>) et sa session (<c>X-Astresang-Session</c>). Détail : <c>docs\api-comptes.md</c>.
    /// </summary>
    public sealed class RoutesSite
    {
        public const string Prefixe = "/site/v1/";
        public const string EnTeteSession = "X-Astresang-Session";
        public const string EnTeteIp = "X-Astresang-Ip";

        private readonly ServiceComptes _s;

        public RoutesSite(ServiceComptes service) => _s = service;

        /// <summary>Le code HTTP de chaque motif. Les erreurs restent neutres : le motif ne dit jamais si un compte existe.</summary>
        internal static int CodeDe(string motif) => motif switch
        {
            "identifiants" or "session" => 401,
            "attente" or "trop-d-emails" => 429,
            "inscriptions" or "vpn" or "verrouille" or "email-a-verifier" or "droit" or "2fa-staff" or "autre-pc" or "production" or "ancien-chemin" or "gele"
                or "banni" or "banni-ip" or "banni-pc" => 403,
            // La porte du serveur (DP-17, DP-32) : une demande bien faite, refusée pour l'instant (D1b-130, INV-195).
            "ferme" or "liste-blanche" or "plein" or "maintenance" or "file-attente" => 403,
            "login-pris" or "pseudo-pris" or "pseudo-interdit" or "email-pris" or "2fa-active" or "pin-existe" => 409,
            "lien" or "defi" or "demande" or "code-site" => 410,
            "compte" or "joueur" => 404,
            _ => 400,
        };

        /// <summary>
        /// Ce qu'une IP bannie du site garde quand le réglage <c>bannissements.contestation_ip_bannie</c> est allumé (D4-17) :
        /// se connecter (code compris), lire ses sanctions, contester, se déconnecter. Rien d'autre, ni inscription, ni compte.
        /// </summary>
        internal static readonly System.Collections.Generic.IReadOnlySet<string> RoutesContestation =
            new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal)
            {
                "POST connexion", "POST connexion/code", "POST deconnexion", "GET sanctions", "POST sanctions/contester",
            };

        internal static bool PourContester(string methode, string chemin) => RoutesContestation.Contains(methode + " " + chemin);

        internal static ReponseAdmin Rendre(ResultatGeste r)
            => r.Ok ? ReponseAdmin.Bien(r.Corps ?? new { bien = true }) : ReponseAdmin.Erreur(CodeDe(r.Motif), r.Motif, r.Message);

        /// <summary>L'IP du joueur. Rien de lisible : l'adresse de l'appelant, c'est-à-dire la machine du site.</summary>
        internal static string IpDuJoueur(DemandeAdmin d)
            => IPAddress.TryParse((d.IpClient ?? "").Trim(), out var ip) ? ip.ToString() : d.Ip;

        internal static ClientCompte Client(DemandeAdmin d) => new(IpDuJoueur(d), ApiAdmin.Texte(d.Corps, "appareil"), ApiAdmin.Texte(d.Corps, "nomAppareil"));

        public ReponseAdmin Repondre(DemandeAdmin d, string route)
        {
            string[] m = route[Prefixe.Length..].Split('/');
            string chemin = string.Join('/', m);
            string methode = d.Methode.ToUpperInvariant();
            string ip = IpDuJoueur(d);
            string corps = d.Corps;
            string T(string champ) => ApiAdmin.Texte(corps, champ);

            // Une IP bannie du jeu et du site (DP-21b, S1.7) : rien ne passe, ni inscription, ni connexion, ni compte.
            // Seulement l'IP du joueur donnée par le site : jamais celle de la machine du site elle-même (ses lectures sans visiteur).
            // Exception (D4-17, S7.31) : réglage allumé, l'IP bannie peut encore se connecter et contester, et rien d'autre.
            if (!string.IsNullOrWhiteSpace(d.IpClient) && _s.IpBannieDuSite(ip) is { } ban
                && !(PourContester(methode, chemin) && _s.ContestationDepuisIpBannie))
                return ReponseAdmin.Erreur(403, Admin.SanctionsDuJeu.TextesBannissements.MotifIp, Admin.SanctionsDuJeu.TextesBannissements.Refus(ban));

            // Le code PIN (DP-29) : ses routes à lui, avec ou sans session.
            if (Pin.RoutesPin.Concerne(chemin)) return Pin.RoutesPin.Repondre(_s, d, methode, chemin);

            // ─── Sans session ───────────────────────────────────────────────────────────────
            if (methode == "POST")
            {
                switch (chemin)
                {
                    case "inscription":
                        return Rendre(_s.Inscrire(T("login"), T("motDePasse"), T("email"), T("pseudo"), T("captcha"), Client(d)));
                    case "email/verifier":
                        return Rendre(_s.VerifierEmail(T("jeton")));
                    case "email/renvoyer":
                        return Rendre(_s.RenvoyerVerification(T("email")));
                    case "connexion":
                        return Rendre(_s.Connecter(new DemandeConnexion(T("identifiant"), T("motDePasse"), Client(d),
                            ApiAdmin.Booleen(corps, "resterConnecte"), T("captcha"))));
                    case "connexion/code":
                        return Rendre(_s.ValiderDefi(T("defi"), T("code")));
                    case "connexion/pas-moi":
                        return Rendre(_s.PasMoi(T("jeton"), ip));
                    case "mot-de-passe/oublie":
                        return Rendre(_s.MotDePasseOublie(T("identifiant")));
                    case "mot-de-passe/reinitialiser":
                        return Rendre(_s.ReinitialiserMotDePasse(T("jeton"), T("motDePasse"), T("code2fa"), ip));
                    case "mot-de-passe/force":
                        return ReponseAdmin.Bien(_s.EvaluerMotDePasse(T("motDePasse"), T("pseudo")));
                    case "email/confirmer":
                        return Rendre(_s.ConfirmerChangementEmail(T("jeton"), ip));
                    case "email/annuler":
                        return Rendre(_s.AnnulerChangementEmail(T("jeton"), ip));
                }
            }

            // Ce que le site peut savoir sans compte : ses interrupteurs, rien sur personne.
            if (methode == "GET" && chemin == "public")
                return ReponseAdmin.Bien(_s.EtatPublic());

            // Les actualités publiées (DP-18) : lues par le site et, par lui, par le launcher.
            if (Admin.Actualites.RoutesActualites.Site.Concerne(chemin))
                return Admin.Actualites.RoutesActualites.Site.Repondre(methode, chemin, d.Requete);

            // Les événements annoncés (DP-33) : jamais une surprise.
            if (Admin.Evenements.RoutesEvenements.Site.Concerne(chemin))
                return Admin.Evenements.RoutesEvenements.Site.Repondre(methode, chemin);

            // Les classements et le profil public (D4-13) : session facultative, la relation du visiteur choisit les blocs montrés.
            if (Admin.ProfilPublic.RoutesProfil.Concerne(chemin))
                return Admin.ProfilPublic.RoutesProfil.Repondre(methode, chemin, d.Requete, corps, _s.Session(d.Session, EspaceSession.Site)?.Compte ?? 0);

            // ─── Avec une session du site ───────────────────────────────────────────────────
            var session = _s.Session(d.Session, EspaceSession.Site);
            if (session == null) return ReponseAdmin.Erreur(401, "session", "Session absente ou expirée.");
            long compte = session.Compte;

            // Le lien Discord ↔ compte (DP-48) : le code à taper avec /lier sur Discord, l'état du lien, le retirer.
            if (Admin.DiscordDuJeu.RoutesLienSite.Concerne(chemin)) return Admin.DiscordDuJeu.RoutesLienSite.Repondre(compte, methode, chemin);

            switch (methode + " " + chemin)
            {
                case "GET compte":
                    return ReponseAdmin.Bien(_s.Compte(compte, session.Id));
                case "POST deconnexion":
                    _s.Deconnecter(d.Session, EspaceSession.Site);
                    return ReponseAdmin.Bien(new { bien = true });
                case "GET sessions":
                    return ReponseAdmin.Bien(_s.Sessions(compte, session.Id));
                case "POST sessions/deconnecter-partout":
                    _s.DeconnecterPartout(compte, session.Id);
                    return ReponseAdmin.Bien(new { bien = true });
                case "GET appareils":
                    return ReponseAdmin.Bien(_s.Appareils(compte));
                case "DELETE appareils":
                    return ReponseAdmin.Bien(new { bien = true, retires = _s.RetirerAppareils(compte) });
                case "GET historique":
                    return ReponseAdmin.Bien(_s.Historique(compte, 100));
                case "POST compte/mot-de-passe":
                    return Rendre(_s.ChangerMotDePasse(compte, session.Id, T("actuel"), T("nouveau"), T("code2fa"), ip));
                case "POST compte/email":
                    return Rendre(_s.DemanderChangementEmail(compte, T("motDePasse"), T("email"), T("code2fa"), ip));
                case "POST compte/2fa/commencer":
                    return Rendre(_s.CommencerDeuxFa(compte, T("motDePasse")));
                case "POST compte/2fa/activer":
                    return Rendre(_s.ActiverDeuxFa(compte, T("code"), ip));
                case "POST compte/2fa/desactiver":
                    return Rendre(_s.DesactiverDeuxFa(compte, T("motDePasse"), T("code"), ip));
                case "POST compte/2fa/regenerer":
                    return Rendre(_s.RegenererCodeRecuperation(compte, T("motDePasse"), T("code"), ip));
                case "POST compte/ip-mobile":
                    return Rendre(_s.ChangerIndiceIpMobile(compte, ApiAdmin.Booleen(corps, "valeur")));
                case "GET sanctions":
                    // Ses sanctions et leurs contestations (DP-21b) : lisibles même banni du jeu [S7.31].
                    return ReponseAdmin.Bien(Admin.SanctionsDuJeu.ServiceContestations.PourLeJoueur(compte));
                case "POST sanctions/contester":
                    return Rendre(Admin.SanctionsDuJeu.ServiceContestations.Deposer(compte, ApiAdmin.Nombre(corps, "sanction"), T("texte")));
                case "GET signalements":
                    // Ses signalements de joueurs (DP-22) : ce qu'il a envoyé, où l'équipe en est, combien il lui en reste aujourd'hui.
                    return Admin.SignalementsDuJeu.RoutesSignalements.Site.Lire(compte);
                case "POST signalements":
                    return Admin.SignalementsDuJeu.RoutesSignalements.Site.Envoyer(compte, corps);
                case "POST launcher/autoriser":
                    // « Se connecter avec le site » (DP-15) : rend l'adresse locale où renvoyer le navigateur.
                    return Rendre(_s.AutoriserLauncher(compte, T("demande"), ip, T("code2fa")));
            }

            // Une session ou un appareil précis : le numéro ne suffit pas, il doit être à ce compte.
            if (methode == "DELETE" && m.Length == 2 && long.TryParse(m[1], out long id) && id > 0)
            {
                if (m[0] == "sessions")
                    return _s.CouperSession(compte, id)
                        ? ReponseAdmin.Bien(new { bien = true })
                        : ReponseAdmin.Erreur(404, "session-inconnue", "Cette session n'existe pas.");
                if (m[0] == "appareils")
                    return _s.RetirerAppareils(compte, id) > 0
                        ? ReponseAdmin.Bien(new { bien = true })
                        : ReponseAdmin.Erreur(404, "appareil-inconnu", "Cet appareil n'existe pas.");
            }

            return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
        }
    }
}
