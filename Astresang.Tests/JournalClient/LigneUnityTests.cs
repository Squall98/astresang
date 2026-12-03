using System;
using AstresangJournal.Noyau;
using Xunit;

namespace Astresang.Tests.JournalClient
{
    /// <summary>
    /// La lecture des messages de Unity et d'Ankama (cahier 11.3). Les textes sont ceux du vrai
    /// Player.log du client 3.6.10.11 (séances du 25/10/2026).
    /// </summary>
    public class LigneUnityTests
    {
        private static readonly DateTime T = new DateTime(2026, 10, 25, 14, 28, 28, 360);

        [Fact]
        public void Erreur_d_Ankama_avec_tag()
        {
            Entree e = LigneUnity.Lire(T, "ERROR [chat:TcpConnectionLayer#4040375920] (TcpConnectionLayer:203) - Unable to write: current state is Disconnected. - 14:28:28.360", "fzg:LogFormat(LogType, Object, String, Object[])\nAnkama.Logging.Log:Error(String, String, Int32, String)\nhci:Envoyer()\n", LigneUnity.TypeErreur);
            Assert.Equal(Niveaux.Erreur, e.Niveau);
            Assert.Equal(Categories.Reseau, e.Categorie);
            Assert.Equal("chat : Unable to write: current state is Disconnected.", e.Texte);
            Assert.Equal(new[] { "hci:Envoyer()" }, e.Pile);
            Assert.Equal("14:28:28.360 | ERREUR | reseau | chat : Unable to write: current state is Disconnected.", Format.Ligne(e));
        }

        [Fact]
        public void Meme_erreur_meme_cle_malgre_le_numero_et_l_heure()
        {
            Entree a = LigneUnity.Lire(T, "ERROR [chat:TcpConnectionLayer#4040375920] (TcpConnectionLayer:203) - Unable to write: current state is Disconnected. - 14:28:28.360", null, 0);
            Entree b = LigneUnity.Lire(T, "ERROR [chat:TcpConnectionLayer#2585223712] (TcpConnectionLayer:203) - Unable to write: current state is Disconnected. - 16:46:12.215", null, 0);
            Entree c = LigneUnity.Lire(T, "ERROR [chat:TcpConnectionLayer#2585223712] (TcpConnectionLayer:203) - Unable to read. - 16:46:12.215", null, 0);
            Assert.Equal(a.Cle, b.Cle);
            Assert.NotEqual(a.Cle, c.Cle);
        }

        [Theory]
        [InlineData("ERROR [SpinConnection`2] (SpinConnection:659) - Authentication failed: Interrupted by Network. - 14:28:31.264", Niveaux.Erreur, Categories.Reseau, "SpinConnection : Authentication failed: Interrupted by Network.")]
        [InlineData("EXCEPTION (TcpConnectionLayer:395) - System.ArgumentException: Message size (1953658213) exceeds maximum allowed size (131072).", Niveaux.Exception, Categories.Reseau, "TcpConnectionLayer : System.ArgumentException: Message size (1953658213) exceeds maximum allowed size (131072).")]
        [InlineData("ERROR (GameActivities:237) - Exception occurred trying to access http://127.0.0.1:8888/configs/useractivities.json. HTTP/1.1 404 Not Found - 14:28:12.766", Niveaux.Erreur, Categories.Reseau, "GameActivities : Exception occurred trying to access http://127.0.0.1:8888/configs/useractivities.json. HTTP/1.1 404 Not Found")]
        [InlineData("ERROR (ZaapService:144) - Error in Zaap: UNKNOWN - updater_isUpdateAvailable failed: unknown result - 14:28:13.812", Niveaux.Erreur, Categories.Reseau, "ZaapService : Error in Zaap: UNKNOWN - updater_isUpdateAvailable failed: unknown result")]
        [InlineData("WARNING [Inventaire] (InventoryUI:12) - objet sans icône - 10:00:00.000", Niveaux.Avert, Categories.Jeu, "Inventaire : objet sans icône")]
        public void Formes_d_Ankama(string texte, string niveau, string categorie, string ecrit)
        {
            Entree e = LigneUnity.Lire(T, texte, null, LigneUnity.TypeErreur);
            Assert.Equal(niveau, e.Niveau);
            Assert.Equal(categorie, e.Categorie);
            Assert.Equal(ecrit, e.Texte);
        }

        [Fact]
        public void Exception_de_Unity_avec_sa_pile()
        {
            const string pile =
                "  at Cysharp.Threading.Tasks.UnityAsyncExtensions+UnityWebRequestAsyncOperationAwaiter.GetResult () [0x00000] in <00000000000000000000000000000000>:0 \n" +
                "  at ecg.vpl (UnityEngine.Networking.UnityWebRequest a) [0x00000] in <00000000000000000000000000000000>:0 \n" +
                "--- End of stack trace from previous location where exception was thrown ---\n" +
                "  at ecg.vpk () [0x00000] in <00000000000000000000000000000000>:0 \n";
            Entree e = LigneUnity.Lire(T, "UnityWebRequestException: Cannot connect to destination host", pile, LigneUnity.TypeException);
            Assert.Equal(Niveaux.Exception, e.Niveau);
            Assert.Equal(Categories.Reseau, e.Categorie);
            Assert.Equal(new[]
            {
                "Cysharp.Threading.Tasks.UnityAsyncExtensions+UnityWebRequestAsyncOperationAwaiter.GetResult ()",
                "ecg.vpl (UnityEngine.Networking.UnityWebRequest a)",
                "---",
                "ecg.vpk ()",
            }, e.Pile);
        }

