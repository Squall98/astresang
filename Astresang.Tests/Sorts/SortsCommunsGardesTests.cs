using System;
using System.IO;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Sorts
{
    /// <summary>
    /// Un sort commun donné à tous qui passe « à gagner » reste aux personnages existants (étape
    /// D1b-261d, DV.201) : une ligne apprise par personnage, une seule fois.
    /// </summary>
    public class SortsCommunsGardesTests
    {
        private static SqliteConnection Base(params long[] persos)
        {
            var c = new SqliteConnection("Data Source=:memory:");
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "CREATE TABLE Characters (Id INTEGER PRIMARY KEY, Name TEXT);" +
                            "CREATE TABLE CharacterSpellChoices (CharacterId INTEGER NOT NULL, PairId INTEGER NOT NULL, SpellId INTEGER NOT NULL, PRIMARY KEY (CharacterId, PairId));";
            q.ExecuteNonQuery();
            foreach (long p in persos)
            {
                using var i = c.CreateCommand();
                i.CommandText = "INSERT INTO Characters (Id, Name) VALUES ($i, 'x');";
                i.Parameters.AddWithValue("$i", p);
                i.ExecuteNonQuery();
            }
            return c;
        }

        private static long Compter(SqliteConnection c, string sql)
        {
            using var q = c.CreateCommand();
            q.CommandText = sql;
            return (long)q.ExecuteScalar()!;
        }

        [Fact]
        public void Chaque_personnage_existant_garde_le_sort_une_fois()
        {
            using var c = Base(1, 2, 3);
            var faits = SortsCommunsGardes.Appliquer(c, new[] { 368 }, DateTime.UtcNow);
            Assert.Equal(3, faits[368]);
            Assert.Equal(3, Compter(c, "SELECT COUNT(*) FROM CharacterSpellChoices WHERE PairId = -368 AND SpellId = 368;"));

            // Un personnage créé après le passage ne reçoit rien au redémarrage suivant.
            using (var i = c.CreateCommand()) { i.CommandText = "INSERT INTO Characters (Id, Name) VALUES (4, 'y');"; i.ExecuteNonQuery(); }
            Assert.Empty(SortsCommunsGardes.Appliquer(c, new[] { 368 }, DateTime.UtcNow));
            Assert.Equal(0, Compter(c, "SELECT COUNT(*) FROM CharacterSpellChoices WHERE CharacterId = 4;"));
            Assert.Equal(1, Compter(c, "SELECT COUNT(*) FROM AstresangMigrations WHERE Name = 'sorts-gardes-368';"));
        }

        [Fact]
        public void Une_variante_deja_apprise_n_est_pas_doublee()
        {
            var paire = SpellTable.PairOf(368)!;   // Libération / Attraction
            using var c = Base(1, 2);
            using (var i = c.CreateCommand())
            {
                i.CommandText = "INSERT INTO CharacterSpellChoices VALUES (1, $k, $s);";
                i.Parameters.AddWithValue("$k", SpellTable.CleDeSortAppris(paire.Variant));
                i.Parameters.AddWithValue("$s", paire.Variant);
                i.ExecuteNonQuery();
            }
            Assert.Equal(1, SortsCommunsGardes.Appliquer(c, new[] { 368 }, DateTime.UtcNow)[368]);
            Assert.Equal(1, Compter(c, "SELECT COUNT(*) FROM CharacterSpellChoices WHERE CharacterId = 1;"));
        }

        [Fact]
        public void Seules_les_paires_marquees_sont_gardees()
        {
            string f = Path.Combine(Path.GetTempPath(), $"gardes-{Guid.NewGuid():N}.json");
            File.WriteAllText(f, "{\"a_gagner\":[{\"base\":366},{\"base\":368,\"garder_aux_existants\":true},{\"base\":18646,\"garder_aux_existants\":false}]}");
            try
            {
                Assert.Equal(new[] { 368 }, SortsCommunsGardes.LireLesGardes(f));
                File.WriteAllText(f, "{ pas du json");
                Assert.Empty(SortsCommunsGardes.LireLesGardes(f));
            }
            finally { File.Delete(f); }
            Assert.Empty(SortsCommunsGardes.LireLesGardes(f));
        }

        [Fact]
        public void Le_fichier_du_serveur_marque_maitrise_des_invocations()
        {
            // Étape D1b-235 (DV.210) : Maîtrise des Invocations passe « à gagner » et reste aux existants ;
            // Libération reste donnée à tous (question du bilan D1b-261d).
            string fichier = Path.Combine(Astresang.Launcher.Paths.Root, "datos", "sorts_communs_a_gagner.json");
            Assert.Equal(new[] { 18646 }, SortsCommunsGardes.LireLesGardes(fichier));
        }
    }
}
