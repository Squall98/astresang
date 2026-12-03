using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.Droits
{
    /// <summary>Pourquoi deux comptes sont liés : une raison lisible par le staff, et combien de fois elle a été vue.</summary>
    public sealed record RaisonLien(string Genre, string Texte, int Fois);

    /// <summary>
    /// Un compte proposé comme lié [S2.14] : ses raisons, s'il est du même foyer déclaré, et s'il est coché au départ
    /// (le foyer déclaré est décoché ; le reste est coché, le staff décide).
    /// </summary>
    public sealed record CompteLiePropose(long Compte, string Pseudo, IReadOnlyList<RaisonLien> Raisons, bool Foyer, bool Coche)
    {
        public bool A(string genre) => Raisons.Any(r => r.Genre == genre);
        public string Raison => string.Join(", ", Raisons.Select(r => r.Texte));
    }

    /// <summary>Ce qui règle la recherche des comptes liés (lu dans les réglages par <see cref="ComptesLies.Actuels"/>).</summary>
    public sealed record ReglesLies(int JoursIp = 30, int JoursJeu = 30, bool CodeAppareil = true);

    /// <summary>
    /// Les comptes liés, étendus (étape DP-26, S2.14, RF.11, cahier 3.2 et 5.5) : un seul endroit dit si deux comptes
    /// sont « liés » et pourquoi, pour le journal du staff (dons à un compte lié), le bannissement groupé (comptes
    /// proposés, foyer décoché) et la page « Comptes suspects ».
    /// <list type="bullet">
    /// <item><b>Même PC</b> : la même empreinte (appareils de confiance, sessions) <b>ou</b> le même code d'appareil
    /// (empreinte tolérante de DL-09 : une pièce changée garde le code) ;</item>
    /// <item><b>Même foyer</b> déclaré par le staff (colonne <c>Foyer</c>) ;</item>
    /// <item><b>Compte joueur et compte staff</b> l'un de l'autre ;</item>
    /// <item><b>Même IP</b> sur une connexion réussie depuis <see cref="ReglesLies.JoursIp"/> jours, <b>hors IP locales
    /// et hors réseaux d'opérateurs mobiles</b> (4G, 5G : une IP partagée par des milliers d'inconnus ne dit rien) ;</item>
    /// <item><b>Échanges</b> et <b>combats</b> en commun : donnés par les sources branchées (<see cref="SourceJeu"/>),
    /// jamais assez seuls pour proposer un compte, mais ajoutés aux raisons d'un compte déjà proche.</item>
    /// </list>
    /// Les tables absentes (base d'essai, base d'avant) ne cassent rien : elles ne disent rien.
    /// </summary>
    public static class ComptesLies
    {
        public const string GenrePc = "pc", GenreFoyer = "foyer", GenreStaff = "staff", GenreIp = "ip", GenreEchanges = "echanges", GenreCombats = "combats";

        /// <summary>
        /// Une source de traces de jeu entre comptes : pour un compte et une date de début, les autres comptes et le
        /// nombre de fois (échanges, combats). Branchée au démarrage par la page des suspects ; null : rien.
        /// </summary>
        public delegate IReadOnlyDictionary<long, int> SourceJeu(long compte, DateTime depuis);

        public static SourceJeu? Echanges { get; set; }
        public static SourceJeu? Combats { get; set; }

        /// <summary>Si une IP est d'un opérateur mobile (fichier de DP-43 et réglage <c>bannissements.ip_mobiles</c>).</summary>
        public static Func<string, bool> IpMobile { get; set; } = ip => Securite.Monocompte.ServiceMonocompte.IpMobile(ip);

        /// <summary>Les règles du moment : <c>droits.ips_liees_jours</c> pour l'IP, <c>suspects.fenetre_jours</c> pour le jeu.</summary>
        public static ReglesLies Actuels()
        {
            int Lire(string cle, int repli)
            {
                try { return (int)Reglages.ReglagesServeur.Entier(cle); }
                catch (Exception) { return repli; }
            }
            return new ReglesLies(Lire(ReglagesDroits.IpsLieesJours, 30), Lire("suspects.fenetre_jours", 30));
        }

        /// <summary>Une IP qui ne dit rien de la personne : vide, illisible, locale, privée, ou d'opérateur mobile.</summary>
        public static bool IpMuette(string? ip, Func<string, bool>? mobile = null)
        {
            if (!IPAddress.TryParse((ip ?? "").Trim(), out var a)) return true;
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            if (IPAddress.IsLoopback(a) || a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any)) return true;
            if (a.IsIPv6LinkLocal || a.IsIPv6SiteLocal) return true;
            if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                byte[] b = a.GetAddressBytes();
                if (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254)) return true;
            }
            else if ((a.GetAddressBytes()[0] & 0xFE) == 0xFC) return true; // fc00::/7, adresses privées IPv6
            try { return (mobile ?? IpMobile)(a.ToString()); }
            catch (Exception) { return false; }
        }

        /// <summary>Si les deux comptes sont liés (PC, foyer, staff et joueur, IP hors 4G). Les échanges et combats seuls ne lient pas.</summary>
        public static bool Lies(string conexion, long a, long b, ReglesLies? regles = null, Func<string, bool>? mobile = null)
        {
            if (a <= 0 || b <= 0 || a == b) return false;
            return Proposer(conexion, a, regles, mobile, 500, avecJeu: false).Any(l => l.Compte == b);
        }

        /// <summary>
        /// Les comptes proposés comme liés à <paramref name="compte"/>, les plus liés d'abord : le staff coche [S2.14].
        /// Le foyer déclaré est marqué et décoché par défaut.
        /// </summary>
        public static List<CompteLiePropose> Proposer(string conexion, long compte, ReglesLies? regles = null,
                                                       Func<string, bool>? mobile = null, int combien = 30, bool avecJeu = true,
                                                       DateTime? maintenant = null)
        {
            var r = regles ?? Actuels();
            var quand = maintenant ?? DateTime.UtcNow;
            var raisons = new Dictionary<long, Dictionary<string, (string Texte, int Fois)>>();
            void Ajouter(long autre, string genre, string texte, int fois = 1)
            {
                if (autre <= 0 || autre == compte) return;
                if (!raisons.TryGetValue(autre, out var d)) raisons[autre] = d = new();
                d[genre] = d.TryGetValue(genre, out var v) ? (v.Texte, v.Fois + fois) : (texte, fois);
            }

            long foyer = 0;
            var pseudos = new Dictionary<long, (string Pseudo, long Foyer)>();
            try
            {
                using var c = new SqliteConnection(conexion);
                c.Open();
                Lire(c, "SELECT IFNULL(Foyer, 0) FROM Accounts WHERE Id = $c;", compte, x => foyer = x.IsDBNull(0) ? 0 : x.GetInt64(0));

                // Même PC : empreinte exacte (appareils de confiance, sessions) ou même code d'appareil (DL-09).
                Lire(c, @"SELECT b.Compte, COUNT(*) FROM AppareilsConfiance a JOIN AppareilsConfiance b ON a.Empreinte = b.Empreinte
                          WHERE a.Compte = $c AND b.Compte <> $c AND a.Empreinte <> '' GROUP BY b.Compte;", compte,
                    x => Ajouter(x.GetInt64(0), GenrePc, Texte(GenrePc), x.GetInt32(1)));
                Lire(c, @"SELECT b.Compte, COUNT(DISTINCT a.Appareil) FROM Sessions a JOIN Sessions b ON a.Appareil = b.Appareil
                          WHERE a.Compte = $c AND b.Compte <> $c AND a.Appareil <> '' GROUP BY b.Compte;", compte,
                    x => Ajouter(x.GetInt64(0), GenrePc, Texte(GenrePc), 0));
                if (r.CodeAppareil)
                    Lire(c, @"SELECT b.Compte, COUNT(*) FROM AppareilsConfiance a JOIN AppareilsConfiance b ON a.CodeAppareil = b.CodeAppareil
                              WHERE a.Compte = $c AND b.Compte <> $c AND a.CodeAppareil <> '' AND a.Empreinte <> b.Empreinte GROUP BY b.Compte;", compte,
                        x => Ajouter(x.GetInt64(0), GenrePc, Texte(GenrePc), x.GetInt32(1)));

                // Même foyer déclaré, compte joueur et compte staff.
                if (foyer > 0)
                    Lire(c, "SELECT Id FROM Accounts WHERE Foyer = $f AND Id <> $c;", compte,
                        x => Ajouter(x.GetInt64(0), GenreFoyer, Texte(GenreFoyer)), ("$f", foyer));
                Lire(c, "SELECT Id FROM Accounts WHERE CompteJoueur = $c UNION SELECT CompteJoueur FROM Accounts WHERE Id = $c AND CompteJoueur IS NOT NULL;",
                    compte, x => { if (!x.IsDBNull(0)) Ajouter(x.GetInt64(0), GenreStaff, Texte(GenreStaff)); });

                // Même IP sur une connexion réussie récente, hors IP locales et mobiles.
                var depuisIp = D(quand.AddDays(-Math.Max(1, r.JoursIp)));
                var ipsVues = new Dictionary<(long, string), bool>();
                Lire(c, @"SELECT DISTINCT b.Compte, a.Ip FROM HistoriqueConnexions a JOIN HistoriqueConnexions b ON REPLACE(a.Ip, '::ffff:', '') = REPLACE(b.Ip, '::ffff:', '')
                          WHERE a.Compte = $c AND b.Compte <> $c AND a.Reussie = 1 AND b.Reussie = 1 AND a.Ip <> ''
                            AND a.Quand >= $d AND b.Quand >= $d;", compte, x =>
                    {
                        string ip = x.GetString(1);
                        if (!IpMuette(ip, mobile)) Ajouter(x.GetInt64(0), GenreIp, Texte(GenreIp));
                    }, ("$d", depuisIp));

                foreach (long autre in raisons.Keys.ToList())
                    Lire(c, "SELECT IFNULL(Nickname, ''), IFNULL(Foyer, 0) FROM Accounts WHERE Id = $c;", autre,
                        x => pseudos[autre] = (x.GetString(0), x.IsDBNull(1) ? 0 : x.GetInt64(1)));
            }
            catch (SqliteException) { }

            // Échanges et combats : ajoutés aux comptes déjà proches, jamais seuls.
            if (avecJeu)
            {
                var depuis = quand.AddDays(-Math.Max(1, r.JoursJeu));
                foreach (var (source, genre, texte) in new[] { (Echanges, GenreEchanges, Texte(GenreEchanges)), (Combats, GenreCombats, Texte(GenreCombats)) })
                {
                    if (source == null) continue;
                    IReadOnlyDictionary<long, int> vus;
                    try { vus = source(compte, depuis); }
                    catch (Exception) { continue; }
                    foreach (var (autre, fois) in vus)
                        if (fois > 0 && raisons.ContainsKey(autre)) Ajouter(autre, genre, texte, fois);
                }
            }

            return raisons
                .Select(kv =>
                {
                    var (pseudo, sonFoyer) = pseudos.TryGetValue(kv.Key, out var p) ? p : ("", 0L);
                    bool memeFoyer = foyer > 0 && sonFoyer == foyer;
                    var liste = kv.Value.Select(x => new RaisonLien(x.Key, x.Value.Texte, x.Value.Fois))
                        .OrderBy(x => Ordre(x.Genre)).ToList();
                    return new CompteLiePropose(kv.Key, pseudo, liste, memeFoyer, Coche: !memeFoyer);
                })
                .OrderByDescending(l => l.Raisons.Sum(x => Poids(x.Genre)))
                .ThenBy(l => l.Compte)
                .Take(Math.Clamp(combien, 1, 500))
                .ToList();
        }

        /// <summary>La raison en mots simples : <c>datos/textes_suspects.json</c>, clé <c>lien.&lt;genre&gt;</c>.</summary>
        private static string Texte(string genre) => Suspects.TextesSuspects.Get("lien." + genre);

        private static int Ordre(string genre) => genre switch
        {
            GenrePc => 0, GenreStaff => 1, GenreFoyer => 2, GenreIp => 3, GenreEchanges => 4, GenreCombats => 5, _ => 9,
        };

        private static int Poids(string genre) => genre switch
        {
            GenrePc => 100, GenreStaff => 90, GenreIp => 40, GenreEchanges => 20, GenreCombats => 10, GenreFoyer => 5, _ => 1,
        };

        private static string D(DateTime d) => Admin.Restrictions.Date(d);

        private static void Lire(SqliteConnection c, string sql, long compte, Action<SqliteDataReader> chaque, params (string Nom, object Valeur)[] autres)
        {
            try
            {
                using var q = c.CreateCommand();
                q.CommandText = sql;
                q.Parameters.AddWithValue("$c", compte);
                foreach (var (nom, valeur) in autres) q.Parameters.AddWithValue(nom, valeur);
                using var r = q.ExecuteReader();
                while (r.Read()) chaque(r);
            }
            catch (SqliteException) { } // table ou colonne absente : rien à dire
        }
    }
}
