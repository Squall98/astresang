using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Comptes.Appareils
{
    /// <summary>Ce que la base garde du matériel d'un appareil de confiance (colonnes DL-09 de <c>AppareilsConfiance</c>).</summary>
    public sealed record MaterielGarde(long Id, long Compte, string Empreinte, string Nom, string[] Elements, string Code, string Systeme,
                                       bool MachineVirtuelle, string IndiceVm, DateTime DernierVu);

    /// <summary>
    /// Les colonnes ajoutées par DL-09 à la table <c>AppareilsConfiance</c> de DP-07 (ajout seul, jamais rien d'enlevé) :
    /// <c>CarteMere</c>, <c>Processeur</c>, <c>Disque</c>, <c>Installation</c> (chaque élément re-chiffré par le serveur,
    /// HMAC avec la clé des comptes : la base ne dit rien du matériel), <c>CodeAppareil</c> (le code que le joueur donne
    /// au staff pour un foyer), <c>Systeme</c>, <c>MachineVirtuelle</c>, <c>IndiceVm</c>, <c>MaterielVuLe</c>.
    /// </summary>
    public sealed class MagasinAppareils
    {
        private static readonly ConcurrentDictionary<string, bool> Migrees = new(StringComparer.Ordinal);

        internal static readonly string[] Colonnes = { "CarteMere", "Processeur", "Disque", "Installation" };

        private readonly string _conexion;

        public MagasinAppareils(string conexion)
        {
            _conexion = conexion;
            if (!Migrees.ContainsKey(conexion))
            {
                using var c = Ouvrir();
                if (Migrer(c)) Migrees[conexion] = true;
            }
        }

        public string Conexion => _conexion;

        /// <summary>Ajoute les colonnes et leurs index s'ils manquent (sans rien toucher d'autre). Rejouable. Faux : pas de table.</summary>
        public static bool Migrer(SqliteConnection c)
        {
            var existantes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var q = c.CreateCommand())
            {
                q.CommandText = "PRAGMA table_info(AppareilsConfiance);";
                using var r = q.ExecuteReader();
                while (r.Read()) existantes.Add(r.GetString(1));
            }
            if (existantes.Count == 0) return false; // la table de DP-07 n'existe pas encore : rien à faire ici
            var ajouts = new List<string>();
            foreach (string col in Colonnes) if (!existantes.Contains(col)) ajouts.Add($"ALTER TABLE AppareilsConfiance ADD COLUMN {col} TEXT NOT NULL DEFAULT '';");
            if (!existantes.Contains("CodeAppareil")) ajouts.Add("ALTER TABLE AppareilsConfiance ADD COLUMN CodeAppareil TEXT NOT NULL DEFAULT '';");
            if (!existantes.Contains("Systeme")) ajouts.Add("ALTER TABLE AppareilsConfiance ADD COLUMN Systeme TEXT NOT NULL DEFAULT '';");
            if (!existantes.Contains("MachineVirtuelle")) ajouts.Add("ALTER TABLE AppareilsConfiance ADD COLUMN MachineVirtuelle INTEGER NOT NULL DEFAULT 0;");
            if (!existantes.Contains("IndiceVm")) ajouts.Add("ALTER TABLE AppareilsConfiance ADD COLUMN IndiceVm TEXT NOT NULL DEFAULT '';");
            if (!existantes.Contains("MaterielVuLe")) ajouts.Add("ALTER TABLE AppareilsConfiance ADD COLUMN MaterielVuLe TEXT NOT NULL DEFAULT '';");
            foreach (string col in Colonnes) ajouts.Add($"CREATE INDEX IF NOT EXISTS AppareilsPar{col} ON AppareilsConfiance ({col});");
            ajouts.Add("CREATE INDEX IF NOT EXISTS AppareilsParCode ON AppareilsConfiance (CodeAppareil);");
            using var t = c.BeginTransaction();
            foreach (string sql in ajouts)
            {
                using var q = c.CreateCommand();
                q.Transaction = t;
                q.CommandText = sql;
                q.ExecuteNonQuery();
            }
            t.Commit();
            return true;
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_conexion);
            c.Open();
            return c;
        }

        private static string D(DateTime d) => Admin.Restrictions.Date(d);
        private static DateTime L(string s) => string.IsNullOrEmpty(s) ? DateTime.MinValue : Admin.Restrictions.LireDate(s);

        private const string Champs = "Id, Compte, Empreinte, Nom, CarteMere, Processeur, Disque, Installation, CodeAppareil, Systeme, MachineVirtuelle, IndiceVm, DernierVu";

        private static MaterielGarde LireLigne(SqliteDataReader r) => new(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3),
            new[] { r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7) }, r.GetString(8), r.GetString(9), r.GetInt64(10) != 0,
            r.GetString(11), L(r.GetString(12)));

        /// <summary>
        /// L'appareil de confiance (tous comptes confondus) qui a le plus d'éléments en commun avec <paramref name="elements"/>
        /// (déjà chiffrés par le serveur), au moins <paramref name="seuil"/> ; à égalité, le plus récemment vu. Null sinon.
        /// </summary>
        public (MaterielGarde Ligne, int Communs)? Meilleur(string[] elements, int seuil)
        {
            if (elements.Length != Colonnes.Length) return null;
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            var ou = new List<string>();
            var score = new List<string>();
            for (int i = 0; i < Colonnes.Length; i++)
            {
                if (elements[i].Length == 0) continue;
                q.Parameters.AddWithValue("$e" + i, elements[i]);
                ou.Add($"{Colonnes[i]} = $e{i}");
                score.Add($"({Colonnes[i]} = $e{i})");
            }
            if (ou.Count < seuil || ou.Count == 0) return null;
            q.CommandText = $@"SELECT {Champs}, ({string.Join(" + ", score)}) AS n FROM AppareilsConfiance
                               WHERE {string.Join(" OR ", ou)} ORDER BY n DESC, DernierVu DESC LIMIT 1;";
            using var r = q.ExecuteReader();
            if (!r.Read()) return null;
            int n = (int)r.GetInt64(13);
            return n >= seuil ? (LireLigne(r), n) : null;
        }

        /// <summary>La ligne de ce compte pour cette empreinte, ou null.</summary>
        public MaterielGarde? Ligne(long compte, string empreinte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Champs} FROM AppareilsConfiance WHERE Compte = $c AND Empreinte = $e;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$e", empreinte);
            using var r = q.ExecuteReader();
            return r.Read() ? LireLigne(r) : null;
        }

        /// <summary>Tous les appareils de ce compte, le plus récent d'abord (la fiche du compte, DP-11/DP-26).</summary>
        public List<MaterielGarde> DuCompte(long compte)
        {
            var l = new List<MaterielGarde>();
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Champs} FROM AppareilsConfiance WHERE Compte = $c ORDER BY DernierVu DESC;";
            q.Parameters.AddWithValue("$c", compte);
            using var r = q.ExecuteReader();
            while (r.Read()) l.Add(LireLigne(r));
            return l;
        }

        /// <summary>Les appareils qui portent ce code d'appareil (le staff qui déclare un foyer), le plus récent d'abord.</summary>
        public List<MaterielGarde> ParCode(string code)
        {
            string propre = (code ?? "").Trim().ToUpperInvariant();
            if (propre.Length == 0) return new List<MaterielGarde>();
            using var c = Ouvrir();
            return ParCode(c, null, propre);
        }

        internal static List<MaterielGarde> ParCode(SqliteTransaction transaction, string code)
            => ParCode(transaction.Connection!, transaction, code);

        private static List<MaterielGarde> ParCode(SqliteConnection c, SqliteTransaction? transaction, string code)
        {
            var l = new List<MaterielGarde>();
            using var q = c.CreateCommand();
            q.Transaction = transaction;
            q.CommandText = $"SELECT {Champs} FROM AppareilsConfiance WHERE CodeAppareil = $k ORDER BY DernierVu DESC;";
            q.Parameters.AddWithValue("$k", code);
            using var r = q.ExecuteReader();
            while (r.Read()) l.Add(LireLigne(r));
            return l;
        }

        /// <summary>Pose le matériel sur la ligne (compte, empreinte) que <c>FaireConfiance</c> vient d'écrire.</summary>
        public bool Poser(long compte, string empreinte, string[] elements, string code, string systeme, bool vm, string indiceVm, DateTime quand)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = @"UPDATE AppareilsConfiance SET CarteMere = $a, Processeur = $b, Disque = $d, Installation = $i, CodeAppareil = $k,
                              Systeme = $s, MachineVirtuelle = $v, IndiceVm = $x, MaterielVuLe = $q WHERE Compte = $c AND Empreinte = $e;";
            u.Parameters.AddWithValue("$a", elements[0]);
            u.Parameters.AddWithValue("$b", elements[1]);
            u.Parameters.AddWithValue("$d", elements[2]);
            u.Parameters.AddWithValue("$i", elements[3]);
            u.Parameters.AddWithValue("$k", code);
            u.Parameters.AddWithValue("$s", systeme);
            u.Parameters.AddWithValue("$v", vm ? 1 : 0);
            u.Parameters.AddWithValue("$x", indiceVm);
            u.Parameters.AddWithValue("$q", D(quand));
            u.Parameters.AddWithValue("$c", compte);
            u.Parameters.AddWithValue("$e", empreinte);
            return u.ExecuteNonQuery() > 0;
        }

        /// <summary>Combien de PC différents ce compte a utilisés depuis <paramref name="depuis"/>.</summary>
        public int PcDuCompteDepuis(long compte, DateTime depuis)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT COUNT(DISTINCT Empreinte) FROM AppareilsConfiance WHERE Compte = $c AND DernierVu >= $d;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$d", D(depuis));
            return (int)(long)(q.ExecuteScalar() ?? 0L);
        }

        /// <summary>Les comptes passés sur ce PC depuis <paramref name="depuis"/>.</summary>
        public List<long> ComptesDuPcDepuis(string empreinte, DateTime depuis)
        {
            var l = new List<long>();
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT DISTINCT Compte FROM AppareilsConfiance WHERE Empreinte = $e AND DernierVu >= $d ORDER BY Compte;";
            q.Parameters.AddWithValue("$e", empreinte);
            q.Parameters.AddWithValue("$d", D(depuis));
            using var r = q.ExecuteReader();
            while (r.Read()) l.Add(r.GetInt64(0));
            return l;
        }

        /// <summary>Combien d'appareils ce compte a en tout.</summary>
        public int NombreDuCompte(long compte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT COUNT(*) FROM AppareilsConfiance WHERE Compte = $c;";
            q.Parameters.AddWithValue("$c", compte);
            return (int)(long)(q.ExecuteScalar() ?? 0L);
        }
    }
}
