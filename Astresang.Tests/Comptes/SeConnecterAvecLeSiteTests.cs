using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Web;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Server.Network;
using Astresang.Tests.Admin;
using Xunit;

namespace Astresang.Tests.Comptes
{
    /// <summary>
    /// « Se connecter avec le site » de bout en bout, par les vraies portes HTTP (étape DP-38, reprise de DP-15
    /// qui ne l'avait essayé qu'avec un navigateur sans fenêtre) :
    /// <list type="number">
    /// <item>le launcher parle au HAAPI (<c>/api/lanceur/…</c>, vrai <see cref="HaapiServer"/>) ;</item>
    /// <item>le site parle à l'API du serveur (<c>/site/v1/launcher/autoriser</c>, vrai <see cref="EcouteurAdmin"/>, clé de service) ;</item>
    /// <item>le « navigateur » suit le renvoi vers le petit serveur du launcher, un vrai écouteur sur 127.0.0.1 ;</item>
    /// <item>le launcher échange le code (PKCE), garde un jeton de 30 jours repoussés à chaque usage, demande un
    /// ticket de 60 s ; un ticket périmé est refusé et le compte libéré.</item>
    /// </list>
    /// Le temps des comptes est celui du banc ; celui des tickets, une horloge propre à ce test
    /// (<see cref="ClientLaunchRegistry.HorlogeDeTest"/>), sans gêner les autres tests.
    /// </summary>
    [Collection("Secrets")]
    public sealed class SeConnecterAvecLeSiteTests : IDisposable
    {
        private const string Cle = "cle-de-service-du-test-dp38";
        private const string Mdp = "mot de passe sur";
        private const string Appareil = "pc-du-joueur-dp38";

        private readonly Banc _b = new();
        private readonly ServiceComptes? _avant = ServiceComptes.Actuel;
        private readonly int _portHaapi = PortLibre();
        private readonly EcouteurAdmin _api;
        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

        public SeConnecterAvecLeSiteTests()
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

        // ─── Les trois portes ───────────────────────────────────────────────────────────────

        /// <summary>Le launcher, au HAAPI.</summary>
        private async Task<(int Code, JsonElement Corps)> Lanceur(string route, object? corps = null)
        {
            string url = $"http://127.0.0.1:{_portHaapi}{LauncherApi.Prefixe}{route}";
            using var rep = corps == null
                ? await _http.GetAsync(url)
                : await _http.PostAsync(url, new StringContent(JsonSerializer.Serialize(corps), Encoding.UTF8, "application/json"));
            string texte = await rep.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(texte);
            return ((int)rep.StatusCode, doc.RootElement.Clone());
        }

