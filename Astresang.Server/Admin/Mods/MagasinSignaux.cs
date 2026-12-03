using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.ModsDuJeu
{
    /// <summary>Les sortes de signaux que le launcher envoie (étape DP-30, cahier 11.7).</summary>
    public static class TypeSignal
    {
        /// <summary>Un mod hors de la liste autorisée : le jeu ne s'est pas lancé, note sur la fiche [S8.22].</summary>
        public const string ModInconnu = "mod_inconnu";
        /// <summary>Un programme greffé sur le jeu (injection) : discret, badge « suspect » [B6, S8.13].</summary>
        public const string OutilDetecte = "outil_detecte";
        /// <summary>Un fichier de la liste des interdits dans le dossier du jeu : discret, badge « suspect » [B6].</summary>
        public const string FichierInterdit = "fichier_interdit";
        /// <summary>Un fichier du jeu modifié, réparé par le launcher : discret, badge « suspect » [S8.13] (DL-12).</summary>
        public const string FichierModifie = "fichier_modifie";

        public static readonly string[] Tous = { ModInconnu, OutilDetecte, FichierInterdit, FichierModifie };

        /// <summary>Les sortes qui posent le badge « suspect » (le mod inconnu, lui, n'est qu'une note : le jeu est refusé).</summary>
        public static readonly string[] Badge = { OutilDetecte, FichierInterdit, FichierModifie };

        public static bool Connu(string type) => Array.IndexOf(Tous, type) >= 0;
        public static bool PoseBadge(string type) => Array.IndexOf(Badge, type) >= 0;
    }

    /// <summary>Ce qu'est devenu un signal : reçu, puis classé par le staff (le badge tombe quand tout est classé).</summary>
    public static class EtatSignal
    {
        public const string Nouveau = "nouveau";
        public const string Classe = "classe";
    }

    /// <summary>Un signal reçu du launcher.</summary>
    public sealed record SignalControle(long Id, DateTime Quand, long Compte, string Type, string Fichier, string Empreinte,
                                        string Ip, string Etat, string ClassePar, DateTime? ClasseLe);

    /// <summary>
    /// Les signaux du contrôle du jeu (étape DP-30), dans <c>auth.db</c> (table <c>SignauxControle</c>) : un par
    /// fichier signalé. Le badge « suspect » d'un compte = au moins un signal d'une sorte « badge » encore à classer.
    /// </summary>
    public sealed class MagasinSignaux
    {
        private static readonly ConcurrentDictionary<string, bool> Prets = new();
        private readonly string _conexion;

        public MagasinSignaux(string conexion)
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

        private static string D(DateTime d) => Restrictions.Date(d);
        private static DateTime L(string s) => Restrictions.LireDate(s);

        private void Preparer()
        {
            if (Prets.ContainsKey(_conexion)) return;
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"
                CREATE TABLE IF NOT EXISTS SignauxControle (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Quand TEXT NOT NULL,
                    Compte INTEGER NOT NULL,
                    Type TEXT NOT NULL,
                    Fichier TEXT NOT NULL DEFAULT '',
                    Empreinte TEXT NOT NULL DEFAULT '',
                    Ip TEXT NOT NULL DEFAULT '',
                    Etat TEXT NOT NULL DEFAULT 'nouveau',
                    ClassePar TEXT NOT NULL DEFAULT '',
                    ClasseLe TEXT);
                CREATE INDEX IF NOT EXISTS SignauxParCompte ON SignauxControle (Compte, Id);
                CREATE INDEX IF NOT EXISTS SignauxParEtat ON SignauxControle (Etat, Id);";
            q.ExecuteNonQuery();
            Prets[_conexion] = true;
        }

        private static SignalControle Lire(SqliteDataReader r) => new(
            r.GetInt64(0), L(r.GetString(1)), r.GetInt64(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
            r.GetString(7), r.GetString(8), r.IsDBNull(9) ? null : L(r.GetString(9)));

        private const string Colonnes = "Id, Quand, Compte, Type, Fichier, Empreinte, Ip, Etat, ClassePar, ClasseLe";

        public SignalControle Ajouter(DateTime quand, long compte, string type, string fichier, string empreinte, string ip)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "INSERT INTO SignauxControle (Quand, Compte, Type, Fichier, Empreinte, Ip) VALUES ($q, $c, $t, $f, $e, $i); SELECT last_insert_rowid();";
            q.Parameters.AddWithValue("$q", D(quand));
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$t", type);
            q.Parameters.AddWithValue("$f", fichier);
            q.Parameters.AddWithValue("$e", empreinte);
            q.Parameters.AddWithValue("$i", ip);
            long id = (long)q.ExecuteScalar()!;
            return new SignalControle(id, quand, compte, type, fichier, empreinte, ip, EtatSignal.Nouveau, "", null);
        }

        /// <summary>Le même signal (compte, sorte, fichier) déjà noté depuis <paramref name="depuis"/> ?</summary>
        public bool DejaVu(long compte, string type, string fichier, DateTime depuis)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT 1 FROM SignauxControle WHERE Compte = $c AND Type = $t AND Fichier = $f AND Quand >= $d LIMIT 1";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$t", type);
            q.Parameters.AddWithValue("$f", fichier);
            q.Parameters.AddWithValue("$d", D(depuis));
            return q.ExecuteScalar() != null;
        }

        /// <summary>Combien de signaux ce compte a envoyés depuis <paramref name="depuis"/>.</summary>
        public int Compter(long compte, DateTime depuis)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT COUNT(*) FROM SignauxControle WHERE Compte = $c AND Quand >= $d";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$d", D(depuis));
            return Convert.ToInt32(q.ExecuteScalar());
        }

        /// <summary>Les signaux, du plus récent au plus ancien, filtrés par compte, sorte et état (vide : tous).</summary>
        public List<SignalControle> Liste(long compte = 0, string type = "", string etat = "", int combien = 100, long avant = 0)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $@"SELECT {Colonnes} FROM SignauxControle
                WHERE ($c = 0 OR Compte = $c) AND ($t = '' OR Type = $t) AND ($e = '' OR Etat = $e) AND ($a = 0 OR Id < $a)
                ORDER BY Id DESC LIMIT $n";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$t", type ?? "");
            q.Parameters.AddWithValue("$e", etat ?? "");
            q.Parameters.AddWithValue("$a", avant);
            q.Parameters.AddWithValue("$n", Math.Clamp(combien, 1, 500));
            var r = new List<SignalControle>();
            using var l = q.ExecuteReader();
            while (l.Read()) r.Add(Lire(l));
            return r;
        }

        public SignalControle? Un(long id)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Colonnes} FROM SignauxControle WHERE Id = $i";
            q.Parameters.AddWithValue("$i", id);
            using var l = q.ExecuteReader();
            return l.Read() ? Lire(l) : null;
        }

        /// <summary>Les comptes qui ont le badge « suspect » : un signal d'une sorte « badge » encore à classer.</summary>
        public List<(long Compte, int Signaux, DateTime Dernier)> Badges()
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $@"SELECT Compte, COUNT(*), MAX(Quand) FROM SignauxControle
                WHERE Etat = 'nouveau' AND Type IN ({string.Join(",", Array.ConvertAll(TypeSignal.Badge, t => "'" + t + "'"))})
                GROUP BY Compte ORDER BY MAX(Quand) DESC";
            var r = new List<(long, int, DateTime)>();
            using var l = q.ExecuteReader();
            while (l.Read()) r.Add((l.GetInt64(0), l.GetInt32(1), L(l.GetString(2))));
            return r;
        }

        public bool ABadge(long compte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $@"SELECT 1 FROM SignauxControle WHERE Compte = $c AND Etat = 'nouveau'
                AND Type IN ({string.Join(",", Array.ConvertAll(TypeSignal.Badge, t => "'" + t + "'"))}) LIMIT 1";
            q.Parameters.AddWithValue("$c", compte);
            return q.ExecuteScalar() != null;
        }

        public int CompterEtat(string etat)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT COUNT(*) FROM SignauxControle WHERE Etat = $e";
            q.Parameters.AddWithValue("$e", etat);
            return Convert.ToInt32(q.ExecuteScalar());
        }

        /// <summary>Classe un signal (le staff l'a vu) ; faux s'il n'existe pas ou l'était déjà.</summary>
        public bool Classer(long id, string par, DateTime quand)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "UPDATE SignauxControle SET Etat = 'classe', ClassePar = $p, ClasseLe = $q WHERE Id = $i AND Etat = 'nouveau'";
            q.Parameters.AddWithValue("$p", par);
            q.Parameters.AddWithValue("$q", D(quand));
            q.Parameters.AddWithValue("$i", id);
            return q.ExecuteNonQuery() == 1;
        }
    }
}
