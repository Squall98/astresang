using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Xunit;

namespace Astresang.Tests.Diagnostics
{
    /// <summary>
    /// Démarrage plus rapide du serveur (étape DL-19, L8 a et b) : la sauvegarde des bases seulement
    /// quand le serveur a changé ou au premier démarrage du jour, et les auto-tests après l'ouverture
    /// des ports.
    /// </summary>
    [Collection("Démarrage rapide")]
    public class DemarrageRapideTests
    {
        private static readonly DateTime Aujourdhui = new(2026, 11, 21, 22, 0, 0, DateTimeKind.Local);

        private static DatabaseBackups.Derniere Faite(DateTime local, string serveur)
            => new(new DateTimeOffset(local).ToUniversalTime(), serveur);

        // ─── a. La sauvegarde au démarrage ───────────────────────────────────

        [Fact]
        public void Sauvegarde_au_premier_demarrage_du_jour_pas_aux_suivants()
        {
            string q = DatabaseBackups.QuandMigrationEtJour;
            Assert.Equal("premier démarrage du jour",
                DatabaseBackups.RaisonDeSauvegarder(q, Faite(Aujourdhui.AddDays(-1), "A"), "A", Aujourdhui));
            Assert.Null(DatabaseBackups.RaisonDeSauvegarder(q, Faite(Aujourdhui.AddHours(-3), "A"), "A", Aujourdhui));
        }

        [Fact]
        public void Sauvegarde_avant_une_migration_quand_le_serveur_a_change()
        {
            string q = DatabaseBackups.QuandMigrationEtJour;
            Assert.StartsWith("nouvelle version du serveur",
                DatabaseBackups.RaisonDeSauvegarder(q, Faite(Aujourdhui.AddMinutes(-5), "A"), "B", Aujourdhui));
            Assert.StartsWith("nouvelle version du serveur",   // ancienne sauvegarde, sans version écrite
                DatabaseBackups.RaisonDeSauvegarder(q, Faite(Aujourdhui.AddMinutes(-5), ""), "B", Aujourdhui));
            Assert.Equal("aucune sauvegarde avant", DatabaseBackups.RaisonDeSauvegarder(q, null, "B", Aujourdhui));
        }

        [Fact]
        public void Le_reglage_toujours_revient_a_l_ancien_comportement()
        {
            Assert.NotNull(DatabaseBackups.RaisonDeSauvegarder(DatabaseBackups.QuandToujours,
                Faite(Aujourdhui.AddMinutes(-1), "A"), "A", Aujourdhui));
        }

        [Fact]
        public void La_derniere_sauvegarde_se_lit_dans_son_manifeste_avec_la_version_du_serveur()
        {
            string dossier = Path.Combine(Path.GetTempPath(), $"sauvegardes-{Guid.NewGuid():N}");
            string db = Path.Combine(dossier, "source", "auth.db");
            Directory.CreateDirectory(Path.GetDirectoryName(db)!);
            try
            {
                using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
                {
                    c.Open();
                    using var cmd = c.CreateCommand();
                    cmd.CommandText = "CREATE TABLE t (x INTEGER); INSERT INTO t VALUES (1);";
                    cmd.ExecuteNonQuery();
                }
                Assert.Null(DatabaseBackups.LireDerniere(Path.Combine(dossier, "sauvegardes")));

                var moment = new DateTimeOffset(2026, 11, 21, 20, 0, 0, TimeSpan.Zero);
                DatabaseBackups.Create(new[] { db }, Path.Combine(dossier, "sauvegardes"), 5, () => moment);
                var derniere = DatabaseBackups.LireDerniere(Path.Combine(dossier, "sauvegardes"));
                Assert.NotNull(derniere);
                Assert.Equal(moment, derniere!.CreeeUtc);
                Assert.Equal(DatabaseBackups.ServeurActuel, derniere.Serveur);

                // Même serveur, même jour : pas de nouvelle sauvegarde.
                Assert.Null(DatabaseBackups.RaisonDeSauvegarder(DatabaseBackups.QuandMigrationEtJour, derniere,
                    DatabaseBackups.ServeurActuel, moment.ToLocalTime().DateTime.AddMinutes(1)));
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { Directory.Delete(dossier, true); } catch { }
            }
        }

        // ─── b. Les auto-tests après l'ouverture des ports ──────────────────

        [Fact]
        public async Task Les_autotests_attendent_les_ports_puis_passent_et_le_disent()
        {
            DemarrageRapide.Vider();
            int passes = 0;
            var journal = new List<string>();
            DemarrageRapide.AutotestsOuDiffere(() => passes++, apresPorts: true, journal.Add);
            Assert.Equal(0, passes);
            Assert.True(DemarrageRapide.AttendLesPorts);

            string? arret = null;
            Assert.True(await DemarrageRapide.LancerApresPortsAsync(journal.Add, m => arret = m));
            Assert.Equal(1, passes);
            Assert.Null(arret);
            Assert.Contains(journal, l => l.Contains("après l'ouverture des ports") && l.Contains("passés"));
            Assert.False(DemarrageRapide.AttendLesPorts);
        }

        [Fact]
        public async Task Des_autotests_en_echec_arretent_le_serveur_comme_avant()
        {
            DemarrageRapide.Vider();
            var journal = new List<string>();
            DemarrageRapide.AutotestsOuDiffere(() => throw new InvalidOperationException("données abîmées"), true, journal.Add);
            string? arret = null;
            Assert.False(await DemarrageRapide.LancerApresPortsAsync(journal.Add, m => arret = m));
            Assert.NotNull(arret);
            Assert.Contains(journal, l => l.Contains("[ERREUR]") && l.Contains("données abîmées"));
        }

        [Fact]
        public async Task Reglage_a_non_les_autotests_passent_tout_de_suite_comme_avant()
        {
            DemarrageRapide.Vider();
            int passes = 0;
            DemarrageRapide.AutotestsOuDiffere(() => passes++, apresPorts: false);
            Assert.Equal(1, passes);
            Assert.False(DemarrageRapide.AttendLesPorts);
            Assert.True(await DemarrageRapide.LancerApresPortsAsync(_ => { }, _ => throw new Exception("ne doit pas arrêter")));
        }

        [Fact]
        public void Les_valeurs_de_depart_sont_le_demarrage_rapide()
        {
            var depart = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(DatabaseBackups).Assembly), null, Profil.Developpement);
            Assert.True(depart.Booleen(DemarrageRapide.CleAutotests));
            Assert.Equal(DatabaseBackups.QuandMigrationEtJour, depart.Valeur(DatabaseBackups.CleQuand));
        }
    }
}
