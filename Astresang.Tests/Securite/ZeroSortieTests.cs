using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Reseau;
using Astresang.Server.Comptes;
using Astresang.Server.Securite;
using Astresang.Server.Securite.ListesIp;
using Xunit;

namespace Astresang.Tests.Securite
{
    /// <summary>
    /// Zéro sortie (étape D1b-145) : rien ne quitte le PC sans le vouloir. La garde refuse toute adresse hors de la
    /// liste blanche AVANT d'ouvrir une connexion (faux transport : il compte les requêtes qui lui arrivent).
    /// </summary>
    public class ZeroSortieTests
    {
        /// <summary>Un faux transport : il ne touche jamais le réseau et compte ce qu'on lui confie.</summary>
        private sealed class FauxTransport : HttpMessageHandler
        {
            public int Requetes;
            public Func<HttpRequestMessage, HttpResponseMessage> Reponse { get; init; } = _ => new HttpResponseMessage(HttpStatusCode.OK);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref Requetes);
                return Task.FromResult(Reponse(request));
            }
        }

        private static HttpClient Client(GardeSorties g, FauxTransport t) => new(g.Handler(t));

        [Theory]
        [InlineData("https://download.db-ip.com/free/dbip-city-lite-2026-11.mmdb.gz")]
        [InlineData("https://raw.githubusercontent.com/X4BNet/lists_vpn/main/output/vpn/ipv4.txt")]
        [InlineData("https://cytrus.cdn.ankama.com/cytrus.json")]
        [InlineData("https://haapi.ankama.com/json/Ankama/v5/")]
        [InlineData("https://av-build-tel-api-v1.avaloniaui.net/api/usage")]
        [InlineData("http://1.1.1.1/")]
        public async Task Une_adresse_hors_liste_est_refusee_avant_toute_connexion(string adresse)
        {
            var g = new GardeSorties();
            var t = new FauxTransport();
            using var http = Client(g, t);

            var e = await Assert.ThrowsAsync<SortieRefuseeException>(() => http.GetAsync(adresse));

            Assert.Equal(0, t.Requetes);
            Assert.Equal(new Uri(adresse).Host, e.Hote);
            Assert.Contains(new Uri(adresse).Host, g.Refus);
        }

        [Theory]
        [InlineData("http://127.0.0.1:8888/estado")]
        [InlineData("http://localhost:2300/")]
        [InlineData("http://[::1]:5555/")]
        [InlineData("http://127.5.6.7/")]
        public async Task Cette_machine_passe_toujours(string adresse)
        {
            var t = new FauxTransport();
            using var http = Client(new GardeSorties(), t);
            using var r = await http.GetAsync(adresse);
            Assert.Equal(1, t.Requetes);
        }

        [Fact]
        public async Task La_liste_blanche_autorise_un_hote_ou_un_domaine_et_rien_qui_lui_ressemble()
        {
            var g = new GardeSorties();
            Assert.Null(g.ChargerTexte("// commentaire\n{ \"autorises\": [\"discord.com\", \"*.astresang.fr\"] }"));
            var t = new FauxTransport();
            using var http = Client(g, t);

            (await http.GetAsync("https://discord.com/api/webhooks/x")).Dispose();
            (await http.GetAsync("https://maj.astresang.fr/liste.json")).Dispose();
            Assert.Equal(2, t.Requetes);

            await Assert.ThrowsAsync<SortieRefuseeException>(() => http.GetAsync("https://evildiscord.com/"));
            await Assert.ThrowsAsync<SortieRefuseeException>(() => http.GetAsync("https://discord.com.exemple.net/"));
            await Assert.ThrowsAsync<SortieRefuseeException>(() => http.GetAsync("https://astresang.fr.exemple.net/"));
            Assert.Equal(2, t.Requetes);
        }

        [Fact]
        public async Task Une_redirection_vers_le_dehors_est_refusee_et_jamais_suivie()
        {
            var t = new FauxTransport
            {
                Reponse = _ =>
                {
                    var r = new HttpResponseMessage(HttpStatusCode.Found);
                    r.Headers.Location = new Uri("https://cytrus.cdn.ankama.com/x");
                    return r;
                },
            };
            var g = new GardeSorties();
            // Un transport qui suivait les redirections : la garde les suit à sa place, en vérifiant chaque saut.
            using var http = new HttpClient(g.Handler(t, suivreRedirections: true));

            await Assert.ThrowsAsync<SortieRefuseeException>(() => http.GetAsync("http://127.0.0.1:2300/"));
            Assert.Equal(1, t.Requetes);
        }

        /// <summary>Une redirection locale est suivie (même comportement qu'avant pour nos adresses).</summary>
        [Fact]
        public async Task Une_redirection_locale_est_suivie()
        {
            int n = 0;
            var t = new FauxTransport
            {
                Reponse = q =>
                {
                    if (n++ > 0) return new HttpResponseMessage(HttpStatusCode.OK);
                    var r = new HttpResponseMessage(HttpStatusCode.Found);
                    r.Headers.Location = new Uri("/ailleurs", UriKind.Relative);
                    return r;
                },
            };
            using var http = new HttpClient(new GardeSorties().Handler(t, suivreRedirections: true));
            using var rep = await http.GetAsync("http://127.0.0.1:2300/");
            Assert.Equal(HttpStatusCode.OK, rep.StatusCode);
            Assert.Equal(2, t.Requetes);
        }

        /// <summary>Le transport réel ne suit plus les redirections lui-même : sinon un saut échapperait à la garde.</summary>
        [Fact]
        public void Le_transport_ne_suit_plus_les_redirections_lui_meme()
        {
            var s = new SocketsHttpHandler();
            Assert.True(s.AllowAutoRedirect);
            using var h = new GardeSorties().Handler(s);
            Assert.False(s.AllowAutoRedirect);
        }

        // ─── Le serveur ───────────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_fichier_du_serveur_ne_permet_que_Discord()
        {
            string fichier = Path.Combine(Depot(), "datos", "reseau", SortiesDuServeur.Fichier);
            var g = new GardeSorties();
            Assert.Null(g.Charger(fichier));

            Assert.True(g.EstPermise(new Uri("https://discord.com/api/webhooks/1/x")));
            Assert.True(g.EstPermise(new Uri("https://discordapp.com/api/webhooks/1/x")));
            var defauts = new ReglagesListesIp();
            foreach (string a in new[] { defauts.AdresseVille, defauts.AdresseAsn, defauts.AdresseVpnIpv4, defauts.AdresseVpnIpv6,
                                         defauts.AdresseHebergeursIpv4, defauts.AdresseHebergeursIpv6, defauts.AdresseAsnHebergeurs,
                                         "https://cytrus.cdn.ankama.com/", "https://api.anthropic.com/", "https://sentry.io/" })
                Assert.False(g.EstPermise(new Uri(a.Replace("{AAAA-MM}", "2026-11"))), a);
        }

        [Fact]
        public async Task Le_client_du_serveur_refuse_les_listes_d_ip_sans_rien_envoyer()
        {
            // Le vrai client du serveur (celui que prendrait le téléchargement des listes) : refus avant toute connexion,
            // donc sans réseau, ce test finit tout de suite et ne sort pas.
            using var http = SortiesDuServeur.Client(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<SortieRefuseeException>(() => http.GetAsync(new ReglagesListesIp().AdresseVpnIpv4));
        }

        [Fact]
        public void Les_listes_d_ip_ne_se_telechargent_jamais_par_defaut()
        {
            Assert.False(new ReglagesListesIp().TelechargementAutomatique);
            Assert.False(ModuleComptes.DoitTelecharger(new ReglagesListesIp(), ""));          // vrai serveur, sans nom : non plus
            Assert.False(ModuleComptes.DoitTelecharger(new ReglagesListesIp(), "D1b-145"));
            Assert.False(ModuleComptes.DoitTelecharger(new ReglagesListesIp { TelechargementAutomatique = true }, "rejeu"));
            Assert.True(ModuleComptes.DoitTelecharger(new ReglagesListesIp { TelechargementAutomatique = true }, ""));
        }

        [Fact]
        public void Un_fichier_de_reglages_des_listes_sans_la_cle_reste_eteint()
        {
            string d = Path.Combine(Path.GetTempPath(), "listes-ip-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            try
            {
                File.WriteAllText(Path.Combine(d, "reglages-listes-ip.json"), "{ \"JoursEntreMisesAJour\": 7 }");
                var r = ReglagesListesIp.Lire(d, out string? erreur);
                Assert.Null(erreur);
                Assert.False(r.TelechargementAutomatique);
            }
            finally { try { Directory.Delete(d, true); } catch { } }
        }

        // ─── Le launcher ──────────────────────────────────────────────────────────────────────

        [Theory]
        [InlineData("https://cytrus.cdn.ankama.com/cytrus.json")]
        [InlineData("https://download.db-ip.com/")]
        [InlineData("https://av-build-tel-api-v1.avaloniaui.net/api/usage")]
        public void Le_launcher_refuse_ce_qui_n_est_pas_a_nous(string adresse)
        {
            Assert.False(Astresang.Launcher.Reseau.SortiesDuLanceur.Garde.EstPermise(new Uri(adresse)));
        }

        [Fact]
        public void Le_fichier_du_launcher_est_vide_par_defaut()
        {
            var g = new GardeSorties();
            Assert.Null(g.Charger(Path.Combine(Depot(), "Astresang.Launcher", "Donnees", Astresang.Launcher.Reseau.SortiesDuLanceur.Fichier)));
            Assert.False(g.EstPermise(new Uri("https://exemple.com/")));
        }

        // ─── Pas de nouveau chemin qui contourne la garde ─────────────────────────────────────

        /// <summary>
        /// Aucun client HTTP créé dans le serveur ou le launcher sans passer par la garde (un <c>new HttpClient</c> nu
        /// serait une sortie sans contrôle). Les tests passent leurs faux clients par les constructeurs.
        /// </summary>
        [Fact]
        public void Aucun_client_http_du_serveur_ou_du_launcher_ne_contourne_la_garde()
        {
            var nu = new Regex(@"new\s+HttpClient\s*[\({]|HttpClient\s+\w+\s*=\s*new\s*\(|new\s+WebClient\s*\(|WebRequest\.Create", RegexOptions.Compiled);
            var fautifs = new System.Collections.Generic.List<string>();
            foreach (string projet in new[] { "Astresang.Server", "Astresang.Launcher", "Astresang.Core", "Astresang.Contract" })
                foreach (string f in Directory.EnumerateFiles(Path.Combine(Depot(), projet), "*.cs", SearchOption.AllDirectories))
                {
                    if (f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
                    if (Path.GetFileName(f) == "GardeSorties.cs") continue;
                    var lignes = File.ReadAllLines(f);
                    for (int i = 0; i < lignes.Length; i++)
                    {
                        string l = lignes[i].TrimStart();
                        if (l.StartsWith("//") || l.StartsWith("*") || l.StartsWith("///")) continue;
                        if (nu.IsMatch(l) && !l.Contains("Garde")) fautifs.Add($"{Path.GetRelativePath(Depot(), f)}:{i + 1}");
                    }
                }
            Assert.True(fautifs.Count == 0, "Client HTTP hors de la garde des sorties : " + string.Join(", ", fautifs));
        }

        private static string Depot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return d!.FullName;
        }
    }
}
