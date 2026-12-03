using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.JournauxDuServeur
{
    /// <summary>Une ligne du journal d'activité, telle qu'elle se relit.</summary>
    public sealed record LigneJournal(long N, string Quand, string Famille, string Evenement, long Compte, long Personnage, string Details);

    /// <summary>Ce qu'on cherche. Tout champ vide ne filtre pas.</summary>
    /// <param name="AvecSansCompte">Montrer aussi les refus sans compte, ceux des tests du serveur (D1a-30).</param>
    /// <param name="Avant">Pour continuer plus haut : les lignes de numéro inférieur.</param>
    public sealed record FiltreJournal(string Famille = "", string Evenement = "", long Compte = 0, long Personnage = 0, string Texte = "",
                                       string Depuis = "", string Jusqua = "", bool AvecSansCompte = false, long Avant = 0, int Combien = 100);

    /// <summary>Une archive connue : son fichier, ce qu'elle contient, et de quoi la contrôler.</summary>
    /// <param name="Genre"><see cref="ArchivesJournaux.GenreJournaux"/> ou <see cref="ArchivesJournaux.GenreStaff"/>.</param>
    /// <param name="Comptes">Les comptes cités, pour garder l'archive tant que l'un d'eux a une sanction en cours [RF.20].</param>
    public sealed record EntreeArchive(string Fichier, string Genre, string Mois, long Lignes, long PremierN, long DernierN,
                                       long Octets, string Empreinte, string CreeeLe, string Comptes);

    /// <summary>
    /// <c>bases\journaux.db</c> : le journal d'activité en base, pour le chercher depuis le panel
    /// (cahier 5.8). <c>activity.jsonl</c> continue d'exister : c'est lui qui survit à une base en
    /// panne, et la base ne le reprend pas (les tests y écrivent aussi). Le jeu dépose, un seul fil écrit, par paquets : une action n'attend jamais le disque,
    /// et une ligne perdue ne coûte qu'une ligne.
    /// </summary>
    public sealed class MagasinJournaux : IDisposable
    {
        private const int Paquet = 500;

        private readonly string _chaine;
        private readonly BlockingCollection<ActivityJournal.LigneActivite> _file = new(new ConcurrentQueue<ActivityJournal.LigneActivite>());
        private readonly Thread? _fil;

        /// <summary>Le fil d'écriture et l'export ne passent jamais en même temps.</summary>
        internal object Verrou { get; } = new();

        public string Chemin { get; }

        /// <param name="direct">Vrai : chaque ligne s'écrit tout de suite, sur place (tests).</param>
        public MagasinJournaux(string chemin, bool direct = false)
        {
            Chemin = chemin;
            string? dossier = Path.GetDirectoryName(chemin);
            if (!string.IsNullOrEmpty(dossier)) Directory.CreateDirectory(dossier);
            _chaine = Chaine(chemin);
            Preparer(chemin);
            if (direct) return;
            _fil = new Thread(Boucle) { IsBackground = true, Name = "Journal d'activité" };
            _fil.Start();
        }

        internal static string Chaine(string chemin) =>
            new SqliteConnectionStringBuilder { DataSource = chemin, Pooling = false }.ToString();

        /// <summary>La même table dans la base vivante et dans une archive : le panel les lit pareil.</summary>
        internal static void Preparer(string chemin)
        {
            using var c = new SqliteConnection(Chaine(chemin));
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText =
                "PRAGMA journal_mode = WAL;" +
                "CREATE TABLE IF NOT EXISTS Lignes (" +
                "  N INTEGER PRIMARY KEY AUTOINCREMENT," +
                "  Quand TEXT NOT NULL," +
                "  Famille TEXT NOT NULL," +
                "  Evenement TEXT NOT NULL," +
                "  Compte INTEGER NOT NULL DEFAULT 0," +
                "  Personnage INTEGER NOT NULL DEFAULT 0," +
                "  Details TEXT NOT NULL DEFAULT '');" +
                "CREATE INDEX IF NOT EXISTS idx_lignes_quand ON Lignes (Quand);" +
                "CREATE INDEX IF NOT EXISTS idx_lignes_famille ON Lignes (Famille, N);" +
                "CREATE INDEX IF NOT EXISTS idx_lignes_compte ON Lignes (Compte, N);" +
                "CREATE INDEX IF NOT EXISTS idx_lignes_personnage ON Lignes (Personnage, N);" +
                "CREATE TABLE IF NOT EXISTS Archives (" +
                "  Fichier TEXT PRIMARY KEY," +
                "  Genre TEXT NOT NULL," +
                "  Mois TEXT NOT NULL," +
                "  Lignes INTEGER NOT NULL," +
                "  PremierN INTEGER NOT NULL," +
                "  DernierN INTEGER NOT NULL," +
                "  Octets INTEGER NOT NULL," +
                "  Empreinte TEXT NOT NULL," +
                "  CreeeLe TEXT NOT NULL," +
                "  Comptes TEXT NOT NULL DEFAULT '');";
            cmd.ExecuteNonQuery();
        }

        /// <summary>L'onglet du panel où va un événement. Un événement inconnu va dans « jeu », jamais nulle part.</summary>
        public static string FamilleDe(string evenement)
        {
            string prefixe = evenement.Split('.')[0];
            return prefixe switch
            {
                "alerte" => "alertes",
                "triche" or "paquets" or "packet" => "securite",
                "admin" or "staff" or "command" => "staff",
                "compte" => "connexions",
                "fight" or "dream" => "combats",
                "chat" => "chat",
                _ => "jeu",
            };
        }

        // ─── Écrire ─────────────────────────────────────────────────────────────────────────

        /// <summary>Dépose une ligne. Ne lance jamais et n'attend pas.</summary>
        public void Deposer(ActivityJournal.LigneActivite ligne)
        {
            if (_fil == null)
            {
                lock (Verrou) Ecrire(new[] { ligne });
                return;
            }
            try { _file.Add(ligne); }
            catch (InvalidOperationException) { /* fermé : le serveur s'arrête, activity.jsonl a la ligne */ }
        }

        private void Boucle()
        {
            var paquet = new List<ActivityJournal.LigneActivite>(Paquet);
            foreach (var ligne in _file.GetConsumingEnumerable())
            {
                paquet.Add(ligne);
                while (paquet.Count < Paquet && _file.TryTake(out var suivante)) paquet.Add(suivante);
                try
                {
                    lock (Verrou) Ecrire(paquet);
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Journaux] {paquet.Count} ligne(s) non écrites : {ex.Message}");
                }
                paquet.Clear();
            }
        }

        private void Ecrire(IReadOnlyCollection<ActivityJournal.LigneActivite> lignes)
        {
            using var c = new SqliteConnection(_chaine);
            c.Open();
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO Lignes (Quand, Famille, Evenement, Compte, Personnage, Details) " +
                              "VALUES ($quand, $famille, $evenement, $compte, $personnage, $details);";
            var quand = cmd.Parameters.Add("$quand", SqliteType.Text);
            var famille = cmd.Parameters.Add("$famille", SqliteType.Text);
            var evenement = cmd.Parameters.Add("$evenement", SqliteType.Text);
            var compte = cmd.Parameters.Add("$compte", SqliteType.Integer);
            var personnage = cmd.Parameters.Add("$personnage", SqliteType.Integer);
            var details = cmd.Parameters.Add("$details", SqliteType.Text);
            foreach (var l in lignes)
            {
                quand.Value = l.Quand.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);
                famille.Value = FamilleDe(l.Evenement);
                evenement.Value = l.Evenement;
                compte.Value = l.Compte;
                personnage.Value = l.Personnage;
                details.Value = l.Details;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        /// <summary>Attend que tout ce qui est déposé soit écrit (tests, export, arrêt).</summary>
        public bool Vider(TimeSpan delai)
        {
            if (_fil == null) return true;
            var limite = DateTime.UtcNow + delai;
            while (_file.Count > 0)
            {
                if (DateTime.UtcNow > limite) return false;
                Thread.Sleep(20);
            }
            // Le dernier paquet peut être en cours d'écriture : le verrou le laisse finir.
            lock (Verrou) return true;
        }

        // ─── Lire ───────────────────────────────────────────────────────────────────────────

        public long Compter()
        {
            using var c = new SqliteConnection(_chaine);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM Lignes;";
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        /// <summary>Cherche dans la base vivante.</summary>
        public List<LigneJournal> Chercher(FiltreJournal f) => Chercher(Chemin, f);

        /// <summary>Cherche dans une base, vivante ou archive rouverte : les deux ont la même table.</summary>
        public static List<LigneJournal> Chercher(string chemin, FiltreJournal f)
        {
            using var c = new SqliteConnection(Chaine(chemin));
            c.Open();
            using var cmd = c.CreateCommand();
            var ou = new List<string>();
            void Si(bool actif, string condition, string nom, object valeur)
            {
                if (!actif) return;
                ou.Add(condition);
                cmd.Parameters.AddWithValue(nom, valeur);
            }
            Si(f.Famille.Length > 0, "Famille = $famille", "$famille", f.Famille);
            Si(f.Evenement.Length > 0, "Evenement LIKE $evenement", "$evenement", "%" + f.Evenement + "%");
            Si(f.Compte > 0, "Compte = $compte", "$compte", f.Compte);
            Si(f.Personnage > 0, "Personnage = $personnage", "$personnage", f.Personnage);
            Si(f.Texte.Length > 0, "Details LIKE $texte", "$texte", "%" + f.Texte + "%");
            Si(f.Depuis.Length > 0, "Quand >= $depuis", "$depuis", f.Depuis);
            Si(f.Jusqua.Length > 0, "Quand <= $jusqua", "$jusqua", f.Jusqua + "￿");
            Si(f.Avant > 0, "N < $avant", "$avant", f.Avant);
            if (!f.AvecSansCompte) ou.Add("NOT (Evenement = 'triche.refusee' AND Compte = 0)");

            cmd.CommandText = "SELECT N, Quand, Famille, Evenement, Compte, Personnage, Details FROM Lignes " +
                              (ou.Count > 0 ? "WHERE " + string.Join(" AND ", ou) + " " : "") +
                              "ORDER BY N DESC LIMIT $combien;";
            cmd.Parameters.AddWithValue("$combien", Math.Clamp(f.Combien, 1, 1000));
            var lignes = new List<LigneJournal>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                lignes.Add(new LigneJournal(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetInt64(5), r.GetString(6)));
            return lignes;
        }

        /// <summary>Combien de lignes par onglet.</summary>
        public Dictionary<string, long> CompterParFamille()
        {
            using var c = new SqliteConnection(_chaine);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Famille, COUNT(*) FROM Lignes GROUP BY Famille;";
            var parFamille = new Dictionary<string, long>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) parFamille[r.GetString(0)] = r.GetInt64(1);
            return parFamille;
        }

        // ─── Le registre des archives ───────────────────────────────────────────────────────

        internal void NoterArchive(EntreeArchive a)
        {
            using var c = new SqliteConnection(_chaine);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO Archives (Fichier, Genre, Mois, Lignes, PremierN, DernierN, Octets, Empreinte, CreeeLe, Comptes) " +
                              "VALUES ($f, $g, $m, $l, $p, $d, $o, $e, $c, $x);";
            cmd.Parameters.AddWithValue("$f", a.Fichier);
            cmd.Parameters.AddWithValue("$g", a.Genre);
            cmd.Parameters.AddWithValue("$m", a.Mois);
            cmd.Parameters.AddWithValue("$l", a.Lignes);
            cmd.Parameters.AddWithValue("$p", a.PremierN);
            cmd.Parameters.AddWithValue("$d", a.DernierN);
            cmd.Parameters.AddWithValue("$o", a.Octets);
            cmd.Parameters.AddWithValue("$e", a.Empreinte);
            cmd.Parameters.AddWithValue("$c", a.CreeeLe);
            cmd.Parameters.AddWithValue("$x", a.Comptes);
            cmd.ExecuteNonQuery();
        }

        internal void OublierArchive(string fichier)
        {
            using var c = new SqliteConnection(_chaine);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM Archives WHERE Fichier = $f;";
            cmd.Parameters.AddWithValue("$f", fichier);
            cmd.ExecuteNonQuery();
        }

        public List<EntreeArchive> Registre()
        {
            using var c = new SqliteConnection(_chaine);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Fichier, Genre, Mois, Lignes, PremierN, DernierN, Octets, Empreinte, CreeeLe, Comptes FROM Archives ORDER BY Mois DESC, Fichier DESC;";
            var liste = new List<EntreeArchive>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                liste.Add(new EntreeArchive(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5),
                                            r.GetInt64(6), r.GetString(7), r.GetString(8), r.GetString(9)));
            return liste;
        }

        public void Dispose()
        {
            _file.CompleteAdding();
            _fil?.Join(TimeSpan.FromSeconds(5));
        }
    }
}
