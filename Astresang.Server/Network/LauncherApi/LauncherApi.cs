using System;
using System.Security.Cryptography;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Admin;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;

namespace Astresang.Server.Network
{
    /// <summary>
    /// Le lien du launcher sur les comptes du site (étape DP-15) : <c>/api/lanceur/…</c>, sur le même
    /// écouteur que l'ancien lien (<see cref="ControlApi"/> renvoie ici par préfixe). Contrat complet,
    /// pour le nouveau launcher (DL) : <c>docs\api-launcher.md</c>.
    ///
    /// Ce qui change par rapport à l'ancien lien : le mot de passe ne sert qu'à la connexion, avec les
    /// règles du site (code « nouveau PC », 2FA, captcha) ; le launcher garde un jeton de 30 jours lié
    /// à son PC, jamais le mot de passe [S8.18] ; le jeu s'ouvre avec un ticket de 60 s, à usage unique
    /// et lié au PC [B2] ; chaque entrée passe par <see cref="ControleEntree"/>.
    ///
    /// Les réponses : 200 et le corps en cas de réussite ; sinon le code HTTP du motif (le même tableau
    /// que le site, <see cref="RoutesSite.CodeDe"/>) et <c>{ "code": "…", "message": "…" }</c>. Le
    /// message est en français et sert de clé : le launcher met sa propre phrase sur le code.
    /// </summary>
    public static class LauncherApi
    {
        public const string Prefixe = Contract.Prefijo + "lanceur/";

        public static ControlApi.Respuesta Responder(string ruta, string metodo, string cuerpo, string ip)
        {
            string chemin = ruta.Substring(Prefixe.Length).TrimEnd('/');
            if (ip.Length == 0) ip = Contract.LocalIp;
            bool post = metodo.Equals("POST", StringComparison.OrdinalIgnoreCase);

            if (chemin == "etat") return Etat();
            // La version minimale [B5] (DL-08) : lue avant la connexion, sans jeton. Network\LauncherApi\Version.cs.
            if (VersionLanceur.EstAMoi(chemin)) return VersionLanceur.Responder();
            if (chemin == Vitrine.Route) return Vitrine.Repondre(); // accueil du launcher (DL-07), public, sans jeton
            // « Signaler un bug » du jeu et du launcher (DL-04) : son identité à lui (clé du jeu ou jeton), Network\LauncherApi\Bugs.cs.
            if (BugsLanceur.EstAMoi(chemin)) return BugsLanceur.Responder(chemin, metodo, cuerpo, ip);
            // Boutons « Signaler » du jeu (DL-05) : identité par la clé du jeu, Network\LauncherApi\Signalements.cs.
            if (SignalementsLanceur.EstAMoi(chemin)) return SignalementsLanceur.Responder(chemin, metodo, cuerpo, ip);
            // Plantages et retour arrière envoyés par le launcher (DL-15) : jeton du launcher, Network\LauncherApi\Rapports.cs.
            if (RapportsLanceur.EstAMoi(chemin)) return RapportsLanceur.Responder(chemin, metodo, cuerpo, ip);
            if (!post) return Erreur(405, "methode", TextesConnexion.Get(null, TextesConnexion.Methode));

            var s = ServiceComptes.Actuel;
            if (s == null) return Erreur(503, "service", TextesConnexion.Get(null, TextesConnexion.Service));

            string T(string champ) => Texte(cuerpo, champ);
            var client = new ClientCompte(ip, T("appareil"), T("nomAppareil"));
            if (AppareilsLanceur.Refus(s, T("appareil"), ip, T("idioma")) is { } refusPc) return refusPc; // machine virtuelle (DL-09)

            // Se connecter ne prend pas de place dans la file (DP-46) : le plafond et la file attendent le ticket.
            using (Admin.Entree.EntreeLauncher.ConnexionSeulement())
            {
                switch (chemin)
                {
                    case "connexion":
                        return Connecte(s, s.ConnecterLauncher(T("identifiant"), T("motDePasse"), client, T("captcha")), ip, T("idioma"));
                    case "connexion/code":
                        return Connecte(s, s.ValiderDefiLauncher(T("defi"), T("code")), ip, T("idioma"));
                    case "site/demande":
                        return Rendre(s.DemanderParSite(T("appareil"), T("nomAppareil"), ip, (int)Nombre(cuerpo, "port"), T("etat"), T("defi")));
                    case "site/echanger":
                        return Connecte(s, s.EchangerCodeSite(T("code"), T("verificateur"), T("appareil"), ip), ip, T("idioma"));
                }
            }

            // ─── Avec le jeton du launcher, sur ce PC ───────────────────────────────────────
            var session = s.SessionLauncher(T("jeton"), T("appareil"));
            if (session == null) return Erreur(401, "session", TextesConnexion.Get(null, TextesConnexion.Session));
            long compte = session.Compte;

            // Le contrôle du jeu, route versionnée (DP-30) : Network\LauncherApi\Controle.cs.
            if (ControleLauncher.EstAMoi(chemin)) return ControleLauncher.Responder(chemin, cuerpo, ip, compte);

            // La file d'attente (DP-46) : la route de suivi garde la place, sans que le joueur reclique « Jouer ».
            if (Admin.Entree.SuiviFile.EstAMoi(chemin))
            {
                if (chemin == Admin.Entree.SuiviFile.RouteQuitter) return Rendre(Admin.Entree.SuiviFile.Quitter(compte, T("idioma")));
                var vf = s.ControlerEntree(compte, ip, session.Appareil);
                return Admin.Entree.SuiviFile.Suivre(compte, vf, T("idioma")) is { } rf
                    ? Rendre(rf) : Erreur(RoutesSite.CodeDe(vf.Motif), vf.Motif, vf.Message);
            }

            switch (chemin)
            {
                case "reprendre":
                {
                    VerdictEntree v;
                    using (Admin.Entree.EntreeLauncher.ConnexionSeulement()) v = s.ControlerEntree(compte, ip, session.Appareil, T("idioma"));
                    if (!v.Permis) return Erreur(RoutesSite.CodeDe(v.Motif), v.Motif, v.Message);
                    return Bien(new { etat = "ok", memoriser = s.Memorisable(compte), compte = s.ProfilLauncher(compte), gele = v.Gele, messageGel = v.MessageGel });
                }
                case "ticket":
                    if (VersionLanceur.Refus(T("versionLanceur"), T("idioma")) is { } trop) return trop;
                    return Ticket(s, compte, ip, T("idioma"), session.Appareil, T("appareil"));
                case "personnages":
                    return AncienLien.Personajes(compte);
                case "fin":
                    ClientLaunchRegistry.RemoveByAccount(compte);
                    return Bien(new { bien = true });
                case "deconnexion":
                    s.DeconnecterLauncher(session);
                    return Bien(new { bien = true });
            }
            return Erreur(404, "route", TextesConnexion.Get(null, TextesConnexion.Route));
        }

