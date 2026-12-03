using Astresang.Server;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Sqlite;

public sealed class SqlitePourTestsTests
{
    [Fact]
    public void La_base_jetable_garde_son_fichier_et_recoit_les_pragmas_a_chaque_ouverture()
    {
        using var dossier = new DossierBase(Path.GetTempPath());
        using (var connexion = Ouvrir(dossier.Fichier))
        {
            VerifierProfilJetable(connexion, "delete");
            Executer(connexion, "CREATE TABLE Valeurs (Id INTEGER); INSERT INTO Valeurs VALUES (42);");
        }

        Assert.True(File.Exists(dossier.Fichier));
        using var reouverte = Ouvrir(dossier.Fichier);
        VerifierProfilJetable(reouverte, "delete");
        Assert.Equal(42L, Executer(reouverte, "SELECT Id FROM Valeurs;"));
    }

    [Fact]
    public void Un_fichier_jetable_en_wal_garde_ce_mode_apres_reouverture()
    {
        using var dossier = new DossierBase(Path.GetTempPath());
        using (var connexion = Ouvrir(dossier.Fichier))
        {
            Assert.Equal("wal", Executer(connexion, "PRAGMA journal_mode=WAL;"));
            Executer(connexion, "CREATE TABLE Valeurs (Id INTEGER); INSERT INTO Valeurs VALUES (42);");
        }

        using var reouverte = Ouvrir(dossier.Fichier);
        Assert.Equal("wal", Executer(reouverte, "PRAGMA journal_mode;"));
        Assert.Equal(SqlitePourTests.Rapide ? 0L : 2L, Executer(reouverte, "PRAGMA synchronous;"));
        Assert.Equal(42L, Executer(reouverte, "SELECT Id FROM Valeurs;"));
    }

    [Fact]
    public void La_base_partagee_survit_a_la_fermeture_des_connexions_courtes_et_reste_isolee()
    {
        using var ancre = SqlitePourTests.OuvrirBasePartagee("partage-verification");
        using var autre = SqlitePourTests.OuvrirBasePartagee("partage-verification");
        string fichier = ancre.DataSource;
        string autreFichier = autre.DataSource;
        try
        {
            VerifierProfilJetable(ancre, "delete");
            using (var ecriture = new SqliteConnection(ancre.ConnectionString))
            {
                ecriture.Open();
                Executer(ecriture, "CREATE TABLE Valeurs (Id INTEGER); INSERT INTO Valeurs VALUES (42);");
            }

            using var lecture = new SqliteConnection(ancre.ConnectionString);
            lecture.Open();
            Assert.Equal(42L, Executer(lecture, "SELECT Id FROM Valeurs;"));
            Assert.Equal(0L, Executer(autre, "SELECT COUNT(*) FROM sqlite_master WHERE name='Valeurs';"));
            Assert.Equal(SqlitePourTests.Rapide ? SqliteOpenMode.Memory : SqliteOpenMode.ReadWriteCreate,
                new SqliteConnectionStringBuilder(ancre.ConnectionString).Mode);
        }
        finally
        {
            autre.Close();
            ancre.Close();
            if (!SqlitePourTests.Rapide)
            {
                File.Delete(fichier);
                File.Delete(autreFichier);
            }
        }
    }

    [Fact]
    public void Le_serveur_conserve_full_par_defaut_et_normal_en_wal_a_l_initialisation()
    {
        using var dossier = new DossierBase(AppContext.BaseDirectory);
        using (var connexion = Ouvrir(dossier.Fichier))
        {
            Assert.Equal(2L, Executer(connexion, "PRAGMA synchronous;")); // FULL par défaut
            Assert.Equal("delete", Executer(connexion, "PRAGMA journal_mode;"));
            Assert.Equal(0L, Executer(connexion, "PRAGMA temp_store;"));

            DatabaseManager.ConfigurerConnexionPrincipale(connexion);
            Assert.Equal(1L, Executer(connexion, "PRAGMA synchronous;")); // NORMAL à l'initialisation
            Assert.Equal("wal", Executer(connexion, "PRAGMA journal_mode;"));
            Assert.Equal(0L, Executer(connexion, "PRAGMA temp_store;"));
        }

        using var reouverte = Ouvrir(dossier.Fichier);
        Assert.Equal(2L, Executer(reouverte, "PRAGMA synchronous;"));
        Assert.Equal("wal", Executer(reouverte, "PRAGMA journal_mode;"));
    }

    private static void VerifierProfilJetable(SqliteConnection connexion, string journalSansOptimisation)
    {
        Assert.Equal(SqlitePourTests.Rapide ? 0L : 2L, Executer(connexion, "PRAGMA synchronous;"));
        Assert.Equal(SqlitePourTests.Rapide ? "memory" : journalSansOptimisation, Executer(connexion, "PRAGMA journal_mode;"));
        Assert.Equal(SqlitePourTests.Rapide ? 2L : 0L, Executer(connexion, "PRAGMA temp_store;"));
    }

    private static SqliteConnection Ouvrir(string fichier)
    {
        var connexion = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fichier, Pooling = false }.ToString());
        connexion.Open();
        return connexion;
    }

    private static object? Executer(SqliteConnection connexion, string sql)
    {
        using var commande = connexion.CreateCommand();
        commande.CommandText = sql;
        return commande.ExecuteScalar();
    }

    private sealed class DossierBase : IDisposable
    {
        private readonly string _dossier;

        internal DossierBase(string racine)
        {
            _dossier = Path.Combine(racine, "sqlite-" + Path.GetRandomFileName());
            Directory.CreateDirectory(_dossier);
        }

        internal string Fichier => Path.Combine(_dossier, "fixture.db");

        public void Dispose() => Directory.Delete(_dossier, recursive: true);
    }
}