        [Fact]
        public void Exception_d_Ankama_sa_pile_quitte_le_texte()
        {
            const string texte = "EXCEPTION (TcpConnectionLayer:395) - System.ArgumentException: Message size (1953658213) exceeds maximum allowed size (131072).\n" +
                "  at Ankama.SpinConnection.Network.Layers.FrameDelimiter+FrameDataBuffer.TryGetPayload (System.Boolean messageSizeIncludesItself, System.Byte[]& payload) [0x00000] in <00000000000000000000000000000000>:0 \n" +
                "  at Ankama.SpinConnection.Network.Layers.TcpConnectionLayer.ReaderThreadMain (System.Object param) [0x00000] in <00000000000000000000000000000000>:0 ";
            Entree e = LigneUnity.Lire(T, texte, "UnityEngine.DebugLogHandler:Internal_Log(LogType, LogOption, String, Object)\nfzg:LogException(Exception)\n", LigneUnity.TypeException);
            Assert.Equal("TcpConnectionLayer : System.ArgumentException: Message size (1953658213) exceeds maximum allowed size (131072).", e.Texte);
            Assert.Equal("Ankama.SpinConnection.Network.Layers.FrameDelimiter+FrameDataBuffer.TryGetPayload (System.Boolean messageSizeIncludesItself, System.Byte[]& payload)", e.Pile[0]);
            Assert.Equal(2, e.Pile.Length);
        }

        [Fact]
        public void Erreur_de_Unity_sans_format_Ankama()
        {
            Entree e = LigneUnity.Lire(T, "The referenced script on this Behaviour is missing!", null, LigneUnity.TypeAvert);
            Assert.Equal(Niveaux.Avert, e.Niveau);
            Assert.Equal(Categories.Unity, e.Categorie);
            Assert.Null(e.Pile);
        }

        [Fact]
        public void Simple_message_ignore()
        {
            Assert.Null(LigneUnity.Lire(T, "UnloadTime: 3.201700 ms", null, LigneUnity.TypeLog));
            Assert.Null(LigneUnity.Lire(T, "INFO (ConfigurationService:108) - Platform : windows - 14:28:11.724", null, LigneUnity.TypeLog));
        }

        [Fact]
        public void Reperes_du_lancement()
        {
            Entree debut = LigneUnity.Lire(T, "INFO [Addressables] (AddressableUtility:137) - ********** Loading Data Catalog - 14:30:24.627", null, LigneUnity.TypeLog);
            Assert.Equal("catalogue_debut", debut.Jalon);
            Entree fin = LigneUnity.Lire(T, "INFO [Addressables] (AddressableUtility:157) - ********** Loading Data Catalog : Succeeded - in 0,8081447 seconds - 14:30:25.437", null, LigneUnity.TypeLog);
            Assert.Equal("catalogue_charge", fin.Jalon);
            Entree donnees = LigneUnity.Lire(T, "INFO (DataCenterModule:1135) - Loading ItemsDataRoot synchronously (not preloaded) - 14:30:25.441", null, LigneUnity.TypeLog);
            Assert.Equal("donnees_chargees", donnees.Jalon);
            Assert.True(donnees.JalonDernier);
            Assert.True(donnees.Silencieuse);

            Entree version = LigneUnity.Lire(T, "INFO (ConfigurationService:109) - Dofus Version : 3.6.10.11 - 14:28:11.724", null, LigneUnity.TypeLog);
            var r = new ResumeSession();
            version.Effet(r);
            Assert.Equal("3.6.10.11", r.VersionClient);
        }

        [Fact]
        public void Pile_de_Unity_sans_le_at_vide()
        {
            const string pile = "Cysharp.Threading.Tasks.UnityAsyncExtensions+UnityWebRequestAsyncOperationAwaiter.GetResult () (at <00000000000000000000000000000000>:0)\n" +
                                "ecg.vpl (UnityEngine.Networking.UnityWebRequest a) (at <00000000000000000000000000000000>:0)\n";
            Assert.Equal(new[]
            {
                "Cysharp.Threading.Tasks.UnityAsyncExtensions+UnityWebRequestAsyncOperationAwaiter.GetResult ()",
                "ecg.vpl (UnityEngine.Networking.UnityWebRequest a)",
            }, LigneUnity.DecouperPile(pile));
        }

        [Fact]
        public void Pile_limitee()
        {
            string pile = string.Join("\n", System.Linq.Enumerable.Range(0, 40).Select(i => "A:F" + i + "()"));
            Assert.Equal(LigneUnity.PileMax, LigneUnity.DecouperPile(pile).Length);
            Assert.Null(LigneUnity.DecouperPile("  \n "));
        }

        [Theory]
        [InlineData("chat:TcpConnectionLayer#4040375920", "TcpConnectionLayer", "chat")]
        [InlineData("SpinConnection`2", "SpinConnection", "SpinConnection")]
        [InlineData(null, "GameActivities", "GameActivities")]
        public void Module(string tag, string src, string attendu) => Assert.Equal(attendu, LigneUnity.Module(tag, src));
    }
}
