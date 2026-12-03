using System;
using Astresang.Server.Admin;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Comptes.Pin
{
    /// <summary>Le PIN d'un compte tel que la base le garde : jamais en clair, seulement son empreinte.</summary>
    public sealed record PinLu(long Compte, string? Empreinte, string Sel, DateTime? DefiniLe, bool ToujoursDemander,
                               int Echecs, DateTime? DernierEchec, DateTime? ReinitialiseLe)
    {
        public bool Defini => !string.IsNullOrEmpty(Empreinte);
    }

    /// <summary>Ce qui oblige à redemander le PIN : les dates du compte que DP-07 tient à jour (cahier 3.4).</summary>
    public sealed record DatesCompte(DateTime? MotDePasseChangeLe, DateTime? EmailChangeLe, DateTime? ToutDeconnecteLe);

    /// <summary>
    /// Le seul stockage du PIN (étape DP-29), dans <c>auth.db</c> : une ligne par compte dans <c>PinsComptes</c>
    /// (l'empreinte, jamais le PIN), et les PC où il est mémorisé dans <c>PinsMemorises</c>. Les tables se
    /// créent d'elles-mêmes au premier usage (ajout seul, rien d'existant n'est touché) ; la création est notée
    /// dans <c>AstresangMigrations</c> sous « pin-1 », comme les migrations des comptes. Étape D1b-215 (DV.169) :
    /// <c>PinsIpConfiance</c>, les adresses IP où le PIN a été tapé (empreinte de l'IP, jamais l'IP en clair),
    /// notée « pin-2 ».
    /// </summary>
    public sealed class MagasinPin
    {
        private const string Migration = "pin-1";
        private const string MigrationIp = "pin-2";

        private const string Tables = @"
            CREATE TABLE IF NOT EXISTS PinsComptes (
                Compte INTEGER PRIMARY KEY,
                Empreinte TEXT,
                Sel TEXT NOT NULL DEFAULT '',
                DefiniLe TEXT,
                ToujoursDemander INTEGER NOT NULL DEFAULT 0,
                Echecs INTEGER NOT NULL DEFAULT 0,
                DernierEchec TEXT,
                ReinitialiseLe TEXT
            );
            CREATE TABLE IF NOT EXISTS PinsMemorises (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Compte INTEGER NOT NULL,
                Appareil TEXT NOT NULL DEFAULT '',
                Pays TEXT NOT NULL DEFAULT '',
                Operateur TEXT NOT NULL DEFAULT '',
                SessionJeu TEXT NOT NULL DEFAULT '',
                CreeLe TEXT NOT NULL,
                ExpireLe TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS PinsMemorisesParCompte ON PinsMemorises (Compte, Appareil);
            CREATE TABLE IF NOT EXISTS PinsIpConfiance (
                Compte INTEGER NOT NULL,
                Ip TEXT NOT NULL,
                ValideLe TEXT NOT NULL,
                ExpireLe TEXT NOT NULL,
                PRIMARY KEY (Compte, Ip)
            );";

        private readonly string _conexion;
        private readonly object _verrou = new();
        private volatile bool _pret;

        public MagasinPin(string conexion) => _conexion = conexion;

        private static string D(DateTime d) => Restrictions.Date(d);
        private static DateTime? L(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : Restrictions.LireDate(r.GetString(i));

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_conexion);
            c.Open();
            if (!_pret) Preparer(c);
            return c;
        }

        /// <summary>Crée les tables une fois. Sans danger si une autre copie du serveur l'a déjà fait.</summary>
        private void Preparer(SqliteConnection c)
        {
            lock (_verrou)
            {
                if (_pret) return;
                using var t = c.BeginTransaction();
                using (var q = c.CreateCommand())
                {
                    q.Transaction = t;
                    q.CommandText = "CREATE TABLE IF NOT EXISTS AstresangMigrations (Name TEXT PRIMARY KEY, AppliedAt TEXT NOT NULL);" + Tables +
                                    "INSERT OR IGNORE INTO AstresangMigrations (Name, AppliedAt) VALUES ($n, $q);" +
                                    "INSERT OR IGNORE INTO AstresangMigrations (Name, AppliedAt) VALUES ($n2, $q);";
                    q.Parameters.AddWithValue("$n", Migration);
                    q.Parameters.AddWithValue("$n2", MigrationIp);
                    q.Parameters.AddWithValue("$q", DateTimeOffset.UtcNow.ToString("O"));
                    q.ExecuteNonQuery();
                }
                t.Commit();
                _pret = true;
            }
        }

        // ─── Le PIN ─────────────────────────────────────────────────────────────────────────

        public PinLu? Lire(long compte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT Compte, Empreinte, Sel, DefiniLe, ToujoursDemander, Echecs, DernierEchec, ReinitialiseLe
                              FROM PinsComptes WHERE Compte = $c;";
            q.Parameters.AddWithValue("$c", compte);
            using var r = q.ExecuteReader();
            if (!r.Read()) return null;
            return new PinLu(r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), L(r, 3),
                             r.GetInt64(4) != 0, (int)r.GetInt64(5), L(r, 6), L(r, 7));
        }

        /// <summary>
        /// Écrit le PIN (son empreinte et son sel), remet les essais à zéro. <paramref name="seulementSiAbsent"/> :
        /// rien n'est écrit si le compte a déjà un PIN (deux créations en même temps n'en gardent qu'une).
        /// </summary>
        public bool Ecrire(long compte, string empreinte, string sel, DateTime quand, bool seulementSiAbsent)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"INSERT INTO PinsComptes (Compte, Empreinte, Sel, DefiniLe, Echecs) VALUES ($c, $e, $s, $q, 0)
                              ON CONFLICT (Compte) DO UPDATE SET Empreinte = $e, Sel = $s, DefiniLe = $q, Echecs = 0, DernierEchec = NULL
                              " + (seulementSiAbsent ? "WHERE PinsComptes.Empreinte IS NULL" : "") + ";";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$e", empreinte);
            q.Parameters.AddWithValue("$s", sel);
            q.Parameters.AddWithValue("$q", D(quand));
            return q.ExecuteNonQuery() > 0;
        }

        /// <summary>Retire le PIN (« Ce n'est pas moi ») : la ligne reste, le joueur en choisira un nouveau.</summary>
        public bool Effacer(long compte, DateTime quand)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"UPDATE PinsComptes SET Empreinte = NULL, Sel = '', Echecs = 0, DernierEchec = NULL, ReinitialiseLe = $q
                              WHERE Compte = $c AND Empreinte IS NOT NULL;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$q", D(quand));
            return q.ExecuteNonQuery() > 0;
        }

        public void ChangerToujoursDemander(long compte, bool valeur)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"INSERT INTO PinsComptes (Compte, ToujoursDemander) VALUES ($c, $v)
                              ON CONFLICT (Compte) DO UPDATE SET ToujoursDemander = $v;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$v", valeur ? 1 : 0);
            q.ExecuteNonQuery();
        }

        /// <summary>
        /// Un PIN faux de plus. Les essais repartent de zéro après <paramref name="oubli"/> sans erreur. Rend le
        /// nombre d'essais faux à la suite, compté en une seule écriture : deux essais en même temps comptent pour deux.
        /// </summary>
        public int NoterEchec(long compte, DateTime quand, TimeSpan oubli)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"UPDATE PinsComptes
                              SET Echecs = CASE WHEN DernierEchec IS NULL OR DernierEchec < $avant THEN 1 ELSE Echecs + 1 END,
                                  DernierEchec = $q
                              WHERE Compte = $c RETURNING Echecs;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$q", D(quand));
            q.Parameters.AddWithValue("$avant", D(quand - oubli));
            object? n = q.ExecuteScalar();
            return n == null ? 0 : (int)(long)n;
        }

        public void RemettreEssais(long compte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "UPDATE PinsComptes SET Echecs = 0, DernierEchec = NULL WHERE Compte = $c;";
            q.Parameters.AddWithValue("$c", compte);
            q.ExecuteNonQuery();
        }

        // ─── La mémorisation (30 jours sur ce PC et cette connexion) ────────────────────────

        public void Memoriser(long compte, string appareil, string pays, string operateur, string sessionJeu, DateTime quand, DateTime expire)
        {
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            using (var vieux = c.CreateCommand())
            {
                // Une seule ligne par PC et par connexion : la nouvelle remplace l'ancienne. Les périmées partent aussi.
                vieux.Transaction = t;
                vieux.CommandText = @"DELETE FROM PinsMemorises WHERE Compte = $c AND (ExpireLe <= $q
                                      OR (Appareil = $a AND Pays = $p AND Operateur = $o AND SessionJeu = $s));";
                vieux.Parameters.AddWithValue("$c", compte);
                vieux.Parameters.AddWithValue("$q", D(quand));
                vieux.Parameters.AddWithValue("$a", appareil ?? "");
                vieux.Parameters.AddWithValue("$p", pays ?? "");
                vieux.Parameters.AddWithValue("$o", operateur ?? "");
                vieux.Parameters.AddWithValue("$s", sessionJeu ?? "");
                vieux.ExecuteNonQuery();
            }
            using (var q = c.CreateCommand())
            {
                q.Transaction = t;
                q.CommandText = @"INSERT INTO PinsMemorises (Compte, Appareil, Pays, Operateur, SessionJeu, CreeLe, ExpireLe)
                                  VALUES ($c, $a, $p, $o, $s, $q, $x);";
                q.Parameters.AddWithValue("$c", compte);
                q.Parameters.AddWithValue("$a", appareil ?? "");
                q.Parameters.AddWithValue("$p", pays ?? "");
                q.Parameters.AddWithValue("$o", operateur ?? "");
                q.Parameters.AddWithValue("$s", sessionJeu ?? "");
                q.Parameters.AddWithValue("$q", D(quand));
                q.Parameters.AddWithValue("$x", D(expire));
                q.ExecuteNonQuery();
            }
            t.Commit();
        }

        /// <summary>
        /// La mémorisation encore bonne pour ce PC et cette connexion, posée après <paramref name="depuis"/>.
        /// Avec <paramref name="sessionJeu"/> non vide, seulement celle de cette connexion au jeu (PC partagé, PC inconnu).
        /// </summary>
        public bool Memorise(long compte, string appareil, string pays, string operateur, string? sessionJeu, DateTime depuis, DateTime maintenant)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT 1 FROM PinsMemorises
                              WHERE Compte = $c AND Appareil = $a AND Pays = $p AND Operateur = $o
                                AND CreeLe >= $d AND ExpireLe > $m" + (sessionJeu != null ? " AND SessionJeu = $s" : "") + " LIMIT 1;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$a", appareil ?? "");
            q.Parameters.AddWithValue("$p", pays ?? "");
            q.Parameters.AddWithValue("$o", operateur ?? "");
            q.Parameters.AddWithValue("$d", D(depuis));
            q.Parameters.AddWithValue("$m", D(maintenant));
            if (sessionJeu != null) q.Parameters.AddWithValue("$s", sessionJeu);
            return q.ExecuteScalar() != null;
        }

        /// <summary>
        /// Oublie tous les PC du compte, et (D1b-215) toutes ses adresses IP de confiance : « toujours me demander le PIN »,
        /// « Ce n'est pas moi », PIN réinitialisé. Le nombre de PC retirés.
        /// </summary>
        public int Oublier(long compte)
        {
            using var c = Ouvrir();
            using (var ips = c.CreateCommand())
            {
                ips.CommandText = "DELETE FROM PinsIpConfiance WHERE Compte = $c;";
                ips.Parameters.AddWithValue("$c", compte);
                ips.ExecuteNonQuery();
            }
            using var q = c.CreateCommand();
            q.CommandText = "DELETE FROM PinsMemorises WHERE Compte = $c;";
            q.Parameters.AddWithValue("$c", compte);
            return q.ExecuteNonQuery();
        }

        // ─── Les adresses IP de confiance (D1b-215, DV.169) ─────────────────────────────────

        /// <summary>Le PIN vient d'être tapé (ou choisi) depuis cette IP : elle est de confiance jusqu'à <paramref name="expire"/>.</summary>
        public void NoterIp(long compte, string empreinteIp, DateTime quand, DateTime expire)
        {
            if (string.IsNullOrEmpty(empreinteIp)) return;
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"DELETE FROM PinsIpConfiance WHERE Compte = $c AND ExpireLe <= $q;
                              INSERT INTO PinsIpConfiance (Compte, Ip, ValideLe, ExpireLe) VALUES ($c, $i, $q, $x)
                              ON CONFLICT (Compte, Ip) DO UPDATE SET ValideLe = $q, ExpireLe = $x;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$i", empreinteIp);
            q.Parameters.AddWithValue("$q", D(quand));
            q.Parameters.AddWithValue("$x", D(expire));
            q.ExecuteNonQuery();
        }

        /// <summary>Cette IP a-t-elle reçu le bon PIN après <paramref name="depuis"/>, et n'a-t-elle pas expiré ?</summary>
        public bool IpDeConfiance(long compte, string empreinteIp, DateTime depuis, DateTime maintenant)
        {
            if (string.IsNullOrEmpty(empreinteIp)) return false;
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT 1 FROM PinsIpConfiance WHERE Compte = $c AND Ip = $i AND ValideLe >= $d AND ExpireLe > $m LIMIT 1;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$i", empreinteIp);
            q.Parameters.AddWithValue("$d", D(depuis));
            q.Parameters.AddWithValue("$m", D(maintenant));
            return q.ExecuteScalar() != null;
        }

        public int NombreIps(long compte, DateTime maintenant)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT COUNT(*) FROM PinsIpConfiance WHERE Compte = $c AND ExpireLe > $m;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$m", D(maintenant));
            return (int)(long)q.ExecuteScalar()!;
        }

        public int NombreMemorises(long compte, DateTime maintenant)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT COUNT(*) FROM PinsMemorises WHERE Compte = $c AND ExpireLe > $m;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$m", D(maintenant));
            return (int)(long)q.ExecuteScalar()!;
        }

        // ─── Les dates du compte, tenues par DP-07 ──────────────────────────────────────────

        public DatesCompte Dates(long compte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT MotDePasseChangeLe, EmailChangeLe, ToutDeconnecteLe FROM Accounts WHERE Id = $c;";
            q.Parameters.AddWithValue("$c", compte);
            using var r = q.ExecuteReader();
            return r.Read() ? new DatesCompte(L(r, 0), L(r, 1), L(r, 2)) : new DatesCompte(null, null, null);
        }
    }
}
