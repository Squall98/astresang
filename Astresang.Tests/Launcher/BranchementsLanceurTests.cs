using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Controle;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Rapports;
using Astresang.Launcher.Socle;
using Xunit;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Recette DL-17 : les étapes prêtes de DL-08 (mise à jour), DL-11 (premier téléchargement, chargeur de mods) et DL-15
    /// (rapports) branchées dans la chaîne de la nouvelle fenêtre, à leur place.
    /// </summary>
    public sealed class BranchementsLanceurTests
    {
        private static ChaineLancement Chaine()
            => BranchementsLanceur.Brancher(ControleDuJeu.Brancher(EtapesParDefaut.Chaine(new ServicesLancement())),
                                            dossierLauncher: Path.GetTempPath());

        [Fact]
        public void Les_etapes_sont_a_leur_place()
        {
            var noms = Chaine().Noms.ToList();
            Assert.Equal(noms.IndexOf(EtapesParDefaut.Client) - 1, noms.IndexOf(BranchementsLanceur.PremierTelechargement));
            // Après « controle » (DL-12 : un fichier trafiqué est signalé avant d'être réparé), avant « ticket ».
            Assert.Equal(noms.IndexOf(EtapeControle.NomEtape) + 1, noms.IndexOf(EtapeMiseAJour.NomEtape));
            Assert.True(noms.IndexOf(EtapeMiseAJour.NomEtape) < noms.IndexOf(EtapesParDefaut.Ticket));
            Assert.Equal(noms.IndexOf(EtapesParDefaut.Surveillance) + 1, noms.IndexOf(EtapeRapports.NomEtape));
        }

        [Fact]
        public void Sans_controle_la_mise_a_jour_suit_la_recherche_du_jeu()
        {
            var noms = BranchementsLanceur.Brancher(EtapesParDefaut.Chaine(new ServicesLancement()), dossierLauncher: Path.GetTempPath()).Noms.ToList();
            Assert.Equal(noms.IndexOf(EtapesParDefaut.Client) + 1, noms.IndexOf(EtapeMiseAJour.NomEtape));
        }

        [Fact]
        public void Chaque_etape_a_sa_phrase()
        {
            var t = TextesLanceur.Charger("fr");
            foreach (string nom in Chaine().Noms) Assert.True(t.A("lancement.etape." + nom), nom);
            Assert.True(t.A("motifs.relancer"));
            Assert.True(t.A("motifs.mise-a-jour-en-panne"));
            Assert.True(t.A("desinstallation.titre"));
            Assert.True(t.A("desinstallation.question"));
        }

        [Fact]
        public async Task Le_premier_telechargement_ne_fait_rien_hors_d_une_installation()
        {
            string dossier = Path.Combine(Path.GetTempPath(), "dl17-pas-installe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dossier);
            try
            {
                int appels = 0;
                var etape = new EtapePremierTelechargement(dossier, (_, _) => { appels++; return Task.FromResult(new IssueMiseAJour(IssuesMiseAJour.AJour)); });
                var r = await etape.Executer(new ContexteLancement(), CancellationToken.None);
                Assert.True(r.Ok);
                Assert.Equal(0, appels);
            }
            finally { Directory.Delete(dossier, true); }
        }

        [Fact]
        public async Task Une_panne_de_telechargement_dit_au_joueur_le_fichier_et_la_cause()
        {
            // Correctif DL-08b : l'étape « mise-a-jour » refuse ; la phrase du refus nomme le fichier et la cause.
            var issue = new IssueMiseAJour(IssuesMiseAJour.Panne, MotifsDistribution.Telechargement)
            {
                Detail = "Dofus_Data/StreamingAssets/Content/Characters/Skins/skins_assets_skin_100.bundle",
                Echecs = new[]
                {
                    new EchecFichier("Dofus_Data/StreamingAssets/Content/Characters/Skins/skins_assets_skin_100.bundle", CausesTelechargement.ConnexionRefusee, 4, 3, "HttpRequestException <- SocketException(ConnectionRefused)"),
                    new EchecFichier("Dofus_Data/StreamingAssets/Content/Characters/Skins/skins_assets_skin_102.bundle", CausesTelechargement.ConnexionRefusee, 4, 3, ""),
                },
            };
            var etape = new EtapeAvecExplication(new EtapeMiseAJour((_, _) => Task.FromResult(issue)));
            var c = new ContexteLancement();
            var r = await etape.Executer(c, CancellationToken.None);
            Assert.False(r.Ok);
            Assert.Equal(EtapeMiseAJour.NomEtape, etape.Nom);
            string? phrase = Astresang.Launcher.UI.Controle.MessageRefus.Lire(c);
            Assert.NotNull(phrase);
            Assert.Contains("skins_assets_skin_100.bundle", phrase);
            Assert.Contains("refusé la connexion", phrase);
            Assert.Contains("1 autre", phrase);
            Assert.DoesNotContain("⟦", phrase);
        }
    }
}
