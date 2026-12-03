using System;
using Astresang.Core.Securite;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.JournalDuStaff
{
    /// <summary>Une ligne du journal du staff : qui, quoi, sur quoi, et son maillon de la chaîne.</summary>
    /// <param name="Origine">D'où vient le geste : « panel », « lanceur », « jeu ».</param>
    /// <param name="Details">Du JSON choisi par l'appelant ; jamais un corps de requête ni un jeton.</param>
    public sealed record LigneStaff(long N, string Quand, string Origine, long Compte, string Nom, string Action,
                                    string Cible, string Details, string Precedente, string Empreinte);

    /// <summary>Une ancre envoyée hors du serveur : « à ce jour, la ligne N avait cette empreinte ».</summary>
    public sealed record AncreStaff(long Numero, string Jour, long N, string Empreinte, string EnvoyeeLe);

    /// <summary>Ce qu'a donné le contrôle de la chaîne.</summary>
    /// <param name="Lignes">Le numéro de la dernière ligne lue (0 : journal vide).</param>
    /// <param name="PremiereFausse">La première ligne qui ne va pas, ou 0.</param>
    /// <param name="Empreinte">L'empreinte de la dernière ligne, celle qu'on ancre.</param>
    public sealed record ControleChaine(bool Ok, long Lignes, long PremiereFausse, string Raison, string Empreinte);

    /// <summary>
    /// <c>bases\journal-staff.db</c> : le journal du staff, qu'on ne peut ni modifier ni effacer,
    /// le fondateur compris [S2.15, D1].
    ///
    /// Trois protections, chacune pour ce que la précédente ne couvre pas :
    /// <list type="bullet">
    /// <item>des déclencheurs SQLite refusent UPDATE et DELETE : aucune erreur de code, aucune
    /// requête du panel ne peut toucher une ligne ;</item>
    /// <item>chaque ligne contient l'empreinte de la précédente : modifier, retirer ou insérer une
    /// ligne en contournant les déclencheurs casse la chaîne à cet endroit ;</item>
    /// <item>une ancre part chaque jour hors du serveur (<see cref="AncrageStaff"/>) : refaire toute
    /// la chaîne à la main, ou couper la fin du journal, ne colle plus avec ce qui a été envoyé.</item>
    /// </list>
    ///
    /// Rien n'efface ce journal. L'export mensuel (5.8, DP-09) sort les vieilles lignes vers une archive
    /// chiffrée : la base repart alors d'une <b>reprise</b> (numéro et empreinte de la dernière ligne
    /// sortie), à laquelle la ligne suivante reste accrochée. Sa durée de garde finale se décide à
    /// l'ouverture [RF.20] : d'ici là, ces archives ne s'expirent pas.
    /// </summary>
    public sealed class MagasinJournalStaff
    {
        /// <summary>Ce qui précède la toute première ligne.</summary>
        public const string Origine = "0000000000000000000000000000000000000000000000000000000000000000";

        private readonly string _chaine;
        private readonly object _verrou = new();

        public string Chemin { get; }

        public MagasinJournalStaff(string chemin)
        {
            Chemin = chemin;
            string? dossier = Path.GetDirectoryName(chemin);
            if (!string.IsNullOrEmpty(dossier)) Directory.CreateDirectory(dossier);
            _chaine = new SqliteConnectionStringBuilder { DataSource = chemin, Pooling = false }.ToString();

            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE IF NOT EXISTS Lignes (" +
                "  N INTEGER PRIMARY KEY," +
                "  Quand TEXT NOT NULL," +
                "  Origine TEXT NOT NULL," +
                "  Compte INTEGER NOT NULL," +
                "  Nom TEXT NOT NULL," +
                "  Action TEXT NOT NULL," +
                "  Cible TEXT NOT NULL," +
                "  Details TEXT NOT NULL," +
                "  Precedente TEXT NOT NULL," +
                "  Empreinte TEXT NOT NULL);" +
                "CREATE TABLE IF NOT EXISTS Ancres (" +
                "  Numero INTEGER PRIMARY KEY AUTOINCREMENT," +
                "  Jour TEXT NOT NULL," +
                "  N INTEGER NOT NULL," +
                "  Empreinte TEXT NOT NULL," +
                "  EnvoyeeLe TEXT NOT NULL);" +
                "CREATE TABLE IF NOT EXISTS Reprise (" +
                "  N INTEGER PRIMARY KEY," +
                "  Empreinte TEXT NOT NULL," +
                "  Archive TEXT NOT NULL," +
                "  SortieLe TEXT NOT NULL);" +
                Garde("Lignes") + Garde("Ancres") + Garde("Reprise");
            cmd.ExecuteNonQuery();
        }

        private static string Garde(string table) =>
            $"CREATE TRIGGER IF NOT EXISTS {table}_pas_de_modification BEFORE UPDATE ON {table} " +
            "BEGIN SELECT RAISE(ABORT, 'le journal du staff ne se modifie pas'); END;" +
            $"CREATE TRIGGER IF NOT EXISTS {table}_pas_d_effacement BEFORE DELETE ON {table} " +
            "BEGIN SELECT RAISE(ABORT, 'le journal du staff ne s''efface pas'); END;";

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_chaine);
            c.Open();
            return c;
        }

        /// <summary>L'empreinte d'une ligne : chaque champ préfixé de sa longueur, pour qu'on ne puisse pas en déplacer un morceau vers le voisin.</summary>
        public static string Calculer(string precedente, long n, string quand, string origine, long compte, string nom,
                                      string action, string cible, string details)
        {
            var texte = new StringBuilder();
            void Champ(string v) => texte.Append(v.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(v).Append('\n');
            Champ(precedente);
            Champ(n.ToString(CultureInfo.InvariantCulture));
            Champ(quand);
            Champ(origine);
            Champ(compte.ToString(CultureInfo.InvariantCulture));
            Champ(nom);
            Champ(action);
            Champ(cible);
            Champ(details);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(texte.ToString()))).ToLowerInvariant();
        }

        /// <summary>Ajoute une ligne au bout de la chaîne et la rend.</summary>
        public LigneStaff Ajouter(DateTime quandUtc, string origine, long compte, string nom, string action,
                                  string cible, string details)
        {
            details = MasquageJournal.Json(details);
            cible = MasquageJournal.Texte(cible);
            nom = MasquageJournal.Texte(nom);
            string quand = quandUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
            lock (_verrou)
            {
                using var c = Ouvrir();
                using var tx = c.BeginTransaction();

                // Une base qui vient de sortir toutes ses lignes continue après la dernière sortie.
                long n = 1;
                string precedente = Origine;
                if (Reprise(c, tx) is { } reprise) (n, precedente) = (reprise.N + 1, reprise.Empreinte);
                using (var cmd = c.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "SELECT N, Empreinte FROM Lignes ORDER BY N DESC LIMIT 1;";
                    using var r = cmd.ExecuteReader();
                    if (r.Read())
                    {
                        n = r.GetInt64(0) + 1;
                        precedente = r.GetString(1);
                    }
                }

                string empreinte = Calculer(precedente, n, quand, origine, compte, nom, action, cible, details);
                using (var cmd = c.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText =
                        "INSERT INTO Lignes (N, Quand, Origine, Compte, Nom, Action, Cible, Details, Precedente, Empreinte) " +
                        "VALUES ($n, $quand, $origine, $compte, $nom, $action, $cible, $details, $precedente, $empreinte);";
                    cmd.Parameters.AddWithValue("$n", n);
                    cmd.Parameters.AddWithValue("$quand", quand);
                    cmd.Parameters.AddWithValue("$origine", origine);
                    cmd.Parameters.AddWithValue("$compte", compte);
                    cmd.Parameters.AddWithValue("$nom", nom);
                    cmd.Parameters.AddWithValue("$action", action);
                    cmd.Parameters.AddWithValue("$cible", cible);
                    cmd.Parameters.AddWithValue("$details", details);
                    cmd.Parameters.AddWithValue("$precedente", precedente);
                    cmd.Parameters.AddWithValue("$empreinte", empreinte);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
                return new LigneStaff(n, quand, origine, compte, nom, action, cible, details, precedente, empreinte);
            }
        }

        /// <summary>Les dernières lignes, la plus récente d'abord ; <paramref name="avant"/> &gt; 0 pour continuer plus haut.</summary>
        public List<LigneStaff> Dernieres(int combien, long avant = 0)
        {
            var lignes = new List<LigneStaff>();
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT N, Quand, Origine, Compte, Nom, Action, Cible, Details, Precedente, Empreinte " +
                              "FROM Lignes WHERE ($avant <= 0 OR N < $avant) ORDER BY N DESC LIMIT $combien;";
            cmd.Parameters.AddWithValue("$avant", avant);
            cmd.Parameters.AddWithValue("$combien", Math.Clamp(combien, 1, 1000));
            using var r = cmd.ExecuteReader();
            while (r.Read()) lignes.Add(Lire(r));
            return lignes;
        }

        /// <summary>
        /// Comme <see cref="Dernieres"/>, avec un filtre sur l'origine (l'onglet des gestes des MJ) et
        /// un texte cherché partout.
        /// </summary>
        /// <param name="origine">Vide : toutes ; sinon une origine, ou plusieurs séparées par des virgules (« jeu,console »).</param>
        public List<LigneStaff> Chercher(string origine, string texte, int combien, long avant = 0)
        {
            var lignes = new List<LigneStaff>();
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT N, Quand, Origine, Compte, Nom, Action, Cible, Details, Precedente, Empreinte FROM Lignes " +
                              "WHERE ($avant <= 0 OR N < $avant) AND ($origine = '' OR instr(',' || $origine || ',', ',' || Origine || ',') > 0) AND " +
                              "($texte = '' OR Nom LIKE $motif OR Action LIKE $motif OR Cible LIKE $motif OR Details LIKE $motif) " +
                              "ORDER BY N DESC LIMIT $combien;";
            cmd.Parameters.AddWithValue("$avant", avant);
            cmd.Parameters.AddWithValue("$origine", origine);
            cmd.Parameters.AddWithValue("$texte", texte);
            cmd.Parameters.AddWithValue("$motif", "%" + texte + "%");
            cmd.Parameters.AddWithValue("$combien", Math.Clamp(combien, 1, 1000));
            using var r = cmd.ExecuteReader();
            while (r.Read()) lignes.Add(Lire(r));
            return lignes;
        }

        /// <summary>Toutes les lignes de la base, dans l'ordre : le contrôle complet avec les archives.</summary>
        public IEnumerable<LigneStaff> Toutes()
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT N, Quand, Origine, Compte, Nom, Action, Cible, Details, Precedente, Empreinte FROM Lignes ORDER BY N;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) yield return Lire(r);
        }

        private static LigneStaff Lire(SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3),
            r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9));

        /// <summary>La dernière ancre envoyée, ou null.</summary>
        public AncreStaff? DerniereAncre()
        {
            var toutes = Ancres(derniereSeulement: true);
            return toutes.Count == 0 ? null : toutes[0];
        }

        /// <summary>Note qu'une ancre est partie.</summary>
        public void AjouterAncre(string jour, long n, string empreinte, DateTime envoyeeUtc)
        {
            lock (_verrou)
            {
                using var c = Ouvrir();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "INSERT INTO Ancres (Jour, N, Empreinte, EnvoyeeLe) VALUES ($jour, $n, $empreinte, $le);";
                cmd.Parameters.AddWithValue("$jour", jour);
                cmd.Parameters.AddWithValue("$n", n);
                cmd.Parameters.AddWithValue("$empreinte", empreinte);
                cmd.Parameters.AddWithValue("$le", envoyeeUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
                cmd.ExecuteNonQuery();
            }
        }

        internal List<AncreStaff> Ancres(bool derniereSeulement = false)
        {
            var ancres = new List<AncreStaff>();
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Numero, Jour, N, Empreinte, EnvoyeeLe FROM Ancres " +
                              (derniereSeulement ? "ORDER BY Numero DESC LIMIT 1;" : "ORDER BY Numero;");
            using var r = cmd.ExecuteReader();
            while (r.Read())
                ancres.Add(new AncreStaff(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetString(3), r.GetString(4)));
            return ancres;
        }

        /// <summary>
        /// Relit toute la chaîne : numéros qui se suivent, chaque ligne recalculée, chaque maillon
        /// accroché au précédent, chaque ancre retrouvée, gardes toujours en place.
        /// </summary>
        public ControleChaine Controler()
        {
            using var c = Ouvrir();

            string dernier = Origine;
            long attendu = 1;
            var reprise = Reprise(c);
            if (reprise != null) (dernier, attendu) = (reprise.Empreinte, reprise.N + 1);
            var empreintes = new Dictionary<long, string>();
            // Une ancre d'avant la reprise parle de lignes parties aux archives : le contrôle
            // complet (ArchivesJournaux.Controler) la vérifie, pas celui-ci.
            var ancres = Ancres().Where(a => reprise == null || a.N > reprise.N).ToList();
            foreach (var a in ancres) empreintes[a.N] = "";

            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT N, Quand, Origine, Compte, Nom, Action, Cible, Details, Precedente, Empreinte " +
                                  "FROM Lignes ORDER BY N;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var l = Lire(r);
                    if (l.N != attendu)
                        return new ControleChaine(false, l.N, attendu, $"la ligne {attendu} a disparu", dernier);
                    if (l.Precedente != dernier)
                        return new ControleChaine(false, l.N, l.N, "elle ne s'accroche pas à la ligne d'avant", dernier);
                    if (Calculer(l.Precedente, l.N, l.Quand, l.Origine, l.Compte, l.Nom, l.Action, l.Cible, l.Details) != l.Empreinte)
                        return new ControleChaine(false, l.N, l.N, "son contenu a changé", dernier);

                    dernier = l.Empreinte;
                    if (empreintes.ContainsKey(l.N)) empreintes[l.N] = l.Empreinte;
                    attendu++;
                }
            }
            long lignes = attendu - 1;

            foreach (var a in ancres)
            {
                if (a.N > lignes)
                    return new ControleChaine(false, lignes, lignes + 1,
                        $"l'ancre du {a.Jour} a vu la ligne {a.N}, qui n'existe plus", dernier);
                if (empreintes[a.N] != a.Empreinte)
                    return new ControleChaine(false, lignes, a.N,
                        $"la ligne {a.N} ne correspond plus à l'ancre du {a.Jour}", dernier);
            }

            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND " +
                                  "name IN ('Lignes_pas_de_modification','Lignes_pas_d_effacement'," +
                                  "'Ancres_pas_de_modification','Ancres_pas_d_effacement'," +
                                  "'Reprise_pas_de_modification','Reprise_pas_d_effacement');";
                if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) != 6)
                    return new ControleChaine(false, lignes, 0, "une garde de la base a été retirée", dernier);
            }

            return new ControleChaine(true, lignes, 0, "", dernier);
        }

        // ─── La sortie vers les archives (DP-09) ────────────────────────────────────────────

        /// <summary>Où la base repart : la dernière ligne sortie, ou null si rien n'est jamais sorti.</summary>
        public sealed record PointDeReprise(long N, string Empreinte, string Archive, string SortieLe);

        private static PointDeReprise? Reprise(SqliteConnection c, SqliteTransaction? tx = null)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT N, Empreinte, Archive, SortieLe FROM Reprise ORDER BY N DESC LIMIT 1;";
            using var r = cmd.ExecuteReader();
            return r.Read() ? new PointDeReprise(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3)) : null;
        }

        public PointDeReprise? Reprise()
        {
            using var c = Ouvrir();
            return Reprise(c);
        }

        /// <summary>Par mois (AAAA-MM), les lignes écrites avant la limite : combien, et de quel numéro à quel numéro.</summary>
        public List<(string Mois, long Lignes, long Premier, long Dernier)> MoisAvant(string limite)
        {
            var mois = new List<(string, long, long, long)>();
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT substr(Quand, 1, 7), COUNT(*), MIN(N), MAX(N) FROM Lignes WHERE Quand < $limite GROUP BY 1 ORDER BY 3;";
            cmd.Parameters.AddWithValue("$limite", limite);
            using var r = cmd.ExecuteReader();
            while (r.Read()) mois.Add((r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3)));
            return mois;
        }

        /// <summary>Copie des lignes dans une base neuve du même modèle : ce qui part dans l'archive.</summary>
        public void Copier(string cible, long premier, long dernier)
        {
            using var c = new MagasinJournalStaff(cible).Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "ATTACH DATABASE $source AS source;" +
                              "INSERT INTO main.Lignes SELECT * FROM source.Lignes WHERE N BETWEEN $premier AND $dernier;" +
                              "DETACH DATABASE source;";
            cmd.Parameters.AddWithValue("$source", Chemin);
            cmd.Parameters.AddWithValue("$premier", premier);
            cmd.Parameters.AddWithValue("$dernier", dernier);
            cmd.ExecuteNonQuery();
        }

        /// <summary>
        /// Sort de la base les lignes jusqu'à <paramref name="jusqua"/>, déjà vérifiées dans leur archive.
        /// </summary>
        /// <remarks>
        /// Les gardes de la base restent posées, on ne les retire jamais : une base neuve reçoit la reprise,
        /// les ancres et les lignes restantes, se contrôle, puis prend la place de l'ancienne d'un seul coup.
        /// Si quoi que ce soit rate, l'ancienne n'a pas bougé.
        /// </remarks>
        /// <returns>Le texte de ce qui a raté, ou null.</returns>
        public string? Sortir(long jusqua, string archive, DateTime quandUtc)
        {
            string neuve = Chemin + ".neuve";
            lock (_verrou)
            {
                var controle = Controler();
                if (!controle.Ok) return $"la chaîne ne se vérifie plus (ligne {controle.PremiereFausse} : {controle.Raison})";

                string? empreinte;
                using (var c = Ouvrir())
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "SELECT Empreinte FROM Lignes WHERE N = $n;";
                    cmd.Parameters.AddWithValue("$n", jusqua);
                    empreinte = cmd.ExecuteScalar() as string;
                }
                if (empreinte == null) return $"la ligne {jusqua} n'est pas dans la base";

                try
                {
                    if (File.Exists(neuve)) File.Delete(neuve);
                    var copie = new MagasinJournalStaff(neuve);
                    using (var c = copie.Ouvrir())
                    using (var cmd = c.CreateCommand())
                    {
                        cmd.CommandText = "ATTACH DATABASE $source AS source;" +
                                          "INSERT INTO main.Reprise SELECT * FROM source.Reprise;" +
                                          "INSERT INTO main.Reprise (N, Empreinte, Archive, SortieLe) VALUES ($n, $empreinte, $archive, $le);" +
                                          "INSERT INTO main.Ancres SELECT * FROM source.Ancres;" +
                                          "INSERT INTO main.Lignes SELECT * FROM source.Lignes WHERE N > $n;" +
                                          "DETACH DATABASE source;";
                        cmd.Parameters.AddWithValue("$source", Chemin);
                        cmd.Parameters.AddWithValue("$n", jusqua);
                        cmd.Parameters.AddWithValue("$empreinte", empreinte);
                        cmd.Parameters.AddWithValue("$archive", archive);
                        cmd.Parameters.AddWithValue("$le", quandUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
                        cmd.ExecuteNonQuery();
                    }

                    var verifiee = copie.Controler();
                    if (!verifiee.Ok || verifiee.Lignes != controle.Lignes)
                        return $"la base neuve ne se vérifie pas ({verifiee.Raison})";

                    // Une lecture en cours tient le fichier le temps d'une requête.
                    for (int essai = 0; ; essai++)
                    {
                        try
                        {
                            File.Move(neuve, Chemin, overwrite: true);
                            return null;
                        }
                        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && essai < 25)
                        {
                            System.Threading.Thread.Sleep(200);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
                {
                    return ex.Message;
                }
                finally
                {
                    try { if (File.Exists(neuve)) File.Delete(neuve); } catch (IOException) { }
                }
            }
        }
    }
}
