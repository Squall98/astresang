using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Web;
using Astresang.Launcher.Ecrans;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Astresang.Launcher.UI.Compte;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Server.Network;
using Astresang.Tests.Admin;
using Astresang.Tests.Launcher;
using Xunit;

namespace Astresang.Tests.Comptes
{
    /// <summary>
    /// Le launcher (étape DL-10) contre le vrai serveur, de bout en bout, par les vraies portes HTTP : le vrai
    /// <see cref="ControleurLanceur"/> et son <see cref="TransportHttp"/> parlent au vrai HAAPI (<c>/api/lanceur/…</c>) ;
    /// le « navigateur » de « Se connecter avec le site » parle à la vraie API du site (<c>/site/v1/launcher/autoriser</c>)
    /// puis suit le renvoi vers l'écoute du launcher sur 127.0.0.1.
    /// <list type="number">
    /// <item>les cinq façons d'entrer : mot de passe + code e-mail (nouveau PC), mot de passe seul (PC connu), compte
    /// mémorisé au redémarrage du launcher, double vérification (2FA), « Se connecter avec le site » ; chacune finit
    /// par un ticket que le Zaap accepte (ce que fait le jeu à son premier <c>connect</c>) ;</item>
    /// <item>un mot de passe changé sur le site sort le jeu (A7, côté serveur) et le launcher oublie ce compte.</item>
    /// </list>
    /// Ce qui ne se voit qu'à l'écran (le vrai jeu ouvert) : ligne DL-10 de <c>developpement\ESSAIS-BETA.md</c>.
    /// </summary>
    [Collection("Secrets")]
    public sealed class LanceurDeBoutEnBoutTests : IDisposable
    {
        private const string Cle = "cle-de-service-du-test-dl10";
        private const string Mdp = "mot de passe sur";

        private readonly Banc _b = new();
        private readonly ServiceComptes? _avant = ServiceComptes.Actuel;
        private readonly int _portHaapi = PortLibre();
        private readonly EcouteurAdmin _api;
        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
        private readonly PreferencesEnMemoire _profil = new();   // le profil Windows du joueur (lanzador.cfg)

        public LanceurDeBoutEnBoutTests()
        {
            ServiceComptes.Actuel = _b.Service;
            HaapiServer.Start(_portHaapi);
            _api = new EcouteurAdmin(PortLibre(), new ApiAdmin(() => Cle, new ComptesFaux(), new ActionsFausses(), () => _b.Service));
            _api.Demarrer();
        }

        public void Dispose()
        {
            HaapiServer.Stop();
            _api.Arreter();
            _http.Dispose();
            ServiceComptes.Actuel = _avant;
            for (long id = 1; id <= 10; id++) ClientLaunchRegistry.RemoveByAccount(id);
            _b.Dispose();
        }

        private static int PortLibre()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        /// <summary>Un launcher qui démarre sur ce PC (même profil à chaque fois : comme le vrai, redémarré).</summary>
        private (ControleurLanceur C, ClientLanceur Client, SessionLanceur Session) Launcher(FauxNavigateur? navigateur = null)
        {
            var r = ReglagesLanceur.Actuels;
            var client = new ClientLanceur(new TransportHttp { Base = $"http://127.0.0.1:{_portHaapi}" }, r);
            var session = new SessionLanceur(_profil);
            var chercheur = new ChercheurClient(_profil, r, () => "");
            var c = new ControleurLanceur(client, session, chercheur, () => new ChaineLancement(), TextesLanceur.Actuels, r, a => a(),
                new ComptesMemorises(_profil, r), navigateur ?? new FauxNavigateur(), () => null);
            return (c, client, session);
        }

        /// <summary>« Jouer », côté serveur : un ticket de 60 s, que le Zaap accepte une fois (le premier <c>connect</c> du jeu).</summary>
        private static async Task<string> EntrerEnJeu(ClientLanceur client, SessionLanceur session, string jeton)
        {
            var t = await client.Ticket(jeton, session.Appareil, "fr");
            Assert.True(t.Ok, t.Motif);
            Assert.True(ClientLaunchRegistry.TryConnect((int)t.Nombre("instancia"), t.Texte("hash"), out string sessionDeJeu), "le Zaap refuse le ticket");
            return sessionDeJeu;
        }

        private string JetonEnCours(ControleurLanceur c) => c.ComptesSurCePc.First(x => x.Id == c.Compte!.Id).Jeton;

        // ─── Les cinq façons d'entrer ───────────────────────────────────────────────────────

