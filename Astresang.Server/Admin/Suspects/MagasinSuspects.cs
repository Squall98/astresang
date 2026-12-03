using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.Suspects
{
    /// <summary>Ce que la base sait d'un compte, pour le score : son pseudo et ses cases.</summary>
    public sealed record CompteSuspect(long Id, string Pseudo, long? Foyer, long? CompteJoueur, bool Test, bool Multicompte, bool VpnAutorise,
                                       string EmailRessemblance, string Email);

    /// <summary>Une connexion réussie (ou refusée) telle que le score la lit.</summary>
    public sealed record ConnexionSuspecte(long Compte, DateTime Quand, string Ip, bool Reussie, string Motif, string Espace);

    /// <summary>Un PC vu sur le compte (fiche du compte) : son nom, son code d'appareil, le début de son empreinte, les autres comptes vus dessus.</summary>
    public sealed record PcVu(string Nom, string Code, string Empreinte, DateTime DernierVu, string DerniereIp, int AutresComptes);

    /// <summary>Une IP de connexion du compte (fiche du compte) : lieu, nombre de connexions, autres comptes passés par elle.</summary>
    public sealed record IpVue(string Ip, string Pays, string Ville, string Operateur, int Fois, DateTime Derniere, int AutresComptes);

    /// <summary>Des adresses e-mail qui se ressemblent (même clé de ressemblance, adresses différentes) [RF.12].</summary>
    public sealed record GroupeEmails(string Cle, IReadOnlyList<(long Compte, string Pseudo, string Email, bool Exception)> Comptes);

    /// <summary>
    /// Les traces que le score des comptes suspects lit (étape DP-26) : la base des comptes (<c>auth.db</c> : appareils de
    /// confiance, sessions, historique des connexions, refus du monocompte) et la base des journaux (<c>journaux.db</c> :
    /// combats commencés, groupes rejoints, échanges faits). Une table absente ne casse rien : elle ne dit rien.
    /// Le magasin garde aussi, dans <c>auth.db</c>, la dernière couleur alertée de chaque compte (<c>SuspectsAlertes</c>) :
    /// une seule alerte par passage au rouge.
    /// </summary>
    public sealed class MagasinSuspects
    {
        private readonly string _auth;
        private readonly string? _journaux;

        /// <param name="auth">La chaîne de connexion de <c>auth.db</c>.</param>
        /// <param name="journaux">Le chemin de <c>journaux.db</c> (null : groupes, combats et échanges ne disent rien).</param>
        public MagasinSuspects(string auth, string? journaux)
        {
            _auth = auth;
            _journaux = journaux;
            Preparer();
        }

        public string Auth => _auth;

        private void Preparer()
        {
            using var c = Ouvrir(_auth);
            using var q = c.CreateCommand();
            q.CommandText = @"CREATE TABLE IF NOT EXISTS SuspectsAlertes (
                                Compte INTEGER PRIMARY KEY,
                                Couleur TEXT NOT NULL,
                                Score INTEGER NOT NULL,
                                Quand TEXT NOT NULL);";
            q.ExecuteNonQuery();
        }

        private static SqliteConnection Ouvrir(string conexion)
        {
            var c = new SqliteConnection(conexion);
            c.Open();
            return c;
        }

        private SqliteConnection? OuvrirJournaux()
        {
            if (string.IsNullOrEmpty(_journaux) || !System.IO.File.Exists(_journaux)) return null;
            var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _journaux, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            c.Open();
            return c;
        }

        internal static string D(DateTime d) => Restrictions.Date(d);

        /// <summary>L'IP sous sa forme normale (IPv4 dans IPv6 ramenée à l'IPv4) ; une chaîne illisible reste telle quelle.</summary>
        internal static string Normale(string ip) => SanctionsDuJeu.MagasinBannissements.IpNormale(ip) is { Length: > 0 } n ? n : ip;

        private static DateTime L(string s)
            => DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : DateTime.MinValue;

        private static void Lire(SqliteConnection? c, string sql, Action<SqliteDataReader> chaque, params (string Nom, object Valeur)[] p)
        {
            if (c == null) return;
            try
            {
                using var q = c.CreateCommand();
                q.CommandText = sql;
                foreach (var (nom, valeur) in p) q.Parameters.AddWithValue(nom, valeur);
                using var r = q.ExecuteReader();
                while (r.Read()) chaque(r);
            }
            catch (SqliteException) { } // table ou colonne absente
        }

        private static string S(SqliteDataReader r, int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
        private static long N(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt64(r.GetValue(i), CultureInfo.InvariantCulture);

        // ─── Les comptes ────────────────────────────────────────────────────────────────────

        private const string ChampsCompte = "Id, IFNULL(Nickname, ''), Foyer, CompteJoueur, IFNULL(CompteTest, 0), IFNULL(MulticompteAutorise, 0), IFNULL(VpnAutorise, 0), IFNULL(EmailRessemblance, ''), IFNULL(Email, '')";

        private static CompteSuspect LireCompte(SqliteDataReader r) => new(r.GetInt64(0), S(r, 1), r.IsDBNull(2) ? null : N(r, 2),
            r.IsDBNull(3) ? null : N(r, 3), N(r, 4) != 0, N(r, 5) != 0, N(r, 6) != 0, S(r, 7), S(r, 8));

        public CompteSuspect? Compte(long id)
        {
            CompteSuspect? lu = null;
            using var c = Ouvrir(_auth);
            Lire(c, $"SELECT {ChampsCompte} FROM Accounts WHERE Id = $c;", r => lu = LireCompte(r), ("$c", id));
            if (lu == null) // base d'avant, sans les colonnes des comptes : le minimum
                Lire(c, "SELECT Id, IFNULL(Nickname, '') FROM Accounts WHERE Id = $c;", r => lu = new CompteSuspect(r.GetInt64(0), S(r, 1), null, null, false, false, false, "", ""), ("$c", id));
            return lu;
        }

        /// <summary>
        /// Les comptes qui ont au moins une trace qui pourrait compter depuis <paramref name="depuis"/> : un PC partagé,
        /// une IP partagée, une connexion refusée (VPN, deuxième compte) ou un refus du monocompte. Les autres ont 0.
        /// </summary>
        public HashSet<long> Candidats(DateTime depuis)
        {
            var ids = new HashSet<long>();
            using var c = Ouvrir(_auth);
            void Ajouter(SqliteDataReader r) { long id = N(r, 0); if (id > 0) ids.Add(id); }
            Lire(c, @"SELECT DISTINCT a.Compte FROM AppareilsConfiance a JOIN AppareilsConfiance b ON a.Empreinte = b.Empreinte AND a.Compte <> b.Compte;", Ajouter);
            Lire(c, @"SELECT DISTINCT a.Compte FROM AppareilsConfiance a JOIN AppareilsConfiance b ON a.CodeAppareil = b.CodeAppareil AND a.Compte <> b.Compte
                      WHERE a.CodeAppareil <> '';", Ajouter);
            Lire(c, @"SELECT DISTINCT a.Compte FROM Sessions a JOIN Sessions b ON a.Appareil = b.Appareil AND a.Compte <> b.Compte WHERE a.Appareil <> '';", Ajouter);
            Lire(c, @"SELECT DISTINCT a.Compte FROM HistoriqueConnexions a JOIN HistoriqueConnexions b
                        ON REPLACE(a.Ip, '::ffff:', '') = REPLACE(b.Ip, '::ffff:', '') AND a.Compte <> b.Compte
                      WHERE a.Ip <> '' AND a.Reussie = 1 AND b.Reussie = 1 AND a.Quand >= $d AND b.Quand >= $d;", Ajouter, ("$d", D(depuis)));
            Lire(c, @"SELECT DISTINCT Compte FROM HistoriqueConnexions WHERE Quand >= $d AND (Motif = 'vpn' OR Motif LIKE 'monocompte-%');", Ajouter, ("$d", D(depuis)));
            return ids;
        }

        /// <summary>Les comptes qui se sont connectés (réussi) depuis cette date, avec leurs IP : pour chercher les VPN.</summary>
        public Dictionary<long, HashSet<string>> IpsReussies(DateTime depuis)
        {
            var d = new Dictionary<long, HashSet<string>>();
            using var c = Ouvrir(_auth);
            Lire(c, "SELECT DISTINCT Compte, Ip FROM HistoriqueConnexions WHERE Quand >= $d AND Reussie = 1 AND Ip <> '';", r =>
            {
                long id = N(r, 0);
                if (!d.TryGetValue(id, out var s)) d[id] = s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                s.Add(S(r, 1));
            }, ("$d", D(depuis)));
            return d;
        }

        // ─── Même PC ────────────────────────────────────────────────────────────────────────

        /// <summary>Les autres comptes vus sur un PC de ce compte : même empreinte, même code d'appareil (DL-09), même appareil de session.</summary>
        public Dictionary<long, int> MemePc(long compte)
        {
            var d = new Dictionary<long, int>();
            using var c = Ouvrir(_auth);
            void Ajouter(SqliteDataReader r) { long id = N(r, 0); if (id > 0 && id != compte) d[id] = d.GetValueOrDefault(id) + Math.Max(1, (int)N(r, 1)); }
            Lire(c, @"SELECT b.Compte, COUNT(*) FROM AppareilsConfiance a JOIN AppareilsConfiance b ON a.Empreinte = b.Empreinte
                      WHERE a.Compte = $c AND b.Compte <> $c AND a.Empreinte <> '' GROUP BY b.Compte;", Ajouter, ("$c", compte));
            Lire(c, @"SELECT b.Compte, COUNT(*) FROM AppareilsConfiance a JOIN AppareilsConfiance b ON a.CodeAppareil = b.CodeAppareil
                      WHERE a.Compte = $c AND b.Compte <> $c AND a.CodeAppareil <> '' AND a.Empreinte <> b.Empreinte GROUP BY b.Compte;", Ajouter, ("$c", compte));
            Lire(c, @"SELECT b.Compte, 0 FROM Sessions a JOIN Sessions b ON a.Appareil = b.Appareil
                      WHERE a.Compte = $c AND b.Compte <> $c AND a.Appareil <> '' GROUP BY b.Compte;",
                r => { long id = N(r, 0); if (id > 0 && id != compte && !d.ContainsKey(id)) d[id] = 1; }, ("$c", compte));
            return d;
        }

        // ─── Connexions ─────────────────────────────────────────────────────────────────────

        /// <summary>Les connexions de ce compte depuis cette date (réussies et refusées), les plus anciennes d'abord.</summary>
        public List<ConnexionSuspecte> Connexions(long compte, DateTime depuis)
        {
            var l = new List<ConnexionSuspecte>();
            using var c = Ouvrir(_auth);
            Lire(c, "SELECT Compte, Quand, Ip, Reussie, Motif, Espace FROM HistoriqueConnexions WHERE Compte = $c AND Quand >= $d ORDER BY Quand, Id;",
                r => l.Add(new ConnexionSuspecte(N(r, 0), L(S(r, 1)), Normale(S(r, 2)), N(r, 3) != 0, S(r, 4), S(r, 5))), ("$c", compte), ("$d", D(depuis)));
            return l;
        }

        /// <summary>Toutes les connexions réussies passées par ces IP depuis cette date, tous comptes, les plus anciennes d'abord.</summary>
        public List<ConnexionSuspecte> ConnexionsSurIps(IEnumerable<string> ips, DateTime depuis)
        {
            var l = new List<ConnexionSuspecte>();
            // Les deux formes d'une même IPv4 (« 1.2.3.4 » et « ::ffff:1.2.3.4 ») : la même IP.
            var liste = ips.Where(i => i.Length > 0).Select(Normale).Distinct().Take(200).ToList();
            if (liste.Count == 0) return l;
            using var c = Ouvrir(_auth);
            var p = liste.Select((ip, i) => ($"$i{i}", (object)ip)).ToList();
            p.Add(("$d", D(depuis)));
            Lire(c, $"SELECT Compte, Quand, Ip, Reussie, Motif, Espace FROM HistoriqueConnexions WHERE Reussie = 1 AND Quand >= $d AND REPLACE(Ip, '::ffff:', '') IN ({string.Join(", ", p.Take(liste.Count).Select(x => x.Item1))}) ORDER BY Quand, Id;",
                r => l.Add(new ConnexionSuspecte(N(r, 0), L(S(r, 1)), Normale(S(r, 2)), true, S(r, 4), S(r, 5))), p.ToArray());
            return l;
        }

        // ─── Le jeu (base des journaux) ─────────────────────────────────────────────────────

        /// <summary>
        /// Les autres comptes qui ont commencé le même combat (même numéro, à moins de <paramref name="heures"/> heures) :
        /// lignes <c>fight.started</c> du journal d'activité, une par personnage.
        /// </summary>
        public Dictionary<long, int> Combats(long compte, DateTime depuis, int heures)
            => MemeNumero(compte, depuis, heures, "fight.started", "$.fightId", null);

        /// <summary>Les autres comptes du même groupe (lignes <c>groupe.rejoint</c> : celui qui rejoint et le compte du chef).</summary>
        public Dictionary<long, int> Groupes(long compte, DateTime depuis, int heures)
            => MemeNumero(compte, depuis, heures, "groupe.rejoint", "$.groupe", "$.chefCompte");

        private Dictionary<long, int> MemeNumero(long compte, DateTime depuis, int heures, string evenement, string chemin, string? cheminChef)
        {
            var d = new Dictionary<long, int>();
            using var c = OuvrirJournaux();
            if (c == null) return d;
            var miens = new List<(long Numero, DateTime Quand)>();
            string ou = cheminChef == null ? "Compte = $c" : $"(Compte = $c OR json_extract(Details, '{cheminChef}') = $c)";
            Lire(c, $"SELECT json_extract(Details, '{chemin}'), Quand FROM Lignes WHERE Evenement = $e AND Quand >= $d AND {ou} ORDER BY N DESC LIMIT 2000;",
                r => { if (!r.IsDBNull(0)) miens.Add((N(r, 0), L(S(r, 1)))); }, ("$e", evenement), ("$d", D(depuis)), ("$c", compte));
            var vus = new HashSet<(long, long, string)>();
            foreach (var (numero, quand) in miens.Distinct())
            {
                var p = new (string, object)[] { ("$e", evenement), ("$n", numero), ("$a", D(quand.AddHours(-heures))), ("$b", D(quand.AddHours(heures))) };
                string champs = cheminChef == null ? "Compte, 0" : $"Compte, IFNULL(json_extract(Details, '{cheminChef}'), 0)";
                Lire(c, $"SELECT {champs} FROM Lignes WHERE Evenement = $e AND json_extract(Details, '{chemin}') = $n AND Quand >= $a AND Quand <= $b;", r =>
                {
                    foreach (long autre in new[] { N(r, 0), N(r, 1) })
                        if (autre > 0 && autre != compte && vus.Add((autre, numero, quand.ToString("yyyyMMddHH", CultureInfo.InvariantCulture))))
                            d[autre] = d.GetValueOrDefault(autre) + 1;
                }, p);
            }
            return d;
        }

        /// <summary>Les autres comptes avec qui ce compte a fini un échange (lignes <c>echange.fait</c>, dans les deux sens).</summary>
        public Dictionary<long, int> Echanges(long compte, DateTime depuis)
        {
            var d = new Dictionary<long, int>();
            using var c = OuvrirJournaux();
            if (c == null) return d;
            void Ajouter(SqliteDataReader r) { long id = N(r, 0); if (id > 0 && id != compte) d[id] = d.GetValueOrDefault(id) + (int)N(r, 1); }
            Lire(c, "SELECT json_extract(Details, '$.autre'), COUNT(*) FROM Lignes WHERE Evenement = 'echange.fait' AND Compte = $c AND Quand >= $d GROUP BY 1;",
                Ajouter, ("$c", compte), ("$d", D(depuis)));
            Lire(c, "SELECT Compte, COUNT(*) FROM Lignes WHERE Evenement = 'echange.fait' AND json_extract(Details, '$.autre') = $c AND Quand >= $d GROUP BY 1;",
                Ajouter, ("$c", compte), ("$d", D(depuis)));
            return d;
        }

        /// <summary>Les refus du monocompte notés au journal pour ce compte (y compris « aurait refusé » en développement), par motif.</summary>
        public List<(DateTime Quand, string Motif, long Autre)> RefusMonocompte(long compte, DateTime depuis)
        {
            var l = new List<(DateTime, string, long)>();
            using var c = OuvrirJournaux();
            Lire(c, @"SELECT Quand, IFNULL(json_extract(Details, '$.motif'), ''), IFNULL(json_extract(Details, '$.autre'), 0) FROM Lignes
                      WHERE Evenement IN ('monocompte.refus', 'monocompte.aurait_refuse') AND Compte = $c AND Quand >= $d ORDER BY N;",
                r => l.Add((L(S(r, 0)), S(r, 1), N(r, 2))), ("$c", compte), ("$d", D(depuis)));
            return l;
        }

        // ─── Empreintes et IP de la fiche [S1.3] ────────────────────────────────────────────

        /// <summary>Les PC du compte (appareils de confiance), du plus récent au plus ancien.</summary>
        public List<PcVu> Pcs(long compte, int combien = 30)
        {
            var l = new List<PcVu>();
            using var c = Ouvrir(_auth);
            Lire(c, @"SELECT a.Nom, IFNULL(a.CodeAppareil, ''), a.Empreinte, a.DernierVu, a.DerniereIp,
                        (SELECT COUNT(DISTINCT b.Compte) FROM AppareilsConfiance b WHERE b.Compte <> a.Compte
                           AND (b.Empreinte = a.Empreinte OR (a.CodeAppareil <> '' AND b.CodeAppareil = a.CodeAppareil)))
                      FROM AppareilsConfiance a WHERE a.Compte = $c ORDER BY a.DernierVu DESC LIMIT $n;",
                r => l.Add(new PcVu(S(r, 0), S(r, 1), Court(S(r, 2)), L(S(r, 3)), S(r, 4), (int)N(r, 5))), ("$c", compte), ("$n", combien));
            if (l.Count == 0) // base d'avant DL-09 : sans code d'appareil
                Lire(c, "SELECT Nom, '', Empreinte, DernierVu, DerniereIp, 0 FROM AppareilsConfiance WHERE Compte = $c ORDER BY DernierVu DESC LIMIT $n;",
                    r => l.Add(new PcVu(S(r, 0), "", Court(S(r, 2)), L(S(r, 3)), S(r, 4), 0)), ("$c", compte), ("$n", combien));
            return l;
        }

        /// <summary>Les IP des connexions réussies du compte, de la plus récente à la plus ancienne.</summary>
        public List<IpVue> Ips(long compte, int combien = 30)
        {
            var l = new List<IpVue>();
            using var c = Ouvrir(_auth);
            Lire(c, @"SELECT h.Ip, MAX(h.Pays), MAX(h.Ville), MAX(h.Operateur), COUNT(*), MAX(h.Quand),
                        (SELECT COUNT(DISTINCT x.Compte) FROM HistoriqueConnexions x WHERE x.Ip = h.Ip AND x.Compte <> h.Compte AND x.Reussie = 1)
                      FROM HistoriqueConnexions h WHERE h.Compte = $c AND h.Reussie = 1 AND h.Ip <> ''
                      GROUP BY h.Ip ORDER BY MAX(h.Quand) DESC LIMIT $n;",
                r => l.Add(new IpVue(S(r, 0), S(r, 1), S(r, 2), S(r, 3), (int)N(r, 4), L(S(r, 5)), (int)N(r, 6))), ("$c", compte), ("$n", combien));
            return l;
        }

        /// <summary>Le début d'une empreinte : assez pour la reconnaître, jamais la valeur entière sur un écran.</summary>
        private static string Court(string e) => e.Length <= 12 ? e : e[..12] + "…";

        // ─── Adresses e-mail proches [RF.12] ────────────────────────────────────────────────

        /// <summary>
        /// Les adresses qui se ressemblent : même clé de ressemblance (<c>EmailRessemblance</c>, posée par l'inscription,
        /// ex. avec ou sans point) mais adresses différentes. Le staff juge ; « exception » = la case du compte.
        /// </summary>
        public List<GroupeEmails> EmailsProches(int combien = 200)
        {
            var groupes = new Dictionary<string, List<(long, string, string, bool)>>(StringComparer.Ordinal);
            using var c = Ouvrir(_auth);
            Lire(c, @"SELECT a.EmailRessemblance, a.Id, IFNULL(a.Nickname, ''), IFNULL(a.Email, ''), IFNULL(a.ExceptionEmail, 0) FROM Accounts a
                      WHERE a.EmailRessemblance IS NOT NULL AND a.EmailRessemblance <> '' AND a.EmailRessemblance IN
                        (SELECT EmailRessemblance FROM Accounts WHERE EmailRessemblance IS NOT NULL AND EmailRessemblance <> ''
                         GROUP BY EmailRessemblance HAVING COUNT(*) > 1)
                      ORDER BY a.EmailRessemblance, a.Id;", r =>
                {
                    string cle = S(r, 0);
                    if (!groupes.TryGetValue(cle, out var g)) groupes[cle] = g = new();
                    g.Add((N(r, 1), S(r, 2), S(r, 3), N(r, 4) != 0));
                });
            return groupes.Take(Math.Clamp(combien, 1, 1000)).Select(kv => new GroupeEmails(kv.Key, kv.Value)).ToList();
        }

        // ─── Les alertes déjà faites ────────────────────────────────────────────────────────

        public string DerniereCouleur(long compte)
        {
            string couleur = "";
            using var c = Ouvrir(_auth);
            Lire(c, "SELECT Couleur FROM SuspectsAlertes WHERE Compte = $c;", r => couleur = S(r, 0), ("$c", compte));
            return couleur;
        }

        public void NoterCouleur(long compte, string couleur, int score, DateTime quand)
        {
            using var c = Ouvrir(_auth);
            using var q = c.CreateCommand();
            q.CommandText = @"INSERT INTO SuspectsAlertes (Compte, Couleur, Score, Quand) VALUES ($c, $k, $s, $q)
                              ON CONFLICT(Compte) DO UPDATE SET Couleur = $k, Score = $s, Quand = $q;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$k", couleur);
            q.Parameters.AddWithValue("$s", score);
            q.Parameters.AddWithValue("$q", D(quand));
            q.ExecuteNonQuery();
        }
    }
}
