using System;
using Astresang.Server;
using Astresang.Server.Admin;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Comptes
{
    /// <summary>D1b-112 : un compte créé par l'ancien lien (crear-cuenta) a sa date de création, comme celui du site.</summary>
    public class CompteAncienLienTests
    {
        [Fact]
        public void LeCompteDeLAncienLienPorteSaDateDeCreation()
        {
            using var b = new Banc();
            var quand = new DateTime(2026, 11, 22, 8, 30, 15, 123, DateTimeKind.Utc);

            using (var c = new SqliteConnection(b.Magasin.Conexion))
            {
                c.Open();
                DatabaseManager.InsererCompteLauncher(c, "ancien", Claves.Cifrar("secret-ancien"), "Ancien", quand);
            }

            var compte = b.Magasin.ParLogin("ancien");
            Assert.NotNull(compte);
            // Même format que l'inscription du site (MagasinComptes.Creer).
            Assert.Equal(Restrictions.Date(quand), compte!.CreeLe);
        }

        [Fact]
        public void LInscriptionDuSiteEtLAncienLienEcriventLeMemeFormat()
        {
            using var b = new Banc();
            b.Actif("site", "site@example.com");
            using (var c = new SqliteConnection(b.Magasin.Conexion))
            {
                c.Open();
                DatabaseManager.InsererCompteLauncher(c, "ancien2", Claves.Cifrar("secret-ancien"), "Ancien2", b.Maintenant);
            }
            var site = b.Magasin.ParLogin("site")!.CreeLe;
            var ancien = b.Magasin.ParLogin("ancien2")!.CreeLe;
            Assert.NotNull(site);
            Assert.NotNull(ancien);
            Assert.Equal(site, ancien); // l'horloge du banc est figée
        }
    }
}
