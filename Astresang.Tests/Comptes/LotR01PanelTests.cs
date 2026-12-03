using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher.Appareil;
using Astresang.Server.Admin;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Admin.StaffDuJeu;
using Astresang.Server.Comptes.Appareils;
using Astresang.Server.Comptes.Pin;
using Astresang.Tests.Launcher;
using Astresang.Tests.Admin;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Comptes
{
    /// <summary>Lot R01 (étape D1b-130), ce que le panel lit et fait : foyer par les codes, IP partagées, noms à revoir, PIN.</summary>
    [Collection("Secrets")]
    public sealed class LotR01PanelTests : IDisposable
    {
        private readonly Banc _b = new();

        public void Dispose() => _b.Dispose();

        private static string Appareil(string variante)
            => new EmpreinteAppareil(new SourceFixe(EmpreinteAppareilTests.Portable(variante)), ReglagesAppareil.Charger(Path.GetTempPath())).Calculer()!.Appareil;

        private static string CodeDe(string appareil) => EmpreinteMaterielle.Lire(appareil)!.Code;

        [Fact]
        public void Un_foyer_se_declare_depuis_la_fiche_avec_un_code_de_ce_compte()
        {
            string pcA = Appareil("-r01-a"), pcB = Appareil("-r01-b");
            long a = _b.Actif();
            long b = _b.Actif("mael", "mael@example.com");
            long c = _b.Actif("tiers", "tiers@example.com");
            LauncherTests.EntrerLauncher(_b, a, appareil: pcA);
            LauncherTests.EntrerLauncher(_b, b, "mael", pcB);

            // Depuis la fiche d'un troisième compte, ces codes ne sont pas les siens : rien ne change.
            Assert.Equal("foyer-codes", _b.Service.DeclarerFoyer(c, new[] { CodeDe(pcA), CodeDe(pcB) }, "staff").Motif);
            Assert.Null(_b.Magasin.ParId(a)!.Foyer);

            var r = _b.Service.DeclarerFoyer(a, new[] { CodeDe(pcA), CodeDe(pcB) }, "staff");
            Assert.True(r.Ok, r.Message);
            Assert.NotNull(_b.Magasin.ParId(a)!.Foyer);
            Assert.Equal(_b.Magasin.ParId(a)!.Foyer, _b.Magasin.ParId(b)!.Foyer);
        }

        [Fact]
        public async Task La_declaration_refuse_le_foyer_entier_si_un_compte_est_protege()
        {
            string pcA = Appareil("-foyer-a"), pcB = Appareil("-foyer-b");
            long a = _b.Actif();
            long b = _b.Actif("foyer", "foyer@example.com");
            LauncherTests.EntrerLauncher(_b, a, appareil: pcA);
            LauncherTests.EntrerLauncher(_b, b, "foyer", pcB);

            using var journal = new JournalJetable();
            JournalStaff.Brancher(journal.Magasin);
            try
            {
                string cle = Guid.NewGuid().ToString("N");
                var comptes = new ComptesFaux { ControleRang = (_, cible) => cible != b };
                var api = new ApiAdmin(() => cle, comptes, new ActionsFausses(), () => _b.Service);
                var demande = new DemandeAdmin("POST", $"/admin/v1/comptes/{a}/foyer-codes", "", cle, "jeton-admin",
                    JsonSerializer.Serialize(new { codes = $"{CodeDe(pcA)} {CodeDe(pcB)}" }), _b.Ip);
                Assert.Equal(403, (await api.RepondreAsync(demande)).Code);
                Assert.Null(_b.Magasin.ParId(a)!.Foyer);
                Assert.Null(_b.Magasin.ParId(b)!.Foyer);

                int controles = 0;
                comptes.ControleRang = (_, cible) => cible != b || ++controles == 1;
                Assert.Equal(403, (await api.RepondreAsync(demande)).Code);
                Assert.Equal(2, controles);
                Assert.Null(_b.Magasin.ParId(a)!.Foyer);
                Assert.Null(_b.Magasin.ParId(b)!.Foyer);

                comptes.ControleRang = (_, _) => true;
                Assert.Equal(200, (await api.RepondreAsync(demande)).Code);
                Assert.Equal(_b.Magasin.ParId(a)!.Foyer, _b.Magasin.ParId(b)!.Foyer);
                Assert.NotNull(_b.Magasin.ParId(b)!.Foyer);
            }
            finally { JournalStaff.Brancher(null); }
        }

        [Fact]
        public void Degeler_depuis_la_fiche_preserve_le_gel_de_moderation()
        {
            long compte = _b.Actif();
            Assert.True(_b.Service.Geler(compte, "gel manuel", 0, "staff").Ok);
            _b.Restrictions.Poser(compte, GenreRestriction.CompteGele, null, "modération", "mjia:15");

            var resultat = _b.Service.Degeler(compte, "staff");

            Assert.Equal(1, Banc.Json(resultat).GetProperty("levees").GetInt32());
            Assert.Equal("mjia:15", Assert.Single(_b.Restrictions.Actives(compte)).Source);
            Assert.False(_b.Restrictions.Controler(compte, ActionControlee.Echanger).Permis);
        }

        [Fact]
        public void Une_IP_ou_passent_beaucoup_de_PC_est_proposee()
        {
            long id = _b.Actif();
            var bans = new MagasinBannissements(_b.Magasin.Conexion);
            for (int i = 0; i < 3; i++) _b.Entrer(id, client: _b.Pc("pc-partage-" + i, "203.0.113.9"));
            _b.Entrer(id, client: _b.Pc("pc-seul", "203.0.113.10"));

            var proposee = Assert.Single(bans.IpsPartagees(3));
            Assert.Equal("203.0.113.9", proposee.Ip);
            Assert.True(proposee.Pcs >= 3);
        }

        [Fact]
        public void Les_noms_deja_crees_se_relisent_sans_rien_changer()
        {
            var noms = NomsInterdits.Existants();
            Assert.True(noms.Count <= 500);
            Assert.DoesNotContain(noms, n => n.Refus.Motif == NomsInterdits.MotifForme);
        }

        [Fact]
        public void Le_PIN_ne_se_regle_pas_plus_long_que_la_fenetre_du_jeu()
        {
            var longueurs = new ReglagesPin().Declarer().Where(r => r.Cle is ReglagesPin.LongueurMin or ReglagesPin.LongueurMax).ToList();
            Assert.Equal(2, longueurs.Count);
            Assert.All(longueurs, r => Assert.Equal(PinEnJeu.ChiffresMaxFenetre, r.Max));
        }
    }
}
