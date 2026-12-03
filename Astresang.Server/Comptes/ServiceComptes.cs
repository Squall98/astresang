using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Astresang.Launcher;
using Astresang.Server.Admin;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes.Briques;
using Astresang.Server.Securite.ListesIp;

namespace Astresang.Server.Comptes
{
    /// <summary>Ce que les comptes demandent au jeu : couper les connexions d'un compte.</summary>
    public interface IJeuComptes
    {
        void Deconnecter(long compte);
    }

    /// <summary>Ce qu'on sait de celui qui demande. L'IP est celle du joueur, donnée par le site.</summary>
    public sealed record ClientCompte(string Ip = "", string Appareil = "", string NomAppareil = "");

    public sealed record DemandeConnexion(string Identifiant, string MotDePasse, ClientCompte Client, bool ResterConnecte = false,
                                          string Captcha = "", string Espace = EspaceSession.Site);

    /// <summary>
    /// Les règles des comptes (cahier 3.1 et 3.3). Tout passe ici : le site et le panel ne touchent
    /// jamais <c>auth.db</c>. Les réponses disent un état ou un motif stable ; le texte est celui du site.
    /// </summary>
    public sealed partial class ServiceComptes
    {
        /// <summary>Le service du serveur ; null si les comptes n'ont pas pu démarrer (clé absente en production).</summary>
        public static ServiceComptes? Actuel { get; set; }

        internal const string ButVerification = "verification";
        internal const string ButMotDePasse = "mot_de_passe";
        internal const string ButNouvelEmail = "email_nouveau";
        internal const string ButAnnulerEmail = "email_annuler";
        internal const string ButPasMoi = "pas_moi";

        private const string DefiEmail = "email";
        private const string DefiTotp = "totp";
        private const int MinutesDefiTotp = 10;
        private const int MinutesCompteARegler = 10;

        private static readonly Regex FormeLogin = new(@"^[a-z0-9_.-]{3,32}$", RegexOptions.CultureInvariant);

        private readonly MagasinComptes _m;
        private readonly Restrictions _restrictions;
        private readonly IEnvoiEmails _emails;
        private readonly Func<ReglesComptes> _regles;
        private readonly Func<DateTime> _maintenant;
        private readonly Func<string, InfosIp?> _lieu;
        private readonly IVerificateurCaptcha? _captcha;
        private readonly IJeuComptes? _jeu;
        private readonly Action<string> _alerteStaff;
        private readonly EmailsJetables _jetables;
        private readonly ForceMotDePasse _force;
        private readonly NormalisationEmail _normalisation;
        private readonly byte[] _cleCodes;
        private readonly byte[] _cleTotp;
        private readonly TimeProvider _horloge;
        private readonly SuiviEchecs _echecs;
        private readonly string _prefixeEssais;

        public MagasinComptes Magasin => _m;
        public Restrictions Restrictions => _restrictions;

        /// <summary>
        /// La table unique des bannissements (DP-21b), branchée par le module des sanctions. Null (outils, tests
        /// sans elle) : le point de contrôle ne sait rien des bannissements.
        /// </summary>
        public Admin.SanctionsDuJeu.MagasinBannissements? Bannissements { get; set; }

        /// <summary>Sort ce compte du jeu (connexions coupées, lancements oubliés), sans toucher à ses sessions du site.</summary>
        public void CouperJeu(long compte)
        {
            try { _jeu?.Deconnecter(compte); }
            catch (Exception ex) { Console.WriteLine($"[Comptes] Sortie du jeu du compte {compte} : {ex.Message}"); }
        }

        /// <summary>
        /// Pourquoi ce pseudo de compte est refusé (réservé, réservé au staff, insulte : D1b-130, INV-174), ou null.
        /// Posé par le module des comptes ; absent (outils, tests) : aucun contrôle.
        /// </summary>
        public Func<string, string, string?>? RefusDuPseudo { get; set; }

        /// <summary>Pour les tests et les outils : l'empreinte que la base garde pour cet identifiant d'appareil.</summary>
        internal string EmpreintePc(string appareil) => EmpreinteAppareil(appareil);

        /// <summary>
        /// Le bannissement qui ferme le site à cette adresse (une IP bannie « du jeu et du site » [S1.7]), ou null.
        /// Le site le demande pour toutes ses routes, avec ou sans compte.
        /// </summary>
        /// <summary>
        /// Contester depuis une IP bannie du site (D4-17, S7.31) : réglage <c>bannissements.contestation_ip_bannie</c>, allumé au départ.
        /// Alors la connexion au site passe, et ses routes ne laissent passer que la contestation (<see cref="RoutesSite"/>).
        /// </summary>
        public bool ContestationDepuisIpBannie =>
            Astresang.Server.Reglages.ReglagesServeur.Booleen(Admin.SanctionsDuJeu.ReglagesBannissements.ContestationIpBannie);

        public Admin.SanctionsDuJeu.Bannissement? IpBannieDuSite(string ip)
        {
            if (Bannissements is not { } bans) return null;
            string normale = Admin.SanctionsDuJeu.MagasinBannissements.IpNormale(ip);
            if (normale.Length == 0) return null;
            try { return bans.Actif(Admin.SanctionsDuJeu.GenreBan.Ip, normale, _maintenant(), siteSeulement: true); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Comptes] Bannissements illisibles pour le site : {ex.Message}");
                return null;
            }
        }

        public ServiceComptes(MagasinComptes magasin, Restrictions restrictions, byte[] cleMaitre, IEnvoiEmails emails,
                              Func<ReglesComptes>? regles = null, Func<DateTime>? horloge = null, Func<string, InfosIp?>? lieu = null,
                              IVerificateurCaptcha? captcha = null, IJeuComptes? jeu = null, Action<string>? alerteStaff = null,
                              EmailsJetables? jetables = null, ForceMotDePasse? force = null, NormalisationEmail? normalisation = null,
                              string prefixeEssais = "")
        {
            _prefixeEssais = prefixeEssais;
            if (cleMaitre == null || cleMaitre.Length < 32) throw new ArgumentException("La clé des comptes doit faire 32 octets au moins.");
            _m = magasin;
            _restrictions = restrictions;
            _emails = emails;
            _regles = regles ?? (() => new ReglesComptes());
            _maintenant = horloge ?? (() => DateTime.UtcNow);
            _lieu = lieu ?? (_ => null);
            _captcha = captcha;
            _jeu = jeu;
            _alerteStaff = alerteStaff ?? (_ => { });
            _jetables = jetables ?? EmailsJetables.Depuis(Array.Empty<string>());
            _force = force ?? new ForceMotDePasse();
            _normalisation = normalisation ?? new NormalisationEmail();
            _cleCodes = HKDF.DeriveKey(HashAlgorithmName.SHA256, cleMaitre, 32, info: Encoding.UTF8.GetBytes("astresang comptes codes"));
            _cleTotp = HKDF.DeriveKey(HashAlgorithmName.SHA256, cleMaitre, 32, info: Encoding.UTF8.GetBytes("astresang comptes totp"));
            _horloge = new HorlogeDe(_maintenant);
            _echecs = new SuiviEchecs(horloge: _horloge);
        }

