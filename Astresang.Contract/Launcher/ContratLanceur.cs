namespace Astresang.Launcher
{
    /// <summary>
    /// Le contrat du nouveau lien du launcher (<c>/api/lanceur/…</c>), partagé par le serveur
    /// (<c>Network/LauncherApi</c>) et le launcher (<c>Reseau/ClientLanceur</c>). Les routes et les motifs sont
    /// stables (DP-15, DP-30, DP-38, DP-46) : on en ajoute, on n'en enlève ni n'en renomme aucun.
    /// Détail : <c>docs\api-launcher.md</c>.
    /// </summary>
    public static class ContratLanceur
    {
        /// <summary>Le préfixe du nouveau lien, sous l'écouteur HAAPI.</summary>
        public const string Prefixe = Contract.Prefijo + "lanceur/";

        // ─── Les routes ─────────────────────────────────────────────────────────────────────
        public const string RouteEtat = "etat";
        public const string RouteConnexion = "connexion";
        public const string RouteConnexionCode = "connexion/code";
        public const string RouteSiteDemande = "site/demande";
        public const string RouteSiteEchanger = "site/echanger";
        public const string RouteReprendre = "reprendre";
        public const string RouteTicket = "ticket";
        public const string RoutePersonnages = "personnages";
        public const string RouteFin = "fin";
        public const string RouteDeconnexion = "deconnexion";

        /// <summary>Toutes les routes POST du lien (sans <c>etat</c>, en GET).</summary>
        public static readonly string[] RoutesPost =
        {
            RouteConnexion, RouteConnexionCode, RouteSiteDemande, RouteSiteEchanger,
            RouteReprendre, RouteTicket, RoutePersonnages, RouteFin, RouteDeconnexion,
        };

        // ─── Les états d'une connexion (champ « etat ») ─────────────────────────────────────
        public const string EtatOk = "ok";
        public const string EtatCodeEmail = "code-email";
        public const string Etat2fa = "2fa";
        public const string EtatCaptcha = "captcha";

        // ─── Les motifs d'un refus (champ « code ») ─────────────────────────────────────────
        public const string MotifIdentifiants = "identifiants";
        public const string MotifSession = "session";
        public const string MotifAttente = "attente";
        public const string MotifFileAttente = "file-attente";
        public const string MotifCompteDejaOuvert = Contract.MotivoCuentaYaAbierta;
        public const string MotifTropDeJeux = Contract.MotivoTopeDeClientes;
        public const string MotifService = "service";

        /// <summary>Le motif que le launcher pose lui-même quand le serveur ne répond pas.</summary>
        public const string MotifInjoignable = "injoignable";

        /// <summary>Le motif que le launcher pose quand la réponse ne se lit pas.</summary>
        public const string MotifReponse = "reponse";
    }
}
