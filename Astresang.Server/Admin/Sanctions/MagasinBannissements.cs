using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.SanctionsDuJeu
{
    /// <summary>Ce qu'on bannit : un compte, une adresse IP, un PC (l'empreinte de son appareil).</summary>
    public enum GenreBan { Compte, Ip, Pc }

    /// <summary>
    /// Un bannissement : une ligne de la table unique <c>Bannissements</c> (compte, IP ou PC) [C10, S2.10].
    /// <see cref="Fin"/> vide : définitif. Jamais effacé : levé (<see cref="LeveeLe"/>) ou arrivé à sa fin.
    /// </summary>
    public sealed record Bannissement
    {
        public long Id { get; init; }
        public GenreBan Genre { get; init; }

        /// <summary>Le numéro du compte, l'IP (forme normale) ou l'empreinte du PC (jamais l'identifiant brut du launcher).</summary>
        public string Cible { get; init; } = "";

        /// <summary>Le compte d'où vient le bannissement (pour une IP ou un PC : le compte sanctionné), ou 0.</summary>
        public long Compte { get; init; }

        /// <summary>La sanction de l'échelle qui l'a posé (son numéro), ou 0.</summary>
        public long Sanction { get; init; }

        public DateTime Debut { get; init; }
        public DateTime? Fin { get; init; }

        /// <summary>Une IP refusée aussi par le site (connexion, inscription, compte) [S1.7].</summary>
        public bool Site { get; init; }

        public string Motif { get; init; } = "";

        /// <summary>Pour le staff : le nom de l'appareil (PC) tel que le launcher l'a donné, ou vide.</summary>
        public string NomCible { get; init; } = "";

        public long ParCompte { get; init; }
        public string ParNom { get; init; } = "";
        public DateTime? LeveeLe { get; init; }
        public string LeveePar { get; init; } = "";
        public string MotifLevee { get; init; } = "";

        public bool Definitif => Fin == null;

        public bool Actif(DateTime maintenant) => LeveeLe == null && (Fin == null || Fin > maintenant);

        /// <summary>Ce qui pèse encore, en une ligne pour le staff.</summary>
        public string Reste(DateTime maintenant)
        {
            if (LeveeLe != null) return "levé";
            if (Fin == null) return "définitif";
            return Fin > maintenant ? "jusqu'au " + TextesBannissements.Date(Fin.Value) : "fini";
        }
    }

    /// <summary>Une adresse ou un PC vu sur un compte, pour que le staff choisisse quoi bannir.</summary>
    public sealed record TraceReseau(string Cible, string Nom, DateTime DernierVu, int AutresComptes, int Pcs, string Refus);

    /// <summary>Un compte qui partage un PC ou une IP avec le compte regardé (multicompte, cahier 5.5).</summary>
    public sealed record CompteLie(long Compte, string Pseudo, string Raison, bool Foyer);

    /// <summary>
    /// La table unique des bannissements, dans <c>auth.db</c> (étape DP-21b) : compte, IP et PC dans la même
    /// table, lue par le point de contrôle de l'entrée (<c>Comptes\ControleEntree</c>), par le site, et plus
    /// tard par le launcher (DL-13). Lue à chaque question, sans cache : un bannissement posé ou levé compte
    /// tout de suite, même écrit par un autre programme dans la base.
    /// </summary>
    public sealed class MagasinBannissements
    {
        private readonly string _conexion;

        public MagasinBannissements(string conexion)
        {
            _conexion = conexion;
            Preparer();
        }

        public string Conexion => _conexion;

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_conexion);
            c.Open();
            return c;
        }

        private void Preparer()
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS Bannissements (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Genre TEXT NOT NULL,
                    Cible TEXT NOT NULL,
                    Compte INTEGER NOT NULL DEFAULT 0,
                    Sanction INTEGER NOT NULL DEFAULT 0,
                    Debut TEXT NOT NULL,
                    Fin TEXT,
                    Site INTEGER NOT NULL DEFAULT 0,
                    Motif TEXT NOT NULL DEFAULT '',
                    NomCible TEXT NOT NULL DEFAULT '',
                    ParCompte INTEGER NOT NULL DEFAULT 0,
                    ParNom TEXT NOT NULL DEFAULT '',
                    LeveeLe TEXT,
                    LeveePar TEXT NOT NULL DEFAULT '',
                    MotifLevee TEXT NOT NULL DEFAULT ''
                );
                CREATE INDEX IF NOT EXISTS BannissementsParCible ON Bannissements (Genre, Cible);
                CREATE INDEX IF NOT EXISTS BannissementsParCompte ON Bannissements (Compte, Id);
                CREATE INDEX IF NOT EXISTS BannissementsParSanction ON Bannissements (Sanction);";
            t.ExecuteNonQuery();
        }

        // ─── Les formes ─────────────────────────────────────────────────────────────────────

        public static string Nom(GenreBan g) => g switch { GenreBan.Ip => "ip", GenreBan.Pc => "pc", _ => "compte" };

        public static GenreBan? Genre(string? s) => (s ?? "").Trim().ToLowerInvariant() switch
        {
            "compte" => GenreBan.Compte,
            "ip" => GenreBan.Ip,
            "pc" => GenreBan.Pc,
            _ => null,
        };

        /// <summary>L'IP sous sa forme normale (une IPv4 vue en IPv6 redevient IPv4), ou vide si ce n'en est pas une.</summary>
        public static string IpNormale(string? ip)
        {
            if (!IPAddress.TryParse((ip ?? "").Trim(), out var a)) return "";
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            return a.ToString();
        }

        /// <summary>Une empreinte de PC : 64 caractères hexadécimaux (HMAC-SHA256 de l'identifiant du launcher).</summary>
        public static bool EstUneEmpreinte(string? e)
            => e is { Length: 64 } && e.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f');

        // ─── Écrire ─────────────────────────────────────────────────────────────────────────

        public Bannissement Ajouter(Bannissement b)
        {
            using var c = Ouvrir();
            using var w = c.CreateCommand();
            w.CommandText = @"INSERT INTO Bannissements (Genre, Cible, Compte, Sanction, Debut, Fin, Site, Motif, NomCible, ParCompte, ParNom)
                              VALUES ($g, $c, $co, $s, $d, $f, $site, $m, $nc, $pc, $pn); SELECT last_insert_rowid();";
            w.Parameters.AddWithValue("$g", Nom(b.Genre));
            w.Parameters.AddWithValue("$c", b.Cible);
            w.Parameters.AddWithValue("$co", b.Compte);
            w.Parameters.AddWithValue("$s", b.Sanction);
            w.Parameters.AddWithValue("$d", MagasinSanctions.Date(b.Debut));
            w.Parameters.AddWithValue("$f", b.Fin is { } f ? MagasinSanctions.Date(f) : DBNull.Value);
            w.Parameters.AddWithValue("$site", b.Site ? 1 : 0);
            w.Parameters.AddWithValue("$m", b.Motif);
            w.Parameters.AddWithValue("$nc", b.NomCible);
            w.Parameters.AddWithValue("$pc", b.ParCompte);
            w.Parameters.AddWithValue("$pn", b.ParNom);
            long id = (long)w.ExecuteScalar()!;
            return b with { Id = id };
        }

        /// <summary>Lève un bannissement encore là. Faux s'il était déjà levé.</summary>
        public bool Lever(long id, string qui, string motif, DateTime quand)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = "UPDATE Bannissements SET LeveeLe = $q, LeveePar = $p, MotifLevee = $m WHERE Id = $i AND LeveeLe IS NULL;";
            u.Parameters.AddWithValue("$q", MagasinSanctions.Date(quand));
            u.Parameters.AddWithValue("$p", qui ?? "");
            u.Parameters.AddWithValue("$m", motif ?? "");
            u.Parameters.AddWithValue("$i", id);
            return u.ExecuteNonQuery() > 0;
        }

        /// <summary>Lève tous les bannissements posés par cette sanction (levée ou annulée).</summary>
        public int LeverDeLaSanction(long sanction, string qui, string motif, DateTime quand)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = "UPDATE Bannissements SET LeveeLe = $q, LeveePar = $p, MotifLevee = $m WHERE Sanction = $s AND LeveeLe IS NULL;";
            u.Parameters.AddWithValue("$q", MagasinSanctions.Date(quand));
            u.Parameters.AddWithValue("$p", qui ?? "");
            u.Parameters.AddWithValue("$m", motif ?? "");
            u.Parameters.AddWithValue("$s", sanction);
            return u.ExecuteNonQuery();
        }

        // ─── Lire ───────────────────────────────────────────────────────────────────────────

        private const string Colonnes = "Id, Genre, Cible, Compte, Sanction, Debut, Fin, Site, Motif, NomCible, ParCompte, ParNom, LeveeLe, LeveePar, MotifLevee";

        public Bannissement? Lire(long id)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Colonnes} FROM Bannissements WHERE Id = $i;";
            q.Parameters.AddWithValue("$i", id);
            return LireTout(q).FirstOrDefault();
        }

        /// <summary>
        /// Le bannissement actif de cette cible, ou null. Plusieurs : le définitif d'abord, sinon celui qui finit
        /// le plus tard (c'est lui que le joueur doit lire).
        /// </summary>
        public Bannissement? Actif(GenreBan genre, string cible, DateTime maintenant, bool siteSeulement = false)
        {
            if (string.IsNullOrEmpty(cible)) return null;
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $@"SELECT {Colonnes} FROM Bannissements
                               WHERE Genre = $g AND Cible = $c AND LeveeLe IS NULL AND (Fin IS NULL OR Fin > $m)
                               {(siteSeulement ? "AND Site = 1" : "")}
                               ORDER BY (Fin IS NULL) DESC, Fin DESC LIMIT 1;";
            q.Parameters.AddWithValue("$g", Nom(genre));
            q.Parameters.AddWithValue("$c", cible);
            q.Parameters.AddWithValue("$m", MagasinSanctions.Date(maintenant));
            return LireTout(q).FirstOrDefault();
        }

        /// <summary>
        /// Le point de contrôle : le bannissement qui ferme la porte à ce compte, cette IP ou ce PC. Sur le site,
        /// seul ce qui y est refusé compte (une IP « jeu et site », un PC) : un compte banni du jeu garde le site,
        /// pour lire sa sanction et la contester [S7.31].
        /// </summary>
        public Bannissement? Chercher(long compte, string ip, string empreintePc, bool site, DateTime maintenant)
        {
            if (!site && compte > 0 && Actif(GenreBan.Compte, compte.ToString(CultureInfo.InvariantCulture), maintenant) is { } b) return b;
            string normale = IpNormale(ip);
            if (normale.Length > 0 && Actif(GenreBan.Ip, normale, maintenant, siteSeulement: site) is { } i) return i;
            if (EstUneEmpreinte(empreintePc) && Actif(GenreBan.Pc, empreintePc, maintenant) is { } p) return p;
            return null;
        }

        /// <summary>Ceux d'un compte (le compte lui-même, et les IP et PC bannis à cause de lui), du plus récent au plus ancien.</summary>
        public List<Bannissement> DuCompte(long compte, int combien = 200)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Colonnes} FROM Bannissements WHERE Compte = $c OR (Genre = 'compte' AND Cible = $cc) ORDER BY Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$cc", compte.ToString(CultureInfo.InvariantCulture));
            q.Parameters.AddWithValue("$n", combien);
            return LireTout(q);
        }

        public List<Bannissement> Dernieres(int combien = 200, bool actifsSeulement = false)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Colonnes} FROM Bannissements " +
                            (actifsSeulement ? "WHERE LeveeLe IS NULL AND (Fin IS NULL OR Fin > $m) " : "") +
                            "ORDER BY Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$n", combien);
            q.Parameters.AddWithValue("$m", MagasinSanctions.Date(DateTime.UtcNow));
            return LireTout(q);
        }

        public List<Bannissement> DeLaSanction(long sanction)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Colonnes} FROM Bannissements WHERE Sanction = $s ORDER BY Id;";
            q.Parameters.AddWithValue("$s", sanction);
            return LireTout(q);
        }

        private static List<Bannissement> LireTout(SqliteCommand q)
        {
            var lignes = new List<Bannissement>();
            using var l = q.ExecuteReader();
            while (l.Read())
            {
                lignes.Add(new Bannissement
                {
                    Id = l.GetInt64(0), Genre = Genre(l.GetString(1)) ?? GenreBan.Compte, Cible = l.GetString(2), Compte = l.GetInt64(3),
                    Sanction = l.GetInt64(4), Debut = MagasinSanctions.LireDate(l.GetString(5)),
                    Fin = l.IsDBNull(6) ? null : MagasinSanctions.LireDate(l.GetString(6)), Site = l.GetInt64(7) != 0,
                    Motif = l.GetString(8), NomCible = l.GetString(9), ParCompte = l.GetInt64(10), ParNom = l.GetString(11),
                    LeveeLe = l.IsDBNull(12) ? null : MagasinSanctions.LireDate(l.GetString(12)), LeveePar = l.GetString(13),
                    MotifLevee = l.GetString(14),
                });
            }
            return lignes;
        }

        // ─── Ce que les comptes ont laissé (tables des comptes, même base) ──────────────────

        /// <summary>
        /// Les IP et les PC vus sur ce compte (sessions, appareils de confiance, connexions réussies), du plus
        /// récent au plus ancien : le staff y choisit ce qu'il bannit. Les tables absentes (base d'essai) : rien.
        /// </summary>
        public (List<TraceReseau> Ips, List<TraceReseau> Pcs) Traces(long compte, Func<string, string> refusIp, int combien = 30)
        {
            var ips = new Dictionary<string, (DateTime Vu, string Nom)>();
            var pcs = new Dictionary<string, (DateTime Vu, string Nom)>();
            using var c = Ouvrir();

            void Ip(string brute, string quand)
            {
                string ip = IpNormale(brute);
                if (ip.Length == 0 || !Date(quand, out var d)) return;
                if (!ips.TryGetValue(ip, out var v) || v.Vu < d) ips[ip] = (d, "");
            }
            void Pc(string empreinte, string nom, string quand)
            {
                if (!EstUneEmpreinte(empreinte) || !Date(quand, out var d)) return;
                if (!pcs.TryGetValue(empreinte, out var v) || v.Vu < d) pcs[empreinte] = (d, nom.Length > 0 ? nom : v.Nom ?? "");
            }

            Lire(c, "SELECT Ip, Appareil, NomAppareil, VuLe FROM Sessions WHERE Compte = $c;", compte, r =>
            {
                Ip(r.GetString(0), r.GetString(3));
                Pc(r.GetString(1), r.GetString(2), r.GetString(3));
            });
            Lire(c, "SELECT Empreinte, Nom, DernierVu, DerniereIp FROM AppareilsConfiance WHERE Compte = $c;", compte, r =>
            {
                Pc(r.GetString(0), r.GetString(1), r.GetString(2));
                Ip(r.GetString(3), r.GetString(2));
            });
            Lire(c, "SELECT Ip, Quand FROM HistoriqueConnexions WHERE Compte = $c AND Reussie = 1 ORDER BY Id DESC LIMIT 200;", compte,
                r => Ip(r.GetString(0), r.GetString(1)));

            var listeIps = ips.OrderByDescending(kv => kv.Value.Vu).Take(combien)
                .Select(kv => new TraceReseau(kv.Key, "", kv.Value.Vu, AutresComptesIp(c, kv.Key, compte), PcsSurIp(kv.Key), refusIp(kv.Key)))
                .ToList();
            var listePcs = pcs.OrderByDescending(kv => kv.Value.Vu).Take(combien)
                .Select(kv => new TraceReseau(kv.Key, kv.Value.Nom, kv.Value.Vu, AutresComptesPc(c, kv.Key, compte), 0, ""))
                .ToList();
            return (listeIps, listePcs);
        }

        /// <summary>Combien de PC différents sont passés par cette IP (sessions et appareils de confiance) : une IP partagée en a beaucoup.</summary>
        public int PcsSurIp(string ip)
        {
            string normale = IpNormale(ip);
            if (normale.Length == 0) return 0;
            using var c = Ouvrir();
            var vus = new HashSet<string>();
            Lire(c, "SELECT Appareil FROM Sessions WHERE Ip = $c AND Appareil <> '';", normale, r => vus.Add(r.GetString(0)));
            Lire(c, "SELECT Empreinte FROM AppareilsConfiance WHERE DerniereIp = $c;", normale, r => vus.Add(r.GetString(0)));
            return vus.Count;
        }

        /// <summary>
        /// Les IP par où sont passés au moins <paramref name="seuil"/> PC différents : « IP partagée probable » [S8.12],
        /// à proposer au staff (D1b-130, INV-364). Une suggestion : elle n'accorde et ne ferme rien.
        /// </summary>
        public List<(string Ip, int Pcs)> IpsPartagees(int seuil, int combien = 100)
        {
            using var c = Ouvrir();
            var parIp = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            void Voir(string ip, string pc)
            {
                string normale = IpNormale(ip);
                if (normale.Length == 0 || pc.Length == 0) return;
                if (!parIp.TryGetValue(normale, out var vus)) parIp[normale] = vus = new HashSet<string>(StringComparer.Ordinal);
                vus.Add(pc);
            }
            Lire(c, "SELECT Ip, Appareil FROM Sessions WHERE Ip <> $c AND Appareil <> '';", "", r => Voir(r.GetString(0), r.GetString(1)));
            Lire(c, "SELECT DerniereIp, Empreinte FROM AppareilsConfiance WHERE DerniereIp <> $c;", "", r => Voir(r.GetString(0), r.GetString(1)));
            return parIp.Where(kv => kv.Value.Count >= seuil).OrderByDescending(kv => kv.Value.Count).Take(combien)
                        .Select(kv => (kv.Key, kv.Value.Count)).ToList();
        }

        /// <summary>Si ce PC a été vu sur ce compte (on ne bannit pas une empreinte inventée).</summary>
        public bool PcVuSur(long compte, string empreinte)
        {
            if (!EstUneEmpreinte(empreinte)) return false;
            using var c = Ouvrir();
            bool vu = false;
            Lire(c, "SELECT 1 FROM Sessions WHERE Compte = $c AND Appareil = $e LIMIT 1;", compte, _ => vu = true, ("$e", empreinte));
            if (!vu) Lire(c, "SELECT 1 FROM AppareilsConfiance WHERE Compte = $c AND Empreinte = $e LIMIT 1;", compte, _ => vu = true, ("$e", empreinte));
            return vu;
        }

        /// <summary>
        /// Les comptes qui partagent un PC ou une IP avec ce compte : le panel les propose, le staff coche ; ceux du
        /// même foyer déclaré sont marqués, et décochés par défaut [S2.14, RF.11].
        /// </summary>
        public List<CompteLie> Lies(long compte, int combien = 30)
            // Étendu par DP-26 : même PC (empreinte ou code d'appareil), foyer, staff et joueur, IP hors 4G, échanges et
            // combats ; un seul endroit le dit (Admin/Droits/ComptesLies.cs).
            => Droits.ComptesLies.Proposer(_conexion, compte, combien: combien)
                .Select(l => new CompteLie(l.Compte, l.Pseudo, l.Raison, l.Foyer)).ToList();

        private static int AutresComptesIp(SqliteConnection c, string ip, long compte)
        {
            var vus = new HashSet<long>();
            Lire(c, "SELECT DISTINCT Compte FROM HistoriqueConnexions WHERE Ip = $c AND Reussie = 1;", ip, r => vus.Add(r.GetInt64(0)));
            Lire(c, "SELECT DISTINCT Compte FROM Sessions WHERE Ip = $c;", ip, r => vus.Add(r.GetInt64(0)));
            vus.Remove(compte);
            return vus.Count;
        }

        private static int AutresComptesPc(SqliteConnection c, string empreinte, long compte)
        {
            var vus = new HashSet<long>();
            Lire(c, "SELECT DISTINCT Compte FROM AppareilsConfiance WHERE Empreinte = $c;", empreinte, r => vus.Add(r.GetInt64(0)));
            Lire(c, "SELECT DISTINCT Compte FROM Sessions WHERE Appareil = $c;", empreinte, r => vus.Add(r.GetInt64(0)));
            vus.Remove(compte);
            return vus.Count;
        }

        /// <summary>Une requête sur une table des comptes ; table absente (base d'essai, tests) : rien.</summary>
        private static void Lire(SqliteConnection c, string sql, object valeur, Action<SqliteDataReader> ligne, params (string, object)[] autres)
        {
            try
            {
                using var q = c.CreateCommand();
                q.CommandText = sql;
                q.Parameters.AddWithValue("$c", valeur);
                foreach (var (n, v) in autres) q.Parameters.AddWithValue(n, v);
                using var l = q.ExecuteReader();
                while (l.Read()) ligne(l);
            }
            catch (SqliteException ex) when (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase)
                                              || ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase)) { }
        }

        private static bool Date(string s, out DateTime d)
        {
            d = default;
            if (string.IsNullOrWhiteSpace(s)) return false;
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d);
        }
    }
}