        private sealed class HorlogeDe(Func<DateTime> f) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(f(), DateTimeKind.Utc));
        }

        private static ResultatGeste Non(string motif, string message) => new(false, motif, message);
        private static ResultatGeste Oui(object corps) => new(true, Corps: corps);
        private static readonly ResultatGeste Neutre = new(true, Corps: new { bien = true });
        private static ResultatGeste Identifiants() => Non("identifiants", "Identifiants incorrects.");
        private static ResultatGeste LienMort() => Non("lien", "Ce lien n'est plus valable.");

        private string Date(DateTime d) => Restrictions.Date(d);

        // ─── Les petites empreintes et le hasard ────────────────────────────────────────────

        private static string Jeton() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary>Un jeton ne se garde jamais en clair : 256 bits de hasard, SHA-256 suffit.</summary>
        internal static string Empreinte(string jeton) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(jeton ?? "")));

        /// <summary>Ce que le site donne pour un appareil, méconnaissable dans la base. Même empreinte sur deux comptes = même appareil.</summary>
        private string EmpreinteAppareil(string appareil) => Materiel.Empreinte(appareil); // tolérante pour le matériel (DL-09)

        private string Hmac(string valeur) => Convert.ToHexStringLower(HMACSHA256.HashData(_cleCodes, Encoding.UTF8.GetBytes(valeur)));

        private Appareils.ServiceAppareils? _materiel;

        /// <summary>L'empreinte tolérante du PC et ses notes et alertes (DL-09, <c>Comptes\Appareils</c>). Remplaçable par les tests.</summary>
        public Appareils.ServiceAppareils Materiel
        {
            get => _materiel ??= new Appareils.ServiceAppareils(new Appareils.MagasinAppareils(_m.Conexion), Hmac, horloge: _maintenant);
            set => _materiel = value;
        }

        /// <summary>Pour les tests : le HMAC de la clé des comptes (celui des appareils).</summary>
        internal Func<string, string> HmacAppareils => Hmac;

        private string Chiffrer(byte[] secret, long compte)
        {
            byte[] nonce = RandomNumberGenerator.GetBytes(12), tag = new byte[16], sortie = new byte[secret.Length];
            using var aes = new AesGcm(_cleTotp, 16);
            aes.Encrypt(nonce, secret, sortie, tag, BitConverter.GetBytes(compte));
            return Convert.ToBase64String(nonce.Concat(tag).Concat(sortie).ToArray());
        }

        private byte[] Dechiffrer(string texte, long compte)
        {
            byte[] tout = Convert.FromBase64String(texte), sortie = new byte[tout.Length - 28];
            using var aes = new AesGcm(_cleTotp, 16);
            aes.Decrypt(tout.AsSpan(0, 12), tout.AsSpan(28), tout.AsSpan(12, 16), sortie, BitConverter.GetBytes(compte));
            return sortie;
        }

        private (string Pays, string Ville, string Operateur, InfosIp? Infos) Lieu(string ip)
        {
            InfosIp? infos = null;
            if (IPAddress.TryParse(ip, out _))
            {
                try { infos = _lieu(ip); }
                catch (Exception ex) { Console.WriteLine($"[Comptes] Lieu de l'IP : {ex.GetType().Name}"); }
            }
            return (infos?.Pays ?? "", infos?.Ville ?? "", infos?.Operateur ?? "", infos);
        }

        private bool Noter(long compte, string evenement, string details, string ip)
        {
            _m.NoterEvenement(compte, _maintenant(), evenement, details, ip);
            ActivityJournal.Current.Write("compte." + evenement, compte, details: new { details });
            return true;
        }

        // ─── Les emails et leurs liens ──────────────────────────────────────────────────────

        private string Lien(ReglesComptes r, string page, string jeton) => $"{r.AdresseSite.TrimEnd('/')}/{page}?jeton={jeton}";

        private string CreerLien(ReglesComptes r, long compte, string but, string page, TimeSpan duree, string donnee = "", bool seul = true)
        {
            string jeton = Jeton();
            DateTime maintenant = _maintenant();
            _m.CreerJeton(compte, Empreinte(jeton), but, donnee, maintenant, maintenant + duree, seul);
            return Lien(r, page, jeton);
        }

        private string LienPasMoi(ReglesComptes r, long compte)
            => CreerLien(r, compte, ButPasMoi, "compte/pas-moi", TimeSpan.FromDays(r.LienAnnulationJours), seul: false);

        /// <summary>
        /// Part, ou non s'il y en a trop : on ne se sert pas du serveur pour noyer une boîte. Les alertes de
        /// sécurité passent toujours, et ne comptent pas dans la limite.
        /// </summary>
        private bool Envoyer(ReglesComptes r, long compte, string genre, string? destinataire, (string Sujet, string Texte) contenu, bool alerte = false)
        {
            if (string.IsNullOrWhiteSpace(destinataire)) return false;
            if (!alerte && _m.EmailsDepuis(compte, _maintenant() - TimeSpan.FromHours(1)) >= r.EmailsParHeure)
            {
                ActivityJournal.Current.Write("compte.emails_limite", compte, details: new { genre });
                return false;
            }
            _emails.Envoyer(new EmailSortant(compte, genre, destinataire, contenu.Sujet, contenu.Texte));
            return true;
        }

        // ─── L'inscription ──────────────────────────────────────────────────────────────────

        public ResultatGeste Inscrire(string login, string motDePasse, string email, string pseudo, string captcha, ClientCompte client)
        {
            var r = _regles();
            login = (login ?? "").Trim().ToLowerInvariant();
            motDePasse = (motDePasse ?? "").Trim();
            pseudo = (pseudo ?? "").Trim();
            if (pseudo.Length == 0) pseudo = login;

            if (r.Inscriptions == "fermees") return Non("inscriptions", "Les inscriptions sont fermées.");
            var (_, _, _, infos) = Lieu(client.Ip);
            if (r.VpnBloque && infos != null && (infos.Vpn || infos.Hebergeur))
                return Non("vpn", "Les VPN et les hébergeurs ne sont pas acceptés.");
            if (_captcha != null && r.CaptchaActif && !CaptchaBon(captcha, client.Ip))
                return Non("captcha", "Le captcha n'est pas valide.");

            if (!FormeLogin.IsMatch(login))
                return Non("login", "Le nom de compte : 3 à 32 lettres, chiffres, « _ », « . » ou « - ».");
            if (pseudo.Length is < 3 or > 24 || pseudo.Any(char.IsControl))
                return Non("pseudo", "Le pseudo : 3 à 24 caractères.");
            if (!_force.Evaluer(motDePasse).Acceptable)
                return Non("mot-de-passe", "Le mot de passe : 6 caractères au moins.");
            var adresse = _normalisation.Analyser(email);
            if (!adresse.Valide) return Non("email", "Cette adresse n'est pas valide.");
            if (_jetables.EstJetable(adresse.Domaine!)) return Non("email-jetable", "Les adresses jetables ne sont pas acceptées.");
            if (r.Inscriptions == "liste" && !r.ListeInscriptions.Select(a => _normalisation.Analyser(a).Canonique).Contains(adresse.Canonique))
                return Non("inscriptions", "Les inscriptions sont réservées pour le moment.");

            if (_m.ParLogin(login) != null) return Non("login-pris", "Ce nom de compte est déjà pris.");
            if (RefusDuPseudo?.Invoke(pseudo, login) is { } refusPseudo) return Non("pseudo-interdit", refusPseudo);
            string canon = pseudo.ToLowerInvariant();
            if (_m.PseudoPris(canon)) return Non("pseudo-pris", "Ce pseudo est déjà pris.");

            // Adresse déjà prise : la même réponse, et un mot à son propriétaire. On ne dit jamais qu'elle existe [A5].
            if (_m.EmailPris(adresse.Canonique!))
            {
                var proprietaire = _m.ParEmail(adresse.Canonique!);
                if (proprietaire != null)
                    Envoyer(r, proprietaire.Id, TextesEmails.DejaInscrit, proprietaire.Email,
                        TextesEmails.PourDejaInscrit($"{r.AdresseSite.TrimEnd('/')}/compte/mot-de-passe-oublie"));
                return Neutre;
            }

            long? id = _m.Creer(login, Managers.Claves.Cifrar(motDePasse), pseudo, canon, adresse.Affichage!, adresse.Canonique!,
                _normalisation.CleRessemblance(adresse.Canonique!), Roles.PorDefecto, null, Network.Subscription.DefaultEndDate(), _maintenant());
            if (id == null) return Non("login-pris", "Ce nom de compte est déjà pris.");

            Noter(id.Value, "creation", "", client.Ip);
            Envoyer(r, id.Value, TextesEmails.Verification, adresse.Affichage, TextesEmails.PourVerification(pseudo,
                CreerLien(r, id.Value, ButVerification, "compte/verifier", TimeSpan.FromHours(r.LienVerificationHeures)), r.LienVerificationHeures));
            return Neutre;
        }

        public ResultatGeste VerifierEmail(string jeton)
        {
            var lu = _m.ConsommerJeton(Empreinte(jeton), ButVerification, _maintenant());
            if (lu == null) return LienMort();
            _m.Mettre(lu.Value.Compte, ("EmailVerifieLe", Date(_maintenant())), ("Etat", EtatCompte.Actif), ("EtatDepuis", Date(_maintenant())));
            Noter(lu.Value.Compte, "email_verifie", "", "");
            return Neutre;
        }

        /// <summary>Réponse toujours la même : on ne dit pas si le compte existe ni s'il est déjà vérifié.</summary>
        public ResultatGeste RenvoyerVerification(string email)
        {
            var r = _regles();
            var adresse = _normalisation.Analyser(email);
            if (!adresse.Valide) return Neutre;
            var c = _m.ParEmail(adresse.Canonique!);
            if (c != null && c.Etat == EtatCompte.AVerifier)
                Envoyer(r, c.Id, TextesEmails.Verification, c.Email, TextesEmails.PourVerification(c.Pseudo,
                    CreerLien(r, c.Id, ButVerification, "compte/verifier", TimeSpan.FromHours(r.LienVerificationHeures)), r.LienVerificationHeures));
            return Neutre;
        }

        public object EvaluerMotDePasse(string motDePasse, string pseudo)
        {
            var f = _force.Evaluer(motDePasse ?? "", pseudo ?? "");
            return new { acceptable = f.Acceptable, niveau = f.Niveau.ToString(), score = f.Score, conseils = f.Conseils };
        }

        // ─── La connexion ───────────────────────────────────────────────────────────────────

        /// <summary>Un identifiant : le nom de compte, ou n'importe quelle forme de l'adresse [S1.2, RF.12].</summary>
        private CompteLu? Trouver(string identifiant)
        {
            if (identifiant.Contains('@'))
            {
                var adresse = _normalisation.Analyser(identifiant);
                if (adresse.Valide)
                {
                    var parEmail = _m.ParEmail(adresse.Canonique!);
                    if (parEmail != null) return parEmail;
                }
            }
            return _m.ParLogin(identifiant);
        }

        /// <summary>Pour le launcher : le nom du compte de cette adresse, ou null (<c>ValidateAccountCredentials</c>).</summary>
        public string? LoginDeLAdresse(string identifiant)
        {
            var adresse = _normalisation.Analyser(identifiant);
            return adresse.Valide ? _m.ParEmail(adresse.Canonique!)?.Login : null;
        }

        /// <summary>
        /// Pour l'ancien lien du launcher (D1b-130, INV-270) : une adresse prend sa forme canonique, pour que ses variantes
        /// partagent leurs essais, que le compte existe ou non. Un vieux compte dont le nom contient « @ » garde ce nom tel quel.
        /// </summary>
        public string IdentifiantDesEssais(string identifiant)
        {
            string id = (identifiant ?? "").Trim().ToLowerInvariant();
            if (!id.Contains('@') || _m.ParLogin(id) != null) return id;
            var adresse = _normalisation.Analyser(id);
            return adresse.Valide ? adresse.Canonique! : id;
        }

        private bool CaptchaBon(string jeton, string ip)
        {
            if (string.IsNullOrWhiteSpace(jeton)) return false;
            try { return _captcha!.VerifierAsync(jeton, ip, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                // Le fournisseur en panne ne doit pas fermer la porte à tout le monde : la console le dit.
                Console.WriteLine($"[Comptes] Captcha injoignable : {ex.GetType().Name}");
                return true;
            }
        }

        private static ResultatGeste AttenteConnexion(string texte, TimeSpan reste)
            => new(false, "attente", texte, new { attenteSecondes = (int)Math.Ceiling(reste.TotalSeconds) });

        public ResultatGeste Connecter(DemandeConnexion d)
        {
            string identifiant = (d.Identifiant ?? "").Trim().ToLowerInvariant();
            string motDePasse = (d.MotDePasse ?? "").Trim();
            var client = d.Client ?? new ClientCompte();
            if (identifiant.Length == 0 || motDePasse.Length == 0) return Identifiants();

            string ipEssais = _prefixeEssais + client.Ip;
            DateTime maintenantEssais = _maintenant();
            if (!Managers.LoginThrottle.TryBeginAddress(ipEssais, maintenantEssais, out string attente, out TimeSpan reste))
                return AttenteConnexion(attente, reste);

            var r = _regles();
            var c = Trouver(identifiant);
            string cleEssais = CleDesEssais(identifiant, c, d.Espace, client);

            // Le même compteur que le launcher : les attentes de 1, 5 et 30 min [A3].
            // La phrase dit la durée, par clé de texte, et le launcher la reçoit en secondes (DP-38).
            if (!Managers.LoginThrottle.TryBeginName(ipEssais, _prefixeEssais + cleEssais, maintenantEssais, out attente, out reste))
                return AttenteConnexion(attente, reste);

            if (_captcha != null && r.CaptchaActif && _echecs.Consulter(cleEssais, client.Ip).CaptchaRequis
                && !CaptchaBon(d.Captcha, client.Ip))
                return Oui(new { etat = "captcha" });

            var lieu = Lieu(client.Ip);
            if (c == null)
            {
                // Le même Argon2id qu'avec un mauvais mot de passe : la durée ne dit pas quels comptes existent [A5].
                Managers.Claves.GastarComoUnaComprobacion(motDePasse);
                _echecs.NoterEchec(cleEssais, client.Ip);
                return Identifiants();
            }

            if (!Managers.Claves.Comprueba(motDePasse, c.MotDePasse, out bool reecrire))
            {
                _echecs.NoterEchec(cleEssais, client.Ip);
                _m.NoterConnexion(c.Id, _maintenant(), d.Espace, false, "mot de passe", client.NomAppareil, client.Ip, lieu.Pays, lieu.Ville, lieu.Operateur);
                return Identifiants();
            }
            if (reecrire) _m.Mettre(c.Id, ("Password", Managers.Claves.Cifrar(motDePasse)));

            // Un joueur à la porte du panel a la même réponse qu'un mauvais mot de passe.
            if (d.Espace == EspaceSession.Panel && !Roles.AlMenos(c.Role, Roles.Moderador))
            {
                _m.NoterConnexion(c.Id, _maintenant(), d.Espace, false, "pas du staff", client.NomAppareil, client.Ip, lieu.Pays, lieu.Ville, lieu.Operateur);
                return Identifiants();
            }

            Managers.LoginThrottle.Succeeded(ipEssais, _prefixeEssais + cleEssais);
            _echecs.NoterReussite(cleEssais, client.Ip);

            // L'état du compte : le point de contrôle unique de l'entrée (DP-15), le même pour le site, le panel et le launcher.
            var entree = ControleEntree.Verifier(c, client.Ip, _restrictions, _maintenant(), bannissements: Bannissements,
                                                 empreintePc: EmpreinteAppareil(client.Appareil), espace: d.Espace,
                                                 contestationIpSite: d.Espace == EspaceSession.Site && ContestationDepuisIpBannie);
            if (!entree.Permis)
            {
                if (entree.Motif.StartsWith("banni", StringComparison.Ordinal))
                    _m.NoterConnexion(c.Id, _maintenant(), d.Espace, false, entree.Motif, client.NomAppareil, client.Ip, lieu.Pays, lieu.Ville, lieu.Operateur);
                return Non(entree.Motif, entree.Message);
            }
            if (r.VpnBloque && lieu.Infos != null && (lieu.Infos.Vpn || lieu.Infos.Hebergeur) && !c.Vpn)
            {
                _m.NoterConnexion(c.Id, _maintenant(), d.Espace, false, "vpn", client.NomAppareil, client.Ip, lieu.Pays, lieu.Ville, lieu.Operateur);
                return Non("vpn", "Les VPN et les hébergeurs ne sont pas acceptés. Le staff peut faire une exception sur demande.");
            }

            string appareil = EmpreinteAppareil(client.Appareil);
            bool connu = appareil.Length > 0 && _m.AppareilConnu(c.Id, appareil);

            // Le fondateur, seulement depuis ses adresses ou ses appareils de confiance [S2.16].
            if (c.Id == r.CompteFondateur && !FondateurAccepte(r, c, client.Ip, connu))
            {
                _m.NoterConnexion(c.Id, _maintenant(), d.Espace, false, "fondateur : lieu inconnu", client.NomAppareil, client.Ip, lieu.Pays, lieu.Ville, lieu.Operateur);
                _alerteStaff("🛑 Connexion au compte du fondateur refusée : adresse et appareil inconnus.");
                return Identifiants();
            }

            // Le launcher du staff : la 2FA à chaque connexion au jeu [S1.10] ; sans 2FA, il la pose d'abord sur le site.
            if (d.Espace == EspaceSession.Launcher && r.DeuxFaStaff && Roles.AlMenos(c.Role, Roles.Moderador))
            {
                if (!c.DeuxFa)
                {
                    _m.NoterConnexion(c.Id, _maintenant(), d.Espace, false, "staff sans 2FA", client.NomAppareil, client.Ip, lieu.Pays, lieu.Ville, lieu.Operateur);
                    return Non("2fa-staff", "Activez d'abord la double authentification sur le site.");
                }
                return PoserDefiTotp(c, d, client, lieu, appareil, !connu);
            }

            // Le panel : la 2FA à chaque connexion, et un staff sans 2FA doit d'abord la poser [S1.10].
            if (d.Espace == EspaceSession.Panel && r.DeuxFaStaff)
            {
                if (!c.DeuxFa)
                {
                    string jetonCompte = Ouvrir(c, EspaceSession.Site, client, lieu, appareil, TimeSpan.FromMinutes(MinutesCompteARegler), 0);
                    return Oui(new { etat = "2fa-a-configurer", jetonCompte });
                }
                return PoserDefiTotp(c, d, client, lieu, appareil, !connu);
            }

            string? raison = RaisonDefi(r, c, connu, lieu.Pays, lieu.Operateur, client.Ip);
            if (raison != null && c.DeuxFa) return PoserDefiTotp(c, d, client, lieu, appareil, !connu);
            if (raison != null && r.CodeEmailActif && !string.IsNullOrEmpty(c.Email))
                return PoserDefiEmail(r, c, d, client, lieu, appareil, !connu, raison);

            return Entrer(r, c, d.Espace, d.ResterConnecte, client, lieu, appareil, !connu, codeEmailEnvoye: false, recuperation: false);
        }

        /// <summary>
        /// Le compteur qui compte cet essai (D1b-130, INV-270).
        /// <list type="bullet">
        /// <item>Une adresse email compte sous sa forme canonique : « jean+1@ » et « jean+2@ » ne valent pas
        /// cinq essais chacun, puisqu'elles ouvrent le même compte.</item>
        /// <item>Un joueur à son poste (un PC de confiance de ce compte ET une adresse d'où il est déjà entré) a son
        /// propre compteur, avec le même seuil et les mêmes attentes : qui rate exprès son mot de passe depuis ailleurs
        /// ne l'enferme plus dehors. Il faut les deux ; l'adresse garde son compteur ; jamais pour le staff ni le panel.</item>
        /// </list>
        /// Les mêmes lectures se font que le compte existe ou non : la durée d'un refus ne le dit pas [A5].
        /// </summary>
        private string CleDesEssais(string identifiant, CompteLu? c, string espace, ClientCompte client)
        {
            string commune = identifiant;
            if (identifiant.Contains('@'))
            {
                var adresse = _normalisation.Analyser(identifiant);
                if (adresse.Valide) commune = adresse.Canonique!;
            }

            string appareil = EmpreinteAppareil(client.Appareil);
            if (appareil.Length == 0 || client.Ip.Length == 0 || espace == EspaceSession.Panel) return commune;

            long id = c?.Id ?? 0;
            bool sonPc = _m.AppareilConnu(id, appareil);
            bool sonAdresse = _m.DejaEntreDepuis(id, client.Ip);
            if (c == null || !sonPc || !sonAdresse || Roles.AlMenos(c.Role, Roles.Moderador)) return commune;
            return $"poste:{id}:{appareil}";
        }

        /// <summary>
        /// Pourquoi demander un code, ou null. Nouveau PC : toujours ; nouvelle IP : si le pays ou l'opérateur
        /// change [RF.16], ou à chaque fois avec l'interrupteur [S1.12] ; 6 mois d'absence : même sur un PC connu [A12].
        /// </summary>
        private string? RaisonDefi(ReglesComptes r, CompteLu c, bool appareilConnu, string pays, string operateur, string ip)
        {
            if (!appareilConnu) return "nouveau-pc";
            if (c.DerniereConnexion != null
                && _maintenant() - Restrictions.LireDate(c.DerniereConnexion) > TimeSpan.FromDays(r.InactifJours)) return "inactif";

            var derniere = _m.Connexions(c.Id, 1, reussiesSeulement: true).FirstOrDefault();
            if (derniere == null) return null;
            if ((r.CodeChaqueIp || c.CodeChaqueIp) && derniere.Ip != ip) return "nouvelle-ip";
            if (pays.Length > 0 && derniere.Pays.Length > 0 && pays != derniere.Pays) return "nouvelle-ip";
            if (operateur.Length > 0 && derniere.Operateur.Length > 0 && operateur != derniere.Operateur) return "nouvelle-ip";
            return null;
        }

        private ResultatGeste PoserDefiEmail(ReglesComptes r, CompteLu c, DemandeConnexion d, ClientCompte client,
                                             (string Pays, string Ville, string Operateur, InfosIp? Infos) lieu, string appareil, bool nouveau, string raison)
        {
            DateTime maintenant = _maintenant();
            using var codes = new CodeEmail(_cleCodes, new ReglagesCodeEmail { DureeValidite = TimeSpan.FromMinutes(r.CodeMinutes), NombreEssais = r.CodeEssais }, _horloge);
            var but = raison switch { "inactif" => ButCodeEmail.CompteInactif, "nouvelle-ip" => ButCodeEmail.NouvelleIp, _ => ButCodeEmail.NouveauPc };
            var cree = codes.Creer(c.Id.ToString(), but);

            bool parti = Envoyer(r, c.Id, TextesEmails.CodeConnexion, c.Email, TextesEmails.PourCode(cree.Code, r.CodeMinutes, maintenant, lieu.Ville, lieu.Pays,
                client.NomAppareil, LienPasMoi(r, c.Id)));
            if (!parti) return Non("trop-d-emails", "Trop de codes demandés. Réessayez dans une heure.");

            string jeton = Jeton();
            _m.RemplacerDefi(new DefiLu(Empreinte(jeton), c.Id, DefiEmail, but.ToString(), cree.Etat.Empreinte, maintenant, maintenant.AddMinutes(r.CodeMinutes),
                r.CodeEssais, d.Espace, appareil, client.NomAppareil, d.ResterConnecte, client.Ip, lieu.Pays, lieu.Ville, lieu.Operateur, nouveau));
            return Oui(new { etat = "code-email", defi = jeton, raison });
        }

        private ResultatGeste PoserDefiTotp(CompteLu c, DemandeConnexion d, ClientCompte client,
                                            (string Pays, string Ville, string Operateur, InfosIp? Infos) lieu, string appareil, bool nouveau)
        {
            var r = _regles();
            DateTime maintenant = _maintenant();
            string jeton = Jeton();
            _m.RemplacerDefi(new DefiLu(Empreinte(jeton), c.Id, DefiTotp, "", "", maintenant, maintenant.AddMinutes(MinutesDefiTotp),
                r.TotpEssais, d.Espace, appareil, client.NomAppareil, d.ResterConnecte, client.Ip, lieu.Pays, lieu.Ville, lieu.Operateur, nouveau));
            return Oui(new { etat = "2fa", defi = jeton });
        }

        /// <summary>La deuxième étape : le code de l'email, celui de l'application, ou le code de récupération.</summary>
        public ResultatGeste ValiderDefi(string jetonDefi, string code)
        {
            var r = _regles();
            string empreinte = Empreinte(jetonDefi);
            var defi = _m.Defi(empreinte);
            DateTime maintenant = _maintenant();
            if (defi == null || maintenant >= defi.ExpireLe)
            {
                if (defi != null) _m.RetirerDefi(empreinte);
                return Non("defi", "Ce code a expiré. Reconnectez-vous.");
            }

            var c = _m.ParId(defi.Compte);
            if (c == null || c.Etat != EtatCompte.Actif)
            {
                _m.RetirerDefi(empreinte);
                return Non("defi", "Ce code a expiré. Reconnectez-vous.");
            }

            return defi.Genre == DefiEmail ? ValiderCodeEmail(r, defi, c, code) : ValiderCodeTotp(r, defi, c, code);
        }

        private ResultatGeste ValiderCodeEmail(ReglesComptes r, DefiLu defi, CompteLu c, string code)
        {
            int reste = _m.PrendreEssai(defi.Empreinte);
            if (reste < 0) return Non("defi", "Ce code a expiré. Reconnectez-vous.");

            using var codes = new CodeEmail(_cleCodes, new ReglagesCodeEmail { DureeValidite = TimeSpan.FromMinutes(r.CodeMinutes), NombreEssais = r.CodeEssais }, _horloge);
            if (!Enum.TryParse<ButCodeEmail>(defi.But, out var but)) but = ButCodeEmail.Autre;
            // L'essai est déjà pris dans la base : on vérifie avec un essai de plus que ce qu'il reste.
            var etat = new EtatCodeEmail(defi.CodeEmpreinte, defi.CreeLe, defi.ExpireLe, reste + 1, false);
            var resultat = codes.Verifier(etat, c.Id.ToString(), but, code);

            if (resultat.Resultat == ResultatVerificationCodeEmail.Bon)
            {
                if (!_m.RetirerDefi(defi.Empreinte)) return Non("defi", "Ce code a expiré. Reconnectez-vous.");
                return EntrerParDefi(r, c, defi, codeEmailEnvoye: true, recuperation: false);
            }

            if (reste > 0) return Non("code", $"Code faux. Il reste {reste} essai(s).");

            // Le dernier essai est raté. RF.15 : gel 1 h des actions à risque et email. La connexion n'est pas
            // bloquée pour autant : le vrai joueur peut redemander un code (limité à quelques emails par heure).
            _m.RetirerDefi(defi.Empreinte);
            _restrictions.Poser(c.Id, GenreRestriction.GelRisque, TimeSpan.FromMinutes(r.GelMinutes), "Trois codes de connexion faux.", "code-email");
            Envoyer(r, c.Id, TextesEmails.CodesFaux, c.Email,
                TextesEmails.PourCodesFaux(_maintenant(), r.GelMinutes, defi.Ville, defi.Pays, LienPasMoi(r, c.Id)), alerte: true);
            Noter(c.Id, "codes_faux", "", defi.Ip);
            _m.NoterConnexion(c.Id, _maintenant(), defi.Espace, false, "3 codes faux", defi.NomAppareil, defi.Ip, defi.Pays, defi.Ville, defi.Operateur);
            return Non("code-epuise", "Trois codes faux : reconnectez-vous pour en recevoir un autre.");
        }

        private ResultatGeste ValiderCodeTotp(ReglesComptes r, DefiLu defi, CompteLu c, string code)
        {
            // Le mot de passe bon efface le compteur : sans celui-ci, quelqu'un qui connaît le mot de passe
            // pourrait essayer des codes à l'infini, 5 par connexion.
            string cleEssais = "2fa:" + c.Id;
            var etatEssais = _echecs.Consulter(cleEssais, null);
            if (etatEssais.AttenteRestante > TimeSpan.Zero) return Non("attente", "Trop d'essais. Réessayez dans quelques minutes.");

            int reste = _m.PrendreEssai(defi.Empreinte);
            if (reste < 0) return Non("defi", "Ce code a expiré. Reconnectez-vous.");

            string saisi = (code ?? "").Trim();
            bool recuperation = saisi.Length > 10;
            bool bon = recuperation
                ? !string.IsNullOrEmpty(c.RecupEmpreinte) && CodeRecuperation.Verifier(saisi, c.RecupEmpreinte, _cleCodes)
                : VerifierTotp(c, saisi);

            if (bon)
            {
                if (!_m.RetirerDefi(defi.Empreinte)) return Non("defi", "Ce code a expiré. Reconnectez-vous.");
                _echecs.NoterReussite(cleEssais, null);
                if (recuperation)
                {
                    // Utilisé une fois, il ouvre le compte et oblige à reconfigurer : l'ancienne 2FA ne vaut plus [S1.9].
                    _m.Mettre(c.Id, ("TotpChiffre", null), ("TotpEnAttente", null), ("TotpDernierPas", null), ("TotpActiveLe", null), ("RecupEmpreinte", null));
                    Noter(c.Id, "2fa_recuperation", "", defi.Ip);
                    Envoyer(r, c.Id, TextesEmails.DeuxFa, c.Email, TextesEmails.PourDeuxFa("retirée par le code de récupération", _maintenant(), LienPasMoi(r, c.Id)), alerte: true);
                    c = c with { TotpChiffre = null };
                }
                return EntrerParDefi(r, c, defi, codeEmailEnvoye: false, recuperation);
            }

            _echecs.NoterEchec(cleEssais, null);
            if (reste > 0) return Non("code", "Code faux.");
            _m.RetirerDefi(defi.Empreinte);
            _m.NoterConnexion(c.Id, _maintenant(), defi.Espace, false, "codes 2FA faux", defi.NomAppareil, defi.Ip, defi.Pays, defi.Ville, defi.Operateur);
            return Non("code-epuise", "Trop de codes faux : reconnectez-vous.");
        }

        private ResultatGeste EntrerParDefi(ReglesComptes r, CompteLu c, DefiLu defi, bool codeEmailEnvoye, bool recuperation)
        {
            var client = new ClientCompte(defi.Ip, "", defi.NomAppareil);

            // Récupération sur le panel : le staff repart sur la pose de sa 2FA, sans session de panel [S1.10].
            if (recuperation && defi.Espace == EspaceSession.Panel && r.DeuxFaStaff)
            {
                string jetonCompte = Ouvrir(c, EspaceSession.Site, client, (defi.Pays, defi.Ville, defi.Operateur, null), defi.Appareil, TimeSpan.FromMinutes(MinutesCompteARegler), 0);
                return Oui(new { etat = "2fa-a-configurer", jetonCompte });
            }

            return Entrer(r, c, defi.Espace, defi.Reste, client, (defi.Pays, defi.Ville, defi.Operateur, null), defi.Appareil, defi.AppareilNouveau, codeEmailEnvoye, recuperation);
        }

        /// <summary>Le compte est entré : l'appareil devient de confiance, l'alerte part, la session s'ouvre.</summary>
        private ResultatGeste Entrer(ReglesComptes r, CompteLu c, string espace, bool reste, ClientCompte client,
                                     (string Pays, string Ville, string Operateur, InfosIp? Infos) lieu, string appareil, bool appareilNouveau,
                                     bool codeEmailEnvoye, bool recuperation)
        {
            DateTime maintenant = _maintenant();
            if (appareil.Length > 0) _m.FaireConfiance(c.Id, appareil, client.NomAppareil, client.Ip, maintenant);
            if (appareil.Length > 0) Materiel.ApresEntree(c.Id, appareil); // matériel, notes et alertes (DL-09), jamais bloquant

            // Avec un code par email, l'alerte c'est cet email : jamais deux. Sinon (2FA, code coupé) : une alerte sans code.
            if (appareilNouveau && !codeEmailEnvoye)
                Envoyer(r, c.Id, TextesEmails.AlerteNouveauPc, c.Email,
                    TextesEmails.PourNouveauPc(maintenant, lieu.Ville, lieu.Pays, client.NomAppareil, LienPasMoi(r, c.Id)), alerte: true);

            var precedente = _m.Connexions(c.Id, 1, reussiesSeulement: true).FirstOrDefault();
            string jeton = espace == EspaceSession.Panel
                ? Ouvrir(c, espace, client, lieu, appareil, TimeSpan.FromMinutes(r.SessionPanelMinutes), r.SessionPanelMinutes)
                : espace == EspaceSession.Launcher
                    ? OuvrirLauncher(r, c, client, lieu, appareil)
                    : Ouvrir(c, espace, client, lieu, appareil, reste ? TimeSpan.FromDays(r.SessionSiteJours) : TimeSpan.FromHours(r.SessionNavigateurHeures), 0);

            _m.NoterConnexion(c.Id, maintenant, espace, true, "", client.NomAppareil, client.Ip, lieu.Pays, lieu.Ville, lieu.Operateur);
            _m.Mettre(c.Id, ("DerniereConnexion", Date(maintenant)));
            ActivityJournal.Current.Write("compte.connexion", c.Id, details: new { espace, nouveau = appareilNouveau });

            return Oui(new
            {
                etat = "ok",
                jeton,
                reconfigurer2fa = recuperation,
                emailManquant = string.IsNullOrEmpty(c.Email),
                derniereConnexion = precedente == null ? null : new { quand = precedente.Quand, ville = precedente.Ville, pays = precedente.Pays },
            });
        }

        private string Ouvrir(CompteLu c, string espace, ClientCompte client, (string Pays, string Ville, string Operateur, InfosIp? Infos) lieu,
                              string appareil, TimeSpan duree, int glisseMinutes)
        {
            string jeton = Jeton();
            DateTime maintenant = _maintenant();
            _m.CreerSession(c.Id, Empreinte(jeton), espace, appareil, client.NomAppareil, client.Ip, lieu.Pays, lieu.Ville, maintenant, maintenant + duree, glisseMinutes);
            return jeton;
        }

        // ─── Les sessions ───────────────────────────────────────────────────────────────────

        /// <summary>La session de ce jeton, dans cet espace. Une session de panel qui sert se prolonge ; 30 min sans rien, elle meurt.</summary>
        public SessionLue? Session(string? jeton, string espace)
        {
            if (string.IsNullOrWhiteSpace(jeton)) return null;
            DateTime maintenant = _maintenant();
            var s = _m.SessionVivante(Empreinte(jeton), maintenant);
            if (s == null || s.Espace != espace) return null;
            var c = _m.ParId(s.Compte);
            if (c == null || c.Etat != EtatCompte.Actif) return null;
            if (maintenant - s.VuLe > TimeSpan.FromMinutes(1))
                _m.ToucherSession(s.Id, maintenant, s.GlisseMinutes > 0 ? maintenant.AddMinutes(s.GlisseMinutes) : s.ExpireLe);
            return s;
        }

        /// <summary>Le compte d'une session du panel, 2FA déjà passée : ce que l'API d'administration veut savoir.</summary>
        public long CompteDuPanel(string? jeton) => Session(jeton, EspaceSession.Panel)?.Compte ?? 0;

        public void Deconnecter(string? jeton, string espace)
        {
            var s = Session(jeton, espace);
            if (s != null) _m.RevoquerSession(s.Compte, s.Id, _maintenant());
        }

        /// <summary>Déconnecte partout : site, panel, launcher, jeu [A7, A8, S8.18]. Sauf la session en cours, si on en donne une.</summary>
        public void DeconnecterPartout(long compte, long saufSession = 0)
        {
            DateTime maintenant = _maintenant();
            _m.RevoquerSessions(compte, saufSession, maintenant);
            _m.RetirerDefisDuCompte(compte);
            _m.Mettre(compte, ("GameToken", null), ("LauncherToken", null), ("ToutDeconnecteLe", Date(maintenant)));
            try { _jeu?.Deconnecter(compte); }
            catch (Exception ex) { Console.WriteLine($"[Comptes] Déconnexion en jeu du compte {compte} : {ex.Message}"); }
        }

        /// <summary>Les interrupteurs du site, lus sans session : inscriptions ouvertes ou non, modules coupés, et
        /// l'invitation du Discord (D1b-311 : vide = pas de lien au pied du site).</summary>
        public object EtatPublic()
        {
            var r = _regles();
            return new { inscriptions = r.Inscriptions, modulesCoupes = r.ModulesCoupes, discord = r.LienDiscord };
        }

        public object Sessions(long compte, long courante) => new
        {
            credit = Credits.Sources[0].Texte,
            sessions = _m.SessionsVivantes(compte, _maintenant()).Select(s => new
            {
                id = s.Id,
                espace = s.Espace,
                appareil = s.NomAppareil,
                pays = s.Pays,
                ville = s.Ville,
                ip = IpMasquee.Masquer(s.Ip),
                depuis = s.CreeLe,
                vue = s.VuLe,
                courante = s.Id == courante,
            }).ToList(),
        };

        public bool CouperSession(long compte, long session) => _m.RevoquerSession(compte, session, _maintenant());

        public object Appareils(long compte) => new
        {
            appareils = _m.Appareils(compte).Select(a => new { id = a.Id, nom = a.Nom, premierVu = a.PremierVu, dernierVu = a.DernierVu }).ToList(),
        };

        public int RetirerAppareils(long compte, long id = 0)
        {
            int retires = _m.RetirerAppareils(compte, id);
            if (retires > 0) Noter(compte, "appareils_retires", retires.ToString(), "");
            return retires;
        }

        /// <summary>Ce que le joueur voit de ses connexions : jamais l'IP complète [S1.13].</summary>
        public object Historique(long compte, int combien) => new
        {
            connexions = _m.Connexions(compte, Math.Clamp(combien, 1, 200)).Select(l => new
            {
                quand = l.Quand,
                espace = l.Espace,
                reussie = l.Reussie,
                appareil = l.NomAppareil,
                pays = l.Pays,
                ville = l.Ville,
                ip = IpMasquee.Masquer(l.Ip),
            }).ToList(),
            evenements = _m.Evenements(compte, Math.Clamp(combien, 1, 200)).Select(e => new { quand = e.Quand, evenement = e.Evenement }).ToList(),
            credit = Credits.Sources[0].Texte,
        };

        public object Compte(long compte, long session = 0)
        {
            var c = _m.ParId(compte)!;
            DateTime maintenant = _maintenant();
            var precedente = _m.Connexions(compte, 2, reussiesSeulement: true).Skip(1).FirstOrDefault();
            return new
            {
                id = c.Id,
                login = c.Login,
                pseudo = c.Pseudo,
                email = c.Email,
                emailManquant = string.IsNullOrEmpty(c.Email),
                emailEnAttente = c.EmailEnAttente,
                deuxFa = c.DeuxFa,
                indiceIpMobile = c.IndiceIpMobile,
                compteTest = c.CompteTest,
                staff = Roles.AlMenos(c.Role, Roles.Moderador),
                credit = Credits.Sources[0].Texte,
                derniereConnexion = precedente == null ? null : new { quand = precedente.Quand, ville = precedente.Ville, pays = precedente.Pays },
                bannissement = BannissementDuCompte(compte),
                restrictions = _restrictions.Actives(compte).Select(x => new
                {
                    genre = x.Genre.ToString(),
                    fin = x.Fin,
                    motif = x.Motif,
                    message = Restrictions.Texte(x, "fr", maintenant),
                }).ToList(),
            };
        }

        /// <summary>Le bannissement du jeu en cours sur ce compte, tel que le site le montre (sa fin, son motif), ou null.</summary>
        private object? BannissementDuCompte(long compte)
        {
            if (Bannissements is not { } bans) return null;
            try
            {
                var b = bans.Actif(Admin.SanctionsDuJeu.GenreBan.Compte, compte.ToString(System.Globalization.CultureInfo.InvariantCulture), _maintenant());
                return b == null ? null : new
                {
                    id = b.Id, sanction = b.Sanction, debut = b.Debut, fin = b.Fin, definitif = b.Definitif, motif = b.Motif,
                    message = Admin.SanctionsDuJeu.TextesBannissements.SurLeSite(b),
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Comptes] Bannissement du compte {compte} illisible : {ex.Message}");
                return null;
            }
        }

        public ResultatGeste ChangerIndiceIpMobile(long compte, bool valeur)
        {
            _m.Mettre(compte, ("IndiceIpMobile", valeur ? 1 : 0));
            return Neutre;
        }

        // ─── Le mot de passe ────────────────────────────────────────────────────────────────

        /// <summary>
        /// Le mot de passe + un code 2FA pour une action sensible [S1.9]. Null : c'est bon, et
        /// <paramref name="parDeuxFa"/> dit si la 2FA l'a confirmée, ce qui évite les 24 h [A11].
        /// </summary>
        private ResultatGeste? ActionSensible(CompteLu c, string motDePasse, string code2fa, out bool parDeuxFa)
        {
            parDeuxFa = false;
            if (!Managers.Claves.Comprueba((motDePasse ?? "").Trim(), c.MotDePasse, out _)) return Non("mot-de-passe-faux", "Mot de passe incorrect.");
            if (!c.DeuxFa) return null;
            if (!VerifierTotp(c, code2fa)) return Non("code", "Code de double authentification incorrect.");
            parDeuxFa = true;
            return null;
        }

        private bool VerifierTotp(CompteLu c, string code)
        {
            if (string.IsNullOrEmpty(c.TotpChiffre)) return false;
            var totp = new Totp(horloge: _horloge);
            var v = totp.Verifier(Dechiffrer(c.TotpChiffre, c.Id), code, c.TotpDernierPas);
            return v.Valide && v.Pas.HasValue && _m.ConsommerPas(c.Id, v.Pas.Value);
        }

        private void PoserDelai(ReglesComptes r, long compte, bool parDeuxFa, string quoi)
        {
            if (parDeuxFa || r.DelaiSensibleHeures <= 0) return;
            _restrictions.Poser(compte, GenreRestriction.DelaiSensible, TimeSpan.FromHours(r.DelaiSensibleHeures), quoi, "compte");
        }

        public ResultatGeste ChangerMotDePasse(long compte, long session, string actuel, string nouveau, string code2fa, string ip)
        {
            var r = _regles();
            var c = _m.ParId(compte);
            if (c == null) return Non("session", "Session expirée.");
            nouveau = (nouveau ?? "").Trim();
            if (!_force.Evaluer(nouveau).Acceptable) return Non("mot-de-passe", "Le mot de passe : 6 caractères au moins.");
            var refus = ActionSensible(c, actuel, code2fa, out bool parDeuxFa);
            if (refus != null) return refus;

            EcrireMotDePasse(r, c, nouveau, session, parDeuxFa, ip);
            return Neutre;
        }

        private void EcrireMotDePasse(ReglesComptes r, CompteLu c, string nouveau, long saufSession, bool parDeuxFa, string ip)
        {
            DateTime maintenant = _maintenant();
            _m.Mettre(c.Id, ("Password", Managers.Claves.Cifrar(nouveau)), ("MotDePasseChangeLe", Date(maintenant)));
            DeconnecterPartout(c.Id, saufSession);
            PoserDelai(r, c.Id, parDeuxFa, "Mot de passe changé.");
            Noter(c.Id, "mot_de_passe", parDeuxFa ? "2fa" : "", ip);
            Envoyer(r, c.Id, TextesEmails.MotDePasseChange, c.Email,
                TextesEmails.PourMotDePasseChange(maintenant, !parDeuxFa, r.DelaiSensibleHeures, LienPasMoi(r, c.Id)), alerte: true);
        }

        /// <summary>Toujours la même réponse : « si ce compte existe, un email a été envoyé » [A5, A6].</summary>
        public ResultatGeste MotDePasseOublie(string identifiant)
        {
            var r = _regles();
            var c = Trouver((identifiant ?? "").Trim().ToLowerInvariant());
            if (c != null && !string.IsNullOrEmpty(c.Email))
                EnvoyerLienMotDePasse(r, c, TextesEmails.MotDePasseOublie);
            return Neutre;
        }

        private void EnvoyerLienMotDePasse(ReglesComptes r, CompteLu c, string genre)
        {
            if (_m.EmailsDepuis(c.Id, _maintenant() - TimeSpan.FromHours(1)) >= r.EmailsParHeure && genre != TextesEmails.PasMoi) return;
            string lien = CreerLien(r, c.Id, ButMotDePasse, "compte/nouveau-mot-de-passe", TimeSpan.FromMinutes(r.LienMotDePasseMinutes));
            var contenu = genre == TextesEmails.PasMoi
                ? TextesEmails.PourPasMoi(lien, r.LienMotDePasseMinutes)
                : TextesEmails.PourMotDePasseOublie(lien, r.LienMotDePasseMinutes);
            Envoyer(r, c.Id, genre, c.Email, contenu, alerte: genre == TextesEmails.PasMoi);
        }

        /// <summary>Le lien du mail : nouveau mot de passe, tout le monde dehors. Il débloque aussi un compte verrouillé [S1.14].</summary>
        public ResultatGeste ReinitialiserMotDePasse(string jeton, string nouveau, string code2fa, string ip)
        {
            var r = _regles();
            nouveau = (nouveau ?? "").Trim();
            if (!_force.Evaluer(nouveau).Acceptable) return Non("mot-de-passe", "Le mot de passe : 6 caractères au moins.");
            if (!_m.JetonValide(Empreinte(jeton), ButMotDePasse, _maintenant())) return LienMort();
            var lu = _m.ConsommerJeton(Empreinte(jeton), ButMotDePasse, _maintenant());
            if (lu == null) return LienMort();

            var c = _m.ParId(lu.Value.Compte);
            if (c == null) return LienMort();

            bool parDeuxFa = c.DeuxFa && !string.IsNullOrWhiteSpace(code2fa) && VerifierTotp(c, code2fa);
            if (c.Etat == EtatCompte.Verrouille)
            {
                _m.Mettre(c.Id, ("Etat", EtatCompte.Actif), ("EtatMotif", ""), ("EtatDepuis", Date(_maintenant())));
                Noter(c.Id, "deverrouille", "mot de passe", ip);
            }
            EcrireMotDePasse(r, c, nouveau, 0, parDeuxFa, ip);
            return Neutre;
        }

        // ─── « Ce n'est pas moi » ───────────────────────────────────────────────────────────

        /// <summary>
        /// Sessions coupées, code annulé, compte verrouillé, appareils de confiance à zéro, email au
        /// propriétaire, staff prévenu, ligne au journal. Il se débloque en changeant son mot de passe [S1.14].
        /// </summary>
        public ResultatGeste PasMoi(string jeton, string ip)
        {
            var r = _regles();
            var lu = _m.ConsommerJeton(Empreinte(jeton), ButPasMoi, _maintenant());
            if (lu == null) return LienMort();
            long compte = lu.Value.Compte;

            DeconnecterPartout(compte);
            _m.RetirerAppareils(compte);
            _m.Mettre(compte, ("Etat", EtatCompte.Verrouille), ("EtatMotif", "ce n'est pas moi"), ("EtatDepuis", Date(_maintenant())));
            Noter(compte, "pas_moi", "", ip);
            RetirerPinApresPasMoi(compte, ip);

            var c = _m.ParId(compte)!;
            EnvoyerLienMotDePasse(r, c, TextesEmails.PasMoi);
            _alerteStaff($"🔒 « Ce n'est pas moi » sur le compte {compte} : verrouillé, connexions coupées.");
            return Neutre;
        }

        // ─── L'adresse email ────────────────────────────────────────────────────────────────

        /// <summary>La nouvelle adresse ne remplace l'ancienne qu'une fois confirmée, par un lien qui lui est envoyé.</summary>
        public ResultatGeste DemanderChangementEmail(long compte, string motDePasse, string nouvelle, string code2fa, string ip)
        {
            var r = _regles();
            var c = _m.ParId(compte);
            if (c == null) return Non("session", "Session expirée.");
            var adresse = _normalisation.Analyser(nouvelle);
            if (!adresse.Valide) return Non("email", "Cette adresse n'est pas valide.");
            if (_jetables.EstJetable(adresse.Domaine!)) return Non("email-jetable", "Les adresses jetables ne sont pas acceptées.");
            var refus = ActionSensible(c, motDePasse, code2fa, out bool parDeuxFa);
            if (refus != null) return refus;

            // Adresse prise : la même réponse et la même page, rien ne part : on ne dit pas qu'un compte l'utilise [A5].
            _m.Mettre(compte, ("EmailEnAttente", adresse.Affichage));
            if (_m.EmailPris(adresse.Canonique!, compte)) return Neutre;

            Noter(compte, "email_demande", "", ip);
            string donnee = JsonSerializer.Serialize(new { email = adresse.Affichage, parDeuxFa });
            Envoyer(r, compte, TextesEmails.NouvelleAdresse, adresse.Affichage, TextesEmails.PourNouvelleAdresse(
                CreerLien(r, compte, ButNouvelEmail, "compte/confirmer-email", TimeSpan.FromHours(r.LienVerificationHeures), donnee), r.LienVerificationHeures));
            return Neutre;
        }

        public ResultatGeste ConfirmerChangementEmail(string jeton, string ip)
        {
            var r = _regles();
            var lu = _m.ConsommerJeton(Empreinte(jeton), ButNouvelEmail, _maintenant());
            if (lu == null) return LienMort();
            var c = _m.ParId(lu.Value.Compte);
            if (c == null) return LienMort();

            string nouvelle = ApiAdmin.Texte(lu.Value.Donnee, "email");
            bool parDeuxFa = ApiAdmin.Booleen(lu.Value.Donnee, "parDeuxFa");
            var adresse = _normalisation.Analyser(nouvelle);
            if (!adresse.Valide || _m.EmailPris(adresse.Canonique!, c.Id)) return LienMort();

            DateTime maintenant = _maintenant();
            if (!_m.Mettre(c.Id, ("Email", adresse.Affichage), ("EmailCanonique", adresse.Canonique), ("EmailRessemblance", _normalisation.CleRessemblance(adresse.Canonique!)),
                    ("EmailVerifieLe", Date(maintenant)), ("EmailEnAttente", null), ("EmailChangeLe", Date(maintenant))))
                return LienMort();
            Noter(c.Id, "email_change", "", ip);

            // Ajouter une première adresse à un compte d'avant n'est pas un changement : il n'y a personne à prévenir.
            if (!string.IsNullOrEmpty(c.Email))
            {
                PoserDelai(r, c.Id, parDeuxFa, "Adresse email changée.");
                string donnee = JsonSerializer.Serialize(new { email = c.Email, canonique = c.EmailCanonique });
                Envoyer(r, c.Id, TextesEmails.AdresseChangee, c.Email, TextesEmails.PourAdresseChangee(adresse.Affichage!, maintenant,
                    CreerLien(r, c.Id, ButAnnulerEmail, "compte/annuler-email", TimeSpan.FromDays(r.LienAnnulationJours), donnee), r.LienAnnulationJours), alerte: true);
            }
            return Neutre;
        }

        /// <summary>Le lien envoyé à l'ancienne adresse : elle revient, et tout le monde est déconnecté (MA.30).</summary>
        public ResultatGeste AnnulerChangementEmail(string jeton, string ip)
        {
            var lu = _m.ConsommerJeton(Empreinte(jeton), ButAnnulerEmail, _maintenant());
            if (lu == null) return LienMort();
            long compte = lu.Value.Compte;
            string email = ApiAdmin.Texte(lu.Value.Donnee, "email");
            var adresse = _normalisation.Analyser(email);
            if (!adresse.Valide || _m.EmailPris(adresse.Canonique!, compte)) return LienMort();

            DateTime maintenant = _maintenant();
            if (!_m.Mettre(compte, ("Email", adresse.Affichage), ("EmailCanonique", adresse.Canonique), ("EmailRessemblance", _normalisation.CleRessemblance(adresse.Canonique!)),
                    ("EmailEnAttente", null), ("EmailChangeLe", Date(maintenant))))
                return LienMort();
            DeconnecterPartout(compte);
            Noter(compte, "email_annule", "", ip);
            _alerteStaff($"✉️ Changement d'adresse annulé sur le compte {compte} : connexions coupées.");
            return Neutre;
        }

        // ─── La double authentification ─────────────────────────────────────────────────────

        public ResultatGeste CommencerDeuxFa(long compte, string motDePasse)
        {
            var c = _m.ParId(compte);
            if (c == null) return Non("session", "Session expirée.");
            if (c.DeuxFa) return Non("2fa-active", "La double authentification est déjà active.");
            if (!Managers.Claves.Comprueba((motDePasse ?? "").Trim(), c.MotDePasse, out _)) return Non("mot-de-passe-faux", "Mot de passe incorrect.");

            byte[] secret = Totp.NouveauSecret();
            _m.Mettre(compte, ("TotpEnAttente", Chiffrer(secret, compte)));
            return Oui(new { secret = Base32.Encoder(secret), adresse = new Totp().UriOtpauth(secret, c.Pseudo) });
        }

        /// <summary>Le premier bon code active la 2FA et donne le code de récupération, montré une seule fois.</summary>
        public ResultatGeste ActiverDeuxFa(long compte, string code, string ip)
        {
            var r = _regles();
            var c = _m.ParId(compte);
            if (c == null) return Non("session", "Session expirée.");
            if (string.IsNullOrEmpty(c.TotpEnAttente)) return Non("2fa-pas-commencee", "Recommencez la mise en place.");

            byte[] secret = Dechiffrer(c.TotpEnAttente, compte);
            var v = new Totp(horloge: _horloge).Verifier(secret, code);
            if (!v.Valide || !v.Pas.HasValue) return Non("code", "Code incorrect.");

            string recuperation = CodeRecuperation.Generer();
            _m.Mettre(compte, ("TotpChiffre", c.TotpEnAttente), ("TotpEnAttente", null), ("TotpDernierPas", v.Pas.Value),
                ("TotpActiveLe", Date(_maintenant())), ("RecupEmpreinte", CodeRecuperation.Empreinte(recuperation, _cleCodes)));
            Noter(compte, "2fa_activee", "", ip);
            Envoyer(r, compte, TextesEmails.DeuxFa, c.Email, TextesEmails.PourDeuxFa("activée", _maintenant(), LienPasMoi(r, compte)), alerte: true);
            return Oui(new { codeRecuperation = recuperation });
        }

        public ResultatGeste DesactiverDeuxFa(long compte, string motDePasse, string code, string ip)
        {
            var r = _regles();
            var c = _m.ParId(compte);
            if (c == null) return Non("session", "Session expirée.");
            if (!c.DeuxFa) return Non("2fa-inactive", "La double authentification n'est pas active.");
            if (r.DeuxFaStaff && Roles.AlMenos(c.Role, Roles.Moderador)) return Non("2fa-staff", "Obligatoire pour le staff.");
            var refus = ActionSensible(c, motDePasse, code, out _);
            if (refus != null) return refus;

            RetirerDeuxFaDeLaBase(r, c, ip, "désactivée");
            return Neutre;
        }

        private void RetirerDeuxFaDeLaBase(ReglesComptes r, CompteLu c, string ip, string quoi)
        {
            _m.Mettre(c.Id, ("TotpChiffre", null), ("TotpEnAttente", null), ("TotpDernierPas", null), ("TotpActiveLe", null), ("RecupEmpreinte", null));
            Noter(c.Id, "2fa_retiree", quoi, ip);
            Envoyer(r, c.Id, TextesEmails.DeuxFa, c.Email, TextesEmails.PourDeuxFa(quoi, _maintenant(), LienPasMoi(r, c.Id)), alerte: true);
        }

        public ResultatGeste RegenererCodeRecuperation(long compte, string motDePasse, string code, string ip)
        {
            var r = _regles();
            var c = _m.ParId(compte);
            if (c == null) return Non("session", "Session expirée.");
            if (!c.DeuxFa) return Non("2fa-inactive", "La double authentification n'est pas active.");
            var refus = ActionSensible(c, motDePasse, code, out _);
            if (refus != null) return refus;

            string recuperation = CodeRecuperation.Generer();
            _m.Mettre(compte, ("RecupEmpreinte", CodeRecuperation.Empreinte(recuperation, _cleCodes)));
            Noter(compte, "2fa_recup_regeneree", "", ip);
            Envoyer(r, compte, TextesEmails.DeuxFa, c.Email, TextesEmails.PourDeuxFa("modifiée (nouveau code de récupération)", _maintenant(), LienPasMoi(r, compte)), alerte: true);
            return Oui(new { codeRecuperation = recuperation });
        }

        // ─── Pour le staff ──────────────────────────────────────────────────────────────────

        /// <summary>
        /// Un compte du staff, à part de son compte joueur [RF.13, S2.18] : nom, mot de passe et adresse
        /// différents, alias refusés (« +staff »), même avec des points. Il vérifie son adresse comme les autres.
        /// </summary>
        public ResultatGeste CreerCompteStaff(long joueur, string login, string motDePasse, string email, string pseudo, int role)
        {
            var r = _regles();
            var j = _m.ParId(joueur);
            if (j == null) return Non("joueur", "Ce compte joueur n'existe pas.");
            login = (login ?? "").Trim().ToLowerInvariant();
            motDePasse = (motDePasse ?? "").Trim();
            pseudo = (pseudo ?? "").Trim();
            if (!FormeLogin.IsMatch(login)) return Non("login", "Nom de compte invalide.");
            if (pseudo.Length is < 3 or > 24) return Non("pseudo", "Pseudo invalide.");
            if (!_force.Evaluer(motDePasse).Acceptable) return Non("mot-de-passe", "Le mot de passe : 6 caractères au moins.");
            if (!Roles.AlMenos(role, Roles.Moderador)) return Non("role", "Un compte staff a un rôle du staff.");
            if (login == j.Login.ToLowerInvariant()) return Non("meme-login", "Le nom doit être différent de celui du compte joueur.");
            if (Managers.Claves.Comprueba(motDePasse, j.MotDePasse, out _)) return Non("meme-mot-de-passe", "Le mot de passe doit être différent de celui du compte joueur.");

            var adresse = _normalisation.Analyser(email);
            if (!adresse.Valide) return Non("email", "Cette adresse n'est pas valide.");
            string ressemblance = _normalisation.CleRessemblance(adresse.Canonique!);
            if (j.EmailCanonique != null
                && (adresse.Canonique == j.EmailCanonique || ressemblance == _normalisation.CleRessemblance(j.EmailCanonique)))
                return Non("meme-email", "L'adresse doit être différente de celle du compte joueur, alias compris.");
            if (_m.EmailPris(adresse.Canonique!)) return Non("email-pris", "Cette adresse est déjà utilisée.");
            if (_m.ParLogin(login) != null) return Non("login-pris", "Ce nom de compte est déjà pris.");
            string canon = pseudo.ToLowerInvariant();
            if (_m.PseudoPris(canon)) return Non("pseudo-pris", "Ce pseudo est déjà pris.");

            long? id = _m.Creer(login, Managers.Claves.Cifrar(motDePasse), pseudo, canon, adresse.Affichage!, adresse.Canonique!, ressemblance,
                role, joueur, Network.Subscription.DefaultEndDate(), _maintenant());
            if (id == null) return Non("login-pris", "Ce nom de compte est déjà pris.");

            Noter(id.Value, "creation_staff", joueur.ToString(), "");
            Envoyer(r, id.Value, TextesEmails.Verification, adresse.Affichage, TextesEmails.PourVerification(pseudo,
                CreerLien(r, id.Value, ButVerification, "compte/verifier", TimeSpan.FromHours(r.LienVerificationHeures)), r.LienVerificationHeures));
            return Oui(new { bien = true, compte = id.Value });
        }

        // ─── Les garde-fous du fondateur et le départ du staff (DP-10) ──────────────────────

        /// <summary>
        /// Depuis ce PC, toujours : c'est le secours, sur place [S9.26]. Sinon ses adresses, ou un appareil
        /// de confiance. Sans adresse réglée et sans appareil connu, la toute première connexion passe.
        /// </summary>
        private bool FondateurAccepte(ReglesComptes r, CompteLu c, string ip, bool appareilConnu)
        {
            if (Locale(ip) || r.IpsFondateur.Contains(ip) || appareilConnu) return true;
            return r.IpsFondateur.Count == 0 && _m.Appareils(c.Id).Count == 0;
        }

        private static bool Locale(string? ip)
            => string.IsNullOrWhiteSpace(ip) || (System.Net.IPAddress.TryParse(ip, out var a) && System.Net.IPAddress.IsLoopback(a));

        /// <summary>
        /// Le launcher : il n'a pas d'appareil de confiance, seulement l'adresse. Sans adresse réglée, rien
        /// ne change pour lui. Vrai pour tous les autres comptes.
        /// </summary>
        public static bool IpDuFondateur(long compte, string ip)
        {
            var r = ReglagesComptes.Actuelles();
            return compte != r.CompteFondateur || r.IpsFondateur.Count == 0 || Locale(ip) || r.IpsFondateur.Contains(ip);
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<long, DateTime> _deuxFaConfirmee = new();

        /// <summary>
        /// La 2FA passée depuis assez peu de temps pour une action très grave : à la connexion, ou par un
        /// code redemandé [S2.16]. Un compte sans 2FA passe : elle est alors coupée, en développement.
        /// </summary>
        public bool DeuxFaAJour(string? jeton)
        {
            var s = Session(jeton, EspaceSession.Panel);
            if (s == null) return false;
            var c = _m.ParId(s.Compte);
            if (c == null) return false;
            if (!c.DeuxFa) return true;
            DateTime derniere = _deuxFaConfirmee.TryGetValue(s.Id, out var quand) && quand > s.CreeLe ? quand : s.CreeLe;
            return _maintenant() - derniere <= TimeSpan.FromMinutes(_regles().DeuxFaRedemandeeMinutes);
        }

        /// <summary>Le code redemandé. Les essais comptent avec ceux de la connexion : on ne devine pas un code ici non plus.</summary>
        public ResultatGeste ConfirmerDeuxFa(string? jeton, string code)
        {
            var s = Session(jeton, EspaceSession.Panel);
            if (s == null) return Non("session", "Session expirée.");
            var c = _m.ParId(s.Compte);
            if (c == null) return Non("session", "Session expirée.");
            if (!c.DeuxFa) return Neutre;

            string cleEssais = "2fa:" + c.Id;
            if (_echecs.Consulter(cleEssais, null).AttenteRestante > TimeSpan.Zero) return Non("attente", "Trop d'essais. Réessayez dans quelques minutes.");
            if (!VerifierTotp(c, (code ?? "").Trim()))
            {
                _echecs.NoterEchec(cleEssais, null);
                return Non("code", "Code faux.");
            }
            _echecs.NoterReussite(cleEssais, null);
            _deuxFaConfirmee[s.Id] = _maintenant();
            return Neutre;
        }

        /// <summary>
        /// Un email au fondateur quand une action très grave part d'un appareil inhabituel [S2.16] : une adresse
        /// hors de sa liste, et un appareil connu depuis peu. Ce PC n'alerte jamais.
        /// </summary>
        public void AlerterGesteGrave(string? jeton, string action)
        {
            var r = _regles();
            var s = Session(jeton, EspaceSession.Panel);
            if (s == null || s.Compte != r.CompteFondateur) return;
            if (Locale(s.Ip) || r.IpsFondateur.Contains(s.Ip)) return;

            var appareil = _m.Appareils(s.Compte).FirstOrDefault(x => x.Nom == s.NomAppareil);
            if (appareil != null && _maintenant() - appareil.PremierVu >= TimeSpan.FromDays(r.AppareilHabituelJours)) return;

            var c = _m.ParId(s.Compte);
            if (c == null) return;
            Envoyer(r, c.Id, TextesEmails.ActionGrave, c.Email, TextesEmails.PourActionGrave(action, _maintenant(), s.Ville, s.Pays, s.NomAppareil, LienPasMoi(r, c.Id)), alerte: true);
            Noter(c.Id, "alerte_action_grave", action, s.Ip);
        }

        /// <summary>
        /// Le départ d'un membre du staff [D8] : déconnecté partout, plus aucun appareil de confiance. Son compte
        /// staff, qui ne sert qu'à ça, se verrouille ; un compte sans compte joueur à côté reste un compte joueur.
        /// Le rôle, c'est l'API qui le retire avec le reste des droits.
        /// </summary>
        public ResultatGeste PartirDuStaff(long compte, string motif, string qui)
        {
            var c = _m.ParId(compte);
            if (c == null) return Non("compte", "Ce compte n'existe pas.");
            DeconnecterPartout(compte);
            RetirerAppareils(compte);
            if (c.CompteJoueur != null)
                _m.Mettre(compte, ("Etat", EtatCompte.Verrouille), ("EtatMotif", "Départ du staff."), ("EtatDepuis", Date(_maintenant())));
            Noter(compte, "depart_staff", motif, "");
            _alerteStaff($"🚪 Départ du staff : compte {compte}, par {qui}.");
            return Neutre;
        }

        /// <summary>Les cases du compte que le staff coche. Le geste est noté par l'API, ici on ne fait que l'écrire.</summary>
        internal static readonly Dictionary<string, string> CasesStaff = new(StringComparer.Ordinal)
        {
            ["multicompte"] = "MulticompteAutorise",
            ["vpn"] = "VpnAutorise",
            ["code_chaque_ip"] = "CodeChaqueIp",
            ["compte_test"] = "CompteTest",
            ["exception_email"] = "ExceptionEmail",
        };

        public ResultatGeste ChangerCase(long compte, string nom, bool valeur)
        {
            if (!CasesStaff.TryGetValue(nom ?? "", out string? colonne)) return Non("case", "Cette case n'existe pas.");
            if (_m.ParId(compte) == null) return Non("compte", "Ce compte n'existe pas.");
            if (!_m.Mettre(compte, (colonne, valeur ? 1 : 0))) return Non("email-pris", "Cette adresse est déjà utilisée par un autre compte.");
            Noter(compte, "case", $"{nom}={valeur}", "");
            return Neutre;
        }

        public ResultatGeste ChangerFoyer(long compte, long foyer)
        {
            if (_m.ParId(compte) == null) return Non("compte", "Ce compte n'existe pas.");
            _m.Mettre(compte, ("Foyer", foyer > 0 ? foyer : null));
            Noter(compte, "foyer", foyer.ToString(), "");
            return Neutre;
        }

        /// <summary>Le gel du compte [S7.35] : il entre, lit le motif, mais ne parle ni n'échange ni ne vend.</summary>
        public ResultatGeste Geler(long compte, string motif, long minutes, string qui)
        {
            if (_m.ParId(compte) == null) return Non("compte", "Ce compte n'existe pas.");
            if (string.IsNullOrWhiteSpace(motif)) return Non("motif", "Le motif est obligatoire : le joueur le lira.");
            _restrictions.Poser(compte, GenreRestriction.CompteGele, minutes > 0 ? TimeSpan.FromMinutes(minutes) : null, motif.Trim(), qui);
            Noter(compte, "gele", minutes.ToString(), "");
            return Neutre;
        }

        public ResultatGeste Degeler(long compte, string qui)
        {
            int levees = _restrictions.Lever(compte, GenreRestriction.CompteGele, qui, saufIA: true);
            if (levees > 0) Noter(compte, "degele", "", "");
            return Oui(new { bien = true, levees });
        }

        /// <summary>Téléphone perdu sans code : le staff la retire, après vérification [S1.9]. Noté, et le Discord du staff prévenu.</summary>
        public ResultatGeste RetirerDeuxFa(long compte, string motif, string qui)
        {
            var r = _regles();
            var c = _m.ParId(compte);
            if (c == null) return Non("compte", "Ce compte n'existe pas.");
            if (!c.DeuxFa) return Non("2fa-inactive", "La double authentification n'est pas active.");
            if (string.IsNullOrWhiteSpace(motif)) return Non("motif", "Le motif est obligatoire.");
            RetirerDeuxFaDeLaBase(r, c, "", "retirée par le staff");
            DeconnecterPartout(compte);
            _alerteStaff($"🔑 Double authentification retirée du compte {compte} par {qui}.");
            return Neutre;
        }

        /// <summary>La fiche du compte pour le staff. Lui voit l'IP complète, que le joueur ne voit jamais.</summary>
        public object Fiche(long compte, int combien = 50)
        {
            var c = _m.ParId(compte);
            if (c == null) return new { };
            return new
            {
                id = c.Id,
                login = c.Login,
                pseudo = c.Pseudo,
                role = c.Role,
                email = c.Email,
                etat = c.Etat,
                etatMotif = c.EtatMotif,
                deuxFa = c.DeuxFa,
                badgeTest = c.CompteTest,
                cases = new { multicompte = c.Multicompte, vpn = c.Vpn, codeChaqueIp = c.CodeChaqueIp, compteTest = c.CompteTest, exceptionEmail = c.ExceptionEmail, indiceIpMobile = c.IndiceIpMobile },
                compteJoueur = c.CompteJoueur,
                foyer = c.Foyer,
                creeLe = c.CreeLe,
                derniereConnexion = c.DerniereConnexion,
                restrictions = _restrictions.Actives(compte),
                appareils = _m.Appareils(compte),
                connexions = _m.Connexions(compte, combien),
                evenements = _m.Evenements(compte, combien),
                credit = Credits.Sources[0].Texte,
            };
        }

        public bool Existe(long compte) => _m.ParId(compte) != null;
    }
}