        /// <summary>Le site, à l'API du serveur, avec la session du joueur et son IP.</summary>
        private async Task<(int Code, JsonElement Corps)> Site(string route, string session, string ipJoueur, object corps)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_api.Port}{RoutesSite.Prefixe}{route}");
            req.Headers.Add(ApiAdmin.EnTeteCle, Cle);
            req.Headers.Add(RoutesSite.EnTeteSession, session);
            req.Headers.Add(RoutesSite.EnTeteIp, ipJoueur);
            req.Content = new StringContent(JsonSerializer.Serialize(corps), Encoding.UTF8, "application/json");
            using var rep = await _http.SendAsync(req);
            string texte = await rep.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(texte);
            return ((int)rep.StatusCode, doc.RootElement.Clone());
        }

        /// <summary>
        /// Le petit serveur du launcher sur 127.0.0.1 (RFC 8252) : il attend UN renvoi du navigateur, répond
        /// une page, et rend ce qu'il a reçu.
        /// </summary>
        private sealed class EcouteLauncher : IDisposable
        {
            private readonly HttpListener _l = new();
            public readonly int Port = PortLibre();
            private readonly Task<Dictionary<string, string>> _recu;

            public EcouteLauncher()
            {
                _l.Prefixes.Add($"http://127.0.0.1:{Port}/astresang/");
                _l.Start();
                _recu = Task.Run(async () =>
                {
                    var ctx = await _l.GetContextAsync();
                    var q = HttpUtility.ParseQueryString(ctx.Request.Url!.Query);
                    var d = new Dictionary<string, string> { ["chemin"] = ctx.Request.Url.AbsolutePath, ["ip"] = ctx.Request.RemoteEndPoint.Address.ToString() };
                    foreach (string? k in q.AllKeys) if (k != null) d[k] = q[k] ?? "";
                    byte[] page = Encoding.UTF8.GetBytes("<p>Le launcher est connecté, vous pouvez fermer cet onglet.</p>");
                    ctx.Response.ContentType = "text/html; charset=utf-8";
                    ctx.Response.ContentLength64 = page.Length;
                    await ctx.Response.OutputStream.WriteAsync(page);
                    ctx.Response.Close();
                    return d;
                });
            }

            public async Task<Dictionary<string, string>> Recu()
            {
                var fini = await Task.WhenAny(_recu, Task.Delay(TimeSpan.FromSeconds(20)));
                Assert.True(fini == _recu, "le launcher n'a rien reçu du navigateur");
                return await _recu;
            }

            public void Dispose() { try { _l.Stop(); _l.Close(); } catch (Exception) { } }
        }

        private string EntrerSurLeSite(long compte, string ip)
            => _b.Entrer(compte, client: new ClientCompte(ip, "navigateur-dp38", "Windows · Chrome"), reste: true);

        // ─── Le parcours ────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Par_le_site_de_bout_en_bout_jeton_30_jours_et_ticket_de_60_s()
        {
            long id = _b.Actif();
            var (verificateur, defi) = LauncherTests.Pkce();
            string etat = "etat-dp38-" + Guid.NewGuid().ToString("N");

            // 0. Le launcher lit l'état du serveur.
            var (code, c) = await Lanceur("etat");
            Assert.Equal(200, code);
            Assert.True(c.GetProperty("comptes").GetBoolean());
            Assert.Equal(60, c.GetProperty("ticketSecondes").GetInt32());

            // 1. Le launcher ouvre son écoute sur 127.0.0.1 et demande au serveur.
            using var ecoute = new EcouteLauncher();
            (code, c) = await Lanceur("site/demande", new { appareil = Appareil, nomAppareil = "Windows · Launcher", port = ecoute.Port, etat, defi });
            Assert.Equal(200, code);
            string demande = c.GetProperty("demande").GetString()!;
            Assert.EndsWith("/compte/launcher?demande=" + demande, c.GetProperty("adresse").GetString());
            Assert.Equal(600, c.GetProperty("expireDans").GetInt32());

            // 2. Le joueur se connecte sur le site (sur le même PC), puis le site autorise la demande.
            string session = EntrerSurLeSite(id, "127.0.0.1");
            (code, c) = await Site("launcher/autoriser", session, "127.0.0.1", new { demande, code2fa = "" });
            Assert.Equal(200, code);
            Assert.Equal("ok", c.GetProperty("etat").GetString());
            string retour = c.GetProperty("retour").GetString()!;
            Assert.StartsWith($"http://127.0.0.1:{ecoute.Port}/astresang?code=", retour);

            // 3. Le navigateur suit le renvoi : le launcher reçoit le code et SON etat.
            using (var page = await _http.GetAsync(retour))
            {
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                Assert.Contains("Le launcher est connecté", await page.Content.ReadAsStringAsync());
            }
            var recu = await ecoute.Recu();
            Assert.Equal("/astresang", recu["chemin"]);
            Assert.Equal(etat, recu["etat"]);
            Assert.Equal("127.0.0.1", recu["ip"]);
            string codeSite = recu["code"];

            // 4. L'échange (PKCE) : le code reçu et le vérificateur que seul le launcher connaît.
            (code, c) = await Lanceur("site/echanger", new { code = codeSite, verificateur, appareil = Appareil });
            Assert.Equal(200, code);
            Assert.Equal("ok", c.GetProperty("etat").GetString());
            string jeton = c.GetProperty("jeton").GetString()!;
            Assert.True(c.GetProperty("memoriser").GetBoolean());
            Assert.Equal(id, c.GetProperty("compte").GetProperty("id").GetInt64());
            // Une seule fois.
            (code, c) = await Lanceur("site/echanger", new { code = codeSite, verificateur, appareil = Appareil });
            Assert.Equal(410, code);
            Assert.Equal("code-site", c.GetProperty("code").GetString());

            // 5. Le jeton : 30 jours, liés à ce PC.
            var s = _b.Service.SessionLauncher(jeton, Appareil)!;
            Assert.Equal(_b.Maintenant.AddDays(30), s.ExpireLe);
            Assert.Equal(401, (await Lanceur("reprendre", new { jeton, appareil = "un-autre-pc" })).Code);

            // 29 jours plus tard : toujours bon, et les 30 jours repartent de là.
            _b.Maintenant = _b.Maintenant.AddDays(29);
            Assert.Equal(200, (await Lanceur("reprendre", new { jeton, appareil = Appareil })).Code);
            Assert.Equal(_b.Maintenant.AddDays(30), _b.Service.SessionLauncher(jeton, Appareil)!.ExpireLe);

            // 6. Le ticket : 60 s, une seule fois.
            (code, c) = await Lanceur("ticket", new { jeton, appareil = Appareil, idioma = "fr" });
            Assert.Equal(200, code);
            Assert.Equal(60, c.GetProperty("expireDans").GetInt32());
            int instance = c.GetProperty("instancia").GetInt32();
            string hash = c.GetProperty("hash").GetString()!;

            // 61 s plus tard (horloge des tickets, propre à ce test) : refusé, et le compte libéré.
            ClientLaunchRegistry.HorlogeDeTest.Value = () => DateTime.UtcNow.AddSeconds(61);
            try
            {
                Assert.False(ClientLaunchRegistry.TryConnect(instance, hash, out _));
                Assert.False(ClientLaunchRegistry.IsActive(id));
            }
            finally { ClientLaunchRegistry.HorlogeDeTest.Value = null; }

            // Un nouveau ticket marche aussitôt, une fois ; le même hash ne sert pas deux fois.
            (code, c) = await Lanceur("ticket", new { jeton, appareil = Appareil });
            Assert.Equal(200, code);
            int instance2 = c.GetProperty("instancia").GetInt32();
            string hash2 = c.GetProperty("hash").GetString()!;
            Assert.False(ClientLaunchRegistry.TryConnect(instance2, hash, out _));      // l'ancien hash : rien
            Assert.True(ClientLaunchRegistry.TryConnect(instance2, hash2, out _));
            Assert.False(ClientLaunchRegistry.TryConnect(instance2, hash2, out _));
            Assert.Equal(200, (await Lanceur("fin", new { jeton, appareil = Appareil })).Code);

            // 7. Trente jours sans le lancer : le jeton est mort, il faut se reconnecter.
            _b.Maintenant = _b.Maintenant.AddDays(30).AddMinutes(1);
            (code, c) = await Lanceur("reprendre", new { jeton, appareil = Appareil });
            Assert.Equal(401, code);
            Assert.Equal("session", c.GetProperty("code").GetString());
            Assert.Equal("Reconnectez-vous.", c.GetProperty("message").GetString());
        }

        [Fact]
        public async Task Par_le_site_un_lien_ouvert_depuis_une_autre_adresse_est_refuse()
        {
            long id = _b.Actif();
            var (_, defi) = LauncherTests.Pkce();
            using var ecoute = new EcouteLauncher();
            var (code, c) = await Lanceur("site/demande", new { appareil = Appareil, nomAppareil = "Launcher", port = ecoute.Port, etat = "etat-dp38-autre-adresse-01", defi });
            Assert.Equal(200, code);
            string demande = c.GetProperty("demande").GetString()!;

            // Le lien envoyé à quelqu'un d'autre : son navigateur n'est pas sur le PC du launcher.
            string ailleurs = "198.51.100.23";
            string session = EntrerSurLeSite(id, ailleurs);
            (code, c) = await Site("launcher/autoriser", session, ailleurs, new { demande, code2fa = "" });
            Assert.Equal(403, code);
            Assert.Equal("autre-pc", c.GetProperty("code").GetString());
        }

        [Fact]
        public async Task Trop_d_essais_au_launcher_attente_en_francais_avec_la_duree()
        {
            _b.Actif();
            int code = 0;
            JsonElement c = default;
            for (int i = 0; i < 10 && code != 429; i++)
                (code, c) = await Lanceur("connexion", new { identifiant = "lina", motDePasse = "faux " + i, appareil = Appareil });
            Assert.Equal(429, code);
            Assert.Equal("attente", c.GetProperty("code").GetString());
            Assert.StartsWith("Trop d'essais. Réessayez dans ", c.GetProperty("message").GetString());
            Assert.InRange(c.GetProperty("attenteSecondes").GetInt32(), 1, 30 * 60);
        }

        [Fact]
        public async Task L_etat_dit_si_les_boutons_d_administration_sont_ouverts()
        {
            var avant = ControlApi.EnProduccion;
            try
            {
                ControlApi.EnProduccion = () => false;
                var (_, c) = await Lanceur("etat");
                Assert.False(c.GetProperty("production").GetBoolean());
                Assert.True(c.GetProperty("administration").GetBoolean());

                ControlApi.EnProduccion = () => true;
                (_, c) = await Lanceur("etat");
                Assert.True(c.GetProperty("production").GetBoolean());
                Assert.False(c.GetProperty("administration").GetBoolean());
                // Le contrat d'avant ne bouge pas.
                foreach (string champ in new[] { "version", "comptes", "ancienChemin", "ticketSecondes" })
                    Assert.True(c.TryGetProperty(champ, out _), champ);
            }
            finally { ControlApi.EnProduccion = avant; }
        }
    }

    /// <summary>Les phrases du lien du launcher et de l'attente : dans <c>datos\textes_connexion.json</c>, avec un repli (DP-38).</summary>
    [Collection("Secrets")]
    public sealed class TextesConnexionTests
    {
        [Fact]
        public void Le_fichier_a_toutes_les_cles_dans_les_trois_langues()
        {
            string livre = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "datos", TextesConnexion.Fichier);
            Assert.True(File.Exists(livre), livre);
            using var doc = JsonDocument.Parse(File.ReadAllText(livre));
            foreach (string langue in new[] { "fr", "es", "en" })
            {
                var phrases = doc.RootElement.GetProperty(langue);
                foreach (string cle in TextesConnexion.Cles)
                    Assert.True(phrases.TryGetProperty(cle, out _), $"{langue}.{cle} manque");
            }
        }

        [Fact]
        public void L_attente_se_dit_en_minutes_ou_en_secondes_arrondies_au_dessus()
        {
            Assert.Equal("Trop d'essais. Réessayez dans 5 min.", TextesConnexion.Attente(TimeSpan.FromMinutes(4.2)));
            Assert.Equal("Trop d'essais. Réessayez dans 30 s.", TextesConnexion.Attente(TimeSpan.FromSeconds(29.4)));
            Assert.Equal("Trop d'essais. Réessayez dans 1 s.", TextesConnexion.Attente(TimeSpan.FromSeconds(-3)));
            Assert.Equal("Too many attempts. Try again in 1 min.", TextesConnexion.Attente(TimeSpan.FromSeconds(60), "en"));
            Assert.StartsWith("Trop d'essais", TextesConnexion.Attente(TimeSpan.FromSeconds(60), "de"));
        }

        [Fact]
        public void Un_fichier_abime_prend_le_repli_et_un_fichier_change_est_relu()
        {
            string dossier = Path.Combine(Path.GetTempPath(), "dp38-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dossier);
            string f = Path.Combine(dossier, TextesConnexion.Fichier);
            try
            {
                File.WriteAllText(f, "{ pas du json");
                TextesConnexion.CheminForce = f;
                Assert.Equal("Reconnectez-vous.", TextesConnexion.Get("fr", TextesConnexion.Session));
                File.WriteAllText(f, "{\"fr\":{\"lanceur.session\":\"Connectez-vous à nouveau.\"}}");
                File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddSeconds(5));
                Assert.Equal("Connectez-vous à nouveau.", TextesConnexion.Get("fr", TextesConnexion.Session));
                Assert.Equal("Connectez-vous à nouveau.", TextesConnexion.Get("es", TextesConnexion.Session));   // langue absente : le français du fichier
                Assert.Equal("cle.inconnue", TextesConnexion.Get("fr", "cle.inconnue"));
            }
            finally
            {
                TextesConnexion.CheminForce = null;
                try { Directory.Delete(dossier, true); } catch (IOException) { }
            }
        }
    }
}
