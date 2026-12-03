using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Journaux.Combats
{
    /// <summary>Un combattant tel qu'il était au début du combat (ou à son arrivée, pour une invocation).</summary>
    /// <param name="Fiche">Le reste de sa fiche en JSON : PV, PA, PM, caractéristiques, résistances, sorts…</param>
    public sealed record Combattant(long Id, string Nom, int Equipe, bool Monstre, int MonstreId, int Grade,
                                    int Niveau, long Personnage, int CaseDepart, string Fiche);

    /// <summary>Une ligne du journal d'un combat. <see cref="Donnees"/> est du JSON.</summary>
    public sealed record Evenement(int N, DateTime Quand, int Ronde, string Genre, long Qui, string Donnees);

    /// <summary>Ce qu'on sait d'un combat sans lire son journal.</summary>
    public sealed class ResumeCombat
    {
        public long Id;
        public long CombatServeur;
        public string Genre = "";
        public bool APlusieurs;
        public long Carte;
        public DateTime Debut;
        public DateTime? Fin;
        public string? Gagnant;
        public int Rondes;
        public bool Garde;
        public string? GardePar;
        public string? GardeMotif;
        public DateTime? SignaleLe;
        public string? SanctionJusquA;
        public string Personnages = "";
        public long Evenements;

        /// <summary>Le fichier d'archive où il est rangé, ou null s'il est dans la base vivante.</summary>
        public string? Archive;
    }

    /// <summary>Les durées de garde (réglables, voir <see cref="ReglagesCombats"/>).</summary>
    public sealed record ReglesPurge(int JoursSolo, int JoursAPlusieurs, int JoursSignale, int MoisArchives);

    /// <summary>Ce qu'une purge a fait.</summary>
    public sealed record BilanPurge(int Supprimes, int Archives, int ArchivesExpirees, int FichiersSupprimes, int Gardes);

    /// <summary>Ce qu'a donné « garder ce combat ».</summary>
    public enum ResultatGarde { Introuvable, Garde, DejaGarde, Retire, PasGarde }

    /// <summary>
    /// La base des journaux de combat, <c>bases\combats.db</c>, et ses archives mensuelles
    /// (<c>bases\archives\combats\combats-AAAA-MM.db</c>, même schéma).
    /// </summary>
    /// <remarks>
    /// Trois tables : <c>Combats</c> (une ligne par combat), <c>Combattants</c> (leur fiche au
    /// début), <c>Evenements</c> (le journal, dans l'ordre). Les dates sont en UTC, au format ISO
    /// (elles se trient comme du texte).
    ///
    /// La purge suit le tableau du cahier (5.8, RF.20) : un combat solo part au bout de 15 jours
    /// sans archive ; un combat à plusieurs au bout de 15 jours, et un combat signalé au bout de 30,
    /// vers l'archive de son mois, gardée 2 ans ; un combat gardé (« .garder ») ou lié à une
    /// sanction en cours ne part jamais.
    /// </remarks>
    public sealed class MagasinCombats
    {
        internal const string FormatDate = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
        internal const string SansFin = "sans-fin";

        private readonly string _chemin;
        private readonly string _connexion;
        private readonly Func<DateTime> _horloge;

        public MagasinCombats(string chemin, string dossierArchives, Func<DateTime>? horloge = null)
            : this(chemin, dossierArchives, new SqliteConnectionStringBuilder { DataSource = chemin }.ToString(), horloge)
        {
        }

        internal MagasinCombats(string chemin, string dossierArchives, string connexion, Func<DateTime>? horloge)
        {
            _chemin = chemin;
            DossierArchives = dossierArchives;
            _connexion = connexion;
            _horloge = horloge ?? (() => DateTime.UtcNow);
        }

        public string Chemin => _chemin;
        public string DossierArchives { get; }

        // ─── Schéma ─────────────────────────────────────────────────────────────

        private static string[] Schema() => new[]
        {
            $@"CREATE TABLE IF NOT EXISTS Combats (
                   Id INTEGER PRIMARY KEY AUTOINCREMENT,
                   CombatServeur INTEGER NOT NULL,
                   Genre TEXT NOT NULL,
                   APlusieurs INTEGER NOT NULL,
                   Carte INTEGER NOT NULL,
                   CarteDuMonde INTEGER NOT NULL,
                   Debut TEXT NOT NULL,
                   Fin TEXT,
                   Gagnant TEXT,
                   Rondes INTEGER NOT NULL DEFAULT 0,
                   Personnages TEXT NOT NULL DEFAULT '',
                   Garde INTEGER NOT NULL DEFAULT 0,
                   GardeQuand TEXT,
                   GardePar TEXT,
                   GardeMotif TEXT,
                   SignaleLe TEXT,
                   SanctionJusquA TEXT)",
            $@"CREATE TABLE IF NOT EXISTS Combattants (
                   Combat INTEGER NOT NULL,
                   Id INTEGER NOT NULL,
                   Nom TEXT NOT NULL,
                   Equipe INTEGER NOT NULL,
                   Monstre INTEGER NOT NULL,
                   MonstreId INTEGER NOT NULL,
                   Grade INTEGER NOT NULL,
                   Niveau INTEGER NOT NULL,
                   Personnage INTEGER NOT NULL,
                   CaseDepart INTEGER NOT NULL,
                   Fiche TEXT NOT NULL,
                   PRIMARY KEY (Combat, Id))",
            $@"CREATE TABLE IF NOT EXISTS Evenements (
                   Combat INTEGER NOT NULL,
                   N INTEGER NOT NULL,
                   Quand TEXT NOT NULL,
                   Ronde INTEGER NOT NULL,
                   Genre TEXT NOT NULL,
                   Qui INTEGER NOT NULL,
                   Donnees TEXT NOT NULL,
                   PRIMARY KEY (Combat, N))",
            $"CREATE INDEX IF NOT EXISTS IX_Combats_Debut ON Combats (Debut)",
            $"CREATE INDEX IF NOT EXISTS IX_Combattants_Personnage ON Combattants (Personnage)",
        };

        /// <summary>Crée la base si besoin. Une base neuve se vide d'elle-même après une purge (auto_vacuum).</summary>
        public void Preparer()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_chemin))!);
            using var c = Ouvrir();
            Executer(c, "PRAGMA auto_vacuum = INCREMENTAL");
            Executer(c, "PRAGMA journal_mode = WAL");
            foreach (string sql in Schema()) Executer(c, sql);
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            Executer(c, "PRAGMA busy_timeout = 5000");
            return c;
        }

        private static void Executer(SqliteConnection c, string sql, SqliteTransaction? t = null,
                                     params (string, object?)[] p)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = sql;
            foreach (var (nom, valeur) in p) cmd.Parameters.AddWithValue(nom, valeur ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        internal static string Date(DateTime d) => d.ToUniversalTime().ToString(FormatDate, CultureInfo.InvariantCulture);

        internal static DateTime LireDate(string s)
            => DateTime.ParseExact(s, FormatDate, CultureInfo.InvariantCulture,
                                   DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

        // ─── Écrire un combat ───────────────────────────────────────────────────

        /// <summary>
        /// Le prochain numéro libre. Le journal numérote lui-même (sans attendre la base) : un seul
        /// serveur écrit dans une base (verrou de l'instance), et les numéros archivés ne
        /// reviennent jamais (AUTOINCREMENT).
        /// </summary>
        public long ProchainNumero()
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT MAX(IFNULL((SELECT seq FROM sqlite_sequence WHERE name = 'Combats'), 0), " +
                              "IFNULL((SELECT MAX(Id) FROM Combats), 0))";
            return Convert.ToInt64(cmd.ExecuteScalar()) + 1;
        }

        public void Ouvrir(long id, long combatServeur, string genre, bool aPlusieurs, long carte, long carteDuMonde,
                           DateTime debut, IEnumerable<Combattant> combattants, IEnumerable<long> personnages)
        {
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            Executer(c, "INSERT INTO Combats (Id, CombatServeur, Genre, APlusieurs, Carte, CarteDuMonde, Debut, Personnages) " +
                        "VALUES ($id, $cs, $g, $ap, $c, $cm, $d, $p)", t,
                ("$id", id), ("$cs", combatServeur), ("$g", genre), ("$ap", aPlusieurs ? 1 : 0), ("$c", carte),
                ("$cm", carteDuMonde), ("$d", Date(debut)),
                ("$p", " " + string.Join(" ", personnages.Distinct()) + " "));
            foreach (var x in combattants) AjouterCombattant(c, t, id, x);
            t.Commit();
        }

        public void AjouterCombattant(long combat, Combattant x)
        {
            using var c = Ouvrir();
            AjouterCombattant(c, null, combat, x);
        }

        private static void AjouterCombattant(SqliteConnection c, SqliteTransaction? t, long combat, Combattant x)
            => Executer(c, "INSERT OR IGNORE INTO Combattants VALUES ($co, $id, $n, $e, $m, $mi, $g, $nv, $p, $cd, $f)", t,
                ("$co", combat), ("$id", x.Id), ("$n", x.Nom ?? ""), ("$e", x.Equipe), ("$m", x.Monstre ? 1 : 0),
                ("$mi", x.MonstreId), ("$g", x.Grade), ("$nv", x.Niveau), ("$p", x.Personnage),
                ("$cd", x.CaseDepart), ("$f", x.Fiche ?? "{}"));

        public void Ajouter(long combat, IReadOnlyList<Evenement> evenements)
        {
            if (evenements.Count == 0) return;
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            foreach (var e in evenements)
            {
                Executer(c, "INSERT OR REPLACE INTO Evenements VALUES ($c, $n, $q, $r, $g, $qui, $d)", t,
                    ("$c", combat), ("$n", e.N), ("$q", Date(e.Quand)), ("$r", e.Ronde), ("$g", e.Genre),
                    ("$qui", e.Qui), ("$d", e.Donnees));
            }
            t.Commit();
        }

        public void Fermer(long combat, DateTime fin, string gagnant, int rondes)
        {
            using var c = Ouvrir();
            Executer(c, "UPDATE Combats SET Fin = $f, Gagnant = $g, Rondes = $r WHERE Id = $id", null,
                ("$f", Date(fin)), ("$g", gagnant), ("$r", rondes), ("$id", combat));
        }

        // ─── Garder, signaler, sanction ─────────────────────────────────────────

        /// <summary>
        /// Garde un combat sans limite de durée (ou retire la garde). Un combat déjà parti en
        /// archive revient dans la base vivante : c'est là que vivent les combats gardés.
        /// </summary>
        public ResultatGarde Garder(long id, bool garder, string par, string motif)
        {
            if (garder && !ExisteIci(id)) RamenerDeLArchive(id);

            using var c = Ouvrir();
            using var lire = c.CreateCommand();
            lire.CommandText = "SELECT Garde FROM Combats WHERE Id = $id";
            lire.Parameters.AddWithValue("$id", id);
            object? deja = lire.ExecuteScalar();
            if (deja == null) return ResultatGarde.Introuvable;
            bool etait = Convert.ToInt64(deja) != 0;

            if (garder)
            {
                if (etait) return ResultatGarde.DejaGarde;
                Executer(c, "UPDATE Combats SET Garde = 1, GardeQuand = $q, GardePar = $p, GardeMotif = $m WHERE Id = $id", null,
                    ("$q", Date(_horloge())), ("$p", par), ("$m", string.IsNullOrWhiteSpace(motif) ? null : motif.Trim()),
                    ("$id", id));
                return ResultatGarde.Garde;
            }

            if (!etait) return ResultatGarde.PasGarde;
            Executer(c, "UPDATE Combats SET Garde = 0, GardeQuand = $q, GardePar = $p, GardeMotif = $m WHERE Id = $id", null,
                ("$q", Date(_horloge())), ("$p", par), ("$m", "garde retirée" + (string.IsNullOrWhiteSpace(motif) ? "" : " : " + motif.Trim())),
                ("$id", id));
            return ResultatGarde.Retire;
        }

        /// <summary>Note qu'un combat a été signalé (le bouton « Signaler » viendra s'y brancher, S5.68).</summary>
        public bool Signaler(long id, DateTime quand)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE Combats SET SignaleLe = IFNULL(SignaleLe, $q) WHERE Id = $id";
            cmd.Parameters.AddWithValue("$q", Date(quand));
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }

        /// <summary>Lie un combat à une sanction, jusqu'à une date (null : sans fin). Il ne part plus tant qu'elle dure.</summary>
        public bool LierSanction(long id, DateTime? jusquA)
        {
            if (!ExisteIci(id)) RamenerDeLArchive(id);
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE Combats SET SanctionJusquA = $s WHERE Id = $id";
            cmd.Parameters.AddWithValue("$s", jusquA.HasValue ? Date(jusquA.Value) : SansFin);
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }

        private bool ExisteIci(long id)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM Combats WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteScalar() != null;
        }

        // ─── Lire ───────────────────────────────────────────────────────────────

        private const string ColonnesResume =
            "Id, CombatServeur, Genre, APlusieurs, Carte, Debut, Fin, Gagnant, Rondes, Garde, GardePar, GardeMotif, " +
            "SignaleLe, SanctionJusquA, Personnages, (SELECT COUNT(*) FROM Evenements e WHERE e.Combat = Combats.Id)";

        private static ResumeCombat LireResume(SqliteDataReader r, string? archive) => new ResumeCombat
        {
            Id = r.GetInt64(0),
            CombatServeur = r.GetInt64(1),
            Genre = r.GetString(2),
            APlusieurs = r.GetInt64(3) != 0,
            Carte = r.GetInt64(4),
            Debut = LireDate(r.GetString(5)),
            Fin = r.IsDBNull(6) ? null : LireDate(r.GetString(6)),
            Gagnant = r.IsDBNull(7) ? null : r.GetString(7),
            Rondes = r.GetInt32(8),
            Garde = r.GetInt64(9) != 0,
            GardePar = r.IsDBNull(10) ? null : r.GetString(10),
            GardeMotif = r.IsDBNull(11) ? null : r.GetString(11),
            SignaleLe = r.IsDBNull(12) ? null : LireDate(r.GetString(12)),
            SanctionJusquA = r.IsDBNull(13) ? null : r.GetString(13),
            Personnages = r.GetString(14).Trim(),
            Evenements = r.GetInt64(15),
            Archive = archive,
        };

        /// <summary>Un combat par son numéro : la base vivante, puis les archives.</summary>
        public ResumeCombat? Lire(long id)
        {
            using (var c = Ouvrir())
            {
                var r = LireDans(c, id, null);
                if (r != null) return r;
            }

            foreach (string fichier in Archives())
            {
                using var a = OuvrirArchive(fichier);
                var r = LireDans(a, id, Path.GetFileName(fichier));
                if (r != null) return r;
            }
            return null;
        }

        private static ResumeCombat? LireDans(SqliteConnection c, long id, string? archive)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT {ColonnesResume} FROM Combats WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? LireResume(r, archive) : null;
        }

        /// <summary>Les derniers combats de la base vivante (d'un personnage, ou de tous avec 0).</summary>
        public List<ResumeCombat> Derniers(long personnage, int combien)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT {ColonnesResume} FROM Combats " +
                              (personnage != 0 ? "WHERE Personnages LIKE $p " : "") +
                              "ORDER BY Id DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$p", $"% {personnage} %");
            cmd.Parameters.AddWithValue("$n", combien);
            using var r = cmd.ExecuteReader();
            var liste = new List<ResumeCombat>();
            while (r.Read()) liste.Add(LireResume(r, null));
            return liste;
        }

        /// <summary>Les derniers combats d'un fichier d'archive (l'écran « Ouvrir en lecture », DP-09). Vide si ce fichier n'en est pas une.</summary>
        public List<ResumeCombat> DerniersDans(string archive, long personnage, int combien)
        {
            var liste = new List<ResumeCombat>();
            if (Archives().All(f => Path.GetFileName(f) != archive)) return liste;
            using var c = OuvrirArchive(Path.Combine(DossierArchives, archive));
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT {ColonnesResume} FROM Combats " +
                              (personnage != 0 ? "WHERE Personnages LIKE $p " : "") +
                              "ORDER BY Id DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$p", $"% {personnage} %");
            cmd.Parameters.AddWithValue("$n", combien);
            using var r = cmd.ExecuteReader();
            while (r.Read()) liste.Add(LireResume(r, archive));
            return liste;
        }

        /// <summary>La base vivante, ou le fichier d'archive nommé s'il en est bien un.</summary>
        private SqliteConnection OuvrirDans(string? archive)
            => archive != null && Archives().Any(f => Path.GetFileName(f) == archive)
                ? OuvrirArchive(Path.Combine(DossierArchives, archive))
                : Ouvrir();

        /// <summary>Le journal d'un combat de la base vivante (ou de l'archive nommée), dans l'ordre.</summary>
        public List<Evenement> Journal(long id, string? archive = null)
        {
            using var c = OuvrirDans(archive);
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT N, Quand, Ronde, Genre, Qui, Donnees FROM Evenements WHERE Combat = $id ORDER BY N";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            var liste = new List<Evenement>();
            while (r.Read())
                liste.Add(new Evenement(r.GetInt32(0), LireDate(r.GetString(1)), r.GetInt32(2), r.GetString(3),
                                        r.GetInt64(4), r.GetString(5)));
            return liste;
        }

        /// <summary>Les combattants d'un combat de la base vivante (ou de l'archive nommée).</summary>
        public List<Combattant> Combattants(long id, string? archive = null)
        {
            using var c = OuvrirDans(archive);
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Id, Nom, Equipe, Monstre, MonstreId, Grade, Niveau, Personnage, CaseDepart, Fiche " +
                              "FROM Combattants WHERE Combat = $id ORDER BY Equipe, Id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            var liste = new List<Combattant>();
            while (r.Read())
                liste.Add(new Combattant(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetInt64(3) != 0,
                                         r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetInt64(7),
                                         r.GetInt32(8), r.GetString(9)));
            return liste;
        }

        // ─── Purge et archives ──────────────────────────────────────────────────

        private const string SanctionEnCours =
            "(SanctionJusquA IS NOT NULL AND (SanctionJusquA = 'sans-fin' OR SanctionJusquA > $maintenant))";

        /// <summary>
        /// Range la base vivante : chaque combat qui a fait son temps part à l'archive de son mois
        /// (à plusieurs, signalé) ou disparaît (solo) ; puis les archives trop vieilles se vident,
        /// sauf ce qui est lié à une sanction en cours.
        /// </summary>
        public BilanPurge Purger(ReglesPurge regles)
        {
            DateTime maintenant = _horloge();
            string m = Date(maintenant);
            string limiteSolo = Date(maintenant.AddDays(-regles.JoursSolo));
            string limitePlusieurs = Date(maintenant.AddDays(-regles.JoursAPlusieurs));
            string limiteSignale = Date(maintenant.AddDays(-regles.JoursSignale));

            var aArchiver = new List<(long Id, DateTime Debut)>();
            var aSupprimer = new List<long>();
            int gardes;

            using (var c = Ouvrir())
            {
                using (var cmd = c.CreateCommand())
                {
                    // La date qui compte : la fin du combat, ou son début s'il ne s'est jamais fini
                    // (serveur arrêté pendant le combat).
                    cmd.CommandText =
                        "SELECT Id, Debut, APlusieurs, SignaleLe IS NOT NULL, IFNULL(Fin, Debut) FROM Combats " +
                        $"WHERE Garde = 0 AND NOT {SanctionEnCours}";
                    cmd.Parameters.AddWithValue("$maintenant", m);
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        long id = r.GetInt64(0);
                        DateTime debut = LireDate(r.GetString(1));
                        bool plusieurs = r.GetInt64(2) != 0;
                        bool signale = r.GetInt64(3) != 0;
                        string date = r.GetString(4);

                        if (signale)
                        {
                            if (string.CompareOrdinal(date, limiteSignale) < 0) aArchiver.Add((id, debut));
                        }
                        else if (plusieurs)
                        {
                            if (string.CompareOrdinal(date, limitePlusieurs) < 0) aArchiver.Add((id, debut));
                        }
                        else if (string.CompareOrdinal(date, limiteSolo) < 0)
                        {
                            aSupprimer.Add(id);
                        }
                    }
                }

                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = $"SELECT COUNT(*) FROM Combats WHERE Garde = 1 OR {SanctionEnCours}";
                    cmd.Parameters.AddWithValue("$maintenant", m);
                    gardes = Convert.ToInt32(cmd.ExecuteScalar());
                }
            }

            foreach (var mois in aArchiver.GroupBy(x => FichierDuMois(x.Debut)))
                Deplacer(mois.Select(x => x.Id).ToList(), mois.Key);

            if (aSupprimer.Count > 0)
            {
                using var c = Ouvrir();
                using var t = c.BeginTransaction();
                foreach (long id in aSupprimer) Effacer(c, t, "", id);
                t.Commit();
            }

            var (expires, fichiers) = ExpirerLesArchives(regles.MoisArchives, maintenant);

            using (var c = Ouvrir()) Executer(c, "PRAGMA incremental_vacuum");

            return new BilanPurge(aSupprimer.Count, aArchiver.Count, expires, fichiers, gardes);
        }

        private static void Effacer(SqliteConnection c, SqliteTransaction? t, string b, long id)
        {
            Executer(c, $"DELETE FROM {b}Evenements WHERE Combat = $id", t, ("$id", id));
            Executer(c, $"DELETE FROM {b}Combattants WHERE Combat = $id", t, ("$id", id));
            Executer(c, $"DELETE FROM {b}Combats WHERE Id = $id", t, ("$id", id));
        }

        /// <summary>Le fichier d'archive du mois d'un combat.</summary>
        internal string FichierDuMois(DateTime debut)
            => Path.Combine(DossierArchives, $"combats-{debut.ToUniversalTime():yyyy-MM}.db");

        /// <summary>Les fichiers d'archive, du plus récent au plus ancien.</summary>
        public List<string> Archives()
        {
            if (!Directory.Exists(DossierArchives)) return new List<string>();
            return Directory.GetFiles(DossierArchives, "combats-????-??.db")
                            .OrderByDescending(f => f, StringComparer.Ordinal).ToList();
        }

        private static SqliteConnection OuvrirArchive(string fichier)
        {
            // Sans pool : une archive vidée doit pouvoir s'effacer tout de suite.
            var c = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = fichier, Pooling = false }.ToString());
            c.Open();
            return c;
        }

        /// <summary>Copie des combats de la base vivante vers un fichier d'archive, puis les efface d'ici.</summary>
        private void Deplacer(List<long> ids, string fichier)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fichier)!);
            using (var a = OuvrirArchive(fichier))
                foreach (string sql in Schema()) Executer(a, sql);

            using var c = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = _chemin, Pooling = false }.ToString());
            c.Open();
            Executer(c, "PRAGMA busy_timeout = 5000");
            Executer(c, "ATTACH DATABASE $f AS arch", null, ("$f", fichier));
            try
            {
                using var t = c.BeginTransaction();
                foreach (long id in ids)
                {
                    Executer(c, "INSERT OR REPLACE INTO arch.Combats SELECT * FROM main.Combats WHERE Id = $id", t, ("$id", id));
                    Executer(c, "INSERT OR REPLACE INTO arch.Combattants SELECT * FROM main.Combattants WHERE Combat = $id", t, ("$id", id));
                    Executer(c, "INSERT OR REPLACE INTO arch.Evenements SELECT * FROM main.Evenements WHERE Combat = $id", t, ("$id", id));
                    Effacer(c, t, "main.", id);
                }
                t.Commit();
            }
            finally
            {
                Executer(c, "DETACH DATABASE arch");
            }
        }

        /// <summary>L'inverse : un combat archivé qu'on veut garder revient dans la base vivante.</summary>
        private bool RamenerDeLArchive(long id)
        {
            foreach (string fichier in Archives())
            {
                using (var a = OuvrirArchive(fichier))
                {
                    if (LireDans(a, id, null) == null) continue;
                }

                using var c = new SqliteConnection(new SqliteConnectionStringBuilder
                    { DataSource = _chemin, Pooling = false }.ToString());
                c.Open();
                Executer(c, "PRAGMA busy_timeout = 5000");
                Executer(c, "ATTACH DATABASE $f AS arch", null, ("$f", fichier));
                try
                {
                    using var t = c.BeginTransaction();
                    Executer(c, "INSERT OR REPLACE INTO main.Combats SELECT * FROM arch.Combats WHERE Id = $id", t, ("$id", id));
                    Executer(c, "INSERT OR REPLACE INTO main.Combattants SELECT * FROM arch.Combattants WHERE Combat = $id", t, ("$id", id));
                    Executer(c, "INSERT OR REPLACE INTO main.Evenements SELECT * FROM arch.Evenements WHERE Combat = $id", t, ("$id", id));
                    Effacer(c, t, "arch.", id);
                    t.Commit();
                }
                finally
                {
                    Executer(c, "DETACH DATABASE arch");
                }
                return true;
            }
            return false;
        }

        /// <summary>
        /// Les archives de plus de <paramref name="mois"/> mois (comptés depuis la fin de leur
        /// mois) se vident, sauf les combats liés à une sanction en cours ; un fichier vide s'efface.
        /// </summary>
        private (int Combats, int Fichiers) ExpirerLesArchives(int mois, DateTime maintenant)
        {
            int combats = 0, fichiers = 0;
            foreach (string fichier in Archives())
            {
                string nom = Path.GetFileNameWithoutExtension(fichier); // combats-AAAA-MM
                if (!DateTime.TryParseExact(nom.Substring("combats-".Length), "yyyy-MM", CultureInfo.InvariantCulture,
                                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                                            out DateTime debutDuMois)) continue;
                if (debutDuMois.AddMonths(1 + mois) > maintenant) continue;

                long restants;
                using (var a = OuvrirArchive(fichier))
                {
                    var ids = new List<long>();
                    using (var cmd = a.CreateCommand())
                    {
                        cmd.CommandText = $"SELECT Id FROM Combats WHERE Garde = 0 AND NOT {SanctionEnCours}";
                        cmd.Parameters.AddWithValue("$maintenant", Date(maintenant));
                        using var r = cmd.ExecuteReader();
                        while (r.Read()) ids.Add(r.GetInt64(0));
                    }
                    using (var t = a.BeginTransaction())
                    {
                        foreach (long id in ids) Effacer(a, t, "", id);
                        t.Commit();
                    }
                    combats += ids.Count;

                    using var compter = a.CreateCommand();
                    compter.CommandText = "SELECT COUNT(*) FROM Combats";
                    restants = Convert.ToInt64(compter.ExecuteScalar());
                    if (restants > 0) Executer(a, "VACUUM");
                }

                if (restants == 0)
                {
                    File.Delete(fichier);
                    fichiers++;
                }
            }
            return (combats, fichiers);
        }
    }
}
