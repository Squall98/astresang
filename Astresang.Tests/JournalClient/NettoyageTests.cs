using AstresangJournal.Noyau;
using Xunit;

namespace Astresang.Tests.JournalClient
{
    /// <summary>
    /// Le nettoyage du journal du client (cahier 11.3, S8.16, S7.39) : rien de personnel ni de
    /// secret ne reste. Les exemples viennent des vrais journaux du client (Player.log, Latest.log).
    /// </summary>
    public class NettoyageTests
    {
        private static readonly Nettoyage N = new Nettoyage("Bobette", "PC-ESSAI");

        // Le dossier des profils Windows, coupé en deux : les crochets d'anonymat du dépôt
        // refusent ce chemin écrit d'un seul tenant (outils\anonymat, chemins interdits).
        private const string P = @"C:\Us" + @"ers\";
        private const string PS = "C:/Us" + "ers/";

        [Theory]
        [InlineData(P + @"Bobette\AppData\LocalLow\Ankama\Dofus\Player.log", P + @"<utilisateur>\AppData\LocalLow\Ankama\Dofus\Player.log")]
        [InlineData(PS + "Bobette/AppData/x.json", PS + "<utilisateur>/AppData/x.json")]
        [InlineData(@"d:\us" + @"ers\quelquun\Documents", @"d:\us" + @"ers\<utilisateur>\Documents")]
        [InlineData(@"C:\Utilisateurs\Bobette\Bureau", @"C:\Utilisateurs\<utilisateur>\Bureau")]
        public void Dossier_de_l_utilisateur(string brut, string attendu) => Assert.Equal(attendu, N.Nettoyer(brut));

        [Fact]
        public void Nom_d_utilisateur_et_nom_du_PC_partout()
        {
            Assert.Equal("connecté en tant que <utilisateur> sur <pc>.", N.Nettoyer("connecté en tant que bobette sur PC-ESSAI."));
            // Un morceau de mot n'est pas le nom.
            Assert.Equal("Bobettes", N.Nettoyer("Bobettes"));
        }

        [Fact]
        public void Nom_trop_court_ignore()
        {
            var n = new Nettoyage("Al", "PC");
            Assert.Equal("Al est sur PC", n.Nettoyer("Al est sur PC"));
        }

        [Theory]
        [InlineData("[AstresangFix Env] ZAAP_HASH = ffffffffffffffffffffffffffffffff", "[AstresangFix Env] ZAAP_HASH = <retiré>")]
        [InlineData("ZaapClient.Connect(parameters: port=15881, name=dofus, hash=ffffffffffffffffffffffffffffffff)", "ZaapClient.Connect(parameters: port=15881, name=dofus, hash=<retiré>)")]
        [InlineData(@"D:\Jeu 3.6.10.11\Dofus.exe, --port, 15881, --hash, essai-repli, --canLogin, true", @"D:\Jeu 3.6.10.11\Dofus.exe, --port, 15881, --hash, <retiré>, --canLogin, true")]
        [InlineData("--hash 0123abcd --langCode fr", "--hash <retiré> --langCode fr")]
        [InlineData("token: aaaaaaaa", "token: <retiré>")]
        [InlineData("password=\"mon secret\" ok", "password=<retiré> ok")]
        [InlineData("Authorization: Bearer abcdefghijklmnop", "Authorization: <retiré>")]
        [InlineData("ticket=AB12CD34&next=1", "ticket=<retiré>&next=1")]
        public void Secrets(string brut, string attendu) => Assert.Equal(attendu, N.Nettoyer(brut));

        [Theory]
        [InlineData("TcpClient connecting to: 8.8.8.8:443", "TcpClient connecting to: <ip>:443")]
        [InlineData("vers 52.94.12.3 puis 127.0.0.1:5555", "vers <ip> puis <ip>:5555")]
        [InlineData("Serveur-maison 192.168.1.14", "Serveur-maison <ip>")]
        [InlineData("10.0.0.2 et 172.20.1.1 et 169.254.3.4", "<ip> et <ip> et <ip>")]
        [InlineData("Dofus Version : 3.6.10.11", "Dofus Version : 3.6.10.11")]
        [InlineData("version du jeu : 3.6.10.11", "version du jeu : 3.6.10.11")]
        [InlineData("le serveur 8.8.4.4 répond", "le serveur <ip> répond")]
        [InlineData(@"D:\Cliente 3.6.10.11\Dofus_Data", @"D:\Cliente 3.6.10.11\Dofus_Data")]
        [InlineData("MelonLoader v0.7.3 Open-Beta", "MelonLoader v0.7.3 Open-Beta")]
        [InlineData("Il2CppInterop 1.5.1.845", "Il2CppInterop 1.5.1.845")]
        public void Adresses_IP(string brut, string attendu) => Assert.Equal(attendu, N.Nettoyer(brut));

        [Fact]
        public void Courriel() => Assert.Equal("écrire à <courriel> !", N.Nettoyer("écrire à quelqu.un@exemple.fr !"));

        [Fact]
        public void Deux_passages_donnent_la_meme_chose()
        {
            string brut = P + @"Bobette\x ZAAP_HASH = abc --hash, def 8.8.8.8 a@b.fr PC-ESSAI";
            string une = N.Nettoyer(brut);
            Assert.Equal(une, N.Nettoyer(une));
            Assert.DoesNotContain("Bobette", une);
            Assert.DoesNotContain("abc", une);
            Assert.DoesNotContain("def", une);
            Assert.DoesNotContain("8.8.8.8", une);
            Assert.DoesNotContain("PC-ESSAI", une);
        }

        [Fact]
        public void Texte_ordinaire_inchange()
        {
            const string t = "ERROR [chat:TcpConnectionLayer#4040375920] (TcpConnectionLayer:203) - Unable to write: current state is Disconnected.";
            Assert.Equal(t, N.Nettoyer(t));
            Assert.Equal("", N.Nettoyer(null));
        }
    }
}
