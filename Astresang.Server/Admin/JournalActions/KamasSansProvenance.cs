using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.JournalDesActions
{
    /// <summary>Un compte dont la fortune a monté sans que la frise dise d'où.</summary>
    public sealed record EcartKamas(long Compte, long Kamas);

    /// <summary>
    /// Les kamas sans provenance (D1b-130, INV-058). Les kamas n'ont pas de numéro : une copie se voit seulement au total.
    /// À chaque relevé, ce qu'un compte a gagné (personnages et banque) est comparé à ce que la frise lui a fait passer
    /// depuis le relevé d'avant (échanges, HDV, maisons, percepteurs) ; le reste est « sans provenance ».
    /// <list type="bullet">
    /// <item>Au seuil ou au-dessus, <b>le staff est prévenu, et c'est tout</b> : ni gel ni reprise. Un don du staff, un
    /// très gros gain de quête ou une annulation le déclenchent aussi.</item>
    /// <item>L'alerte attend le relevé suivant : une écriture en retard d'un échange s'annule d'elle-même (seulement à
    /// hauteur de ce que le compte a échangé) ; dépenser aussitôt des kamas copiés ne l'efface pas.</item>
    /// <item>Les relevés sont en base (<c>journaux.db</c>) : un redémarrage ne fait pas repartir de zéro.</item>
    /// </list>
    /// Ce qu'il ne voit pas : une copie plus petite que le seuil à chaque relevé.
    /// </summary>
    public sealed class KamasSansProvenance
    {
        private sealed record Releve(long Fortune, long Reste, long Net);

        private readonly string _monde;
        private readonly string _journaux;
        private readonly object _verrou = new();

        public KamasSansProvenance(string mondeConnexion, string journauxConnexion)
        {
            _monde = mondeConnexion;
            _journaux = journauxConnexion;
            using var c = Ouvrir(_journaux);
            using var t = c.CreateCommand();
            t.CommandText = @"CREATE TABLE IF NOT EXISTS KamasReleves (
                                  Compte INTEGER PRIMARY KEY, Fortune INTEGER NOT NULL, Reste INTEGER NOT NULL, Net INTEGER NOT NULL);
                              CREATE TABLE IF NOT EXISTS KamasReleveEtat (Id INTEGER PRIMARY KEY CHECK (Id = 1), DerniereLigne INTEGER NOT NULL);
                              CREATE TABLE IF NOT EXISTS KamasReleveHdv (Id INTEGER PRIMARY KEY CHECK (Id = 1), DerniereVente INTEGER NOT NULL);";
            t.ExecuteNonQuery();
        }

        /// <summary>
        /// Fait un relevé ; rend les écarts à signaler (<paramref name="seuil"/> 0 : aucun, mais le relevé se fait).
        /// </summary>
        public List<EcartKamas> Relever(long seuil) => Faire(seuil, seulementLePremier: false);

        /// <summary>Au démarrage : le point de départ, si aucun relevé n'a jamais été fait ; sinon rien ne bouge.</summary>
        public void Commencer() => Faire(0, seulementLePremier: true);

        private List<EcartKamas> Faire(long seuil, bool seulementLePremier)
        {
            lock (_verrou)
            {
                using var j = Ouvrir(_journaux);
                long derniere = Nombre(j, "SELECT IFNULL(MAX(Id), 0) FROM ActionsEnJeu;");
                bool premier = Nombre(j, "SELECT COUNT(*) FROM KamasReleveEtat;") == 0;
                bool premierHdv = Nombre(j, "SELECT COUNT(*) FROM KamasReleveHdv;") == 0;
                long depuisVente = Nombre(j, "SELECT COALESCE(MAX(DerniereVente), 0) FROM KamasReleveHdv;");
                if (seulementLePremier && !premier && !premierHdv) return new List<EcartKamas>();

                var netsHdv = new Dictionary<long, long>();
                var fortunes = Fortunes(premierHdv ? null : depuisVente, netsHdv, out long derniereVente);
                if (seulementLePremier && !premier)
                {
                    SauverCurseurHdv(j, null, derniereVente);
                    return new List<EcartKamas>();
                }
                long depuis = premier ? derniere : Nombre(j, "SELECT DerniereLigne FROM KamasReleveEtat WHERE Id = 1;");
                var avant = new Dictionary<long, Releve>();
                var nets = new Dictionary<long, long>();
                using (var q = j.CreateCommand())
                {
                    q.CommandText = "SELECT Compte, Fortune, Reste, Net FROM KamasReleves;";
                    using var l = q.ExecuteReader();
                    while (l.Read()) avant[l.GetInt64(0)] = new Releve(l.GetInt64(1), l.GetInt64(2), l.GetInt64(3));
                }
                using (var q = j.CreateCommand())
                {
                    q.CommandText = @"SELECT Compte, VersCompte, Kamas FROM ActionsEnJeu
                                      WHERE Id > $d AND Id <= $f AND Kamas <> 0 AND Compte <> VersCompte
                                      AND NOT (Genre = $hdv AND CASE WHEN json_valid(Details)
                                          THEN IFNULL(json_extract(Details, '$.venteHdv') BETWEEN 1 AND $derniereVente, 0) ELSE 0 END);";
                    q.Parameters.AddWithValue("$d", depuis);
                    q.Parameters.AddWithValue("$f", derniere);
                    q.Parameters.AddWithValue("$hdv", GenresAction.Hdv);
                    q.Parameters.AddWithValue("$derniereVente", derniereVente);
                    using var l = q.ExecuteReader();
                    while (l.Read())
                        AjouterMouvement(nets, l.GetInt64(0), l.GetInt64(1), l.GetInt64(2));
                }

                var ecarts = new List<EcartKamas>();
                var apres = new Dictionary<long, Releve>();
                foreach (long compte in fortunes.Keys.Union(avant.Keys).Union(nets.Keys).Union(netsHdv.Keys))
                {
                    long fortune = fortunes.GetValueOrDefault(compte), net = nets.GetValueOrDefault(compte);
                    if (premier)
                    {
                        apres[compte] = new Releve(fortune, 0, 0);
                        continue;
                    }
                    var a = avant.GetValueOrDefault(compte) ?? new Releve(0, 0, 0);
                    long reste = fortune - a.Fortune - net - netsHdv.GetValueOrDefault(compte);
                    if (seuil > 0 && a.Reste >= seuil)
                    {
                        long retard = Math.Max(Math.Min(reste, 0), -Math.Abs(a.Net));
                        if (a.Reste + retard >= seuil) ecarts.Add(new EcartKamas(compte, a.Reste + retard));
                    }
                    apres[compte] = new Releve(fortune, reste, net);
                }

                using var tx = j.BeginTransaction();
                foreach (var (compte, r) in apres)
                {
                    using var u = j.CreateCommand();
                    u.Transaction = tx;
                    u.CommandText = "INSERT OR REPLACE INTO KamasReleves (Compte, Fortune, Reste, Net) VALUES ($c, $f, $r, $n);";
                    u.Parameters.AddWithValue("$c", compte);
                    u.Parameters.AddWithValue("$f", r.Fortune);
                    u.Parameters.AddWithValue("$r", r.Reste);
                    u.Parameters.AddWithValue("$n", r.Net);
                    u.ExecuteNonQuery();
                }
                using (var u = j.CreateCommand())
                {
                    u.Transaction = tx;
                    u.CommandText = "INSERT OR REPLACE INTO KamasReleveEtat (Id, DerniereLigne) VALUES (1, $d);";
                    u.Parameters.AddWithValue("$d", derniere);
                    u.ExecuteNonQuery();
                }
                SauverCurseurHdv(j, tx, derniereVente);
                tx.Commit();
                return ecarts;
            }
        }

        private static void SauverCurseurHdv(SqliteConnection j, SqliteTransaction? tx, long derniereVente)
        {
            using var u = j.CreateCommand();
            u.Transaction = tx;
            u.CommandText = "INSERT OR REPLACE INTO KamasReleveHdv (Id, DerniereVente) VALUES (1, $vente);";
            u.Parameters.AddWithValue("$vente", derniereVente);
            u.ExecuteNonQuery();
        }

        private static void AjouterMouvement(Dictionary<long, long> nets, long de, long vers, long kamas)
        {
            if (de == vers) return;
            if (de > 0) nets[de] = nets.GetValueOrDefault(de) - kamas;
            if (vers > 0) nets[vers] = nets.GetValueOrDefault(vers) + kamas;
        }

        private Dictionary<long, long> Fortunes(long? depuisVente, Dictionary<long, long> nets, out long derniereVente)
        {
            var f = new Dictionary<long, long>();
            using var c = Ouvrir(_monde);
            using var lecture = c.BeginTransaction(deferred: true);
            void Ajouter(string sql)
            {
                using var q = c.CreateCommand();
                q.Transaction = lecture;
                q.CommandText = sql;
                using var l = q.ExecuteReader();
                while (l.Read()) f[l.GetInt64(0)] = f.GetValueOrDefault(l.GetInt64(0)) + l.GetInt64(1);
            }
            Ajouter("SELECT AccountId, IFNULL(SUM(Kamas), 0) FROM Characters WHERE AccountId > 0 GROUP BY AccountId;");
            bool Existe(string table)
            {
                using var q = c.CreateCommand();
                q.Transaction = lecture;
                q.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $table;";
                q.Parameters.AddWithValue("$table", table);
                return q.ExecuteScalar() != null;
            }
            if (Existe("BanqueKamas")) Ajouter("SELECT Compte, IFNULL(SUM(Kamas), 0) FROM BanqueKamas WHERE Compte > 0 GROUP BY Compte;");
            derniereVente = depuisVente ?? 0;
            if (Existe("hdv_ventes"))
            {
                using var q = c.CreateCommand();
                q.Transaction = lecture;
                q.CommandText = "SELECT COALESCE(MAX(Id), 0) FROM hdv_ventes;";
                derniereVente = Math.Max(derniereVente, (long)q.ExecuteScalar()!);
                if (depuisVente.HasValue && derniereVente > depuisVente.Value)
                {
                    q.CommandText = "SELECT Acheteur, Vendeur, Prix FROM hdv_ventes WHERE Id > $depuis ORDER BY Id;";
                    q.Parameters.AddWithValue("$depuis", depuisVente.Value);
                    using var lignes = q.ExecuteReader();
                    while (lignes.Read())
                        AjouterMouvement(nets, lignes.GetInt64(0), lignes.GetInt64(1), lignes.GetInt64(2));
                }
            }
            lecture.Commit();
            return f;
        }

        private static long Nombre(SqliteConnection c, string sql)
        {
            using var q = c.CreateCommand();
            q.CommandText = sql;
            return Convert.ToInt64(q.ExecuteScalar());
        }

        private static SqliteConnection Ouvrir(string connexion)
        {
            var c = new SqliteConnection(connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = "PRAGMA busy_timeout = 3000;";
            t.ExecuteNonQuery();
            return c;
        }
    }
}
