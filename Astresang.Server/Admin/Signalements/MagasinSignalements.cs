using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.SignalementsDuJeu
{
    /// <summary>Ce qu'est devenu un signalement : reçu, puis jugé par le staff.</summary>
    public static class EtatSignalement
    {
        public const string Nouveau = "nouveau";
        public const string Fonde = "fonde";
        public const string NonFonde = "non_fonde";
        /// <summary>Faux exprès (vengeance, harcèlement par signalements) : pèse deux fois sur la fiabilité de son auteur.</summary>
        public const string Abusif = "abusif";

        public static readonly string[] Decisions = { Fonde, NonFonde, Abusif };

        /// <summary>Le nom lisible (<c>datos	extes_signalements.json</c>, clés <c>etat.*</c>).</summary>
        public static string Nom(string etat)
            => TextesSignalements.Get("fr", TextesSignalements.NomEtat(etat is Fonde or NonFonde or Abusif ? etat : Nouveau));
    }

    /// <summary>D'où vient le signalement : le jeu, le site, Discord (même formulaire, même table [7.4]).</summary>
    public static class SourceSignalement
    {
        public const string Jeu = "jeu";
        public const string Site = "site";
        public const string Discord = "discord";
    }

    /// <summary>
    /// Où le joueur a cliqué : c'est ce qui pré-classe le signalement, il ne choisit pas de catégorie [S5.68].
    /// <c>commande</c> : la commande <c>.signaler</c> ; les autres viendront avec les boutons du mod (DL-05).
    /// </summary>
    public static class LieuSignalement
    {
        public const string Commande = "commande";
        public const string Combat = "combat";
        public const string Chat = "chat";
        public const string Monde = "monde";
        public const string Autre = "autre";

        public static readonly string[] Tous = { Commande, Combat, Chat, Monde, Autre };

        /// <summary>Le nom lisible (<c>datos	extes_signalements.json</c>, clés <c>lieu.*</c>).</summary>
        public static string Nom(string lieu)
            => TextesSignalements.Get("fr", TextesSignalements.NomLieu(Array.IndexOf(Tous, lieu) >= 0 ? lieu : Autre));
    }

    /// <summary>Une ligne du chat jointe au signalement, copiée au moment où il part : elle ne bouge plus ensuite.</summary>
    public sealed record MessageJoint(long N, string Quand, long Compte, string Nom, int Canal, string Texte, string CibleNom, string Etat)
    {
        public bool Prive => Canal == ChatDuJeu.CanauxChat.Prive;
    }

    /// <summary>Un signalement : qui, contre qui, pourquoi, d'où, et ce que le staff en a dit.</summary>
    public sealed record Signalement(long Id, DateTime Quand, string Source, string Lieu, long CompteAuteur, long PersonnageAuteur, string NomAuteur,
                                     long CompteCible, long PersonnageCible, string NomCible, string Raison, long Carte, long Combat,
                                     string Etat, string Note, string TraitePar, long TraiteParCompte, DateTime? TraiteLe, long Sanction)
    {
        public bool Traite => Etat != EtatSignalement.Nouveau;
    }

    /// <summary>Le bilan d'un compte : combien de signalements jugés, et lesquels.</summary>
    public sealed record BilanSignalements(int Fondes, int NonFondes, int Abusifs, int EnAttente)
    {
        public int Juges => Fondes + NonFondes + Abusifs;
    }

    /// <summary>
    /// Les signalements des joueurs (étape DP-22, cahier 5.7) dans <c>auth.db</c>, à côté des sanctions : deux tables,
    /// le signalement et les messages du chat copiés avec lui. Rien n'est effacé : un signalement jugé garde sa ligne.
    /// </summary>
    public sealed class MagasinSignalements
    {
        private readonly string _conexion;

        public MagasinSignalements(string conexion)
        {
            _conexion = conexion;
            Preparer();
        }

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
                CREATE TABLE IF NOT EXISTS Signalements (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Quand TEXT NOT NULL,
                    Source TEXT NOT NULL DEFAULT 'jeu',
                    Lieu TEXT NOT NULL DEFAULT 'commande',
                    CompteAuteur INTEGER NOT NULL,
                    PersonnageAuteur INTEGER NOT NULL DEFAULT 0,
                    NomAuteur TEXT NOT NULL DEFAULT '',
                    CompteCible INTEGER NOT NULL,
                    PersonnageCible INTEGER NOT NULL DEFAULT 0,
                    NomCible TEXT NOT NULL DEFAULT '',
                    Raison TEXT NOT NULL DEFAULT '',
                    Carte INTEGER NOT NULL DEFAULT 0,
                    Combat INTEGER NOT NULL DEFAULT 0,
                    Etat TEXT NOT NULL DEFAULT 'nouveau',
                    Note TEXT NOT NULL DEFAULT '',
                    TraitePar TEXT NOT NULL DEFAULT '',
                    TraiteParCompte INTEGER NOT NULL DEFAULT 0,
                    TraiteLe TEXT,
                    Sanction INTEGER NOT NULL DEFAULT 0);
                CREATE INDEX IF NOT EXISTS idx_signalements_auteur ON Signalements (CompteAuteur, Quand);
                CREATE INDEX IF NOT EXISTS idx_signalements_cible ON Signalements (CompteCible, Quand);
                CREATE INDEX IF NOT EXISTS idx_signalements_etat ON Signalements (Etat, Id);
                CREATE TABLE IF NOT EXISTS SignalementsMessages (
                    Signalement INTEGER NOT NULL,
                    N INTEGER NOT NULL DEFAULT 0,
                    Quand TEXT NOT NULL DEFAULT '',
                    Compte INTEGER NOT NULL DEFAULT 0,
                    Nom TEXT NOT NULL DEFAULT '',
                    Canal INTEGER NOT NULL DEFAULT 0,
                    Texte TEXT NOT NULL DEFAULT '',
                    CibleNom TEXT NOT NULL DEFAULT '',
                    Etat TEXT NOT NULL DEFAULT '');
                CREATE INDEX IF NOT EXISTS idx_signalements_messages ON SignalementsMessages (Signalement);";
            t.ExecuteNonQuery();
        }

        public static string Date(DateTime d) => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        private static DateTime LireDate(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

        /// <summary>Enregistre un signalement et ses messages, en une écriture. Rend son numéro.</summary>
        public long Ajouter(Signalement s, IReadOnlyList<MessageJoint> messages)
        {
            using var c = Ouvrir();
            using var tr = c.BeginTransaction();
            long id;
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tr;
                cmd.CommandText = @"INSERT INTO Signalements (Quand, Source, Lieu, CompteAuteur, PersonnageAuteur, NomAuteur, CompteCible, PersonnageCible,
                                        NomCible, Raison, Carte, Combat, Etat)
                                    VALUES ($q, $s, $l, $ca, $pa, $na, $cc, $pc, $nc, $r, $carte, $combat, 'nouveau');
                                    SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("$q", Date(s.Quand));
                cmd.Parameters.AddWithValue("$s", s.Source);
                cmd.Parameters.AddWithValue("$l", s.Lieu);
                cmd.Parameters.AddWithValue("$ca", s.CompteAuteur);
                cmd.Parameters.AddWithValue("$pa", s.PersonnageAuteur);
                cmd.Parameters.AddWithValue("$na", s.NomAuteur ?? "");
                cmd.Parameters.AddWithValue("$cc", s.CompteCible);
                cmd.Parameters.AddWithValue("$pc", s.PersonnageCible);
                cmd.Parameters.AddWithValue("$nc", s.NomCible ?? "");
                cmd.Parameters.AddWithValue("$r", s.Raison ?? "");
                cmd.Parameters.AddWithValue("$carte", s.Carte);
                cmd.Parameters.AddWithValue("$combat", s.Combat);
                id = (long)cmd.ExecuteScalar()!;
            }
            using (var m = c.CreateCommand())
            {
                m.Transaction = tr;
                m.CommandText = @"INSERT INTO SignalementsMessages (Signalement, N, Quand, Compte, Nom, Canal, Texte, CibleNom, Etat)
                                  VALUES ($s, $n, $q, $c, $nom, $canal, $t, $cn, $e);";
                var ps = m.Parameters.Add("$s", SqliteType.Integer);
                var pn = m.Parameters.Add("$n", SqliteType.Integer);
                var pq = m.Parameters.Add("$q", SqliteType.Text);
                var pc = m.Parameters.Add("$c", SqliteType.Integer);
                var pnom = m.Parameters.Add("$nom", SqliteType.Text);
                var pcanal = m.Parameters.Add("$canal", SqliteType.Integer);
                var pt = m.Parameters.Add("$t", SqliteType.Text);
                var pcn = m.Parameters.Add("$cn", SqliteType.Text);
                var pe = m.Parameters.Add("$e", SqliteType.Text);
                foreach (var l in messages)
                {
                    ps.Value = id; pn.Value = l.N; pq.Value = l.Quand ?? ""; pc.Value = l.Compte; pnom.Value = l.Nom ?? "";
                    pcanal.Value = l.Canal; pt.Value = l.Texte ?? ""; pcn.Value = l.CibleNom ?? ""; pe.Value = l.Etat ?? "";
                    m.ExecuteNonQuery();
                }
            }
            tr.Commit();
            return id;
        }

        private const string Colonnes = "Id, Quand, Source, Lieu, CompteAuteur, PersonnageAuteur, NomAuteur, CompteCible, PersonnageCible, NomCible, " +
                                        "Raison, Carte, Combat, Etat, Note, TraitePar, TraiteParCompte, TraiteLe, Sanction";

        private static Signalement LireLigne(SqliteDataReader r) => new(
            r.GetInt64(0), LireDate(r.GetString(1)), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetInt64(5), r.GetString(6),
            r.GetInt64(7), r.GetInt64(8), r.GetString(9), r.GetString(10), r.GetInt64(11), r.GetInt64(12), r.GetString(13),
            r.GetString(14), r.GetString(15), r.GetInt64(16), r.IsDBNull(17) ? null : LireDate(r.GetString(17)), r.GetInt64(18));

        private List<Signalement> Chercher(string ou, Action<SqliteCommand> parametres, int combien)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT {Colonnes} FROM Signalements {ou} ORDER BY Id DESC LIMIT $combien;";
            parametres(cmd);
            cmd.Parameters.AddWithValue("$combien", Math.Clamp(combien, 1, 1000));
            var liste = new List<Signalement>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) liste.Add(LireLigne(r));
            return liste;
        }

        public Signalement? Lire(long id) => Chercher("WHERE Id = $id", c => c.Parameters.AddWithValue("$id", id), 1).FirstOrDefault();

        /// <summary>Les derniers, tous comptes ; <paramref name="etat"/> vide : tous les états.</summary>
        public List<Signalement> Derniers(int combien, string etat = "")
            => string.IsNullOrWhiteSpace(etat)
                ? Chercher("", _ => { }, combien)
                : Chercher("WHERE Etat = $etat", c => c.Parameters.AddWithValue("$etat", etat), combien);

        /// <summary>Ceux qu'un compte a envoyés.</summary>
        public List<Signalement> DeLAuteur(long compte, int combien = 100)
            => Chercher("WHERE CompteAuteur = $c", c => c.Parameters.AddWithValue("$c", compte), combien);

        /// <summary>Ceux qui visent un compte.</summary>
        public List<Signalement> ContreLeCompte(long compte, int combien = 100)
            => Chercher("WHERE CompteCible = $c", c => c.Parameters.AddWithValue("$c", compte), combien);

        /// <summary>Combien un compte en a envoyé depuis cette heure (la limite par jour).</summary>
        public int EnvoyesDepuis(long compte, DateTime depuis)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM Signalements WHERE CompteAuteur = $c AND Quand >= $d;";
            cmd.Parameters.AddWithValue("$c", compte);
            cmd.Parameters.AddWithValue("$d", Date(depuis));
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        /// <summary>Un signalement encore à traiter du même auteur contre le même compte, depuis cette heure.</summary>
        public Signalement? Ouvert(long auteur, long cible, DateTime depuis)
            => Chercher("WHERE CompteAuteur = $a AND CompteCible = $c AND Etat = 'nouveau' AND Quand >= $d", cmd =>
            {
                cmd.Parameters.AddWithValue("$a", auteur);
                cmd.Parameters.AddWithValue("$c", cible);
                cmd.Parameters.AddWithValue("$d", Date(depuis));
            }, 1).FirstOrDefault();

        /// <summary>Les signalements jugés d'un compte, comme auteur (<paramref name="commeAuteur"/>) ou comme cible.</summary>
        public BilanSignalements Bilan(long compte, bool commeAuteur)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT Etat, COUNT(*) FROM Signalements WHERE {(commeAuteur ? "CompteAuteur" : "CompteCible")} = $c GROUP BY Etat;";
            cmd.Parameters.AddWithValue("$c", compte);
            int f = 0, n = 0, a = 0, e = 0;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                int nb = r.GetInt32(1);
                switch (r.GetString(0))
                {
                    case EtatSignalement.Fonde: f += nb; break;
                    case EtatSignalement.NonFonde: n += nb; break;
                    case EtatSignalement.Abusif: a += nb; break;
                    default: e += nb; break;
                }
            }
            return new BilanSignalements(f, n, a, e);
        }

        /// <summary>Combien de comptes différents ont signalé ce compte depuis cette heure.</summary>
        public int SignaleursDistincts(long cible, DateTime depuis)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(DISTINCT CompteAuteur) FROM Signalements WHERE CompteCible = $c AND Quand >= $d AND Etat <> 'abusif';";
            cmd.Parameters.AddWithValue("$c", cible);
            cmd.Parameters.AddWithValue("$d", Date(depuis));
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        public List<MessageJoint> Messages(long signalement)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT N, Quand, Compte, Nom, Canal, Texte, CibleNom, Etat FROM SignalementsMessages WHERE Signalement = $s ORDER BY Quand, N;";
            cmd.Parameters.AddWithValue("$s", signalement);
            var liste = new List<MessageJoint>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                liste.Add(new MessageJoint(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetString(3), r.GetInt32(4), r.GetString(5), r.GetString(6), r.GetString(7)));
            return liste;
        }

        public int CompterMessages(long signalement)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM SignalementsMessages WHERE Signalement = $s;";
            cmd.Parameters.AddWithValue("$s", signalement);
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        /// <summary>Le jugement du staff, une seule fois : faux si le signalement est déjà jugé (deux membres en même temps).</summary>
        public bool Juger(long id, string etat, string note, string par, long parCompte, DateTime quand, long sanction)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = @"UPDATE Signalements SET Etat = $e, Note = $n, TraitePar = $p, TraiteParCompte = $pc, TraiteLe = $q, Sanction = $s
                                WHERE Id = $id AND Etat = 'nouveau';";
            cmd.Parameters.AddWithValue("$e", etat);
            cmd.Parameters.AddWithValue("$n", note ?? "");
            cmd.Parameters.AddWithValue("$p", par ?? "");
            cmd.Parameters.AddWithValue("$pc", parCompte);
            cmd.Parameters.AddWithValue("$q", Date(quand));
            cmd.Parameters.AddWithValue("$s", sanction);
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() == 1;
        }

        /// <summary>Relie après coup la sanction posée pour ce signalement (posée après le jugement).</summary>
        public void RelierSanction(long id, long sanction)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE Signalements SET Sanction = $s WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$s", sanction);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        public long Compter(string etat = "")
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = string.IsNullOrEmpty(etat) ? "SELECT COUNT(*) FROM Signalements;" : "SELECT COUNT(*) FROM Signalements WHERE Etat = $e;";
            if (!string.IsNullOrEmpty(etat)) cmd.Parameters.AddWithValue("$e", etat);
            return (long)cmd.ExecuteScalar()!;
        }
    }
}
