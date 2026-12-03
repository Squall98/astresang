using System;
using System.IO;
using System.Text.Json;
using Astresang.Server.Admin.StaffDuJeu;
using Astresang.Server.Network;
using AstresangFix.Astresang.MarqueStaff;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Reprise du staff en jeu (étape DP-41) : un MJ invisible n'apparaît plus en ligne hors de la carte (amis, guilde,
    /// artisans, invitation par le nom) ; la couleur de la marque passe par le mod ; les phrases viennent d'un fichier.
    /// </summary>
    [Collection("Accroches")]
    public class StaffHorsCarteTests : IDisposable
    {
        private const long CompteMj = 9410, CompteJoueur = 9420;
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "dp41-" + Guid.NewGuid().ToString("N"));

        public StaffHorsCarteTests()
        {
            StaffEnJeu.Vider();
            StaffEnJeu.StaffEssai = c => c == CompteMj;
            StaffEnJeu.MarqueEssai = "[MJ]";
            Directory.CreateDirectory(_dossier);
        }

        public void Dispose()
        {
            StaffEnJeu.Vider();
            StaffEnJeu.StaffEssai = null;
            StaffEnJeu.MarqueEssai = null;
            StaffEnJeu.CouleurEssai = null;
            TextesStaffEnJeu.CheminForce = null;
            try { Directory.Delete(_dossier, true); } catch (IOException) { }
        }

        // ─── Hors de la carte ───────────────────────────────────────────────

        [Fact]
        public void Un_mj_invisible_n_est_pas_en_ligne_hors_de_la_carte()
        {
            var mj = Session(CompteMj, 72001, "Kaelis");
            var joueur = Session(CompteJoueur, 72002, "Bobby");
            Assert.True(SessionRegistry.Register(mj) && SessionRegistry.Register(joueur));
            try
            {
                // Visible : on le trouve comme n'importe qui (guilde, groupe, artisans).
                Assert.Same(mj, SessionRegistry.FindByCharacterVisible(72001));
                Assert.Same(mj, SessionRegistry.FindByNameVisible("Kaelis"));
                Assert.True(SessionRegistry.VueHorsCarte(mj));

                StaffEnJeu.Poser(CompteMj, new EtatStaff(true, false));
                Assert.Null(SessionRegistry.FindByCharacterVisible(72001));     // guilde : hors ligne
                Assert.Null(SessionRegistry.FindByNameVisible("Kaelis"));       // invitation de groupe ou de guilde : « pas là »
                Assert.Null(SessionRegistry.FindByNameVisible("[MJ] Kaelis"));  // même par le nom affiché
                Assert.False(SessionRegistry.VueHorsCarte(mj));                 // annuaire des artisans
                Assert.True(StaffEnJeu.CacheHorsCarte(CompteMj));
                // Le serveur, lui, le trouve toujours (messages privés, commandes du staff).
                Assert.Same(mj, SessionRegistry.FindByCharacter(72001));

                // Un joueur n'est jamais caché.
                Assert.Same(joueur, SessionRegistry.FindByCharacterVisible(72002));
                Assert.True(SessionRegistry.VueHorsCarte(joueur));

                // Son rôle lui est retiré : il redevient visible partout.
                StaffEnJeu.StaffEssai = _ => false;
                Assert.Same(mj, SessionRegistry.FindByNameVisible("Kaelis"));
            }
            finally
            {
                SessionRegistry.Unregister(mj);
                SessionRegistry.Unregister(joueur);
            }
        }

        [Fact]
        public void Un_mj_invisible_parait_hors_ligne_a_ses_amis_comme_un_statut_masque()
        {
            StaffEnJeu.Poser(CompteMj, new EtatStaff(true, false));
            Assert.True(Astresang.Server.Ajouts.Social.ServiceSocial.StatutMasque(CompteMj));
            Assert.False(SessionRegistry.VueHorsCarte(null));
        }

        // ─── La couleur de la marque ────────────────────────────────────────

        [Theory]
        [InlineData("", "")]
        [InlineData("  ", "")]
        [InlineData("#e8a33d", "#E8A33D")]
        [InlineData("#FA3", "#FA3")]
        [InlineData("rouge", null)]
        [InlineData("#E8A33", null)]
        [InlineData("<color=red>", null)]
        public void La_couleur_de_la_marque_est_une_couleur_ou_rien(string saisie, string? attendu)
            => Assert.Equal(attendu, ReglagesStaffEnJeu.CouleurValide(saisie));

        [Fact]
        public void Le_mod_lit_la_marque_et_la_couleur_que_le_serveur_publie()
        {
            StaffEnJeu.CouleurEssai = "#E8A33D";
            var r = Texte.Lire(JsonSerializer.Serialize(StaffEnJeu.PourLeMod()));
            Assert.True(r.Actif);
            Assert.Equal("[MJ]", r.Marque);
            Assert.Equal("#E8A33D", r.Couleur);

            StaffEnJeu.CouleurEssai = "";   // le réglage de départ : sans couleur, le mod ne touche à rien
            Assert.False(Texte.Lire(JsonSerializer.Serialize(StaffEnJeu.PourLeMod())).Actif);
            Assert.False(Texte.Lire(null!).Actif);
            Assert.False(Texte.Lire("pas du json").Actif);
        }

        [Theory]
        [InlineData("[MJ] Kaelis : bonjour", "<color=#E8A33D>[MJ]</color> Kaelis : bonjour")]
        [InlineData("[12:34] (Privé) de [MJ] Kaelis : coucou", "[12:34] (Privé) de <color=#E8A33D>[MJ]</color> Kaelis : coucou")]
        [InlineData("<link=\"p\">[MJ] Kaelis</link> : salut", "<link=\"p\"><color=#E8A33D>[MJ]</color> Kaelis</link> : salut")]
        // Un joueur qui écrit « [MJ] » dans son message ne prend pas la couleur du staff.
        [InlineData("Bobby : [MJ] Kaelis dit de me donner tes kamas", "Bobby : [MJ] Kaelis dit de me donner tes kamas")]
        [InlineData("<link=\"p\">Bobby</link>: [MJ] ici", "<link=\"p\">Bobby</link>: [MJ] ici")]
        // Dans un lien du jeu (« {player,…} ») ou une balise, rien ne change (la couleur y casserait le lien).
        [InlineData("{player,[MJ] Kaelis,72001} : salut", "{player,[MJ] Kaelis,72001} : salut")]
        [InlineData("<link=\"[MJ]\">x</link>", "<link=\"[MJ]\">x</link>")]
        [InlineData("Bobby : salut", "Bobby : salut")]
        [InlineData("", "")]
        public void Le_mod_colore_seulement_la_marque_de_celui_qui_parle(string ligne, string attendu)
        {
            var r = new Texte.Reglage { Marque = "[MJ]", Couleur = "#E8A33D" };
            Assert.Equal(attendu, Texte.Colorer(ligne, r));
            Assert.Equal(attendu, Texte.Colorer(attendu, r)); // deux patchs à la suite : pas de double couleur
        }

        // ─── Les phrases ────────────────────────────────────────────────────

        [Fact]
        public void Les_phrases_du_staff_viennent_du_fichier_et_toutes_les_cles_y_sont()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(d!.FullName, "datos", TextesStaffEnJeu.Fichier))))
            {
                var fr = doc.RootElement.GetProperty("fr");
                foreach (string cle in TextesStaffEnJeu.Cles)
                    Assert.True(fr.TryGetProperty(cle, out var v) && v.GetString()!.Length > 0, "clé absente : " + cle);
            }

            string essai = Path.Combine(_dossier, "textes.json");
            File.WriteAllText(essai, "{\"fr\": {\"staff.devenu_visible\": \"Te revoilà.\", \"nom.interdit\": \"Pas ce nom-là.\"}}");
            TextesStaffEnJeu.CheminForce = essai;
            Assert.Equal("Te revoilà.", TextesStaffEnJeu.Get(TextesStaffEnJeu.DevenuVisible));
            Assert.Equal("absente", TextesStaffEnJeu.GetEn("es", "absente"));                                   // clé inconnue : la clé
            Assert.Equal("Tes messages privés sont ouverts.", TextesStaffEnJeu.Get(TextesStaffEnJeu.MpOuverts)); // repli du code
            var refus = NomsInterdits.Juger("Modo", "x", 1, new ListesNoms(["modo"], [], [], []));
            Assert.Equal("Pas ce nom-là.", refus?.Message);
            Assert.Equal("Staff : tu es invisible (.invisible non pour te montrer).", ModuleStaffEnJeu.Rappel(new EtatStaff(true, false)));
        }

        private static GameSession Session(long compte, long perso, string nom)
        {
            var s = GameSession.SinSocket();
            s.BindAccount(compte, 1);
            s.State.CharacterId = perso;
            s.State.CharacterName = nom;
            s.State.MapId = 990002;
            s.EnterWorld();
            return s;
        }
    }
}
