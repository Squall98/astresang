using System;
using System.IO;
using System.Linq;
using Astresang.Server.Securite;
using Xunit;

namespace Astresang.Tests.Securite
{
    /// <summary>
    /// Pose un poivre de test en mémoire, le même pour tous les tests : aucun test ne lit ni
    /// n'écrit le vrai poivre du coffre Windows.
    /// </summary>
    internal static class PoivreDeTest
    {
        public static readonly string Valeur = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());

        public static SecretsEnMemoire Poser()
        {
            var memoire = new SecretsEnMemoire();
            memoire.Ecrire(Secrets.Poivre, Valeur);
            Secrets.Remplacer(memoire);
            return memoire;
        }
    }

    /// <summary>Une seule lecture des secrets, deux rangements (coffre Windows, fichier protégé) [RF.18].</summary>
    [Collection("Secrets")]
    public class SecretsTests : IDisposable
    {
        public SecretsTests() => PoivreDeTest.Poser();
        public void Dispose() => PoivreDeTest.Poser();

        [Fact]
        public void Le_poivre_se_lit_par_son_nom()
        {
            Assert.Equal(PoivreDeTest.Valeur, Secrets.Exiger(Secrets.Poivre));
        }

        [Fact]
        public void Un_secret_absent_donne_une_erreur_qui_ne_dit_pas_de_valeur()
        {
            Secrets.Remplacer(new SecretsEnMemoire());
            var e = Assert.Throws<InvalidOperationException>(() => Secrets.Exiger(Secrets.Poivre));
            Assert.Contains("poivre-1", e.Message);
            Assert.Null(Secrets.Lire(Secrets.Poivre));
        }

        [Fact]
        public void En_developpement_le_poivre_manquant_est_cree_une_fois()
        {
            var memoire = new SecretsEnMemoire();
            Secrets.Remplacer(memoire);

            string a = Secrets.LireOuCreer(Secrets.Poivre, peutCreer: true, out bool cree1);
            string b = Secrets.LireOuCreer(Secrets.Poivre, peutCreer: true, out bool cree2);

            Assert.True(cree1);
            Assert.False(cree2);
            Assert.Equal(a, b);
            Assert.Equal(32, Convert.FromBase64String(a).Length);
            Assert.Equal(1, memoire.Ecritures);
        }

        [Fact]
        public void En_production_le_poivre_manquant_arrete_tout()
        {
            // Un poivre neuf rendrait faux tous les mots de passe : en production c'est une
            // erreur à réparer, jamais quelque chose à fabriquer en silence.
            var memoire = new SecretsEnMemoire();
            Secrets.Remplacer(memoire);

            Assert.Throws<InvalidOperationException>(() => Secrets.LireOuCreer(Secrets.Poivre, peutCreer: false, out _));
            Assert.Equal(0, memoire.Ecritures);
        }

        [Fact]
        public void Le_module_du_demarrage_est_essentiel()
        {
            var module = new SecretsAuDemarrage().Modules().Single();
            Assert.Equal("Secrets", module.Nom);
            Assert.True(module.Essentiel);
        }

        [Fact]
        public void Le_demarrage_en_developpement_garde_le_poivre_existant()
        {
            var memoire = PoivreDeTest.Poser();
            SecretsAuDemarrage.Verifier();
            Assert.Equal(1, memoire.Ecritures);   // seulement celle de PoivreDeTest
            Assert.Equal(PoivreDeTest.Valeur, Secrets.Exiger(Secrets.Poivre));
        }

        [Fact]
        public void Le_fichier_protege_lit_ce_qu_il_a_ecrit()
        {
            string dossier = Path.Combine(Path.GetTempPath(), "astresang-secrets-" + Guid.NewGuid().ToString("N"));
            try
            {
                var fichier = new FichierProtege(dossier);
                Assert.Null(fichier.Lire("poivre-1"));
                fichier.Ecrire("poivre-1", "abc");
                Assert.Equal("abc", fichier.Lire("poivre-1"));

                if (!OperatingSystem.IsWindows())
                {
                    var mode = File.GetUnixFileMode(Path.Combine(dossier, "poivre-1"));
                    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
                }
            }
            finally
            {
                if (Directory.Exists(dossier)) Directory.Delete(dossier, true);
            }
        }

        [Theory]
        [InlineData("../passwd")]
        [InlineData("..")]
        [InlineData("")]
        public void Le_fichier_protege_refuse_un_nom_qui_sort_du_dossier(string nom)
        {
            var fichier = new FichierProtege(Path.GetTempPath());
            Assert.Throws<ArgumentException>(() => fichier.Lire(nom));
        }

        [Fact]
        public void Le_dossier_du_vps_vient_de_la_variable_sinon_etc()
        {
            string? avant = Environment.GetEnvironmentVariable(FichierProtege.Variable);
            try
            {
                Environment.SetEnvironmentVariable(FichierProtege.Variable, null);
                Assert.Equal("/etc/astresang/secrets", FichierProtege.DossierParDefaut());
                Environment.SetEnvironmentVariable(FichierProtege.Variable, "/srv/x");
                Assert.Equal("/srv/x", FichierProtege.DossierParDefaut());
            }
            finally
            {
                Environment.SetEnvironmentVariable(FichierProtege.Variable, avant);
            }
        }

        [Fact]
        public void Le_coffre_windows_ecrit_lit_et_retire_une_entree_d_essai()
        {
            if (!OperatingSystem.IsWindows()) return;

            // Une entrée jetable « astresang/essai-… », jamais le vrai poivre.
            string nom = "essai-" + Guid.NewGuid().ToString("N");
            var coffre = new CoffreWindows();
            try
            {
                Assert.Null(coffre.Lire(nom));
                coffre.Ecrire(nom, "valeur d'essai ñ €");
                Assert.Equal("valeur d'essai ñ €", coffre.Lire(nom));
            }
            finally
            {
                CoffreWindows.Retirer(nom);
            }
            Assert.Null(coffre.Lire(nom));
        }
    }
}
