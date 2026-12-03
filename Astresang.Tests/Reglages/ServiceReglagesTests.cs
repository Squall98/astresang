using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Reglages
{
    /// <summary>Une base de réglages jetable, dans le dossier temporaire.</summary>
    internal sealed class BaseJetable : IDisposable
    {
        public string Dossier { get; } = Path.Combine(Path.GetTempPath(), "reglages-" + Path.GetRandomFileName());
        public string Chemin => Path.Combine(Dossier, "reglages.db");

        public MagasinReglages Magasin() => new MagasinReglages(Chemin);

        public void Dispose()
        {
            try { Directory.Delete(Dossier, recursive: true); } catch { }
        }
    }

    /// <summary>Une horloge qu'on avance à la main.</summary>
    internal sealed class Horloge
    {
        public DateTime Maintenant { get; set; } = new DateTime(2026, 10, 28, 12, 0, 0, DateTimeKind.Utc);
        public DateTime Lire() => Maintenant;
        public void Avancer(TimeSpan duree) => Maintenant += duree;
    }

    /// <summary>
    /// Le socle des réglages (D1a-11) : valeurs de départ, changement, historique, retour arrière,
    /// prise d'effet au redémarrage, et refus en production [3.6, 3.7, S9.16].
    /// </summary>
    public class ServiceReglagesTests
    {
        internal static List<Reglage> Catalogue() => new()
        {
            Reglage.Nombre("depart.kamas", "Départ", "kamas", 0, 0, 1_000_000_000) with
            {
                Dangereux = v => long.Parse(v) > 10_000,
                PourquoiDangereux = "valeur d'essai",
            },
            Reglage.OuiNon("loterie.active", "Havre-sac", "loterie", false) with { Dangereux = v => v == "true" },
            Reglage.UnParmi("pnj.prix", "Marchands", "prix", "officiel", "officiel", "tournoi"),
            Reglage.OuiNon("module.songes.actif", "Modules", "songes", true) with { PriseEffet = PriseEffet.AuRedemarrage },
            Reglage.Texte("serveur.accueil", "Serveur", "message d'accueil", "Bienvenue"),
        };

        private static ServiceReglages Service(BaseJetable b, Profil profil = Profil.Developpement, Horloge? h = null)
            => new ServiceReglages(Catalogue(), b.Magasin(), profil, h == null ? null : h.Lire);

        [Fact]
        public void Sans_changement_on_lit_la_valeur_de_depart()
        {
            using var b = new BaseJetable();
            var s = Service(b);
            Assert.Equal(0, s.Entier("depart.kamas"));
            Assert.False(s.Booleen("loterie.active"));
            Assert.Equal("officiel", s.Valeur("pnj.prix"));
            Assert.False(s.EstChange("depart.kamas"));
            Assert.Empty(s.Historique(10));
        }

        [Fact]
        public void Un_changement_immediat_s_applique_et_laisse_sa_ligne_d_historique()
        {
            using var b = new BaseJetable();
            var s = Service(b);
            Reglage? vu = null;
            s.Change += (r, v) => vu = r;

            var r = s.Changer("depart.kamas", "1 000", "staff-test", "essai");

            Assert.True(r.Ok, r.Erreur);
            Assert.Equal(1000, s.Entier("depart.kamas"));
            Assert.Equal("depart.kamas", vu!.Cle);
            var h = Assert.Single(s.Historique(10));
            Assert.Equal(r.IdHistorique, h.Id);
            Assert.Null(h.Avant);
            Assert.Equal("1000", h.Apres);
            Assert.Equal("staff-test", h.Qui);
            Assert.Equal("essai", h.Motif);
        }

        [Theory]
        [InlineData("depart.kamas", "beaucoup")]
        [InlineData("depart.kamas", "-5")]
        [InlineData("loterie.active", "peut-être")]
        [InlineData("pnj.prix", "gratuit")]
        [InlineData("inconnu.reglage", "1")]
        public void Une_valeur_qui_ne_va_pas_est_refusee_sans_rien_changer(string cle, string valeur)
        {
            using var b = new BaseJetable();
            var s = Service(b);
            var r = s.Changer(cle, valeur, "test");
            Assert.False(r.Ok);
            Assert.NotEmpty(r.Erreur);
            Assert.Empty(s.Historique(10));
        }

        [Fact]
        public void Les_valeurs_sont_gardees_dans_la_base_et_relues_au_demarrage_suivant()
        {
            using var b = new BaseJetable();
            Service(b).Changer("pnj.prix", "TOURNOI", "test");
            Service(b).Changer("loterie.active", "oui", "test");

            var relu = Service(b);
            Assert.Equal("tournoi", relu.Valeur("pnj.prix"));
            Assert.True(relu.Booleen("loterie.active"));
            Assert.Equal(2, relu.Historique(10).Count);
        }

        [Fact]
        public void Remettre_la_valeur_de_depart_efface_la_valeur_et_le_dit_dans_l_historique()
        {
            using var b = new BaseJetable();
            var s = Service(b);
            s.Changer("depart.kamas", "500", "test");
            var r = s.RemettreParDefaut("depart.kamas", "test");

            Assert.True(r.Ok);
            Assert.Equal(0, s.Entier("depart.kamas"));
            Assert.False(s.EstChange("depart.kamas"));
            Assert.Null(s.Historique(1)[0].Apres);
            Assert.False(Service(b).EstChange("depart.kamas"));
        }

        [Fact]
        public void Mettre_la_valeur_de_depart_revient_a_la_remettre()
        {
            using var b = new BaseJetable();
            var s = Service(b);
            s.Changer("depart.kamas", "500", "test");
            s.Changer("depart.kamas", "0", "test");
            Assert.False(s.EstChange("depart.kamas"));
        }

        [Fact]
        public void Remettre_la_meme_valeur_ne_laisse_aucune_ligne()
        {
            using var b = new BaseJetable();
            var s = Service(b);
            s.Changer("depart.kamas", "500", "test");
            var r = s.Changer("depart.kamas", "500", "test");
            Assert.True(r.Ok);
            Assert.Equal(0, r.IdHistorique);
            Assert.Single(s.Historique(10));
        }

        [Fact]
        public void Un_reglage_au_redemarrage_attend_le_redemarrage()
        {
            using var b = new BaseJetable();
            var s = Service(b);

            var r = s.Changer("module.songes.actif", "non", "test");

            Assert.True(r.Ok);
            Assert.True(r.AuRedemarrage);
            Assert.True(s.Booleen("module.songes.actif"));             // toujours actif ici
            Assert.Equal("false", s.ValeurEnregistree("module.songes.actif"));
            Assert.Equal("module.songes.actif", Assert.Single(s.EnAttenteDeRedemarrage()).Cle);

            var apres = Service(b);                                     // le redémarrage
            Assert.False(apres.Booleen("module.songes.actif"));
            Assert.Empty(apres.EnAttenteDeRedemarrage());
        }

        [Fact]
        public void Annuler_une_ligne_remet_la_valeur_d_avant_elle()
        {
            using var b = new BaseJetable();
            var s = Service(b);
            s.Changer("depart.kamas", "100", "test");
            long deux = s.Changer("depart.kamas", "200", "test").IdHistorique;

            var r = s.Annuler(deux, "annuleur");

            Assert.True(r.Ok, r.Erreur);
            Assert.Equal(100, s.Entier("depart.kamas"));
            var derniere = s.Historique(1)[0];
            Assert.Equal("200", derniere.Avant);
            Assert.Equal("100", derniere.Apres);
            Assert.Equal("annuleur", derniere.Qui);
            Assert.Contains($"n°{deux}", derniere.Motif);
            Assert.Equal(3, s.Historique(10).Count);                    // rien n'est effacé
        }

        [Fact]
        public void Annuler_le_premier_changement_remet_la_valeur_de_depart()
        {
            using var b = new BaseJetable();
            var s = Service(b);
            long un = s.Changer("loterie.active", "oui", "test").IdHistorique;
            Assert.True(s.Annuler(un, "test").Ok);
            Assert.False(s.Booleen("loterie.active"));
            Assert.False(s.EstChange("loterie.active"));
        }

        [Fact]
        public void Annuler_une_ligne_qui_n_existe_pas_est_refuse()
        {
            using var b = new BaseJetable();
            Assert.False(Service(b).Annuler(42, "test").Ok);
        }

        [Fact]
        public void Revenir_a_un_instant_remet_chaque_reglage_comme_il_etait()
        {
            using var b = new BaseJetable();
            var h = new Horloge();
            var s = Service(b, h: h);

            s.Changer("depart.kamas", "100", "test");           // 12:00
            h.Avancer(TimeSpan.FromMinutes(10));
            s.Changer("pnj.prix", "tournoi", "test");           // 12:10
            var photo = h.Maintenant;
            h.Avancer(TimeSpan.FromMinutes(10));
            s.Changer("depart.kamas", "300", "test");           // 12:20
            s.Changer("loterie.active", "oui", "test");         // 12:20, changé seulement après la photo
            s.RemettreParDefaut("pnj.prix", "test");

            var faits = s.RevenirA(photo, "test");

            Assert.All(faits, f => Assert.True(f.Ok, f.Erreur));
            Assert.Equal(3, faits.Count);
            Assert.Equal(100, s.Entier("depart.kamas"));
            Assert.Equal("tournoi", s.Valeur("pnj.prix"));
            Assert.False(s.Booleen("loterie.active"));
            Assert.Equal("Bienvenue", s.Valeur("serveur.accueil"));
            Assert.Empty(s.RevenirA(photo, "test"));            // déjà comme ça : rien de plus
        }

        [Fact]
        public void En_production_le_serveur_refuse_de_demarrer_avec_un_reglage_dangereux_et_dit_lequel()
        {
            using var b = new BaseJetable();
            Service(b).Changer("depart.kamas", "1000000", "test");
            Service(b).Changer("loterie.active", "oui", "test");

            var prod = Service(b, Profil.Production);
            var refus = Assert.Throws<RefusDeDemarrage>(prod.VerifierAuDemarrage);

            Assert.Equal(new[] { "depart.kamas", "loterie.active" }, refus.Cles);
            Assert.Contains("depart.kamas = 1000000", refus.Message);
            Assert.Contains("valeur d'essai", refus.Message);
            Assert.Contains("PRODUCTION", refus.Message);
        }

        [Fact]
        public void En_developpement_les_reglages_dangereux_sont_permis()
        {
            using var b = new BaseJetable();
            var dev = Service(b);
            Assert.True(dev.Changer("depart.kamas", "1000000", "test").Ok);
            dev.VerifierAuDemarrage();                           // ne lève rien
            Assert.Equal("depart.kamas", Assert.Single(dev.Dangereux()).Reglage.Cle);
        }

        [Fact]
        public void En_production_on_ne_peut_pas_mettre_une_valeur_dangereuse()
        {
            using var b = new BaseJetable();
            var prod = Service(b, Profil.Production);
            prod.VerifierAuDemarrage();                          // rien de dangereux : il démarre

            var r = prod.Changer("depart.kamas", "1000000", "test");
            Assert.False(r.Ok);
            Assert.Contains("dangereux en production", r.Erreur);
            Assert.Equal(0, prod.Entier("depart.kamas"));
            Assert.True(prod.Changer("depart.kamas", "5000", "test").Ok);   // une valeur raisonnable passe
        }

        [Fact]
        public void En_production_on_ne_peut_pas_annuler_vers_une_valeur_dangereuse()
        {
            using var b = new BaseJetable();
            var dev = Service(b);
            dev.Changer("loterie.active", "oui", "test");
            long coupe = dev.Changer("loterie.active", "non", "test").IdHistorique;

            Assert.False(Service(b, Profil.Production).Annuler(coupe, "test").Ok);
        }

        [Fact]
        public void Une_valeur_de_la_base_qui_ne_va_plus_est_ignoree()
        {
            using var b = new BaseJetable();
            var m = b.Magasin();
            m.Ecrire("reglage.disparu", null, "1", "test", "", DateTime.UtcNow);
            m.Ecrire("depart.kamas", null, "pas un nombre", "test", "", DateTime.UtcNow);

            var s = Service(b);
            Assert.Equal(2, s.Ignorees.Count);
            Assert.Equal(0, s.Entier("depart.kamas"));
        }

        [Fact]
        public void Un_reglage_declare_deux_fois_ou_avec_un_mauvais_depart_est_refuse()
        {
            var double_ = Catalogue();
            double_.Add(Reglage.OuiNon("loterie.active", "Autre", "encore", true));
            Assert.Throws<InvalidOperationException>(() => new ServiceReglages(double_, null, Profil.Developpement));

            var mauvais = new List<Reglage> { Reglage.Nombre("x.y", "X", "x", 5, 10, 20) };
            Assert.Throws<InvalidOperationException>(() => new ServiceReglages(mauvais, null, Profil.Developpement));
        }

        [Fact]
        public void Sans_base_on_lit_et_on_change_en_memoire_sans_historique()
        {
            var s = new ServiceReglages(Catalogue(), null, Profil.Developpement);
            Assert.False(s.Garde);
            Assert.True(s.Changer("depart.kamas", "7", "test").Ok);
            Assert.Equal(7, s.Entier("depart.kamas"));
            Assert.Empty(s.Historique(5));
            Assert.False(s.Annuler(1, "test").Ok);
        }
    }
}
