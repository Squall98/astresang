using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Astresang.Manifeste;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.UI.Installation;
using Xunit;

namespace Astresang.Tests.Launcher.MisesAJour
{
    /// <summary>
    /// DL-08b (défaut n° 2 de la recette DL-17) : au premier téléchargement, 52 fichiers d'une même série
    /// (<c>Characters/Skins/skins_assets_skin_100…109x</c>) manquaient après une panne passagère du dépôt, et le launcher
    /// disait seulement « panne telechargement ». Chaque fichier avait 4 essais à 2 s d'écart (6 s) : une panne d'une
    /// minute suffisait. Maintenant l'attente double, les ratés sont repris à la fin, et une panne qui reste dit le
    /// fichier et la cause (phrases de <c>textes-installation.fr.json</c>).
    /// </summary>
    public class RepriseTelechargementTests
    {
        private const string Reglages = "{ \"telechargement\": { \"attente_entre_essais_secondes\": 0, \"attente_reprise_secondes\": 0 } }";

        [Fact]
        public async Task Une_panne_passagere_du_depot_ne_laisse_aucun_fichier_manquant()
        {
            using var d = new DepotEssai();
            var fichiers = Enumerable.Range(0, 12)
                .Select(i => ($"Dofus_Data/StreamingAssets/Content/Characters/Skins/skins_assets_skin_{100 + i}.bundle", DepotEssai.Octets(2000 + i * 37, 40 + i)))
                .ToArray();
            d.Publier(d.Paquet("client", "1", fichiers));
            var s = d.Service(Reglages);
            var essais = new List<EchecFichier>();
            s.SurEchec = e => { lock (essais) essais.Add(e); };

            // Le dépôt « tombe » pour les 60 prochains objets demandés : plus que 12 fichiers × 4 essais (l'ancien code
            // s'arrêtait là), moins que ce que les reprises de la fin redemandent.
            d.Http.PanneObjets = 60;
            var res = await s.AppliquerAsync(d.Jeu, new[] { "client" }, reparer: false, null, CancellationToken.None);

            Assert.Equal(12, res.Telecharges);
            foreach (var (chemin, contenu) in fichiers) Assert.Equal(contenu, File.ReadAllBytes(d.Chemin(chemin)));
            Assert.Empty(Directory.GetFiles(d.Jeu, "*.part", SearchOption.AllDirectories));
            // Chaque essai raté a été noté avec son fichier et sa cause (ici : connexion refusée), passes 1 et 2.
            Assert.Equal(60, essais.Count);
            Assert.All(essais, e => Assert.Equal(CausesTelechargement.ConnexionRefusee, e.Cause));
            Assert.Contains(essais, e => e.Passe == 2);
        }

        [Fact]
        public async Task Une_panne_qui_reste_dit_quel_fichier_et_pourquoi()
        {
            using var d = new DepotEssai();
            d.Publier(d.Paquet("client", "1", ("Dofus.exe", DepotEssai.Octets(3000, 1)),
                ("Dofus_Data/StreamingAssets/Content/Characters/Skins/skins_assets_skin_100.bundle", DepotEssai.Octets(4000, 2))));
            // L'objet du skin a disparu du dépôt : 404 à chaque essai, à chaque passe.
            string objet = Path.Combine(d.E.Depot, Depot.CheminObjet(Empreinte.DeOctets(DepotEssai.Octets(4000, 2))).Replace('/', Path.DirectorySeparatorChar));
            File.Move(objet, objet + ".cache");
            var s = d.Service(Reglages);
            var journal = new List<string>();
            var passage = new MiseAJourAuLancement(s) { AvecLauncher = false, Journal = l => { lock (journal) journal.Add(l); } };

            var issue = await passage.FaireAsync(d.Jeu, hd: false, k4: false, null, CancellationToken.None);

            Assert.Equal(IssuesMiseAJour.Panne, issue.Issue);
            Assert.Equal(MotifsDistribution.Telechargement, issue.Motif);
            Assert.Equal("Dofus_Data/StreamingAssets/Content/Characters/Skins/skins_assets_skin_100.bundle", issue.Detail);
            var echec = Assert.Single(issue.Echecs);
            Assert.Equal(CausesTelechargement.Http, echec.Cause);
            Assert.Equal(404, echec.CodeHttp);
            Assert.True(File.Exists(d.Chemin("Dofus.exe")));   // le reste est bien arrivé

            var textes = new SuiviMiseAJour();
            string phrase = textes.Explication(issue);
            Assert.Contains("skins_assets_skin_100.bundle", phrase);
            Assert.Contains("404", phrase);
            Assert.DoesNotContain("⟦", phrase);
            // Le journal du launcher dit chaque essai (3 passes × 4 essais) puis la panne, avec le fichier.
            Assert.Equal(12, journal.Count(l => l.Contains("Téléchargement raté") && l.Contains("skins_assets_skin_100.bundle") && l.Contains("http")));
            Assert.Contains(journal, l => l.Contains("1 fichier(s) manquant(s)") && l.Contains("skins_assets_skin_100.bundle (http)"));
        }

