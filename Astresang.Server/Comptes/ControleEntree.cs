using System;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Admin;
using Astresang.Server.Admin.SanctionsDuJeu;

namespace Astresang.Server.Comptes
{
    /// <summary>
    /// Ce que dit le point de contrôle : entrer ou non, et pourquoi. Un compte gelé entre (pour lire
    /// son motif), mais le jeu le sait : ni parler, ni échanger, ni vendre [S7.35]. Un compte banni du jeu
    /// entre sur le site (pour lire sa sanction et la contester [S7.31]) : <see cref="Banni"/> le dit.
    /// </summary>
    public sealed record VerdictEntree(bool Permis, string Motif = "", string Message = "", bool Gele = false, string MessageGel = "",
                                       bool Banni = false, string MessageBan = "")
    {
        public static VerdictEntree Non(string motif, string message) => new(false, motif, message);
    }

    /// <summary>
    /// Le point de contrôle unique de l'entrée (étape DP-15) : tout chemin qui ouvre une session de
    /// jeu, ou qui la prépare, passe ici avant, avec le compte tel que la base le connaît maintenant.
    /// La connexion du site et du launcher (<see cref="ServiceComptes.Connecter"/>), la reprise d'un
    /// jeton mémorisé, le ticket de jeu (<c>Network/LauncherApi</c>) et l'ancien chemin du launcher
    /// (<c>ControlApi</c>) l'appellent ; les bannissements (compte, IP, PC : table unique, DP-21b) sont
    /// contrôlés ici et nulle part ailleurs (le site refuse en plus une IP bannie sur toutes ses routes).
    ///
    /// Ce qu'il ne fait pas : le mot de passe, les codes et l'appareil, qui sont des questions de
    /// connexion (<see cref="ServiceComptes"/>), pas d'état du compte.
    /// </summary>
    public static class ControleEntree
    {
        /// <summary>Les motifs, stables : le launcher et le site mettent leurs phrases dessus.</summary>
        public const string MotifInconnu = "identifiants";
        public const string MotifAVerifier = "email-a-verifier";
        public const string MotifVerrouille = "verrouille";
        public const string MotifFondateur = "identifiants";

        /// <summary>
        /// Le verdict pour ce compte, à cette adresse, depuis ce PC. <paramref name="restrictions"/> peut manquer
        /// (outils, tests) : alors on ne sait rien des gels, et on laisse entrer ; <paramref name="bannissements"/>
        /// aussi : on ne sait rien des bannissements.
        /// </summary>
        /// <param name="empreintePc">L'empreinte de l'appareil (jamais l'identifiant brut du launcher), ou vide.</param>
        /// <param name="espace">Où l'on entre (<see cref="EspaceSession"/>) : sur le site, un compte banni du jeu entre quand même.</param>
        /// <param name="langue">La langue du message de gel (celle du launcher) ; vide ou inconnue : le français.</param>
        /// <param name="contestationIpSite">Sur le site seulement : une IP bannie du site n'empêche pas d'entrer pour contester (D4-17).</param>
        public static VerdictEntree Verifier(CompteLu? compte, string ip, Restrictions? restrictions, DateTime maintenant,
                                             Func<long, string, bool>? ipDuFondateur = null, MagasinBannissements? bannissements = null,
                                             string empreintePc = "", string espace = EspaceSession.Launcher,
                                             bool contestationIpSite = false, string langue = "fr")
        {
            if (compte == null) return VerdictEntree.Non(MotifInconnu, "Identifiants incorrects.");

            if (compte.Etat == EtatCompte.AVerifier)
                return VerdictEntree.Non(MotifAVerifier, "Vérifiez d'abord votre adresse email.");
            if (compte.Etat == EtatCompte.Verrouille)
                return VerdictEntree.Non(MotifVerrouille,
                    "Ce compte est verrouillé. Changez votre mot de passe par « Mot de passe oublié » pour le débloquer.");

            // Le fondateur, seulement depuis ses adresses [S2.16] : la même réponse qu'un mauvais mot de passe.
            if (ipDuFondateur != null && !ipDuFondateur(compte.Id, ip))
                return VerdictEntree.Non(MotifFondateur, "Identifiants incorrects.");

            // Les bannissements (DP-21b) : compte, IP, PC. Sur le site, seul ce qui y est refusé ferme la porte.
            bool site = espace == EspaceSession.Site;
            Bannissement? banDuCompte = null;
            if (bannissements != null)
            {
                Bannissement? ban;
                try { ban = bannissements.Chercher(compte.Id, ip, empreintePc, site, maintenant); }
                catch (Exception ex)
                {
                    // Une table illisible ne ferme pas la porte à tout le serveur : on laisse entrer, et on le dit au journal.
                    Console.WriteLine($"[Comptes] Bannissements illisibles au contrôle : {ex.Message}");
                    ban = null;
                }
                // Contester depuis une IP bannie du site (D4-17, S7.31) : l'IP seule ne ferme pas la connexion au site ; ses routes
                // (RoutesSite) ne laissent alors passer que la contestation. Un PC banni reste refusé.
                if (ban != null && site && contestationIpSite && ban.Genre == GenreBan.Ip)
                {
                    try { ban = bannissements.Chercher(compte.Id, "", empreintePc, site, maintenant); }
                    catch (Exception) { ban = null; }
                }
                if (ban != null) return VerdictEntree.Non(TextesBannissements.Motif(ban), TextesBannissements.Refus(ban));
                if (site)
                {
                    try { banDuCompte = bannissements.Actif(GenreBan.Compte, compte.Id.ToString(), maintenant); }
                    catch (Exception) { banDuCompte = null; }
                }
            }

            // L'ouverture du serveur (DP-17) : fermé, bêta fermée, plafond, maintenance. Le site et le panel restent ouverts.
            if (!site && espace != EspaceSession.Panel && Admin.OuvertureDuServeur.Ouverture.Verifier(compte.Id) is { } fermee)
                return fermee;

            var gel = restrictions?.Actives(compte.Id).FirstOrDefault(r => r.Genre == GenreRestriction.CompteGele);
            string messageBan = banDuCompte != null ? TextesBannissements.SurLeSite(banDuCompte) : "";
            if (gel != null)
                return new VerdictEntree(true, Gele: true, MessageGel: Restrictions.Texte(gel, langue, maintenant),
                                         Banni: banDuCompte != null, MessageBan: messageBan);

            return new VerdictEntree(true, Banni: banDuCompte != null, MessageBan: messageBan);
        }
    }
}