        /// <summary>
        /// Ce que le launcher lit avant tout : le serveur répond, et ce qu'il peut montrer.
        /// <c>production</c> et <c>administration</c> (DP-38) : les boutons d'administration de l'ancien lien
        /// (<c>registro</c>, <c>apagar</c>, <c>rol</c>, <c>personaje</c>) ne s'ouvrent pas en production ;
        /// le launcher les cache quand <c>administration</c> est faux. Champs ajoutés : rien d'enlevé.
        /// </summary>
        private static ControlApi.Respuesta Etat()
        {
            var r = ReglagesComptes.Actuelles();
            bool production = ControlApi.EnProduccion();
            return Bien(new
            {
                version = Astresang.Server.Network.VersionDuJeu.Annoncee, // D1b-224 (L2) : le client installé, plus la constante
                comptes = ServiceComptes.Actuel != null,
                ancienChemin = r.LauncherAncienChemin,
                ticketSecondes = r.TicketSecondes,
                production,
                administration = !production,
                controle = ControleLauncher.Versions,
                file = Admin.Entree.SuiviFile.Route,
                versionMin = VersionLanceur.Route,
                bugs = BugsLanceur.Route,
                signalements = SignalementsLanceur.Route,
                rapports = new[] { RapportsLanceur.RoutePlantage, RapportsLanceur.RouteRetourArriere },
            });
        }