        [Fact]
        public async Task Un_depot_mort_dit_panne_vite_sans_essayer_chaque_fichier()
        {
            using var d = new DepotEssai();
            var fichiers = Enumerable.Range(0, 60).Select(i => ($"Dofus_Data/f{i:D3}.bundle", DepotEssai.Octets(500 + i, 70 + i))).ToArray();
            d.Publier(d.Paquet("client", "1", fichiers));
            var s = d.Service("{ \"telechargement\": { \"attente_entre_essais_secondes\": 0, \"attente_reprise_secondes\": 0, \"paralleles\": 1, \"arret_apres_echecs_d_affilee\": 3 } }");
            d.Http.PanneObjets = int.MaxValue;   // le dépôt ne revient pas

            var e = await Assert.ThrowsAsync<DistributionException>(() => s.AppliquerAsync(d.Jeu, new[] { "client" }, reparer: false, null, CancellationToken.None));

            Assert.Equal(MotifsDistribution.Telechargement, e.Motif);
            Assert.Equal(60, e.Echecs.Count);                       // tous dits manquants…
            Assert.Equal("Dofus_Data/f000.bundle", e.Detail);
            int objets = d.Http.Demandes.Count(x => x.Chemin.Contains("/" + Depot.DossierObjets + "/"));
            Assert.Equal(3 * 4 * 3, objets);                        // …mais 3 fichiers × 4 essais × 3 passes, pas 60 × 4 × 3
        }

        [Fact]
        public void Chaque_cause_a_sa_phrase_et_l_attente_double()
        {
            var textes = new SuiviMiseAJour();
            foreach (string cause in typeof(CausesTelechargement).GetFields()
                         .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!))
                Assert.DoesNotContain("⟦", textes.Cause(new EchecFichier("a.bundle", cause, 1, 1, "", 503)));

            Assert.Equal(CausesTelechargement.ConnexionRefusee,
                CausesTelechargement.De(new HttpRequestException("x", new SocketException((int)SocketError.ConnectionRefused))));
            Assert.Equal(CausesTelechargement.Http, CausesTelechargement.De(new HttpRequestException("503", null, HttpStatusCode.ServiceUnavailable)));
            Assert.Equal(CausesTelechargement.FichierVerrouille, CausesTelechargement.De(new IOException("pris", unchecked((int)0x80070020))));
            Assert.Equal(CausesTelechargement.Delai, CausesTelechargement.De(new TaskCanceledException()));
            Assert.Equal(CausesTelechargement.Incomplet, CausesTelechargement.De(new FichierIncompletException("a")));

            var t = new Telechargeur(new SourceDepot(new[] { "http://127.0.0.1:1/" }, new HttpClient(), new[] { "ankama" }))
            {
                AttenteEntreEssais = TimeSpan.FromSeconds(2),
                AttenteMax = TimeSpan.FromSeconds(30),
            };
            Assert.Equal(new[] { 2.0, 4, 8, 16, 30, 30 }, Enumerable.Range(1, 6).Select(e => t.Attente(e).TotalSeconds));
        }
    }
}
