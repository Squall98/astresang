using System;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Astresang.Launcher;
using Astresang.Server.Admin;
using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Comptes
{
    /// <summary>
    /// Le launcher sur les comptes du site (étape DP-15, cahier 3.3 et 11.6) : connexion directe,
    /// « Se connecter avec le site », jeton de 30 jours lié au PC. Le ticket de jeu est dans
    /// <c>Network/LauncherApi</c> : il touche aux lancements. Contrat : <c>docs\api-launcher.md</c>.
    /// </summary>
    public sealed partial class ServiceComptes
    {
        /// <summary>Une demande « Se connecter avec le site » vit dix minutes : le temps de taper ses codes sur le site.</summary>
        internal static readonly TimeSpan DureeDemande = TimeSpan.FromMinutes(10);

        private readonly DemandesLauncher _demandes = new();

        private static readonly Regex FormeEtat = new(@"^[A-Za-z0-9_\-]{16,128}$", RegexOptions.CultureInvariant);
        private static readonly Regex FormeDefi = new(@"^[A-Za-z0-9_\-]{43}$", RegexOptions.CultureInvariant);

        // ─── La connexion directe ───────────────────────────────────────────────────────────

        /// <summary>
        /// Identifiant et mot de passe dans le launcher : les mêmes règles que le site (captcha, code
        /// « nouveau PC », 2FA), puis un jeton du launcher lié à ce PC. La suite d'un code : <see cref="ValiderDefi"/>.
        /// </summary>
        public ResultatGeste ConnecterLauncher(string identifiant, string motDePasse, ClientCompte client, string captcha = "")
        {
            if (string.IsNullOrWhiteSpace(client.Appareil))
                return Non("appareil", "Le launcher n'a pas donné l'empreinte de ce PC.");
            return Connecter(new DemandeConnexion(identifiant, motDePasse, client, ResterConnecte: true, captcha, EspaceSession.Launcher));
        }

        /// <summary>
        /// La suite d'une connexion du launcher (code email, code de l'application ou de secours). Un défi
        /// posé par le site ou le panel ne se valide pas ici : il ouvrirait une autre sorte de session.
        /// </summary>
        public ResultatGeste ValiderDefiLauncher(string jetonDefi, string code)
        {
            var defi = string.IsNullOrWhiteSpace(jetonDefi) ? null : _m.Defi(Empreinte(jetonDefi));
            if (defi == null || defi.Espace != EspaceSession.Launcher) return Non("defi", "Ce code a expiré. Reconnectez-vous.");
            return ValiderDefi(jetonDefi, code);
        }

        /// <summary>Le compte d'un jeton du launcher qui vient d'être donné (sans l'empreinte du PC : juste après la connexion).</summary>
        internal long CompteDuJetonLauncher(string jeton)
        {
            var s = string.IsNullOrWhiteSpace(jeton) ? null : _m.SessionVivante(Empreinte(jeton), _maintenant());
            return s != null && s.Espace == EspaceSession.Launcher ? s.Compte : 0;
        }

        /// <summary>Le jeton du launcher : 30 jours repoussés à chaque usage pour un joueur, quelques heures pour le staff.</summary>
        private string OuvrirLauncher(ReglesComptes r, CompteLu c, ClientCompte client,
                                      (string Pays, string Ville, string Operateur, Securite.ListesIp.InfosIp? Infos) lieu, string appareil)
        {
            bool staff = r.DeuxFaStaff && Roles.AlMenos(c.Role, Roles.Moderador);
            return staff
                ? Ouvrir(c, EspaceSession.Launcher, client, lieu, appareil, TimeSpan.FromHours(r.LauncherStaffHeures), 0)
                : Ouvrir(c, EspaceSession.Launcher, client, lieu, appareil, TimeSpan.FromDays(r.LauncherJours), r.LauncherJours * 24 * 60);
        }

        /// <summary>Le staff ne mémorise pas : sa 2FA revient à chaque connexion au jeu [S1.10].</summary>
        public bool Memorisable(long compte)
        {
            var c = _m.ParId(compte);
            return c != null && !(_regles().DeuxFaStaff && Roles.AlMenos(c.Role, Roles.Moderador));
        }

        /// <summary>
        /// La session du launcher de ce jeton, sur CE PC. Un jeton présenté avec une autre empreinte ne
        /// vaut rien, et ne la prolonge pas. Elle se prolonge à chaque usage (30 jours repoussés) [S8.18].
        /// </summary>
        public SessionLue? SessionLauncher(string? jeton, string appareil)
        {
            if (string.IsNullOrWhiteSpace(jeton) || string.IsNullOrWhiteSpace(appareil)) return null;
            DateTime maintenant = _maintenant();
            var s = _m.SessionVivante(Empreinte(jeton), maintenant);
            if (s == null || s.Espace != EspaceSession.Launcher) return null;
            if (!Egales(EmpreinteAppareil(appareil), s.Appareil)) return null;
            var c = _m.ParId(s.Compte);
            if (c == null || c.Etat != EtatCompte.Actif) return null;
            if (maintenant - s.VuLe > TimeSpan.FromMinutes(1))
                _m.ToucherSession(s.Id, maintenant, s.GlisseMinutes > 0 ? maintenant.AddMinutes(s.GlisseMinutes) : s.ExpireLe);
            return s;
        }

        private static bool Egales(string a, string b)
            => a.Length > 0 && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b ?? ""));

        /// <summary>
        /// Le point de contrôle de l'entrée en jeu pour ce compte, maintenant, à cette adresse, depuis ce PC
        /// (fondateur et bannissements compris).
        /// </summary>
        /// <param name="empreintePc">L'empreinte de l'appareil telle que la base la garde (celle d'une session du launcher), ou vide.</param>
        public VerdictEntree ControlerEntree(long compte, string ip, string empreintePc = "", string langue = "fr")
        {
            var r = _regles();
            return ControleEntree.Verifier(_m.ParId(compte), ip, _restrictions, _maintenant(),
                (id, adresse) => id != r.CompteFondateur || r.CompteFondateur == 0 || r.IpsFondateur.Count == 0
                                 || Locale(adresse) || r.IpsFondateur.Contains(adresse),
                Bannissements, empreintePc, EspaceSession.Launcher, langue: langue);
        }

        /// <summary>Ce que le launcher montre du compte : jamais l'email ni rien de sensible.</summary>
        public object ProfilLauncher(long compte)
        {
            var c = _m.ParId(compte);
            return new { id = compte, pseudo = c?.Pseudo ?? "", role = c?.Role ?? Roles.Jugador, deuxFa = c?.DeuxFa ?? false };
        }

        public void DeconnecterLauncher(SessionLue s) => _m.RevoquerSession(s.Compte, s.Id, _maintenant());

        // ─── « Se connecter avec le site » ──────────────────────────────────────────────────
        //
        // Le principe des applications de bureau (RFC 8252, avec PKCE de la RFC 7636) : le launcher écoute
        // sur 127.0.0.1, ouvre le navigateur sur le site, le joueur s'y connecte (mot de passe, 2FA, code
        // « nouveau PC » tapés là seulement), et le site renvoie le navigateur vers 127.0.0.1 avec un code
        // de 60 s. Le launcher l'échange avec son secret, que le navigateur n'a jamais vu. Ni fenêtre de
        // confirmation, ni inscription dans Windows [S8.9, RF.17].

        /// <summary>Le launcher ouvre une demande. Il garde pour lui le vérificateur dont <paramref name="defi"/> est l'empreinte.</summary>
        public ResultatGeste DemanderParSite(string appareil, string nomAppareil, string ip, int port, string etat, string defi)
        {
            if (string.IsNullOrWhiteSpace(appareil)) return Non("appareil", "Le launcher n'a pas donné l'empreinte de ce PC.");
            if (port < 1024 || port > 65535) return Non("port", "Port d'écoute du launcher invalide.");
            if (!FormeEtat.IsMatch(etat ?? "")) return Non("etat", "Valeur « etat » invalide (16 à 128 caractères sûrs).");
            if (!FormeDefi.IsMatch(defi ?? "")) return Non("defi-pkce", "Valeur « defi » invalide (SHA-256 du vérificateur, base64url).");

            DateTime maintenant = _maintenant();
            string id = Jeton();
            var d = new DemandeLauncher
            {
                Id = id, Appareil = EmpreinteAppareil(appareil), NomAppareil = (nomAppareil ?? "").Trim(),
                Ip = ip ?? "", Port = port, Etat = etat!, Defi = defi!, ExpireLe = maintenant + DureeDemande,
            };
            if (!_demandes.Ajouter(d, maintenant)) return Non("attente", "Trop de demandes. Réessayez dans quelques minutes.");

            var r = _regles();
            return Oui(new
            {
                demande = id,
                adresse = $"{r.AdresseSite.TrimEnd('/')}/compte/launcher?demande={id}",
                expireDans = (int)DureeDemande.TotalSeconds,
            });
        }

        /// <summary>Le navigateur et le launcher sont sur le même PC : même adresse, ou toutes deux locales.</summary>
        private static bool MemeLieu(string a, string b)
        {
            if (Locale(a) && Locale(b)) return true;
            return IPAddress.TryParse(a, out var x) && IPAddress.TryParse(b, out var y) && x.Equals(y);
        }

        /// <summary>
        /// Le site, avec la session du joueur, autorise la demande : il rend l'adresse locale où renvoyer le
        /// navigateur. Pour le staff, le code de l'application est demandé ici, sur le site [S1.10].
        /// </summary>
        public ResultatGeste AutoriserLauncher(long compte, string demandeId, string ip, string code2fa)
        {
            DateTime maintenant = _maintenant();
            var d = _demandes.Lire(demandeId, maintenant);
            if (d == null || d.Compte != 0)
                return Non("demande", "Cette demande a expiré. Relancez « Se connecter avec le site » depuis le launcher.");
            if (!MemeLieu(d.Ip, ip))
                return Non("autre-pc", "Ouvrez ce lien sur le PC où le launcher attend.");

            var entree = ControlerEntree(compte, ip, d.Appareil);
            if (!entree.Permis) return Non(entree.Motif, entree.Message);
            var c = _m.ParId(compte)!;

            var r = _regles();
            if (r.DeuxFaStaff && Roles.AlMenos(c.Role, Roles.Moderador))
            {
                if (!c.DeuxFa) return Non("2fa-staff", "Activez d'abord la double authentification sur le site.");
                if (string.IsNullOrWhiteSpace(code2fa)) return Oui(new { etat = "2fa" });
                string cleEssais = "2fa:" + c.Id;
                if (_echecs.Consulter(cleEssais, null).AttenteRestante > TimeSpan.Zero)
                    return Non("attente", "Trop d'essais. Réessayez dans quelques minutes.");
                if (!VerifierTotp(c, code2fa.Trim()))
                {
                    _echecs.NoterEchec(cleEssais, null);
                    return Non("code", "Code faux.");
                }
                _echecs.NoterReussite(cleEssais, null);
            }

            string code = Jeton();
            lock (d)
            {
                if (d.Compte != 0) return Non("demande", "Cette demande a expiré. Relancez « Se connecter avec le site » depuis le launcher.");
                d.Compte = c.Id;
                d.CodeEmpreinte = Empreinte(code);
                d.CodeExpireLe = maintenant.AddSeconds(r.TicketSecondes);
            }
            _demandes.PoserCode(d, d.CodeEmpreinte);
            return Oui(new { etat = "ok", retour = $"http://127.0.0.1:{d.Port}/astresang?code={code}&etat={d.Etat}" });
        }

        /// <summary>
        /// Le launcher échange le code reçu sur 127.0.0.1 contre son jeton : avec le vérificateur (PKCE),
        /// depuis le même PC, dans les 60 s, une seule fois. Le PC devient de confiance : le joueur vient
        /// d'entrer sur le site, depuis ce PC et cette adresse.
        /// </summary>
        public ResultatGeste EchangerCodeSite(string code, string verificateur, string appareil, string ip)
        {
            DateTime maintenant = _maintenant();
            var d = string.IsNullOrWhiteSpace(code) ? null : _demandes.Prendre(Empreinte(code));
            var perime = Non("code-site", "Ce code a expiré. Relancez la connexion depuis le launcher.");
            if (d == null || d.Compte == 0 || maintenant >= d.CodeExpireLe) return perime;

            string attendu = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verificateur ?? "")))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            if (!Egales(attendu, d.Defi) || !Egales(EmpreinteAppareil(appareil), d.Appareil) || !MemeLieu(d.Ip, ip)) return perime;

            var entree = ControlerEntree(d.Compte, ip, d.Appareil);
            if (!entree.Permis) return Non(entree.Motif, entree.Message);
            var c = _m.ParId(d.Compte)!;

            var r = _regles();
            bool nouveau = !_m.AppareilConnu(c.Id, d.Appareil);
            var client = new ClientCompte(ip, "", d.NomAppareil);
            return Entrer(r, c, EspaceSession.Launcher, true, client, Lieu(ip), d.Appareil, nouveau, codeEmailEnvoye: false, recuperation: false);
        }

        /// <summary>Pour les tests : combien de demandes vivent encore.</summary>
        internal int DemandesEnCours => _demandes.Nombre;
    }
}
