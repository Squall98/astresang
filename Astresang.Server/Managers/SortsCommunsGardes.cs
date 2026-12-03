using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Astresang.Server.Reglages.Demarrage;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Les sorts communs donnés à tous qui passent « à gagner » (étape D1b-261d, DV.201) : les
    /// personnages qui existent déjà les <b>gardent</b>. Une paire de
    /// <c>datos/sorts_communs_a_gagner.json</c> marquée <c>"garder_aux_existants": true</c> reçoit,
    /// une seule fois, une ligne « sort appris » (clé négative de D1a-53) pour chaque personnage
    /// présent à ce moment-là ; un personnage créé ensuite doit la gagner comme à l'officiel.
    /// </summary>
    /// <remarks>
    /// Le passage est noté « sorts-gardes-&lt;base&gt; » dans <c>AstresangMigrations</c> : un
    /// redémarrage ne redonne rien, et retirer puis remettre la ligne ne rouvre pas la porte.
    /// Une ligne déjà là (base ou variante apprise) n'est pas touchée.
    /// </remarks>
    public static class SortsCommunsGardes
    {
        /// <summary>Le nom du passage dans <c>AstresangMigrations</c>.</summary>
        internal static string NomDuPassage(int base_) => $"sorts-gardes-{base_}";

        /// <summary>Les bases marquées <c>garder_aux_existants</c> ; fichier absent ou illisible : aucune.</summary>
        internal static List<int> LireLesGardes(string fichier)
        {
            var bases = new List<int>();
            if (!File.Exists(fichier)) return bases;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
                foreach (var sort in doc.RootElement.GetProperty("a_gagner").EnumerateArray())
                {
                    if (sort.TryGetProperty("garder_aux_existants", out var g) && g.ValueKind == JsonValueKind.True)
                        bases.Add(sort.GetProperty("base").GetInt32());
                }
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IOException)
            {
                Console.WriteLine($"[Sorts gardés] sorts_communs_a_gagner.json illisible, rien n'est donné : {ex.Message}");
                bases.Clear();
            }
            return bases;
        }

        /// <summary>
        /// Donne la ligne « sort appris » de chaque base à tous les personnages de la base ouverte,
        /// une fois par base. Rend, par base nouvellement passée, le nombre de lignes ajoutées.
        /// </summary>
        internal static Dictionary<int, int> Appliquer(SqliteConnection connexion, IEnumerable<int> bases, DateTime maintenant)
        {
            var faits = new Dictionary<int, int>();
            using (var creer = connexion.CreateCommand())
            {
                creer.CommandText = "CREATE TABLE IF NOT EXISTS AstresangMigrations (Name TEXT PRIMARY KEY, AppliedAt TEXT NOT NULL);";
                creer.ExecuteNonQuery();
            }

            foreach (int b in bases)
            {
                using var tx = connexion.BeginTransaction();
                using (var deja = connexion.CreateCommand())
                {
                    deja.Transaction = tx;
                    deja.CommandText = "SELECT 1 FROM AstresangMigrations WHERE Name = $n;";
                    deja.Parameters.AddWithValue("$n", NomDuPassage(b));
                    if (deja.ExecuteScalar() != null) { tx.Rollback(); continue; }
                }

                int lignes = 0;
                var paire = SpellTable.PairOf(b);
                using (var donner = connexion.CreateCommand())
                {
                    donner.Transaction = tx;
                    // Un personnage qui a déjà appris la base ou la variante garde sa ligne telle quelle.
                    donner.CommandText =
                        "INSERT OR IGNORE INTO CharacterSpellChoices (CharacterId, PairId, SpellId) " +
                        "SELECT c.Id, $cle, $sort FROM Characters c WHERE NOT EXISTS (" +
                        "  SELECT 1 FROM CharacterSpellChoices s WHERE s.CharacterId = c.Id AND s.PairId IN ($cle, $cleVariante));";
                    donner.Parameters.AddWithValue("$cle", SpellTable.CleDeSortAppris(b));
                    donner.Parameters.AddWithValue("$sort", b);
                    donner.Parameters.AddWithValue("$cleVariante",
                        paire != null && paire.Variant != 0 ? SpellTable.CleDeSortAppris(paire.Variant) : SpellTable.CleDeSortAppris(b));
                    lignes = donner.ExecuteNonQuery();
                }

                using (var noter = connexion.CreateCommand())
                {
                    noter.Transaction = tx;
                    noter.CommandText = "INSERT INTO AstresangMigrations (Name, AppliedAt) VALUES ($n, $q);";
                    noter.Parameters.AddWithValue("$n", NomDuPassage(b));
                    noter.Parameters.AddWithValue("$q", maintenant.ToString("o"));
                    noter.ExecuteNonQuery();
                }
                tx.Commit();
                faits[b] = lignes;
            }
            return faits;
        }

        /// <summary>Au démarrage, après la base et les sorts.</summary>
        internal static void Demarrer()
        {
            string fichier = Path.Combine(Astresang.Launcher.Paths.Root, "datos", "sorts_communs_a_gagner.json");
            var bases = LireLesGardes(fichier);
            if (bases.Count == 0) return;
            try
            {
                using var connexion = new SqliteConnection(DatabaseManager.WorldConnectionString);
                connexion.Open();
                foreach (var (b, n) in Appliquer(connexion, bases, DateTime.UtcNow))
                    Console.WriteLine($"[Sorts gardés] sort {b} : passé « à gagner », gardé par les {n} personnage(s) existant(s).");
            }
            catch (SqliteException ex)
            {
                Console.WriteLine($"[Sorts gardés] base inaccessible, rien n'est donné ce démarrage : {ex.Message}");
            }
        }
    }

    /// <summary>Le module de <see cref="SortsCommunsGardes"/>.</summary>
    internal sealed class ModuleSortsCommunsGardes : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("SortsGardes",
                "les sorts communs passés « à gagner » gardés par les personnages existants",
                SortsCommunsGardes.Demarrer) { Essentiel = true, Apres = new[] { "Database", "Spells" } };
        }
    }
}
