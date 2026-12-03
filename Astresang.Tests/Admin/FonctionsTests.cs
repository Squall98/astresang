using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Astresang.Server.Admin.OuvertureDuServeur;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>Couper une fonction à chaud (DP-39) : interrupteur par fonction, relu sans redémarrage.</summary>
    [Collection("Réglages du serveur")]
    public sealed class FonctionsTests : IDisposable
    {
        private readonly string _dossier = Directory.CreateTempSubdirectory("dp39-").FullName;
        private readonly ServiceReglages _reglages;

        public FonctionsTests()
        {
            Fonctions.CatalogueEssai =
            [
                new FonctionCoupable("essai_a", "Essai A", "Une fonction.", ["essai a :"], "A est fermé."),
                new FonctionCoupable("essai_b", "Essai B", "Une autre.", ["essai b :"], ""),
            ];
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly),
                new MagasinReglages(Path.Combine(_dossier, "reglages.db")), Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
        }

        public void Dispose()
        {
            Fonctions.CatalogueEssai = null;
            ReglagesServeur.Remplacer(null);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch (IOException) { }
        }

        [Fact]
        public void Chaque_fonction_du_catalogue_a_son_interrupteur_allume_et_immediat()
        {
            Assert.True(_reglages.Existe("fonction.essai_a.active"));
            Assert.True(Fonctions.Active("essai_a"));
            Assert.Null(Fonctions.Coupee("essai a : vendre"));
        }

        [Fact]
        public void Couper_vaut_tout_de_suite_et_rallumer_aussi()
        {
            Assert.True(_reglages.Changer("fonction.essai_a.active", "false", "test").Ok);
            Assert.False(Fonctions.Active("essai_a"));
            Assert.Equal("essai_a", Fonctions.Coupee("Essai A : acheter")!.Id);
            Assert.Equal("A est fermé.", Fonctions.MessageSiCoupee("essai a : acheter"));
            // L'autre fonction et un rôle inconnu ne sont pas touchés.
            Assert.Null(Fonctions.Coupee("essai b : acheter"));
            Assert.Null(Fonctions.Coupee("autre chose"));

            Assert.True(_reglages.Changer("fonction.essai_a.active", "true", "test").Ok);
            Assert.Null(Fonctions.MessageSiCoupee("essai a : acheter"));
        }

        [Fact]
        public void Sans_message_au_catalogue_le_message_de_repli_est_dit()
        {
            _reglages.Changer("fonction.essai_b.active", "false", "test");
            Assert.Equal(Fonctions.MessageDeRepli, Fonctions.MessageSiCoupee("essai b : x"));
        }

        [Fact]
        public void Le_catalogue_se_lit_dans_le_fichier_et_un_fichier_abime_ne_coupe_rien()
        {
            string bon = Path.Combine(_dossier, "bon.json");
            File.WriteAllText(bon, """{"fonctions":[{"id":"Hdv","nom":"HDV","roles":["HDV :"],"message":"Fermé."},{"id":"hdv"},{"nom":"sans id"}]}""");
            var l = Fonctions.Lire(bon);
            Assert.Single(l);
            Assert.Equal("hdv", l[0].Id);
            Assert.Equal("fonction.hdv.active", l[0].Cle);

            string abime = Path.Combine(_dossier, "abime.json");
            File.WriteAllText(abime, "{ pas du json");
            Assert.Empty(Fonctions.Lire(abime));
            Assert.Empty(Fonctions.Lire(Path.Combine(_dossier, "absent.json")));
        }

        [Fact]
        public void Le_fichier_du_serveur_est_lisible_et_ses_roles_existent_dans_l_aiguillage()
        {
            string fichier = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "content", Fonctions.Fichier));
            if (!File.Exists(fichier)) return; // copie sans le dossier content
            var l = Fonctions.Lire(fichier);
            Assert.NotEmpty(l);
            var roles = Aiguillage.Toutes().Select(r => r.Role).ToList();
            foreach (var f in l)
            {
                Assert.NotEmpty(f.Roles);
                foreach (string p in f.Roles)
                    Assert.Contains(roles, r => r.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            }
        }

        [Fact]
        public async Task L_aiguillage_ne_traite_plus_un_message_dont_la_fonction_est_coupee()
        {
            string type = "zqf" + Random.Shared.Next(100, 999);
            int appels = 0;
            Aiguillage.Inscrire(new RouteMessage(type, "essai a : un geste", _ => { appels++; return Task.CompletedTask; }));
            try
            {
                var session = GameSession.SinSocket();
                session.BindAccount(4242, 1);
                session.State.CharacterId = 777001;
                session.EnterWorld();
                string s = "\n\u0013type.ankama.com/" + type + "\u0012\u0002\b\u0001";
                var p = Encoding.UTF8.GetBytes(s);
                using (SessionContext.Push(session))
                {
                    Assert.Equal(Aiguillage.Issue.Traite, await Aiguillage.TraiterAsync(session, null, p, s));
                    _reglages.Changer("fonction.essai_a.active", "false", "test");
                    Assert.Equal(Aiguillage.Issue.FonctionCoupee, await Aiguillage.TraiterAsync(session, null, p, s));
                    _reglages.Changer("fonction.essai_a.active", "true", "test");
                    Assert.Equal(Aiguillage.Issue.Traite, await Aiguillage.TraiterAsync(session, null, p, s));
                }
                Assert.Equal(2, appels);
            }
            finally { Aiguillage.Retirer(type); }
        }
    }
}