        [Fact]
        public async Task Cinq_facons_d_entrer_puis_mot_de_passe_change_le_jeu_sort_et_le_compte_est_oublie()
        {
            long lina = _b.Actif();
            long mira = _b.Actif("mira", "mira@example.com", Mdp);
            long sora = _b.Actif("sora", "sora@example.com", Mdp);
            var (secretMira, _) = _b.DeuxFa(mira, Mdp);

            // 1. Mot de passe sur un PC nouveau : le code de 6 chiffres parti par e-mail, tapé dans le launcher.
            var (c, client, session) = Launcher();
            await c.SonderServeur();
            Assert.True(c.ServeurEnLigne);
            await c.SeConnecter("lina", Mdp, rester: true);
            Assert.Equal(EcranId.Code, c.Ecran);
            Assert.Equal("nouveau-pc", c.RaisonDefi);
            await c.ValiderCode(Banc.CodeDe(_b.Email(lina, TextesEmails.CodeConnexion)));
            Assert.Equal(lina, c.Compte!.Id);
            Assert.Equal(EcranId.Jouer, c.Ecran);
            await EntrerEnJeu(client, session, JetonEnCours(c));
            Assert.Equal(200, (await client.Fin(JetonEnCours(c), session.Appareil)).Http);

            // 2. Mot de passe seul : ce PC est maintenant de confiance, plus de code.
            await c.SeDeconnecter();
            Assert.Empty(c.ComptesSurCePc);
            await c.SeConnecter("lina", Mdp, rester: true);
            Assert.Equal(lina, c.Compte!.Id);
            Assert.Equal("", c.Defi);
            await EntrerEnJeu(client, session, JetonEnCours(c));
            await client.Fin(JetonEnCours(c), session.Appareil);
            c.Dispose();

            // 3. Compte mémorisé : le launcher redémarre et reprend tout seul, sans rien taper (jeton DPAPI, lié à ce PC).
            (c, client, session) = Launcher();
            Assert.Equal(EcranId.Accueil, c.Ecran);
            await c.Reprendre();
            Assert.Equal(lina, c.Compte!.Id);
            Assert.Single(c.ComptesSurCePc);
            await EntrerEnJeu(client, session, JetonEnCours(c));
            await client.Fin(JetonEnCours(c), session.Appareil);

            // 4. Double vérification : le code de l'application, tapé dans le launcher.
            await c.SeConnecter("mira", Mdp, rester: true);
            Assert.Equal(EcranId.Code, c.Ecran);
            Assert.Equal("2fa", c.RaisonDefi);
            await c.ValiderCode(_b.CodeTotp(mira, secretMira));
            Assert.Equal(mira, c.Compte!.Id);
            await EntrerEnJeu(client, session, JetonEnCours(c));
            await client.Fin(JetonEnCours(c), session.Appareil);

            // 5. « Se connecter avec le site » : tout se tape sur le site, le launcher se connecte seul (RF.17, S8.9).
            var site = new FauxNavigateur();
            site.Quand = adresse => { _ = Task.Run(() => LeJoueurSurLeSite(adresse, sora)); return true; };
            c.Dispose();
            (c, client, session) = Launcher(site);
            await c.SeConnecterAvecLeSite();
            Assert.True(c.Compte != null, c.Message);
            Assert.Equal(sora, c.Compte!.Id);
            Assert.False(c.AttenteSite);
            Assert.Contains("/compte/launcher?demande=", Assert.Single(site.Ouvertes));
            await EntrerEnJeu(client, session, JetonEnCours(c));
            await client.Fin(JetonEnCours(c), session.Appareil);

            // Trois comptes gardés sur ce PC, le dernier en tête ; un clic suffit pour revenir sur un autre.
            Assert.Equal(new[] { sora, mira, lina }, c.ComptesSurCePc.Select(x => x.Id));
            await c.EntrerAvec(lina);
            Assert.Equal(lina, c.Compte!.Id);

            // ─── Mot de passe changé sur le site : le jeu sort, le launcher oublie ce compte (A7) ───
            string jetonLina = JetonEnCours(c);
            await EntrerEnJeu(client, session, jetonLina);
            Assert.True(_b.Service.ChangerMotDePasse(lina, 0, Mdp, "un tout nouveau mot de passe", "", "127.0.0.1").Ok);
            Assert.Contains(lina, _b.Deconnectes);                                   // le serveur sort le jeu
            Assert.Equal("session", (await client.Ticket(jetonLina, session.Appareil, "fr")).Motif);
            await c.EntrerAvec(lina);
            Assert.Null(c.Compte);
            Assert.Equal(EcranId.Connexion, c.Ecran);
            Assert.Equal(new[] { sora, mira }, c.ComptesSurCePc.Select(x => x.Id));  // lina oubliée, les autres restent
            c.Dispose();
        }

        /// <summary>Ce que fait le joueur dans son navigateur : il se connecte au site, le site autorise, le navigateur suit le renvoi.</summary>
        private async Task LeJoueurSurLeSite(string adresse, long compte)
        {
            string demande = HttpUtility.ParseQueryString(new Uri(adresse).Query)["demande"]!;
            string sessionSite = _b.Entrer(compte, "sora", Mdp, new ClientCompte("127.0.0.1", "navigateur-dl10", "Windows · Chrome"), reste: true);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_api.Port}{RoutesSite.Prefixe}launcher/autoriser");
            req.Headers.Add(ApiAdmin.EnTeteCle, Cle);
            req.Headers.Add(RoutesSite.EnTeteSession, sessionSite);
            req.Headers.Add(RoutesSite.EnTeteIp, "127.0.0.1");
            req.Content = new StringContent(JsonSerializer.Serialize(new { demande, code2fa = "" }), Encoding.UTF8, "application/json");
            using var rep = await _http.SendAsync(req);
            using var doc = JsonDocument.Parse(await rep.Content.ReadAsStringAsync());
            string retour = doc.RootElement.GetProperty("retour").GetString()!;
            using var page = await _http.GetAsync(retour);
            Assert.Contains(TextesLanceur.Actuels.T("site.pageTitre"), await page.Content.ReadAsStringAsync());
        }
    }
}
