using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Comptes.Pin
{
    /// <summary>
    /// Les routes du PIN pour le site : <c>/site/v1/pin…</c>, sur le même écouteur et derrière la même clé de
    /// service que les autres routes du site (<see cref="RoutesSite"/> leur passe la main). Détail : <c>docs\pin.md</c>.
    /// </summary>
    public static class RoutesPin
    {
        public static bool Concerne(string chemin) => chemin == "pin" || chemin.StartsWith("pin/", System.StringComparison.Ordinal);

        public static ReponseAdmin Repondre(ServiceComptes s, DemandeAdmin d, string methode, string chemin)
        {
            string ip = RoutesSite.IpDuJoueur(d);
            string T(string champ) => ApiAdmin.Texte(d.Corps, champ);

            // Les liens des emails : sans session, le jeton suffit (un seul usage, quelques minutes).
            if (methode == "POST" && chemin == "pin/reinitialiser")
                return RoutesSite.Rendre(s.ReinitialiserPin(T("jeton"), T("pin"), T("confirmation"), ip));

            var session = s.Session(d.Session, EspaceSession.Site);
            if (session == null) return ReponseAdmin.Erreur(401, "session", "Session absente ou expirée.");
            long compte = session.Compte;

            switch (methode + " " + chemin)
            {
                case "GET pin":
                    return ReponseAdmin.Bien(s.EtatPinSite(compte));
                case "POST pin/creer":
                    return RoutesSite.Rendre(s.CreerPinSite(compte, T("pin"), T("confirmation"), T("motDePasse"), T("code2fa"), ip));
                case "POST pin/changer":
                    return RoutesSite.Rendre(s.ChangerPin(compte, T("actuel"), T("pin"), T("confirmation"), ip));
                case "POST pin/toujours":
                    return RoutesSite.Rendre(s.ChangerToujoursDemander(compte, ApiAdmin.Booleen(d.Corps, "valeur"), ip));
                case "POST pin/oublie":
                    return RoutesSite.Rendre(s.PinOublie(compte, ip));
            }
            return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
        }
    }
}
