using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Admin.ComptesDeJeu;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Tests.Comptes;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Étape D1b-224 (relevé D1b-220) : P2, le fondateur est le seul compte de <c>journal_staff.compte_fondateur</c>
    /// (l'ancien rôle de jeu 5 et le bot de test n'ouvrent plus les droits « Fondateur seul ») ; DV.177, le fondateur
    /// valide seul ; P3, un compte supprimé perd ses rôles.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class FondateurEtRolesD1b224Tests : IDisposable
    {
        private readonly Banc _b = new();
        private readonly ServiceReglages _reglages;
        private readonly MagasinDroits _magasin;
        private readonly long _fondateur, _bot, _admin, _ancien;

        public FondateurEtRolesD1b224Tests()
        {
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            _magasin = new MagasinDroits(_b.Magasin.Conexion);
            _magasin.Semer();
            Autorisations.Brancher(_magasin);

            _fondateur = _b.Actif("fondateur", "fondateur@example.com");
            _bot = _b.Actif("bot", "bot@example.com");
            _admin = _b.Actif("admin", "admin@example.com");
            _ancien = _b.Actif("ancien", "ancien@example.com");
            Assert.True(_reglages.Changer(ReglagesJournalStaff.Fondateur, _fondateur.ToString(), "essai").Ok);
            Sql($"UPDATE Accounts SET Role = 5 WHERE Id IN ({_fondateur}, {_bot}, {_admin}, {_ancien});");
            Sql($"UPDATE Accounts SET CompteTest = 1 WHERE Id = {_bot};");
            Sql($"UPDATE Accounts SET RoleStaff = {_magasin.RoleParCle("admin")!.Id} WHERE Id = {_admin};");
        }

        public void Dispose()
        {
            Autorisations.Brancher(null);
            ReglagesServeur.Remplacer(null);
            SqliteConnection.ClearAllPools();
            _b.Dispose();
        }

        private void Sql(string sql)
        {
            using var c = new SqliteConnection(_b.Magasin.Conexion);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = sql;
            q.ExecuteNonQuery();
        }

        private int Role(long compte) => _b.Magasin.ParId(compte)!.Role;

        [Fact]
        public void Seul_le_compte_du_reglage_est_fondateur()
        {
            Assert.True(Autorisations.EstFondateur(_fondateur));
            foreach (long c in new[] { _bot, _admin, _ancien }) Assert.False(Autorisations.EstFondateur(c), c.ToString());
            Assert.Equal(DroitsStaff.Tous.Count, Autorisations.De(_fondateur).Count);
            Assert.True(Autorisations.A(_fondateur, "serveur.regler"));
            Assert.Equal("Fondateur", Autorisations.NomRole(_fondateur));
        }

        [Theory]
        [InlineData("serveur.regler")]
        [InlineData("base.lire")]
        [InlineData("base.ecrire")]
        [InlineData("sauvegardes.gerer")]
        [InlineData("evenements.emissaire")]
        public void Le_role_de_jeu_5_et_le_bot_de_test_n_ont_pas_les_droits_du_fondateur(string droit)
        {
            Assert.True(Autorisations.ReserveAuFondateur(droit));
            foreach (long c in new[] { _bot, _admin, _ancien })
            {
                Assert.False(Autorisations.A(c, droit), $"{c} : {droit}");
                Assert.DoesNotContain(droit, Autorisations.De(c));
            }
        }

        [Fact]
        public void Les_autres_droits_viennent_du_role_staff()
        {
            // L'ancien rôle 5 sans rôle staff prend le rôle de départ « Administrateur » (61 droits), comme son badge.
            foreach (long c in new[] { _bot, _admin, _ancien })
            {
                Assert.Equal("Administrateur", Autorisations.NomRole(c));
                Assert.True(Autorisations.A(c, "comptes.consulter"));
                Assert.Equal(61, Autorisations.De(c).Count);
            }
            // Un rôle staff plus bas l'emporte sur l'ancien rôle de jeu resté à 5.
            Sql($"UPDATE Accounts SET RoleStaff = {_magasin.RoleParCle("modo")!.Id} WHERE Id = {_ancien};");
            Assert.Equal("Modo", Autorisations.NomRole(_ancien));
            Assert.False(Autorisations.A(_ancien, "comptes.modifier"));
            Assert.Equal(Roles.Moderador, Autorisations.Niveau(_ancien));
            Assert.Equal(Roles.Administrador, Autorisations.Niveau(_fondateur));
        }

        [Fact]
        public void Ni_une_exception_ni_un_role_coche_ne_donnent_un_droit_du_fondateur()
        {
            _magasin.PoserException(_admin, "serveur.regler", true, "essai", "test", DateTime.UtcNow);
            var admin = _magasin.RoleParCle("admin")!;
            _magasin.ChangerCases(admin.Id, admin.Droits.Append("base.lire").ToList());
            Assert.False(Autorisations.A(_admin, "serveur.regler"));
            Assert.False(Autorisations.A(_admin, "base.lire"));
        }

        [Fact]
        public void Le_fondateur_valide_seul_les_autres_attendent_un_deuxieme()
        {
            // DV.177 : le fondateur passe sans deuxième membre du staff (supprimer un compte, par exemple).
            Assert.True(Autorisations.SansValidation(_fondateur));
            Assert.False(Autorisations.SansValidation(_admin));
            Assert.False(Autorisations.SansValidation(_ancien));
            // Le bot testeur (compte de test de niveau 5, en développement) garde son passe-droit de validation.
            Assert.True(Autorisations.SansValidation(_bot));
            Assert.True(_reglages.Changer(ReglagesDroits.TestToutPermis, "false", "essai").Ok);
            Assert.False(Autorisations.SansValidation(_bot));
        }

        [Fact]
        public void La_creation_libre_suit_le_niveau_du_role_staff()
        {
            Assert.True(CreationLibre.Pour(_ancien));
            Sql($"UPDATE Accounts SET RoleStaff = {_magasin.RoleParCle("modo")!.Id} WHERE Id = {_ancien};");
            Assert.False(CreationLibre.Pour(_ancien));
            Assert.True(CreationLibre.Pour(_fondateur));
        }

        // ─── P3 : la suppression retire les rôles ───────────────────────────────────────────

        [Fact]
        public void Un_compte_efface_perd_son_role_staff_son_role_de_jeu_et_ses_exceptions()
        {
            _magasin.PoserException(_admin, "journaux.lire", true, "essai", "test", DateTime.UtcNow);
            var fiches = new MagasinFiches(_b.Magasin.Conexion);
            fiches.Effacer(_admin, banni: false, DateTime.UtcNow);

            Assert.Equal(Roles.Jugador, Role(_admin));
            Assert.True(_magasin.LireCompte(_admin, out _, out long? roleStaff));
            Assert.Null(roleStaff);
            Assert.Empty(_magasin.Exceptions(_admin));
            Assert.Null(Autorisations.RoleDe(_admin));
            Assert.DoesNotContain(_magasin.Equipe(), m => m.Compte == _admin);
            Assert.Contains(_magasin.Equipe(), m => m.Compte == _ancien);
        }

        [Fact]
        public void Au_demarrage_les_comptes_supprimes_avant_perdent_leur_role()
        {
            var fiches = new MagasinFiches(_b.Magasin.Conexion);
            Assert.Equal(0, fiches.RetirerRolesDesSupprimes());
            Sql($@"INSERT INTO SuppressionsComptes (Compte, DemandeeLe, Prevue, Par, Motif, Etat) VALUES
                   ({_ancien}, '2026-11-25T17:28:56.126Z', '2026-11-25T17:28:56.126Z', 'essai', 'essai', '{EtatSuppression.Faite}'),
                   ({_admin}, '2026-11-25T17:28:56.126Z', '2027-01-01T00:00:00.000Z', 'essai', 'essai', '{EtatSuppression.EnAttente}');");
            Assert.Equal(1, fiches.RetirerRolesDesSupprimes());
            Assert.Equal(Roles.Jugador, Role(_ancien));
            Assert.Equal(Roles.Administrador, Role(_admin)); // pas encore supprimé : il garde tout
            Assert.Equal(0, fiches.RetirerRolesDesSupprimes()); // rejouer ne change rien
            Assert.DoesNotContain(_magasin.Equipe(), m => m.Compte == _ancien);
        }
    }

    /// <summary>D1b-224, P2 : les routes des rôles refusent de donner un droit « Fondateur seul ».</summary>
    [Collection("Réglages du serveur")]
    public sealed class DroitsDuFondateurRoutesD1b224Tests : IDisposable
    {
        private const string Cle = "cle";
        private readonly Banc _b = new();
        private readonly JournalJetable _journal = new();
        private readonly MagasinDroits _magasin;
        private readonly ApiAdmin _api;

        public DroitsDuFondateurRoutesD1b224Tests()
        {
            JournalStaff.Brancher(_journal.Magasin);
            _magasin = new MagasinDroits(_b.Magasin.Conexion);
            _magasin.Semer();
            Autorisations.Brancher(_magasin);
            _api = new ApiAdmin(() => Cle, new ComptesAvecDroits(), new ActionsFausses(), () => _b.Service, null);
            for (int i = 0; i < 6; i++) _b.Actif($"reserve{i}", $"reserve{i}@example.com");
        }

        public void Dispose()
        {
            Autorisations.Brancher(null);
            JournalStaff.Brancher(null);
            _journal.Dispose();
            _b.Dispose();
        }

        private async Task<string?> Code(string methode, string route, object corps)
        {
            var r = await _api.RepondreAsync(new DemandeAdmin(methode, "/admin/v1/" + route, "", Cle, "fondateur", JsonSerializer.Serialize(corps)));
            using var doc = JsonDocument.Parse(r.Json);
            return doc.RootElement.TryGetProperty("code", out var c) ? c.GetString() : r.Code.ToString();
        }

        [Fact]
        public async Task Un_role_ne_recoit_pas_un_droit_du_fondateur()
        {
            var modo = _magasin.RoleParCle("modo")!;
            Assert.Equal("fondateur-seul", await Code("PUT", $"roles/{modo.Id}", new { droits = modo.Droits.Append("serveur.regler").ToList() }));
            Assert.DoesNotContain("serveur.regler", _magasin.RoleParCle("modo")!.Droits);
        }

        [Fact]
        public async Task Une_exception_ne_donne_pas_un_droit_du_fondateur()
        {
            long compte = _b.Actif();
            Assert.Equal("fondateur-seul", await Code("POST", $"comptes/{compte}/droit", new { droit = "base.lire", accorde = true, motif = "essai" }));
            Assert.Empty(_magasin.Exceptions(compte));
        }
    }

    /// <summary>D1b-224, S13 : aucun code ni lien dans le sujet d'un email (notifications d'un écran verrouillé).</summary>
    public sealed class SujetsDesEmailsD1b224Tests
    {
        private const string Code = "987654";
        private const string Lien = "https://site.essai/lien-secret-42";

        [Fact]
        public void Le_code_de_connexion_n_est_plus_dans_le_sujet()
        {
            var (sujet, texte) = TextesEmails.PourCode(Code, 15, DateTime.UtcNow, "Paris", "France", "PC", Lien);
            Assert.Equal("Votre code de connexion", sujet);
            Assert.Contains(Code, texte);
        }

        [Fact]
        public void Aucun_email_a_code_ou_lien_ne_le_met_dans_son_sujet()
        {
            var t = DateTime.UtcNow;
            var emails = new[]
            {
                TextesEmails.PourVerification("lina", Lien, 24),
                TextesEmails.PourDejaInscrit(Lien),
                TextesEmails.PourCode(Code, 15, t, null, null, null, Lien),
                TextesEmails.PourNouveauPc(t, null, null, null, Lien),
                TextesEmails.PourMotDePasseOublie(Lien, 30),
                TextesEmails.PourMotDePasseChange(t, true, 24, Lien),
                TextesEmails.PourNouvelleAdresse(Lien, 24),
                TextesEmails.PourAdresseChangee("nouvelle@example.com", t, Lien, 7),
                TextesEmails.PourDeuxFa("activée", t, Lien),
                TextesEmails.PourActionGrave("base.ecrire", t, null, null, "PC", Lien),
                TextesEmails.PourCodesFaux(t, 30, null, null, Lien),
                TextesEmails.PourPasMoi(Lien, 30),
            };
            foreach (var (sujet, texte) in emails)
            {
                Assert.DoesNotContain(Code, sujet);
                Assert.DoesNotContain("http", sujet, StringComparison.OrdinalIgnoreCase);
                Assert.True(texte.Contains(Lien) || texte.Contains(Code), sujet);
            }
        }
    }

    /// <summary>D1b-224, L1 à L3 et L7 côté serveur : la vitrine donne liens, nom du monde et version du client installé.</summary>
    [Collection("Réglages du serveur")]
    public sealed class VitrineD1b224Tests : IDisposable
    {
        private readonly ServiceReglages _reglages;
        private readonly string _client = Path.Combine(Path.GetTempPath(), "d1b224-client-" + Guid.NewGuid().ToString("N"));

        public VitrineD1b224Tests()
        {
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
        }

        public void Dispose()
        {
            VersionDuJeu.DossierEssai = null;
            ReglagesServeur.Remplacer(null);
            try { Directory.Delete(_client, true); } catch (Exception) { }
        }

        [Fact]
        public void Les_liens_viennent_de_l_adresse_du_site_et_des_reglages()
        {
            var l = Vitrine.LiensDuServeur();
            Assert.Equal("https://127.0.0.1:8891", l.Site);
            Assert.Equal("https://127.0.0.1:8891/compte/mot-de-passe-oublie", l.MotDePasseOublie);
            Assert.Equal("", l.Voter);

            // L'adresse publique : un seul réglage à changer.
            Assert.True(_reglages.Changer(ReglagesComptes.AdresseSite, "https://astresang.example/", "essai").Ok);
            Assert.True(_reglages.Changer(ReglagesVitrine.LienDiscord, "https://discord.example/x", "essai").Ok);
            Assert.True(_reglages.Changer(ReglagesVitrine.LienVoter, "javascript:alert(1)", "essai").Ok);
            l = Vitrine.LiensDuServeur();
            Assert.Equal("https://astresang.example", l.Site);
            Assert.Equal("https://astresang.example/compte/mot-de-passe-oublie", l.MotDePasseOublie);
            Assert.Equal("https://discord.example/x", l.Discord);
            Assert.Equal("", l.Voter); // seulement http(s)
        }

        [Fact]
        public void La_vitrine_dit_le_nom_du_monde_et_ses_liens()
        {
            var e = Vitrine.Lire();
            Assert.Equal("Astresang", e.Monde);
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(Vitrine.Corps(e)));
            Assert.Equal("Astresang", doc.RootElement.GetProperty("monde").GetString());
            Assert.Equal("https://127.0.0.1:8891", doc.RootElement.GetProperty("liens").GetProperty("site").GetString());
        }

        [Fact]
        public void La_version_annoncee_est_celle_du_client_installe()
        {
            Directory.CreateDirectory(Path.Combine(_client, "Dofus_Data", "StreamingAssets"));
            File.WriteAllText(Path.Combine(_client, VersionDuClient.CheminRelatif), "Version=3.6.10.11\nBuildDate=2026-08-24T11:33:20+00:00\n");
            VersionDuJeu.DossierEssai = () => _client;
            Assert.Equal("3.6.10.11", VersionDuJeu.Annoncee);
            Assert.Equal("3.6.10.11", Vitrine.Lire().Version);

            Assert.True(_reglages.Changer(ReglagesVitrine.VersionJeu, "3.6.10.12", "essai").Ok);
            Assert.Equal("3.6.10.12", VersionDuJeu.Annoncee);

            Assert.True(_reglages.RemettreParDefaut(ReglagesVitrine.VersionJeu, "essai").Ok);
            VersionDuJeu.DossierEssai = () => Path.Combine(_client, "absent");
            Assert.Equal(Contract.Version, VersionDuJeu.Annoncee); // rien de lisible : la version du protocole
        }

        [Fact]
        public void Le_launcher_garde_un_compte_aussi_longtemps_que_le_site()
        {
            Assert.True(_reglages.Changer(ReglagesComptes.SessionSiteJours, "45", "essai").Ok);
            Assert.Equal(45, ReglagesComptes.Actuelles().LauncherJours);
            Assert.False(_reglages.Existe(ReglagesComptes.LauncherJours));
        }
    }
}