        /// <summary>
        /// Le ticket de jeu [B2] : le <c>hash</c> que le launcher donne au jeu (<c>--hash</c>, <c>ZAAP_HASH</c>),
        /// bon pour un seul <c>connect</c> du Zaap, dans les 60 s, demandé avec le jeton de CE PC.
        /// </summary>
        private static ControlApi.Respuesta Ticket(ServiceComptes s, long compte, string ip, string idioma, string empreintePc = "", string appareil = "")
        {
            // Le PC compte aussi (bannissement d'un PC, DP-21b) : l'empreinte de la session du launcher, liée à ce PC.
            var v = s.ControlerEntree(compte, ip, empreintePc, idioma);
            // Serveur complet : la place dans la file, quand redemander et la route de suivi (DP-46).
            if (Admin.Entree.SuiviFile.Refus(compte, v) is { } file) return Rendre(file);
            if (!v.Permis) return Erreur(RoutesSite.CodeDe(v.Motif), v.Motif, v.Message);

            if (idioma.Length == 0) idioma = "fr";
            var r = ReglagesComptes.Actuelles();
            string hash = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            try
            {
                // Le monocompte (DL-13, Securite\Monocompte) : VPN, 1 par PC, 1 par IP, jugés en inscrivant le ticket ; l'empreinte du PC suit le ticket jusqu'au jeu, le code PIN s'en souvient (DL-14).
                var lancement = s.EnregistrerTicket(compte, hash, idioma, ip, TimeSpan.FromSeconds(r.TicketSecondes), empreintePc, appareil);
                ActivityJournal.Current.Write("launcher.ticket", compte, details: new { ip, gele = v.Gele });
                return Bien(new
                {
                    instancia = lancement.InstanceId,
                    hash,
                    expireDans = r.TicketSecondes,
                    compte,
                    role = Admin.Droits.Autorisations.Niveau(compte),
                    idioma,
                    gele = v.Gele,
                    messageGel = v.MessageGel,
                });
            }
            catch (Securite.Monocompte.MonocompteRefuse refus)
            {
                // « monocompte-pc », « monocompte-ip » ou « vpn », avec le code d'appareil de ce PC (pour déclarer un foyer).
                return new(refus.Http, JsonSerializer.Serialize(new
                {
                    code = refus.Verdict.Motif, message = refus.Verdict.Message, codeAppareil = refus.Verdict.CodeAppareil,
                }));
            }
            catch (InvalidOperationException ex)
            {
                // « cuenta-ya-abierta » ou « tope-de-clientes » : des codes, comme l'ancien lien.
                return Erreur(409, ex.Message, TextesConnexion.Get(idioma, ex.Message == Contract.MotivoCuentaYaAbierta
                    ? TextesConnexion.CompteDejaOuvert : TextesConnexion.TropDeJeux));
            }
        }

        /// <summary>Une connexion réussie : le jeton, le compte, et ce que le launcher doit en faire.</summary>
        private static ControlApi.Respuesta Connecte(ServiceComptes s, ResultatGeste r, string ip, string langue)
        {
            if (!r.Ok) return Echec(r);
            var corps = JsonSerializer.SerializeToElement(r.Corps);
            if (!corps.TryGetProperty("etat", out var etat) || etat.GetString() != "ok" || !corps.TryGetProperty("jeton", out var j))
                return Bien(r.Corps!);

            string jeton = j.GetString() ?? "";
            long compte = s.CompteDuJetonLauncher(jeton);
            var v = s.ControlerEntree(compte, ip, langue: langue);
            return Bien(new
            {
                etat = "ok",
                jeton,
                memoriser = s.Memorisable(compte),
                compte = s.ProfilLauncher(compte),
                gele = v.Gele,
                messageGel = v.MessageGel,
                emailManquant = corps.TryGetProperty("emailManquant", out var e) && e.ValueKind == JsonValueKind.True,
            });
        }

        private static ControlApi.Respuesta Rendre(ResultatGeste r)
            => r.Ok ? Bien(r.Corps ?? new { bien = true }) : Echec(r);

        private static ControlApi.Respuesta Rendre(Admin.Entree.ReponseFile r) => new(r.Code, JsonSerializer.Serialize(r.Corps));

        /// <summary>
        /// Un refus : <c>{ code, message }</c>, et pour <c>attente</c> le temps à attendre en secondes
        /// (<c>attenteSecondes</c>, DP-38) quand le serveur le connaît, pour que le launcher l'affiche.
        /// </summary>
        private static ControlApi.Respuesta Echec(ResultatGeste r)
        {
            int code = RoutesSite.CodeDe(r.Motif);
            if (r.Corps != null && JsonSerializer.SerializeToElement(r.Corps).TryGetProperty("attenteSecondes", out var a)
                && a.TryGetInt32(out int secondes))
                return new(code, JsonSerializer.Serialize(new { code = r.Motif, message = r.Message, attenteSecondes = secondes }));
            return Erreur(code, r.Motif, r.Message);
        }

        private static ControlApi.Respuesta Bien(object corps) => new(200, JsonSerializer.Serialize(corps));

        private static ControlApi.Respuesta Erreur(int code, string motif, string message)
            => new(code, JsonSerializer.Serialize(new { code = motif, message }));

        private static string Texte(string json, string champ)
        {
            try
            {
                using var doc = JsonDocument.Parse(json.Length == 0 ? "{}" : json);
                return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(champ, out var v)
                       && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";
            }
            catch (JsonException) { return ""; }
        }

        private static long Nombre(string json, string champ)
        {
            try
            {
                using var doc = JsonDocument.Parse(json.Length == 0 ? "{}" : json);
                return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(champ, out var v)
                       && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;
            }
            catch (JsonException) { return 0; }
        }
    }
}
