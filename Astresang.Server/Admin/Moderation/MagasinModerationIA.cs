using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.ModerationIA
{
    /// <summary>Un message que le serveur donne à l'IA : une ligne douteuse du chat, un message privé signalé, un message de Discord.</summary>
    public sealed record MessageIA(long Id, string Quand, string Source, string Ref, long Compte, long Personnage, string Nom,
                                   string DiscordId, string Salon, string MessageDiscord, int Canal, bool Prive, bool Signale,
                                   string Texte, string EtatFiltre, string Langue, string Etat);

    /// <summary>Ce que l'IA a décidé d'un message, ce que le serveur a appliqué, et ce qu'en a dit le staff.</summary>
    public sealed record DecisionIA(long Id, string Quand, long Message, string Source, long Compte, string DiscordId, string Nom,
                                    string Texte, bool Prive, int Niveau, string Categorie, double Confiance, string Actions, int Minutes,
                                    string Motif, string Modele, string Statut, string Raison, string Appliquees, string Verdict,
                                    string VerdictPar, string VerdictLe, string Note, string LeveeLe, string LeveePar);

    /// <summary>Un geste à faire sur Discord par le bot (supprimer un message, exclure, lever une exclusion).</summary>
    public sealed record TacheDiscordIA(long Id, long Decision, string Genre, string DiscordId, string Salon, string MessageDiscord,
                                        int Minutes, string Motif, string Etat, int Essais, string Message);

    public static class EtatFileIA
    {
        public const string Attente = "attente";
        public const string Donne = "donne";
        public const string Decide = "decide";
    }

    public static class GenreTacheIA
    {
        public const string Supprimer = "supprimer";
        public const string Exclure = "exclure";
        public const string Lever = "lever";
    }

    /// <summary>
    /// <c>bases\moderation_ia.db</c> (à côté de <c>chat.db</c>, pour la même raison : elle garde des textes de messages privés
    /// signalés) : la file des messages donnés à l'IA, ses décisions, les gestes Discord, et où en est la lecture du chat.
    /// Rien ne s'efface : une décision levée ou jugée garde sa ligne.
    /// </summary>
    public sealed class MagasinModerationIA
    {
        private readonly string _chaine;
        private readonly object _verrou = new();

        public string Chemin { get; }

        public MagasinModerationIA(string chemin)
        {
            Chemin = chemin;
            string? dossier = Path.GetDirectoryName(chemin);
            if (!string.IsNullOrEmpty(dossier)) Directory.CreateDirectory(dossier);
            _chaine = new SqliteConnectionStringBuilder { DataSource = chemin, Pooling = false }.ToString();
            Preparer();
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
            cmd.CommandText = @"PRAGMA journal_mode = WAL;
CREATE TABLE IF NOT EXISTS FileIA (
  Id INTEGER PRIMARY KEY AUTOINCREMENT, Quand TEXT NOT NULL, Source TEXT NOT NULL, Ref TEXT NOT NULL DEFAULT '',
  Compte INTEGER NOT NULL DEFAULT 0, Personnage INTEGER NOT NULL DEFAULT 0, Nom TEXT NOT NULL DEFAULT '',
  DiscordId TEXT NOT NULL DEFAULT '', Salon TEXT NOT NULL DEFAULT '', MessageDiscord TEXT NOT NULL DEFAULT '',
  Canal INTEGER NOT NULL DEFAULT 0, Prive INTEGER NOT NULL DEFAULT 0, Signale INTEGER NOT NULL DEFAULT 0,
  Texte TEXT NOT NULL DEFAULT '', EtatFiltre TEXT NOT NULL DEFAULT '', Langue TEXT NOT NULL DEFAULT 'fr',
  Etat TEXT NOT NULL DEFAULT 'attente', DonneLe TEXT);
CREATE UNIQUE INDEX IF NOT EXISTS idx_file_ref ON FileIA (Ref) WHERE Ref <> '';
CREATE INDEX IF NOT EXISTS idx_file_etat ON FileIA (Etat, Id);
CREATE TABLE IF NOT EXISTS DecisionsIA (
  Id INTEGER PRIMARY KEY AUTOINCREMENT, Quand TEXT NOT NULL, Message INTEGER NOT NULL, Source TEXT NOT NULL,
  Compte INTEGER NOT NULL DEFAULT 0, DiscordId TEXT NOT NULL DEFAULT '', Nom TEXT NOT NULL DEFAULT '', Texte TEXT NOT NULL DEFAULT '',
  Prive INTEGER NOT NULL DEFAULT 0, Niveau INTEGER NOT NULL DEFAULT 0, Categorie TEXT NOT NULL DEFAULT 'aucune',
  Confiance REAL NOT NULL DEFAULT 0, Actions TEXT NOT NULL DEFAULT '', Minutes INTEGER NOT NULL DEFAULT 0,
  Motif TEXT NOT NULL DEFAULT '', Modele TEXT NOT NULL DEFAULT '', Statut TEXT NOT NULL DEFAULT '', Raison TEXT NOT NULL DEFAULT '',
  Appliquees TEXT NOT NULL DEFAULT '', Verdict TEXT NOT NULL DEFAULT '', VerdictPar TEXT NOT NULL DEFAULT '', VerdictLe TEXT NOT NULL DEFAULT '',
  Note TEXT NOT NULL DEFAULT '', LeveeLe TEXT NOT NULL DEFAULT '', LeveePar TEXT NOT NULL DEFAULT '');
CREATE UNIQUE INDEX IF NOT EXISTS idx_decisions_message ON DecisionsIA (Message);
CREATE INDEX IF NOT EXISTS idx_decisions_compte ON DecisionsIA (Compte, Id);
CREATE TABLE IF NOT EXISTS TachesDiscordIA (
  Id INTEGER PRIMARY KEY AUTOINCREMENT, Decision INTEGER NOT NULL, Genre TEXT NOT NULL, DiscordId TEXT NOT NULL,
  Salon TEXT NOT NULL DEFAULT '', MessageDiscord TEXT NOT NULL DEFAULT '', Minutes INTEGER NOT NULL DEFAULT 0,
  Motif TEXT NOT NULL DEFAULT '', Etat TEXT NOT NULL DEFAULT 'attente', Essais INTEGER NOT NULL DEFAULT 0, Message TEXT NOT NULL DEFAULT '',
  Quand TEXT NOT NULL, FaiteLe TEXT NOT NULL DEFAULT '');
CREATE INDEX IF NOT EXISTS idx_taches_etat ON TachesDiscordIA (Etat, Id);
CREATE TABLE IF NOT EXISTS CurseursIA (Nom TEXT PRIMARY KEY, Valeur INTEGER NOT NULL DEFAULT 0);";
            cmd.ExecuteNonQuery();
        }

        public static string Date(DateTime d) => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        // ─── La file ────────────────────────────────────────────────────────────────────────

        /// <summary>Ajoute un message à la file ; 0 s'il y est déjà (même référence : « chat:N », « discord:… »).</summary>
        public long Ajouter(MessageIA m, DateTime quand)
        {
            lock (_verrou)
            {
                using var c = Ouvrir();
                using var cmd = c.CreateCommand();
                cmd.CommandText = @"INSERT OR IGNORE INTO FileIA (Quand, Source, Ref, Compte, Personnage, Nom, DiscordId, Salon, MessageDiscord, Canal,
                                    Prive, Signale, Texte, EtatFiltre, Langue, Etat)
                                    VALUES ($q, $s, $r, $c, $p, $n, $d, $sa, $md, $ca, $pr, $si, $t, $e, $l, 'attente');
                                    SELECT CASE WHEN changes() = 0 THEN 0 ELSE last_insert_rowid() END;";
                cmd.Parameters.AddWithValue("$q", Date(quand));
                cmd.Parameters.AddWithValue("$s", m.Source);
                cmd.Parameters.AddWithValue("$r", m.Ref ?? "");
                cmd.Parameters.AddWithValue("$c", m.Compte);
                cmd.Parameters.AddWithValue("$p", m.Personnage);
                cmd.Parameters.AddWithValue("$n", m.Nom ?? "");
                cmd.Parameters.AddWithValue("$d", m.DiscordId ?? "");
                cmd.Parameters.AddWithValue("$sa", m.Salon ?? "");
                cmd.Parameters.AddWithValue("$md", m.MessageDiscord ?? "");
                cmd.Parameters.AddWithValue("$ca", m.Canal);
                cmd.Parameters.AddWithValue("$pr", m.Prive ? 1 : 0);
                cmd.Parameters.AddWithValue("$si", m.Signale ? 1 : 0);
                cmd.Parameters.AddWithValue("$t", m.Texte ?? "");
                cmd.Parameters.AddWithValue("$e", m.EtatFiltre ?? "");
                cmd.Parameters.AddWithValue("$l", string.IsNullOrWhiteSpace(m.Langue) ? "fr" : m.Langue);
                return (long)cmd.ExecuteScalar()!;
            }
        }

        /// <summary>Les messages à donner à l'IA : en attente, ou donnés il y a trop longtemps sans réponse. Ils passent « donnés ».</summary>
        public List<MessageIA> Donner(int combien, DateTime maintenant, TimeSpan redonner)
        {
            lock (_verrou)
            {
                using var c = Ouvrir();
                using var t = c.BeginTransaction();
                var lus = new List<MessageIA>();
                using (var q = c.CreateCommand())
                {
                    q.Transaction = t;
                    q.CommandText = Colonnes + " WHERE Etat = 'attente' OR (Etat = 'donne' AND DonneLe < $avant) ORDER BY Id LIMIT $n;";
                    q.Parameters.AddWithValue("$avant", Date(maintenant - redonner));
                    q.Parameters.AddWithValue("$n", Math.Clamp(combien, 1, 500));
                    using var l = q.ExecuteReader();
                    while (l.Read()) lus.Add(LireMessage(l));
                }
                using (var u = c.CreateCommand())
                {
                    u.Transaction = t;
                    u.CommandText = "UPDATE FileIA SET Etat = 'donne', DonneLe = $m WHERE Id = $i;";
                    var i = u.Parameters.Add("$i", SqliteType.Integer);
                    u.Parameters.AddWithValue("$m", Date(maintenant));
                    foreach (var m in lus) { i.Value = m.Id; u.ExecuteNonQuery(); }
                }
                t.Commit();
                return lus;
            }
        }

        private const string Colonnes = @"SELECT Id, Quand, Source, Ref, Compte, Personnage, Nom, DiscordId, Salon, MessageDiscord, Canal, Prive, Signale,
                                          Texte, EtatFiltre, Langue, Etat FROM FileIA";

        private static MessageIA LireMessage(SqliteDataReader l) => new(l.GetInt64(0), l.GetString(1), l.GetString(2), l.GetString(3),
            l.GetInt64(4), l.GetInt64(5), l.GetString(6), l.GetString(7), l.GetString(8), l.GetString(9), l.GetInt32(10), l.GetInt64(11) != 0,
            l.GetInt64(12) != 0, l.GetString(13), l.GetString(14), l.GetString(15), l.GetString(16));

        public MessageIA? Message(long id)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = Colonnes + " WHERE Id = $i;";
            q.Parameters.AddWithValue("$i", id);
            using var l = q.ExecuteReader();
            return l.Read() ? LireMessage(l) : null;
        }

        public int Compter(string etat)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT COUNT(*) FROM FileIA WHERE Etat = $e;";
            q.Parameters.AddWithValue("$e", etat);
            return (int)(long)q.ExecuteScalar()!;
        }

        // ─── Les décisions ──────────────────────────────────────────────────────────────────

        /// <summary>Enregistre une décision et marque son message « décidé ». 0 si ce message en a déjà une.</summary>
        public long AjouterDecision(DecisionIA d)
        {
            lock (_verrou)
            {
                using var c = Ouvrir();
                using var t = c.BeginTransaction();
                using var cmd = c.CreateCommand();
                cmd.Transaction = t;
                cmd.CommandText = @"INSERT OR IGNORE INTO DecisionsIA (Quand, Message, Source, Compte, DiscordId, Nom, Texte, Prive, Niveau, Categorie,
                                    Confiance, Actions, Minutes, Motif, Modele, Statut, Raison)
                                    VALUES ($q, $m, $s, $c, $d, $n, $t, $p, $ni, $ca, $co, $a, $mi, $mo, $md, $st, $r);
                                    SELECT CASE WHEN changes() = 0 THEN 0 ELSE last_insert_rowid() END;";
                cmd.Parameters.AddWithValue("$q", d.Quand);
                cmd.Parameters.AddWithValue("$m", d.Message);
                cmd.Parameters.AddWithValue("$s", d.Source);
                cmd.Parameters.AddWithValue("$c", d.Compte);
                cmd.Parameters.AddWithValue("$d", d.DiscordId ?? "");
                cmd.Parameters.AddWithValue("$n", d.Nom ?? "");
                cmd.Parameters.AddWithValue("$t", d.Texte ?? "");
                cmd.Parameters.AddWithValue("$p", d.Prive ? 1 : 0);
                cmd.Parameters.AddWithValue("$ni", d.Niveau);
                cmd.Parameters.AddWithValue("$ca", d.Categorie ?? "");
                cmd.Parameters.AddWithValue("$co", d.Confiance);
                cmd.Parameters.AddWithValue("$a", d.Actions ?? "");
                cmd.Parameters.AddWithValue("$mi", d.Minutes);
                cmd.Parameters.AddWithValue("$mo", d.Motif ?? "");
                cmd.Parameters.AddWithValue("$md", d.Modele ?? "");
                cmd.Parameters.AddWithValue("$st", d.Statut ?? "");
                cmd.Parameters.AddWithValue("$r", d.Raison ?? "");
                long id = (long)cmd.ExecuteScalar()!;
                if (id > 0)
                {
                    using var u = c.CreateCommand();
                    u.Transaction = t;
                    u.CommandText = "UPDATE FileIA SET Etat = 'decide' WHERE Id = $i;";
                    u.Parameters.AddWithValue("$i", d.Message);
                    u.ExecuteNonQuery();
                }
                t.Commit();
                return id;
            }
        }

        private const string ColonnesDecision = @"SELECT Id, Quand, Message, Source, Compte, DiscordId, Nom, Texte, Prive, Niveau, Categorie, Confiance,
                                                  Actions, Minutes, Motif, Modele, Statut, Raison, Appliquees, Verdict, VerdictPar, VerdictLe, Note,
                                                  LeveeLe, LeveePar FROM DecisionsIA";

        private static DecisionIA LireDecision(SqliteDataReader l) => new(l.GetInt64(0), l.GetString(1), l.GetInt64(2), l.GetString(3),
            l.GetInt64(4), l.GetString(5), l.GetString(6), l.GetString(7), l.GetInt64(8) != 0, l.GetInt32(9), l.GetString(10), l.GetDouble(11),
            l.GetString(12), l.GetInt32(13), l.GetString(14), l.GetString(15), l.GetString(16), l.GetString(17), l.GetString(18),
            l.GetString(19), l.GetString(20), l.GetString(21), l.GetString(22), l.GetString(23), l.GetString(24));

        public DecisionIA? Decision(long id)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = ColonnesDecision + " WHERE Id = $i;";
            q.Parameters.AddWithValue("$i", id);
            using var l = q.ExecuteReader();
            return l.Read() ? LireDecision(l) : null;
        }

        internal List<DecisionIA> NonLevees(long compte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = ColonnesDecision + " WHERE Compte = $c AND Statut = 'decide' AND LeveeLe = '' ORDER BY Id;";
            q.Parameters.AddWithValue("$c", compte);
            using var lecteur = q.ExecuteReader();
            var resultats = new List<DecisionIA>();
            while (lecteur.Read()) resultats.Add(LireDecision(lecteur));
            return resultats;
        }

        /// <summary>Les dernières décisions. <paramref name="quoi"/> : « » (toutes), « actions » (niveau 1 à 3 appliqué),
        /// « a_valider » (niveau 2 ou 3 pas encore levé ni jugé), « a_juger » (sans verdict), « incertaines ».</summary>
        public List<DecisionIA> Decisions(string quoi = "", long compte = 0, long avant = 0, int combien = 100)
        {
            var conditions = new List<string>();
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            switch (quoi)
            {
                case "actions": conditions.Add("Statut = 'decide' AND Niveau > 0"); break;
                case "a_valider": conditions.Add("Statut = 'decide' AND Niveau >= 2 AND LeveeLe = '' AND Verdict = ''"); break;
                case "a_juger": conditions.Add("Statut = 'decide' AND Niveau > 0 AND Verdict = ''"); break;
                case "incertaines": conditions.Add("Statut = 'incertain'"); break;
            }
            if (compte > 0) { conditions.Add("Compte = $c"); q.Parameters.AddWithValue("$c", compte); }
            if (avant > 0) { conditions.Add("Id < $a"); q.Parameters.AddWithValue("$a", avant); }
            q.CommandText = ColonnesDecision + (conditions.Count > 0 ? " WHERE " + string.Join(" AND ", conditions) : "") + " ORDER BY Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$n", Math.Clamp(combien, 1, 500));
            var r = new List<DecisionIA>();
            using var l = q.ExecuteReader();
            while (l.Read()) r.Add(LireDecision(l));
            return r;
        }

        public Dictionary<string, long> Resume()
        {
            var r = new Dictionary<string, long>(StringComparer.Ordinal);
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT
                (SELECT COUNT(*) FROM DecisionsIA),
                (SELECT COUNT(*) FROM DecisionsIA WHERE Statut = 'decide' AND Niveau = 1),
                (SELECT COUNT(*) FROM DecisionsIA WHERE Statut = 'decide' AND Niveau = 2),
                (SELECT COUNT(*) FROM DecisionsIA WHERE Statut = 'decide' AND Niveau = 3),
                (SELECT COUNT(*) FROM DecisionsIA WHERE Statut = 'decide' AND Niveau >= 2 AND LeveeLe = '' AND Verdict = ''),
                (SELECT COUNT(*) FROM DecisionsIA WHERE Verdict = 'raison'),
                (SELECT COUNT(*) FROM DecisionsIA WHERE Verdict = 'erreur'),
                (SELECT COUNT(*) FROM DecisionsIA WHERE Statut = 'incertain'),
                (SELECT COUNT(*) FROM FileIA WHERE Etat <> 'decide');";
            using var l = q.ExecuteReader();
            if (l.Read())
            {
                string[] noms = { "decisions", "niveau1", "niveau2", "niveau3", "aValider", "raison", "erreur", "incertaines", "enFile" };
                for (int i = 0; i < noms.Length; i++) r[noms[i]] = l.GetInt64(i);
            }
            return r;
        }

        public void Appliquees(long id, string appliquees)
        {
            lock (_verrou)
            {
                using var c = Ouvrir();
                using var u = c.CreateCommand();
                u.CommandText = "UPDATE DecisionsIA SET Appliquees = $a WHERE Id = $i;";
                u.Parameters.AddWithValue("$a", appliquees ?? "");
                u.Parameters.AddWithValue("$i", id);
                u.ExecuteNonQuery();
            }
        }

        /// <summary>Le verdict du staff (« raison » ou « erreur ») ; faux si déjà jugée.</summary>
        public bool Juger(long id, string verdict, string par, string note, DateTime quand)
        {
            lock (_verrou)
            {
                using var c = Ouvrir();
                using var u = c.CreateCommand();
                u.CommandText = "UPDATE DecisionsIA SET Verdict = $v, VerdictPar = $p, VerdictLe = $q, Note = $n WHERE Id = $i AND Verdict = '';";
                u.Parameters.AddWithValue("$v", verdict);
                u.Parameters.AddWithValue("$p", par ?? "");
                u.Parameters.AddWithValue("$q", Date(quand));
                u.Parameters.AddWithValue("$n", note ?? "");
                u.Parameters.AddWithValue("$i", id);
                return u.ExecuteNonQuery() > 0;
            }
        }

        /// <summary>Marque la décision levée ; faux si elle l'était déjà.</summary>
        public bool Lever(long id, string par, DateTime quand)
        {
            lock (_verrou)
            {
                using var c = Ouvrir();
                using var u = c.CreateCommand();
                u.CommandText = "UPDATE DecisionsIA SET LeveeLe = $q, LeveePar = $p WHERE Id = $i AND LeveeLe = '';";
                u.Parameters.AddWithValue("$q", Date(quand));
                u.Parameters.AddWithValue("$p", par ?? "");
                u.Parameters.AddWithValue("$i", id);
                return u.ExecuteNonQuery() > 0;
            }
        }

        // ─── Les gestes Discord ─────────────────────────────────────────────────────────────

        public long AjouterTache(TacheDiscordIA t, DateTime quand)
        {
            lock (_verrou)
            {
                using var c = Ouvrir();
                using var cmd = c.CreateCommand();
                cmd.CommandText = @"INSERT INTO TachesDiscordIA (Decision, Genre, DiscordId, Salon, MessageDiscord, Minutes, Motif, Etat, Quand)
                                    VALUES ($d, $g, $di, $s, $m, $mi, $mo, 'attente', $q); SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("$d", t.Decision);
                cmd.Parameters.AddWithValue("$g", t.Genre);
                cmd.Parameters.AddWithValue("$di", t.DiscordId);
                cmd.Parameters.AddWithValue("$s", t.Salon ?? "");
                cmd.Parameters.AddWithValue("$m", t.MessageDiscord ?? "");
                cmd.Parameters.AddWithValue("$mi", t.Minutes);
                cmd.Parameters.AddWithValue("$mo", t.Motif ?? "");
                cmd.Parameters.AddWithValue("$q", Date(quand));
                return (long)cmd.ExecuteScalar()!;
            }
        }

        private const string ColonnesTache = "SELECT Id, Decision, Genre, DiscordId, Salon, MessageDiscord, Minutes, Motif, Etat, Essais, Message FROM TachesDiscordIA";

        private static TacheDiscordIA LireTache(SqliteDataReader l) => new(l.GetInt64(0), l.GetInt64(1), l.GetString(2), l.GetString(3),
            l.GetString(4), l.GetString(5), l.GetInt32(6), l.GetString(7), l.GetString(8), l.GetInt32(9), l.GetString(10));

        public List<TacheDiscordIA> TachesAFaire(int combien, int essaisMax)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = ColonnesTache + " WHERE Etat = 'attente' AND Essais < $e ORDER BY Id LIMIT $n;";
            q.Parameters.AddWithValue("$e", essaisMax);
            q.Parameters.AddWithValue("$n", Math.Clamp(combien, 1, 200));
            var r = new List<TacheDiscordIA>();
            using var l = q.ExecuteReader();
            while (l.Read()) r.Add(LireTache(l));
            return r;
        }

        public List<TacheDiscordIA> TachesDe(long decision)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = ColonnesTache + " WHERE Decision = $d ORDER BY Id;";
            q.Parameters.AddWithValue("$d", decision);
            var r = new List<TacheDiscordIA>();
            using var l = q.ExecuteReader();
            while (l.Read()) r.Add(LireTache(l));
            return r;
        }

        public TacheDiscordIA? Tache(long id)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = ColonnesTache + " WHERE Id = $i;";
            q.Parameters.AddWithValue("$i", id);
            using var l = q.ExecuteReader();
            return l.Read() ? LireTache(l) : null;
        }

        /// <summary>Ce que le bot a fait d'une tâche : faite, ou un essai raté de plus (« echec » au dernier).</summary>
        public bool Rapporter(long id, bool ok, string message, int essaisMax, DateTime quand)
        {
            lock (_verrou)
            {
                using var c = Ouvrir();
                using var u = c.CreateCommand();
                u.CommandText = ok
                    ? "UPDATE TachesDiscordIA SET Etat = 'faite', Message = $m, FaiteLe = $q WHERE Id = $i AND Etat = 'attente';"
                    : "UPDATE TachesDiscordIA SET Essais = Essais + 1, Message = $m, Etat = CASE WHEN Essais + 1 >= $e THEN 'echec' ELSE 'attente' END WHERE Id = $i AND Etat = 'attente';";
                u.Parameters.AddWithValue("$m", message ?? "");
                u.Parameters.AddWithValue("$q", Date(quand));
                u.Parameters.AddWithValue("$e", essaisMax);
                u.Parameters.AddWithValue("$i", id);
                return u.ExecuteNonQuery() > 0;
            }
        }

        // ─── Où en est la lecture du chat et des signalements ───────────────────────────────

        public long Curseur(string nom)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Valeur FROM CurseursIA WHERE Nom = $n;";
            q.Parameters.AddWithValue("$n", nom);
            return q.ExecuteScalar() is long v ? v : -1;
        }

        public void Curseur(string nom, long valeur)
        {
            lock (_verrou)
            {
                using var c = Ouvrir();
                using var u = c.CreateCommand();
                u.CommandText = "INSERT INTO CurseursIA (Nom, Valeur) VALUES ($n, $v) ON CONFLICT(Nom) DO UPDATE SET Valeur = $v;";
                u.Parameters.AddWithValue("$n", nom);
                u.Parameters.AddWithValue("$v", valeur);
                u.ExecuteNonQuery();
            }
        }
    }
}
