using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.ChatDuJeu
{
    /// <summary>Ce qui est arrivé à une ligne de chat.</summary>
    public static class EtatMessage
    {
        public const string Envoye = "envoye";
        public const string Masque = "masque";
        public const string Lien = "lien";
        public const string Mot = "mot";
        public const string Flood = "flood";
        public const string Muet = "muet";
        public const string Gele = "gele";
        public const string Absent = "absent";
    }

    /// <summary>Une ligne du journal du chat.</summary>
    /// <param name="Texte">Ce que le joueur a tapé, tel quel.</param>
    /// <param name="Envoye">Ce qui est parti (masqué par le filtre), vide si rien n'est parti.</param>
    /// <param name="Cible">Pour un message privé : le personnage visé.</param>
    public sealed record LigneChat(long N, string Quand, long Compte, long Personnage, string Nom, int Canal, string Texte,
                                   string Envoye, long Cible, string CibleNom, long Carte, string Etat);

    /// <summary>Ce qu'on cherche. Tout champ vide ne filtre pas.</summary>
    /// <param name="Prives">Vrai : seulement les messages privés ; faux : seulement les canaux (jamais les deux d'un coup).</param>
    /// <param name="Nom">Un bout du nom du personnage qui parle (ou, pour les privés, de l'un des deux).</param>
    public sealed record FiltreLignesChat(bool Prives = false, int? Canal = null, long Compte = 0, string Nom = "", string Texte = "",
                                          string Etat = "", string Depuis = "", string Jusqua = "", long Avant = 0, int Combien = 100);

    /// <summary>
    /// <c>bases\chat.db</c> : tout le chat [C8, S2.9], canaux et messages privés, avec ce qui a été bloqué.
    /// À part du journal d'activité, que le droit « Lire les journaux » ouvre : les messages privés ne
    /// se lisent qu'avec « Lire les MP », chaque lecture notée au journal du staff. Le jeu dépose, un
    /// seul fil écrit : une ligne de chat n'attend jamais le disque.
    /// </summary>
    public sealed class MagasinChat : IDisposable
    {
        private readonly string _chaine;
        private readonly BlockingCollection<LigneChat> _file = new(new ConcurrentQueue<LigneChat>());
        private readonly Thread? _fil;
        private readonly object _verrou = new();

        public string Chemin { get; }

        /// <param name="direct">Vrai : chaque ligne s'écrit tout de suite (tests).</param>
        public MagasinChat(string chemin, bool direct = false)
        {
            Chemin = chemin;
            string? dossier = Path.GetDirectoryName(chemin);
            if (!string.IsNullOrEmpty(dossier)) Directory.CreateDirectory(dossier);
            _chaine = new SqliteConnectionStringBuilder { DataSource = chemin, Pooling = false }.ToString();
            Preparer();
            if (direct) return;
            _fil = new Thread(Boucle) { IsBackground = true, Name = "Journal du chat" };
            _fil.Start();
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_chaine);
            c.Open();
            return c;
        }

        private void Preparer()
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText =
                "PRAGMA journal_mode = WAL;" +
                "CREATE TABLE IF NOT EXISTS Messages (" +
                "  N INTEGER PRIMARY KEY AUTOINCREMENT," +
                "  Quand TEXT NOT NULL," +
                "  Compte INTEGER NOT NULL DEFAULT 0," +
                "  Personnage INTEGER NOT NULL DEFAULT 0," +
                "  Nom TEXT NOT NULL DEFAULT ''," +
                "  Canal INTEGER NOT NULL DEFAULT 0," +
                "  Texte TEXT NOT NULL DEFAULT ''," +
                "  Envoye TEXT NOT NULL DEFAULT ''," +
                "  Cible INTEGER NOT NULL DEFAULT 0," +
                "  CibleNom TEXT NOT NULL DEFAULT ''," +
                "  Carte INTEGER NOT NULL DEFAULT 0," +
                "  Etat TEXT NOT NULL DEFAULT 'envoye');" +
                "CREATE INDEX IF NOT EXISTS idx_messages_quand ON Messages (Quand);" +
                "CREATE INDEX IF NOT EXISTS idx_messages_compte ON Messages (Compte, N);" +
                "CREATE INDEX IF NOT EXISTS idx_messages_canal ON Messages (Canal, N);" +
                "CREATE INDEX IF NOT EXISTS idx_messages_cible ON Messages (Cible, N);";
            cmd.ExecuteNonQuery();
        }

        /// <summary>Dépose une ligne. Ne lance jamais et n'attend pas.</summary>
        public void Deposer(LigneChat ligne)
        {
            if (_fil == null)
            {
                lock (_verrou) Ecrire(new[] { ligne });
                return;
            }
            try { _file.Add(ligne); }
            catch (InvalidOperationException) { /* fermé : le serveur s'arrête */ }
        }

        private void Boucle()
        {
            var paquet = new List<LigneChat>(200);
            foreach (var ligne in _file.GetConsumingEnumerable())
            {
                paquet.Add(ligne);
                while (paquet.Count < 200 && _file.TryTake(out var suivante)) paquet.Add(suivante);
                try
                {
                    lock (_verrou) Ecrire(paquet);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Chat] {paquet.Count} ligne(s) du journal du chat non écrites : {ex.Message}");
                }
                paquet.Clear();
            }
        }

        private void Ecrire(IEnumerable<LigneChat> lignes)
        {
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = @"INSERT INTO Messages (Quand, Compte, Personnage, Nom, Canal, Texte, Envoye, Cible, CibleNom, Carte, Etat)
                                VALUES ($q, $c, $p, $n, $ca, $t, $e, $ci, $cn, $m, $et);";
            var q = cmd.Parameters.Add("$q", SqliteType.Text);
            var co = cmd.Parameters.Add("$c", SqliteType.Integer);
            var p = cmd.Parameters.Add("$p", SqliteType.Integer);
            var n = cmd.Parameters.Add("$n", SqliteType.Text);
            var ca = cmd.Parameters.Add("$ca", SqliteType.Integer);
            var te = cmd.Parameters.Add("$t", SqliteType.Text);
            var en = cmd.Parameters.Add("$e", SqliteType.Text);
            var ci = cmd.Parameters.Add("$ci", SqliteType.Integer);
            var cn = cmd.Parameters.Add("$cn", SqliteType.Text);
            var m = cmd.Parameters.Add("$m", SqliteType.Integer);
            var et = cmd.Parameters.Add("$et", SqliteType.Text);
            foreach (var l in lignes)
            {
                q.Value = l.Quand; co.Value = l.Compte; p.Value = l.Personnage; n.Value = l.Nom ?? "";
                ca.Value = l.Canal; te.Value = l.Texte ?? ""; en.Value = l.Envoye ?? ""; ci.Value = l.Cible;
                cn.Value = l.CibleNom ?? ""; m.Value = l.Carte; et.Value = l.Etat ?? EtatMessage.Envoye;
                cmd.ExecuteNonQuery();
            }
            t.Commit();
        }

        /// <summary>Attend que la file soit écrite (arrêt du serveur, tests), au plus <paramref name="delai"/>.</summary>
        public void Vider(TimeSpan delai)
        {
            var fin = DateTime.UtcNow + delai;
            while (_file.Count > 0 && DateTime.UtcNow < fin) Thread.Sleep(20);
            lock (_verrou) { }
        }

        // ─── Lire ───────────────────────────────────────────────────────────────────────────

        public List<LigneChat> Chercher(FiltreLignesChat f)
        {
            var conditions = new List<string> { f.Prives ? "Canal = $prive" : "Canal <> $prive" };
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.Parameters.AddWithValue("$prive", CanauxChat.Prive);
            if (f.Canal.HasValue && !f.Prives) { conditions.Add("Canal = $canal"); cmd.Parameters.AddWithValue("$canal", f.Canal.Value); }
            if (f.Compte > 0)
            {
                conditions.Add(f.Prives ? "(Compte = $compte OR Cible IN (SELECT DISTINCT Personnage FROM Messages WHERE Compte = $compte))" : "Compte = $compte");
                cmd.Parameters.AddWithValue("$compte", f.Compte);
            }
            if (!string.IsNullOrWhiteSpace(f.Nom))
            {
                conditions.Add(f.Prives ? "(Nom LIKE $nom ESCAPE '\\' OR CibleNom LIKE $nom ESCAPE '\\')" : "Nom LIKE $nom ESCAPE '\\'");
                cmd.Parameters.AddWithValue("$nom", "%" + Echapper(f.Nom.Trim()) + "%");
            }
            if (!string.IsNullOrWhiteSpace(f.Texte))
            {
                conditions.Add("Texte LIKE $texte ESCAPE '\\'");
                cmd.Parameters.AddWithValue("$texte", "%" + Echapper(f.Texte.Trim()) + "%");
            }
            if (!string.IsNullOrWhiteSpace(f.Etat)) { conditions.Add("Etat = $etat"); cmd.Parameters.AddWithValue("$etat", f.Etat.Trim()); }
            if (!string.IsNullOrWhiteSpace(f.Depuis)) { conditions.Add("Quand >= $depuis"); cmd.Parameters.AddWithValue("$depuis", f.Depuis.Trim()); }
            if (!string.IsNullOrWhiteSpace(f.Jusqua)) { conditions.Add("Quand <= $jusqua"); cmd.Parameters.AddWithValue("$jusqua", Fin(f.Jusqua.Trim())); }
            if (f.Avant > 0) { conditions.Add("N < $avant"); cmd.Parameters.AddWithValue("$avant", f.Avant); }

            cmd.CommandText = "SELECT N, Quand, Compte, Personnage, Nom, Canal, Texte, Envoye, Cible, CibleNom, Carte, Etat FROM Messages WHERE " +
                              string.Join(" AND ", conditions) + " ORDER BY N DESC LIMIT $combien;";
            cmd.Parameters.AddWithValue("$combien", Math.Clamp(f.Combien, 1, 500));

            var lignes = new List<LigneChat>();
            using var l = cmd.ExecuteReader();
            while (l.Read())
                lignes.Add(new LigneChat(l.GetInt64(0), l.GetString(1), l.GetInt64(2), l.GetInt64(3), l.GetString(4), l.GetInt32(5),
                    l.GetString(6), l.GetString(7), l.GetInt64(8), l.GetString(9), l.GetInt64(10), l.GetString(11)));
            return lignes;
        }

        /// <summary>Combien de lignes, par état, depuis une date (le résumé du panel).</summary>
        public Dictionary<string, long> CompterEtats(string depuis)
        {
            var r = new Dictionary<string, long>(StringComparer.Ordinal);
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Etat, COUNT(*) FROM Messages WHERE Quand >= $d GROUP BY Etat;";
            cmd.Parameters.AddWithValue("$d", depuis);
            using var l = cmd.ExecuteReader();
            while (l.Read()) r[l.GetString(0)] = l.GetInt64(1);
            return r;
        }

        public long Compter()
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM Messages;";
            return (long)cmd.ExecuteScalar()!;
        }

        /// <summary>« 2026-11-04 » jusqu'à la fin de ce jour ; une heure précise telle quelle.</summary>
        private static string Fin(string jusqua) => jusqua.Length == 10 ? jusqua + "T23:59:59.999Z" : jusqua;

        private static string Echapper(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

        /// <summary>L'heure telle qu'elle s'écrit dans la base (UTC, triable).</summary>
        public static string Date(DateTime d) => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        public void Dispose()
        {
            _file.CompleteAdding();
            _fil?.Join(TimeSpan.FromSeconds(3));
        }
    }
}
