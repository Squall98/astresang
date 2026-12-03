using System.IO;
using Astresang.Launcher;
using Astresang.Launcher.UI;
using Astresang.Server;
using Astresang.World.Client;
using Astresang.World.Content;
using AstresangFix.Astresang.AideDonjons;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Ce que voit le joueur suit sa langue (étape D1a-47) : noms lus dans la table du client, et
    /// messages du launcher dans les trois langues. Contre le vrai client quand il est là.
    /// </summary>
    public class NomsDansLaLangueTests
    {
        private static bool ClientLa => File.Exists(Paths.ClientTextFile("fr"));

        [Theory]
        [InlineData("fr", GameLanguage.French)]
        [InlineData("en", GameLanguage.English)]
        [InlineData("es", GameLanguage.Spanish)]
        [InlineData("EN ", GameLanguage.English)]
        [InlineData("de", GameLanguage.German)]
        [InlineData("pt", GameLanguage.Portuguese)]
        [InlineData("0", GameLanguage.French)]
        [InlineData("", GameLanguage.French)]
        [InlineData(null, GameLanguage.French)]
        public void Un_code_inconnu_donne_le_francais(string? code, GameLanguage attendue)
            => Assert.Equal(attendue, TextesClient.LangueDe(code));

        /// <summary>La clé 556980 : le nom de sous-zone « Pueblo de Amakna » de la table Translations.</summary>
        [Fact]
        public void Le_nom_de_la_sous_zone_suit_la_langue()
        {
            if (!ClientLa) return;

            Assert.Equal("Village d'Amakna", TextesClient.Nom(556980, "fr"));
            Assert.Equal("Pueblo de Amakna", TextesClient.Nom(556980, "es"));
            Assert.Equal("Amakna Village", TextesClient.Nom(556980, "en"));
        }

        [Fact]
        public void Une_cle_absente_rend_vide_pour_que_l_appelant_decide()
            => Assert.Equal("", TextesClient.Nom(-1, "fr"));

        [Fact]
        public void Le_nom_des_raids_a_sa_cle_dans_la_table_du_client()
        {
            if (!ClientLa) return;

            foreach (var raid in Raids.All)
            {
                Assert.Equal(raid.Name, TextesClient.Nom(raid.NameTextKey, "es"));
                Assert.NotEqual(raid.Name, TextesClient.Nom(raid.NameTextKey, "fr"));
                Assert.NotEqual("", TextesClient.Nom(raid.NameTextKey, "en"));
            }
        }

        [Theory]
        [InlineData("fr", "mardi")]
        [InlineData("en", "Tuesday")]
        [InlineData("es", "martes")]
        [InlineData("de", "Dienstag")]
        [InlineData("pt", "terça-feira")]
        public void L_aide_des_donjons_ne_parle_plus_du_mardi(string langue, string jour)
        {
            if (!ClientLa) return;

            string avant = TextesClient.Nom(TexteAideDonjons.Cle, langue);
            Assert.Contains(jour, avant);

            string apres = TexteAideDonjons.Corriger(avant);
            Assert.DoesNotContain(jour, apres);
            Assert.Contains("48", apres);
            Assert.StartsWith(avant[..40], apres);
        }

        [Fact]
        public void Un_texte_inconnu_de_l_aide_reste_tel_quel()
        {
            Assert.Equal("autre chose", TexteAideDonjons.Corriger("autre chose"));
            Assert.Equal("", TexteAideDonjons.Corriger(""));
        }

        [Theory]
        [InlineData(Language.Fr, "introuvable", "Où est le client")]
        [InlineData(Language.En, "not found", "Where is the")]
        [InlineData(Language.Es, "No se encuentra", "¿Dónde está")]
        public void Le_launcher_parle_du_client_dans_les_trois_langues(Language langue, string absent, string titre)
        {
            Assert.Contains(absent, Textos.ClienteNoEncontrado(langue));
            Assert.Contains(titre, Textos.DondeEstaElCliente(langue));
            Assert.Contains("Dofus.exe", Textos.ClienteYaNoEsta(langue));
            Assert.NotEqual("", Textos.Ejecutables(langue));
        }
    }
}
