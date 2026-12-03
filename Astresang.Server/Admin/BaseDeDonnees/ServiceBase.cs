using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Astresang.Launcher;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.BaseDeDonnees
{
    /// <summary>
    /// L'interrupteur d'écriture de la page SQL [V.9] : coupé au départ (voie sûre), dangereux en production,
    /// où la base se lit seulement. Il se change dans le panel (page « Écriture de la base ») ou par
    /// <c>.reglage base.ecriture oui</c> ; les deux demandent un droit du fondateur seul.
    /// </summary>
    internal sealed class ReglagesBase : IDeclareReglages
    {
        public const string Module = "Base de données";
        public const string Ecriture = "base.ecriture";
        public const string SauvegardesGardees = "base.sauvegardes_gardees";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Ecriture, Module,
                "Permettre d'écrire dans la base depuis la page SQL du panel (fondateur seul, une copie de la base avant chaque écriture). " +
                "Coupé : lecture seule.", false) with
            {
                Dangereux = v => v == "true",
                PourquoiDangereux = "en production, la base se lit seulement depuis le panel",
            };
            yield return Reglage.Nombre(SauvegardesGardees, Module,
                "Nombre de copies gardées, faites avant chaque écriture depuis la page SQL (les plus anciennes partent).", 30, 1, 1000);
        }
    }

    /// <summary>Une base que la page SQL peut ouvrir.</summary>
    public sealed record BaseConnue(string Nom, string Chemin, long Octets, bool Inscriptible);

    /// <summary>Ce que rend une requête : les colonnes, les lignes (texte), et ce qu'il faut savoir.</summary>
    public sealed record ResultatRequete(bool Ok, string Erreur, IReadOnlyList<string> Colonnes, IReadOnlyList<string?[]> Lignes,
                                         bool Coupe, int Modifiees, long Millisecondes, string Sauvegarde = "");

    /// <summary>
    /// La page SQL du panel (étape DP-17) [V.9] : lire une base du serveur, et y écrire pendant le
    /// développement et la bêta si l'interrupteur le permet.
    ///
    /// Les garde-fous :
    /// <list type="bullet">
    /// <item>une lecture ouvre la base <b>en lecture seule</b> (SQLite refuse alors toute écriture, quoi qu'on tape) ;</item>
    /// <item>pas d'<c>ATTACH</c>, de <c>VACUUM</c> ni d'extension : une requête ne touche que la base choisie, et n'écrit aucun fichier ;</item>
    /// <item>le journal du staff ne s'écrit jamais d'ici (« impossible à modifier, le fondateur compris », S2.15) ;</item>
    /// <item>avant chaque écriture, une copie vérifiée de la base (<c>bases\backups\panel-sql\</c>), et tout se fait dans une transaction ;</item>
    /// <item>500 lignes au plus, 2 000 caractères par case, 15 secondes au plus.</item>
    /// </list>
    /// </summary>
    public static class ServiceBase
    {
        public const int MaxLignes = 500;
        public const int MaxCase = 2000;
        public const int MaxRequete = 20_000;
        public static readonly TimeSpan Delai = TimeSpan.FromSeconds(15);

        /// <summary>Jamais écrite d'ici.</summary>
        public static readonly IReadOnlySet<string> JamaisEcrites = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "journal-staff.db" };

        private static readonly Regex Interdit = new(@"\b(ATTACH|DETACH|VACUUM|LOAD_EXTENSION)\b",
                                                     RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Pour les tests : le dossier des bases (null = celui du serveur).</summary>
        internal static Func<IEnumerable<string>>? FichiersEssai;

        /// <summary>Les bases du serveur : celles du dossier des bases, plus <c>auth.db</c> si elle est ailleurs (monde de test).</summary>
        public static List<BaseConnue> Bases()
        {
            IEnumerable<string> fichiers = FichiersEssai?.Invoke() ?? FichiersDuServeur();
            return fichiers.Where(File.Exists)
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(f => new BaseConnue(Path.GetFileName(f), f, new FileInfo(f).Length, !JamaisEcrites.Contains(Path.GetFileName(f))))
                .GroupBy(b => b.Nom, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                .OrderBy(b => b.Nom, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static IEnumerable<string> FichiersDuServeur()
        {
            var liste = new List<string>();
            try { liste.AddRange(Directory.GetFiles(Paths.DatabaseDir, "*.db", SearchOption.TopDirectoryOnly)); } catch (Exception) { }
            try { liste.Add(Paths.AuthDb); } catch (Exception) { }
            return liste;
        }

        public static BaseConnue? Trouver(string nom)
            => Bases().FirstOrDefault(b => string.Equals(b.Nom, (nom ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>Les tables et vues d'une base, avec leurs colonnes (pour aider à écrire la requête).</summary>
        public static List<object> Tables(BaseConnue b)
        {
            var tables = new List<object>();
            using var c = Ouvrir(b.Chemin, ecrire: false);
            var noms = new List<(string Nom, string Genre)>();
            using (var q = c.CreateCommand())
            {
                q.CommandText = "SELECT name, type FROM sqlite_schema WHERE type IN ('table','view') AND name NOT LIKE 'sqlite_%' ORDER BY name;";
                using var r = q.ExecuteReader();
                while (r.Read()) noms.Add((r.GetString(0), r.GetString(1)));
            }
            foreach (var (nom, genre) in noms)
            {
                var colonnes = new List<string>();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT name FROM pragma_table_info($t);";
                q.Parameters.AddWithValue("$t", nom);
                using var r = q.ExecuteReader();
                while (r.Read()) colonnes.Add(r.GetString(0));
                tables.Add(new { nom, genre, colonnes });
            }
            return tables;
        }

        /// <summary>Pourquoi ce texte est refusé avant même d'ouvrir la base, ou null.</summary>
        public static string? Refus(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) return "La requête est vide.";
            if (sql.Length > MaxRequete) return $"La requête dépasse {MaxRequete} caractères.";
            var m = Interdit.Match(sql);
            if (m.Success) return $"« {m.Value.ToUpperInvariant()} » n'est pas permis ici : une requête ne touche que la base choisie.";
            return null;
        }

        /// <summary>
        /// Lance la requête. En lecture, la base est ouverte en lecture seule. En écriture, une copie vérifiée
        /// de la base est faite avant, puis la requête passe dans une transaction (annulée si elle échoue).
        /// </summary>
        /// <param name="sauvegarder">Fait la copie et rend son dossier (null : pas de copie, tests).</param>
        public static ResultatRequete Lancer(BaseConnue b, string sql, bool ecrire, Func<string, string>? sauvegarder = null)
        {
            if (Refus(sql) is { } refus) return Echec(refus);
            if (ecrire && !b.Inscriptible) return Echec($"{b.Nom} ne s'écrit jamais depuis le panel.");

            var chrono = Stopwatch.StartNew();
            string copie = "";
            try
            {
                if (ecrire && sauvegarder != null) copie = sauvegarder(b.Chemin);

                using var c = Ouvrir(b.Chemin, ecrire);
                using var tx = ecrire ? c.BeginTransaction() : null;
                using var q = c.CreateCommand();
                q.Transaction = tx;
                q.CommandText = sql;
                q.CommandTimeout = (int)Delai.TotalSeconds;

                using var minuterie = new Timer(_ => { try { q.Cancel(); } catch (Exception) { } }, null, Delai, Timeout.InfiniteTimeSpan);
                var colonnes = new List<string>();
                var lignes = new List<string?[]>();
                bool coupe = false;
                int modifiees;
                using (var r = q.ExecuteReader())
                {
                    // Plusieurs instructions : on montre le dernier résultat qui a des colonnes.
                    do
                    {
                        if (r.FieldCount == 0) continue;
                        colonnes.Clear();
                        lignes.Clear();
                        coupe = false;
                        for (int i = 0; i < r.FieldCount; i++) colonnes.Add(r.GetName(i));
                        while (r.Read())
                        {
                            if (lignes.Count >= MaxLignes) { coupe = true; break; }
                            var ligne = new string?[r.FieldCount];
                            for (int i = 0; i < r.FieldCount; i++) ligne[i] = Case(r, i);
                            lignes.Add(ligne);
                        }
                    } while (r.NextResult());
                    modifiees = r.RecordsAffected;
                }
                tx?.Commit();
                return new ResultatRequete(true, "", colonnes, lignes, coupe, Math.Max(0, modifiees), chrono.ElapsedMilliseconds, copie);
            }
            catch (SqliteException ex)
            {
                string texte = ex.SqliteErrorCode == 8 // SQLITE_READONLY
                    ? "Cette requête écrit dans la base : en lecture, la base est ouverte en lecture seule. Rien n'a changé."
                    : ex.SqliteErrorCode == 9 // SQLITE_INTERRUPT
                        ? $"Arrêtée au bout de {Delai.TotalSeconds:0} secondes. Rien n'a changé."
                        : "SQLite : " + ex.Message.Replace("SQLite Error ", "", StringComparison.Ordinal);
                return Echec(texte, copie, chrono.ElapsedMilliseconds);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                return Echec(ex.Message, copie, chrono.ElapsedMilliseconds);
            }
        }

        private static ResultatRequete Echec(string erreur, string copie = "", long ms = 0)
            => new(false, erreur, Array.Empty<string>(), Array.Empty<string?[]>(), false, 0, ms, copie);

        private static string? Case(SqliteDataReader r, int i)
        {
            if (r.IsDBNull(i)) return null;
            object v = r.GetValue(i);
            string texte = v is byte[] octets ? $"<{octets.Length} octets>" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "";
            return texte.Length > MaxCase ? texte[..MaxCase] + "…" : texte;
        }

        private static SqliteConnection Ouvrir(string chemin, bool ecrire)
        {
            var chaine = new SqliteConnectionStringBuilder
            {
                DataSource = chemin,
                Mode = ecrire ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 5,
            }.ToString();
            var c = new SqliteConnection(chaine);
            c.Open();
            return c;
        }
    }
}
