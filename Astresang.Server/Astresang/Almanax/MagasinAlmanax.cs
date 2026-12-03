using System;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Almanax
{
    /// <summary>
    /// Les offrandes faites (étape D1b-36) : une ligne par personnage et par quête d'offrande, avec le
    /// jour (heure française) où elle a été rendue. C'est ce qui permet « une offrande par jour » :
    /// CharacterQuests ne garde pas de date.
    ///
    ///   AlmanaxOffrandes (Personnage, Quete, Jour 'aaaa-mm-jj')
    /// </summary>
    internal sealed class MagasinAlmanax
    {
        private readonly string _connexion;

        internal MagasinAlmanax(string connexion) => _connexion = connexion;

        private static MagasinAlmanax? _actuel;

        /// <summary>Celui du serveur (la base du monde) ; les tests en posent un autre.</summary>
        internal static MagasinAlmanax Actuel
        {
            get => _actuel ??= Creer(DatabaseManager.WorldConnectionString);
            set => _actuel = value;
        }

        internal static MagasinAlmanax Creer(string connexion)
        {
            var m = new MagasinAlmanax(connexion);
            m.CreerTables();
            return m;
        }

        internal void CreerTables()
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS AlmanaxOffrandes (
                    Personnage INTEGER NOT NULL,
                    Quete      INTEGER NOT NULL,
                    Jour       TEXT    NOT NULL,
                    PRIMARY KEY (Personnage, Quete));";
            t.ExecuteNonQuery();
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }

        internal static string Cle(DateTime jour) => jour.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Note l'offrande de ce jour (remplace la précédente de la même quête).</summary>
        internal void Noter(long personnage, int quete, DateTime jour)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "INSERT OR REPLACE INTO AlmanaxOffrandes (Personnage, Quete, Jour) VALUES ($p, $q, $j);";
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$q", quete);
            t.Parameters.AddWithValue("$j", Cle(jour));
            t.ExecuteNonQuery();
        }

        /// <summary>Le jour de la dernière offrande de cette quête, ou null.</summary>
        internal string? Derniere(long personnage, int quete)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Jour FROM AlmanaxOffrandes WHERE Personnage = $p AND Quete = $q;";
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$q", quete);
            return t.ExecuteScalar() as string;
        }

        /// <summary>Si ce personnage a déjà fait une offrande ce jour-là (n'importe laquelle).</summary>
        internal bool DejaCeJour(long personnage, DateTime jour)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT 1 FROM AlmanaxOffrandes WHERE Personnage = $p AND Jour = $j LIMIT 1;";
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$j", Cle(jour));
            return t.ExecuteScalar() != null;
        }
    }
}
