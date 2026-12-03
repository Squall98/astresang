using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Security
{
    /// <summary>Ouvre une adresse dans le navigateur du joueur (remplaçable dans les tests).</summary>
    public interface INavigateur
    {
        /// <returns>Faux si rien n'a pu s'ouvrir.</returns>
        bool Ouvrir(string adresse);
    }

    /// <summary>Le navigateur par défaut de Windows.</summary>
    public sealed class NavigateurSysteme : INavigateur
    {
        public bool Ouvrir(string adresse)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = adresse, UseShellExecute = true });
                return true;
            }
            catch (Exception ex)
            {
                Program.LogDebug(Socle.TextesLanceur.Actuels.Journal("navigateurAbsent", ex.Message));
                return false;
            }
        }
    }

    /// <summary>
    /// « Se connecter avec le site » (étape DL-10 ; contrat DP-15 : <c>Astresang\docs\api-launcher.md</c> § 2 ; RF.17, S8.9).
    /// Le modèle des applications de bureau (RFC 8252) avec PKCE (RFC 7636), sur les routes du serveur et non plus sur
    /// un fournisseur OAuth (l'ancien <see cref="OAuthFlow"/>, gardé pour l'ancienne fenêtre) :
    /// <list type="number">
    /// <item>un petit serveur HTTP sur <c>127.0.0.1</c> (jamais <c>localhost</c>), port libre ; un vérificateur et un
    /// <c>etat</c> tirés par le générateur sûr, gardés en mémoire ;</item>
    /// <item><c>POST site/demande</c> avec le défi (SHA-256 du vérificateur) ;</item>
    /// <item>le navigateur s'ouvre sur l'adresse rendue : mot de passe, code « nouveau PC » et 2FA se tapent sur le site
    /// seulement ;</item>
    /// <item>le site renvoie le navigateur vers <c>http://127.0.0.1:&lt;port&gt;/astresang?code=…&amp;etat=…</c> : on
    /// vérifie <c>etat</c>, on répond une petite page, on ferme l'écoute ;</item>
    /// <item><c>POST site/echanger</c> avec le code et le vérificateur : la même réponse qu'une connexion.</item>
    /// </list>
    /// Aucune fenêtre de confirmation, aucun protocole inscrit dans Windows. Ne prend aucune place dans la file
    /// d'attente du serveur : seul « Jouer » (<c>ticket</c>) en prend une (DP-46).
    /// </summary>
    public sealed class ConnexionParLeSite
    {
        /// <summary>Motifs propres au launcher (jamais renvoyés par le serveur).</summary>
        public const string MotifNavigateur = "navigateur";
        public const string MotifDelaiSite = "delai-site";
        public const string MotifAnnule = "site-annule";
        public const string MotifRetourSite = "retour-site";

        private readonly ClientLanceur _client;
        private readonly INavigateur _navigateur;
        private readonly ReglagesLanceur _r;
        private readonly TextesLanceur _t;

        public ConnexionParLeSite(ClientLanceur client, INavigateur? navigateur = null, ReglagesLanceur? reglages = null, TextesLanceur? textes = null)
        {
            _client = client;
            _navigateur = navigateur ?? new NavigateurSysteme();
            _r = reglages ?? ReglagesLanceur.Actuels;
            _t = textes ?? TextesLanceur.Actuels;
        }

        /// <summary>Le chemin attendu du renvoi (<c>/astresang</c>, réglage <c>site.chemin_retour</c>).</summary>
        public string CheminRetour => "/" + _r.Texte("site.chemin_retour", "astresang").Trim('/');

        /// <summary>Le temps laissé au joueur sur le site (réglage <c>site.attente_minutes</c>, 10 : la vie de la demande).</summary>
        public TimeSpan Attente => TimeSpan.FromMinutes(Math.Max(1, _r.Nombre("site.attente_minutes", 10)));

        /// <summary>Appelé quand le navigateur s'est ouvert (l'écran dit alors « Termine la connexion sur le site »).</summary>
        public event Action? NavigateurOuvert;

        /// <summary>Tout le parcours ; rend la réponse de <c>site/echanger</c> (ou un refus, motif compris).</summary>
        public async Task<ReponseLanceur> Connecter(string appareil, string nomAppareil, CancellationToken annuler = default)
        {
            string verificateur = Base64Url(RandomNumberGenerator.GetBytes(32));                 // 43 caractères
            string etat = Base64Url(RandomNumberGenerator.GetBytes(24));                         // 32 caractères [A-Za-z0-9_-]
            string defi = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verificateur)));     // 43 caractères

            using var ecoute = Ouvrir(out int port);
            if (ecoute == null) return Refus(MotifNavigateur);

            var demande = await _client.SiteDemande(appareil, nomAppareil, port, etat, defi, annuler).ConfigureAwait(false);
            if (!demande.Ok) return demande;

            string adresse = demande.Texte("adresse");
            if (!AdresseSure(adresse)) return Refus(ContratLanceur.MotifReponse);
            if (!_navigateur.Ouvrir(adresse)) return Refus(MotifNavigateur);
            NavigateurOuvert?.Invoke();

            int vie = (int)demande.Nombre("expireDans");
            TimeSpan delai = vie > 0 ? TimeSpan.FromSeconds(Math.Min(vie, Attente.TotalSeconds)) : Attente;
            string? code = await AttendreLeRetour(ecoute, etat, delai, annuler).ConfigureAwait(false);
            if (code == null) return Refus(annuler.IsCancellationRequested ? MotifAnnule : MotifDelaiSite);
            if (code.Length == 0) return Refus(MotifRetourSite);

            return await _client.SiteEchanger(code, verificateur, appareil, annuler).ConfigureAwait(false);
        }

        private static ReponseLanceur Refus(string motif) => new() { Arrivee = true, Http = 0, Motif = motif };

        /// <summary>Seulement une adresse web (pas un fichier ni un programme du PC).</summary>
        private static bool AdresseSure(string adresse)
            => Uri.TryCreate(adresse, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);

        private HttpListener? Ouvrir(out int port)
        {
            // Deux essais : le port libre trouvé peut être pris entre-temps par un autre programme.
            for (int essai = 0; essai < 2; essai++)
            {
                port = PortLibre();
                var l = new HttpListener();
                l.Prefixes.Add($"http://127.0.0.1:{port}{CheminRetour}/");
                try { l.Start(); return l; }
                catch (HttpListenerException ex)
                {
                    Program.LogDebug(Socle.TextesLanceur.Actuels.Journal("retourSiteErreur", port, ex.Message));
                    l.Close();
                }
            }
            port = 0;
            return null;
        }

        private static int PortLibre()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        /// <summary>Le code renvoyé par le site ; vide : le site a dit non ; null : délai passé ou annulé.</summary>
        private async Task<string?> AttendreLeRetour(HttpListener ecoute, string etat, TimeSpan delai, CancellationToken annuler)
        {
            using var limite = CancellationTokenSource.CreateLinkedTokenSource(annuler);
            limite.CancelAfter(delai);
            using var arret = limite.Token.Register(() => { try { ecoute.Stop(); } catch (ObjectDisposedException) { } });
            while (!limite.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await ecoute.GetContextAsync().ConfigureAwait(false); }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return null;
                }

                var q = ctx.Request.QueryString;
                string? code = q["code"];
                string? recu = q["etat"];
                string chemin = ctx.Request.Url?.AbsolutePath.TrimEnd('/') ?? "";

                // L'icône du site, une autre page : ce n'est pas le retour attendu.
                if (!string.Equals(chemin, CheminRetour, StringComparison.Ordinal) || (code == null && q["erreur"] == null))
                {
                    Repondre(ctx, 404, "");
                    continue;
                }
                // L'etat lie ce retour à CETTE demande : une autre page du navigateur ne peut pas glisser son code.
                if (!PareilSansFuite(recu, etat))
                {
                    Repondre(ctx, 400, Page("site.pageRefusTitre", "site.pageRefusTexte"));
                    continue;
                }
                if (string.IsNullOrEmpty(code))
                {
                    Repondre(ctx, 400, Page("site.pageRefusTitre", "site.pageRefusTexte"));
                    return "";
                }
                Repondre(ctx, 200, Page("site.pageTitre", "site.pageTexte"));
                return code;
            }
            return null;
        }

        private string Page(string cleTitre, string cleTexte)
        {
            string titre = WebUtility.HtmlEncode(_t.T(cleTitre));
            string texte = WebUtility.HtmlEncode(_t.T(cleTexte));
            string fond = WebUtility.HtmlEncode(_r.Couleur("ombre", "#0A0303"));
            string or = WebUtility.HtmlEncode(_r.Couleur("or", "#FFB347"));
            string clair = WebUtility.HtmlEncode(_r.Couleur("texte", "#F1E6DE"));
            return "<!doctype html><html lang=\"" + WebUtility.HtmlEncode(_t.Langue) + "\"><meta charset=\"utf-8\"><title>" + titre + "</title>" +
                   $"<body style=\"background:{fond};color:{clair};font:16px/1.6 system-ui,sans-serif;display:flex;flex-direction:column;" +
                   "align-items:center;justify-content:center;height:100vh;margin:0\">" +
                   $"<h1 style=\"color:{or};font-size:24px;margin:0 0 8px\">{titre}</h1><p style=\"margin:0\">{texte}</p></body></html>";
        }

        private static void Repondre(HttpListenerContext ctx, int code, string html)
        {
            try
            {
                byte[] octets = Encoding.UTF8.GetBytes(html);
                ctx.Response.StatusCode = code;
                ctx.Response.ContentType = "text/html; charset=utf-8";
                ctx.Response.Headers["Cache-Control"] = "no-store";
                ctx.Response.ContentLength64 = octets.Length;
                ctx.Response.OutputStream.Write(octets, 0, octets.Length);
                ctx.Response.Close();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { }
        }

        private static bool PareilSansFuite(string? a, string b)
            => a != null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));

        internal static string Base64Url(byte[] octets) => Convert.ToBase64String(octets).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
