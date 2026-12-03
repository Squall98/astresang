using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace Astresang.Tests.Sqlite;

/// <summary>Configure les connexions physiques du processus de tests, y compris celles des magasins serveur.</summary>
internal static unsafe partial class SqlitePourTests
{
    internal static bool Rapide { get; } = Environment.GetEnvironmentVariable("ASTRESANG_SQLITE_TESTS_RAPIDES") != "0";
    private static string _dossier = "";

    internal static void Installer()
    {
        if (!Rapide || _dossier.Length != 0) return;

        // Seuls les fichiers créés dans ce dossier propre au testhost sont éligibles.
        // Les bases du dépôt et les sources lues pour préparer les fixtures restent hors de ce dossier.
        string dossier = Path.Combine(Path.GetTempPath(), "astresang-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dossier);
        Environment.SetEnvironmentVariable("TEMP", dossier);
        Environment.SetEnvironmentVariable("TMP", dossier);
        _dossier = Path.GetFullPath(dossier) + Path.DirectorySeparatorChar;

        // Le fournisseur natif déjà livré par Microsoft.Data.Sqlite appelle cette extension
        // pour chaque nouveau handle. Une connexion reprise du pool garde ses PRAGMA de session.
        int resultat = sqlite3_auto_extension(&Configurer);
        if (resultat != SQLitePCL.raw.SQLITE_OK)
            throw new InvalidOperationException($"Installation des réglages SQLite de test impossible ({resultat}).");
    }

    internal static SqliteConnection OuvrirBasePartagee(string nom)
    {
        Installer();
        var chaine = new SqliteConnectionStringBuilder
        {
            DataSource = nom + "-" + Guid.NewGuid().ToString("N"),
            Pooling = false,
        };
        if (Rapide)
        {
            chaine.Mode = SqliteOpenMode.Memory;
            chaine.Cache = SqliteCacheMode.Shared;
        }
        else
        {
            chaine.DataSource = Path.Combine(Path.GetTempPath(), chaine.DataSource + ".db");
        }

        var connexion = new SqliteConnection(chaine.ToString());
        try
        {
            connexion.Open();
            return connexion;
        }
        catch
        {
            connexion.Dispose();
            throw;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Configurer(nint db, nint erreur, nint api)
    {
        try
        {
            string fichier = Marshal.PtrToStringUTF8(sqlite3_db_filename(db, "main")) ?? "";
            bool enMemoire = fichier.Length == 0;
            if (!enMemoire && !Path.GetFullPath(fichier).StartsWith(_dossier, StringComparison.OrdinalIgnoreCase))
                return SQLitePCL.raw.SQLITE_OK;

            int resultat = sqlite3_exec(db, "PRAGMA synchronous=OFF; PRAGMA temp_store=MEMORY;", null, null, 0);
            if (resultat != SQLitePCL.raw.SQLITE_OK || enMemoire)
                return ResultatOuErreurDifferee(resultat);

            // Une fixture qui choisit WAL doit pouvoir garder son WAL, même après réouverture.
            bool wal = false;
            resultat = sqlite3_exec(db, "PRAGMA journal_mode;", &LireWal, &wal, 0);
            if (resultat == SQLitePCL.raw.SQLITE_OK && !wal)
                resultat = sqlite3_exec(db, "PRAGMA journal_mode=MEMORY;", null, null, 0);
            return ResultatOuErreurDifferee(resultat);
        }
        catch
        {
            return SQLitePCL.raw.SQLITE_ERROR;
        }
    }

    private static int ResultatOuErreurDifferee(int resultat) => (resultat & 0xff) switch
    {
        // L'ouverture reste possible pendant une écriture concurrente ou pour les tests qui
        // ouvrent une base volontairement endommagée. Le premier accès garde ses erreurs habituelles.
        SQLitePCL.raw.SQLITE_BUSY or SQLitePCL.raw.SQLITE_LOCKED or
        SQLitePCL.raw.SQLITE_CORRUPT or SQLitePCL.raw.SQLITE_NOTADB or
        SQLitePCL.raw.SQLITE_READONLY => SQLitePCL.raw.SQLITE_OK,
        _ => resultat,
    };

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int LireWal(void* etat, int nombre, nint* valeurs, nint* colonnes)
    {
        *(bool*)etat = nombre == 1 && Marshal.PtrToStringUTF8(valeurs[0]) == "wal";
        return SQLitePCL.raw.SQLITE_OK;
    }

    [LibraryImport("e_sqlite3")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int sqlite3_auto_extension(delegate* unmanaged[Cdecl]<nint, nint, nint, int> extension);

    [LibraryImport("e_sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint sqlite3_db_filename(nint db, string schema);

    [LibraryImport("e_sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int sqlite3_exec(nint db, string sql,
        delegate* unmanaged[Cdecl]<void*, int, nint*, nint*, int> retour, void* etat, nint erreur);
}
