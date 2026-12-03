using Astresang.Core.Securite;
using System;
using System.Collections.Generic;
using Astresang.Server.Admin;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Comptes
{
    public static class EtatCompte
    {
        public const string AVerifier = "a_verifier";
        public const string Actif = "actif";
        public const string Verrouille = "verrouille";
    }

    public static class EspaceSession
    {
        public const string Site = "site";
        public const string Panel = "panel";

        /// <summary>Le launcher (DP-15) : un jeton de 30 jours lié au PC, jamais le mot de passe [S8.18, B2].</summary>
        public const string Launcher = "launcher";
    }

    /// <summary>Un compte tel que la base le connaît. Le hachage et le secret 2FA ne sortent jamais d'ici par l'API.</summary>
    public sealed record CompteLu
    {
        public long Id { get; init; }
        public string Login { get; init; } = "";
        public string Pseudo { get; init; } = "";
        public int Role { get; init; }
        public string MotDePasse { get; init; } = "";
        public string? Email { get; init; }
        public string? EmailCanonique { get; init; }
        public string? EmailVerifieLe { get; init; }
        public string? EmailEnAttente { get; init; }
        public string Etat { get; init; } = EtatCompte.Actif;
        public string EtatMotif { get; init; } = "";
        public string? TotpChiffre { get; init; }
        public string? TotpEnAttente { get; init; }
        public long? TotpDernierPas { get; init; }
        public string? RecupEmpreinte { get; init; }
        public bool Multicompte { get; init; }
        public bool Vpn { get; init; }
        public bool CodeChaqueIp { get; init; }
        public bool IndiceIpMobile { get; init; }
        public bool CompteTest { get; init; }
        public bool ExceptionEmail { get; init; }
        public long? CompteJoueur { get; init; }
        public long? Foyer { get; init; }
        public string? CreeLe { get; init; }
        public string? DerniereConnexion { get; init; }
        public bool DeuxFa => !string.IsNullOrEmpty(TotpChiffre);
    }

    public sealed record SessionLue(long Id, long Compte, string Espace, string NomAppareil, string Ip, string Pays, string Ville,
                                    DateTime CreeLe, DateTime VuLe, DateTime ExpireLe, int GlisseMinutes, string Appareil = "");

    public sealed record AppareilLu(long Id, string Nom, DateTime PremierVu, DateTime DernierVu);

    public sealed record ConnexionLue(long Id, DateTime Quand, string Espace, bool Reussie, string Motif, string NomAppareil,
                                      string Ip, string Pays, string Ville, string Operateur);

    public sealed record EvenementLu(long Id, DateTime Quand, string Evenement, string Details);

    public sealed record EmailLu(long Id, long Compte, DateTime Quand, string Genre, string Destinataire, string Sujet, string Texte);

    public sealed record DefiLu(string Empreinte, long Compte, string Genre, string But, string CodeEmpreinte, DateTime CreeLe, DateTime ExpireLe,
                                int Essais, string Espace, string Appareil, string NomAppareil, bool Reste, string Ip, string Pays,
                                string Ville, string Operateur, bool AppareilNouveau);

    /// <summary>Tout le SQL des comptes, dans <c>auth.db</c> : le service décide, ici on lit et on écrit.</summary>
    public sealed class MagasinComptes
    {
        private const string ChampsCompte =
            "Id, Login, Nickname, Role, Password, Email, EmailCanonique, EmailVerifieLe, EmailEnAttente, Etat, EtatMotif, " +
            "TotpChiffre, TotpEnAttente, TotpDernierPas, RecupEmpreinte, MulticompteAutorise, VpnAutorise, CodeChaqueIp, " +
            "IndiceIpMobile, CompteTest, ExceptionEmail, CompteJoueur, Foyer, CreeLe, DerniereConnexion";

        /// <summary>Les seules colonnes que <see cref="Mettre"/> a le droit d'écrire.</summary>
        private static readonly HashSet<string> Modifiables = new(StringComparer.Ordinal)
        {
            "Password", "Nickname", "Role", "Email", "EmailCanonique", "EmailRessemblance", "EmailVerifieLe", "EmailEnAttente",
            "ExceptionEmail", "Etat", "EtatMotif", "EtatDepuis", "TotpChiffre", "TotpEnAttente", "TotpDernierPas", "TotpActiveLe",
            "RecupEmpreinte", "MulticompteAutorise", "VpnAutorise", "CodeChaqueIp", "IndiceIpMobile", "CompteTest", "CompteJoueur",
            "Foyer", "DerniereConnexion", "MotDePasseChangeLe", "EmailChangeLe", "ToutDeconnecteLe", "GameToken", "LauncherToken", "RoleStaff",
        };

        private readonly string _conexion;

        public MagasinComptes(string conexion) => _conexion = conexion;

        public string Conexion => _conexion;

        internal SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_conexion);
            c.Open();
            return c;
        }

        private static string D(DateTime d) => Restrictions.Date(d);
        private static DateTime L(string s) => Restrictions.LireDate(s);

        // ─── Les comptes ────────────────────────────────────────────────────────────────────

        private static CompteLu LireCompte(SqliteDataReader r) => new()
        {
            Id = r.GetInt64(0),
            Login = r.GetString(1),
            Pseudo = r.GetString(2),
            Role = r.GetInt32(3),
            MotDePasse = r.IsDBNull(4) ? "" : r.GetString(4),
            Email = r.IsDBNull(5) ? null : r.GetString(5),
            EmailCanonique = r.IsDBNull(6) ? null : r.GetString(6),
            EmailVerifieLe = r.IsDBNull(7) ? null : r.GetString(7),
            EmailEnAttente = r.IsDBNull(8) ? null : r.GetString(8),
            Etat = r.GetString(9),
            EtatMotif = r.GetString(10),
            TotpChiffre = r.IsDBNull(11) ? null : r.GetString(11),
            TotpEnAttente = r.IsDBNull(12) ? null : r.GetString(12),
            TotpDernierPas = r.IsDBNull(13) ? null : r.GetInt64(13),
            RecupEmpreinte = r.IsDBNull(14) ? null : r.GetString(14),
            Multicompte = r.GetInt64(15) != 0,
            Vpn = r.GetInt64(16) != 0,
            CodeChaqueIp = r.GetInt64(17) != 0,
            IndiceIpMobile = r.GetInt64(18) != 0,
            CompteTest = r.GetInt64(19) != 0,
            ExceptionEmail = r.GetInt64(20) != 0,
            CompteJoueur = r.IsDBNull(21) ? null : r.GetInt64(21),
            Foyer = r.IsDBNull(22) ? null : r.GetInt64(22),
            CreeLe = r.IsDBNull(23) ? null : r.GetString(23),
            DerniereConnexion = r.IsDBNull(24) ? null : r.GetString(24),
        };

        private CompteLu? UnCompte(string ou, string nom, object valeur)
        {
            using var c = Ouvrir();
            return UnCompte(c, null, ou, nom, valeur);
        }

        private static CompteLu? UnCompte(SqliteConnection c, SqliteTransaction? transaction, string ou, string nom, object valeur)
        {
            using var q = c.CreateCommand();
            q.Transaction = transaction;
            q.CommandText = $"SELECT {ChampsCompte} FROM Accounts WHERE {ou} ORDER BY ExceptionEmail, Id LIMIT 1;";
            q.Parameters.AddWithValue(nom, valeur);
            using var r = q.ExecuteReader();
            return r.Read() ? LireCompte(r) : null;
        }

        public CompteLu? ParId(long id) => UnCompte("Id = $v", "$v", id);
        internal static CompteLu? ParId(SqliteTransaction transaction, long id)
            => UnCompte(transaction.Connection!, transaction, "Id = $v", "$v", id);
        public CompteLu? ParLogin(string login) => UnCompte("LOWER(Login) = $v", "$v", login.ToLowerInvariant());
        public CompteLu? ParEmail(string canonique) => UnCompte("EmailCanonique = $v", "$v", canonique);

        /// <summary>Une adresse déjà prise. Un compte « exception » ne la bloque pas pour les autres [RF.12].</summary>
        public bool EmailPris(string canonique, long sauf = 0)
            => Compter("SELECT COUNT(*) FROM Accounts WHERE EmailCanonique = $v AND ExceptionEmail = 0 AND Id <> $s;", canonique, sauf) > 0;

        public bool PseudoPris(string canon, long sauf = 0)
            => Compter("SELECT COUNT(*) FROM Accounts WHERE PseudoCanon = $v AND Id <> $s;", canon, sauf) > 0;

        private long Compter(string sql, string valeur, long sauf)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = sql;
            q.Parameters.AddWithValue("$v", valeur);
            q.Parameters.AddWithValue("$s", sauf);
            return (long)(q.ExecuteScalar() ?? 0L);
        }

        /// <summary>Crée un compte. Null si le nom, le pseudo ou l'adresse viennent d'être pris (les index uniques tranchent).</summary>
        public long? Creer(string login, string hachage, string pseudo, string pseudoCanon, string email, string canonique, string ressemblance,
                           int role, long? compteJoueur, string abonnement, DateTime quand)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"INSERT INTO Accounts (Login, Password, Nickname, PseudoCanon, Email, EmailCanonique, EmailRessemblance,
                                  Role, CompteJoueur, SubscriptionEnd, Etat, EtatDepuis, CreeLe)
                              VALUES ($login, $pass, $nick, $canon, $email, $ec, $er, $role, $joueur, $hasta, $etat, $q, $q);
                              SELECT last_insert_rowid();";
            q.Parameters.AddWithValue("$login", login);
            q.Parameters.AddWithValue("$pass", hachage);
            q.Parameters.AddWithValue("$nick", pseudo);
            q.Parameters.AddWithValue("$canon", pseudoCanon);
            q.Parameters.AddWithValue("$email", email);
            q.Parameters.AddWithValue("$ec", canonique);
            q.Parameters.AddWithValue("$er", ressemblance);
            q.Parameters.AddWithValue("$role", role);
            q.Parameters.AddWithValue("$joueur", compteJoueur.HasValue ? compteJoueur.Value : DBNull.Value);
            q.Parameters.AddWithValue("$hasta", abonnement);
            q.Parameters.AddWithValue("$etat", EtatCompte.AVerifier);
            q.Parameters.AddWithValue("$q", D(quand));
            try { return (long)q.ExecuteScalar()!; }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19) { return null; }
        }

        /// <summary>Change des colonnes d'un compte. Faux si une règle d'unicité refuse.</summary>
        public bool Mettre(long compte, params (string Colonne, object? Valeur)[] champs)
        {
            using var c = Ouvrir();
            return Mettre(c, null, compte, champs);
        }

        internal static bool Mettre(SqliteTransaction transaction, long compte, params (string Colonne, object? Valeur)[] champs)
            => Mettre(transaction.Connection!, transaction, compte, champs);

        private static bool Mettre(SqliteConnection c, SqliteTransaction? transaction, long compte, (string Colonne, object? Valeur)[] champs)
        {
            using var u = c.CreateCommand();
            u.Transaction = transaction;
            var morceaux = new List<string>();
            for (int i = 0; i < champs.Length; i++)
            {
                if (!Modifiables.Contains(champs[i].Colonne))
                    throw new ArgumentException($"Colonne non modifiable : {champs[i].Colonne}");
                morceaux.Add($"{champs[i].Colonne} = $p{i}");
                u.Parameters.AddWithValue($"$p{i}", champs[i].Valeur ?? DBNull.Value);
            }
            u.CommandText = $"UPDATE Accounts SET {string.Join(", ", morceaux)} WHERE Id = $id;";
            u.Parameters.AddWithValue("$id", compte);
            try { return u.ExecuteNonQuery() > 0; }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19) { return false; }
        }

        /// <summary>Garde le pas 2FA accepté, de façon atomique : le même code ne sert pas deux fois [S1.8].</summary>
        public bool ConsommerPas(long compte, long pas)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = "UPDATE Accounts SET TotpDernierPas = $p WHERE Id = $id AND (TotpDernierPas IS NULL OR TotpDernierPas < $p);";
            u.Parameters.AddWithValue("$p", pas);
            u.Parameters.AddWithValue("$id", compte);
            return u.ExecuteNonQuery() == 1;
        }

        /// <summary>
        /// Deux comptes de la même personne, ou de la même maison : même PC (un appareil de confiance en
        /// commun), même foyer déclaré, compte joueur et compte staff l'un de l'autre, ou la même adresse IP
        /// sur une connexion réussie depuis <paramref name="joursIp"/> jours (hors adresses locales, qui ne disent rien).
        /// </summary>
        public bool ComptesLies(long a, long b, int joursIp = 30)
        {
            if (a == b) return false;
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT
                (SELECT COUNT(*) FROM AppareilsConfiance x JOIN AppareilsConfiance y ON x.Empreinte = y.Empreinte
                 WHERE x.Compte = $a AND y.Compte = $b)
              + (SELECT COUNT(*) FROM Accounts x JOIN Accounts y ON x.Foyer = y.Foyer
                 WHERE x.Id = $a AND y.Id = $b AND x.Foyer IS NOT NULL)
              + (SELECT COUNT(*) FROM Accounts x JOIN Accounts y
                 WHERE x.Id = $a AND y.Id = $b AND (x.CompteJoueur = y.Id OR y.CompteJoueur = x.Id))
              + (SELECT COUNT(*) FROM HistoriqueConnexions x JOIN HistoriqueConnexions y ON x.Ip = y.Ip
                 WHERE x.Compte = $a AND y.Compte = $b AND x.Reussie = 1 AND y.Reussie = 1
                   AND x.Quand >= $depuis AND y.Quand >= $depuis
                   AND x.Ip NOT IN ('', '127.0.0.1', '::1', '::ffff:127.0.0.1'));";
            q.Parameters.AddWithValue("$a", a);
            q.Parameters.AddWithValue("$b", b);
            q.Parameters.AddWithValue("$depuis", D(DateTime.UtcNow.AddDays(-joursIp)));
            return (long)(q.ExecuteScalar() ?? 0L) > 0;
        }

        // ─── Les sessions ───────────────────────────────────────────────────────────────────

        public void CreerSession(long compte, string empreinte, string espace, string appareil, string nomAppareil, string ip, string pays,
                                 string ville, DateTime quand, DateTime expire, int glisseMinutes)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"INSERT INTO Sessions (Compte, Empreinte, Espace, Appareil, NomAppareil, Ip, Pays, Ville, CreeLe, VuLe, ExpireLe, GlisseMinutes)
                              VALUES ($c, $e, $es, $a, $n, $i, $p, $v, $q, $q, $x, $g);";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$e", empreinte);
            q.Parameters.AddWithValue("$es", espace);
            q.Parameters.AddWithValue("$a", appareil);
            q.Parameters.AddWithValue("$n", nomAppareil);
            q.Parameters.AddWithValue("$i", ip);
            q.Parameters.AddWithValue("$p", pays);
            q.Parameters.AddWithValue("$v", ville);
            q.Parameters.AddWithValue("$q", D(quand));
            q.Parameters.AddWithValue("$x", D(expire));
            q.Parameters.AddWithValue("$g", glisseMinutes);
            q.ExecuteNonQuery();
        }

        private const string ChampsSession = "Id, Compte, Espace, NomAppareil, Ip, Pays, Ville, CreeLe, VuLe, ExpireLe, GlisseMinutes, Appareil";

        private static SessionLue LireSession(SqliteDataReader r) => new(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3),
            r.GetString(4), r.GetString(5), r.GetString(6), L(r.GetString(7)), L(r.GetString(8)), L(r.GetString(9)), r.GetInt32(10), r.GetString(11));

        /// <summary>La session vivante de ce jeton (par son empreinte), ou null.</summary>
        public SessionLue? SessionVivante(string empreinte, DateTime maintenant)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {ChampsSession} FROM Sessions WHERE Empreinte = $e AND RevoqueLe IS NULL AND ExpireLe > $m;";
            q.Parameters.AddWithValue("$e", empreinte);
            q.Parameters.AddWithValue("$m", D(maintenant));
            using var r = q.ExecuteReader();
            return r.Read() ? LireSession(r) : null;
        }

        public void ToucherSession(long id, DateTime vuLe, DateTime expire)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = "UPDATE Sessions SET VuLe = $v, ExpireLe = $x WHERE Id = $i;";
            u.Parameters.AddWithValue("$v", D(vuLe));
            u.Parameters.AddWithValue("$x", D(expire));
            u.Parameters.AddWithValue("$i", id);
            u.ExecuteNonQuery();
        }

        public List<SessionLue> SessionsVivantes(long compte, DateTime maintenant)
        {
            var lignes = new List<SessionLue>();
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {ChampsSession} FROM Sessions WHERE Compte = $c AND RevoqueLe IS NULL AND ExpireLe > $m ORDER BY VuLe DESC;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$m", D(maintenant));
            using var r = q.ExecuteReader();
            while (r.Read()) lignes.Add(LireSession(r));
            return lignes;
        }

        /// <summary>Coupe une session de ce compte. Faux si elle n'est pas à lui.</summary>
        public bool RevoquerSession(long compte, long id, DateTime quand)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = "UPDATE Sessions SET RevoqueLe = $q WHERE Id = $i AND Compte = $c AND RevoqueLe IS NULL;";
            u.Parameters.AddWithValue("$q", D(quand));
            u.Parameters.AddWithValue("$i", id);
            u.Parameters.AddWithValue("$c", compte);
            return u.ExecuteNonQuery() > 0;
        }

        public int RevoquerSessions(long compte, long sauf, DateTime quand)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = "UPDATE Sessions SET RevoqueLe = $q WHERE Compte = $c AND Id <> $s AND RevoqueLe IS NULL;";
            u.Parameters.AddWithValue("$q", D(quand));
            u.Parameters.AddWithValue("$c", compte);
            u.Parameters.AddWithValue("$s", sauf);
            return u.ExecuteNonQuery();
        }

        // ─── Les appareils de confiance ─────────────────────────────────────────────────────

        public bool AppareilConnu(long compte, string empreinte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT 1 FROM AppareilsConfiance WHERE Compte = $c AND Empreinte = $e LIMIT 1;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$e", empreinte);
            return q.ExecuteScalar() != null;
        }

        public void FaireConfiance(long compte, string empreinte, string nom, string ip, DateTime quand)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"INSERT INTO AppareilsConfiance (Compte, Empreinte, Nom, PremierVu, DernierVu, DerniereIp) VALUES ($c, $e, $n, $q, $q, $i)
                              ON CONFLICT (Compte, Empreinte) DO UPDATE SET DernierVu = $q, DerniereIp = $i, Nom = CASE WHEN $n = '' THEN Nom ELSE $n END;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$e", empreinte);
            q.Parameters.AddWithValue("$n", nom);
            q.Parameters.AddWithValue("$q", D(quand));
            q.Parameters.AddWithValue("$i", ip);
            q.ExecuteNonQuery();
        }

        public List<AppareilLu> Appareils(long compte)
        {
            var lignes = new List<AppareilLu>();
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Id, Nom, PremierVu, DernierVu FROM AppareilsConfiance WHERE Compte = $c ORDER BY DernierVu DESC;";
            q.Parameters.AddWithValue("$c", compte);
            using var r = q.ExecuteReader();
            while (r.Read()) lignes.Add(new AppareilLu(r.GetInt64(0), r.GetString(1), L(r.GetString(2)), L(r.GetString(3))));
            return lignes;
        }

        /// <summary>Retire un appareil de ce compte, ou tous avec <paramref name="id"/> à 0.</summary>
        public int RetirerAppareils(long compte, long id = 0)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = id > 0
                ? "DELETE FROM AppareilsConfiance WHERE Compte = $c AND Id = $i;"
                : "DELETE FROM AppareilsConfiance WHERE Compte = $c;";
            u.Parameters.AddWithValue("$c", compte);
            u.Parameters.AddWithValue("$i", id);
            return u.ExecuteNonQuery();
        }

        // ─── Les historiques ────────────────────────────────────────────────────────────────

        public void NoterConnexion(long compte, DateTime quand, string espace, bool reussie, string motif, string nomAppareil, string ip,
                                   string pays, string ville, string operateur)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"INSERT INTO HistoriqueConnexions (Compte, Quand, Espace, Reussie, Motif, NomAppareil, Ip, Pays, Ville, Operateur)
                              VALUES ($c, $q, $e, $r, $m, $n, $i, $p, $v, $o);";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$q", D(quand));
            q.Parameters.AddWithValue("$e", espace);
            q.Parameters.AddWithValue("$r", reussie ? 1 : 0);
            q.Parameters.AddWithValue("$m", motif);
            q.Parameters.AddWithValue("$n", nomAppareil);
            q.Parameters.AddWithValue("$i", ip);
            q.Parameters.AddWithValue("$p", pays);
            q.Parameters.AddWithValue("$v", ville);
            q.Parameters.AddWithValue("$o", operateur);
            q.ExecuteNonQuery();
        }

        /// <summary>Ce compte est déjà entré, pour de bon, depuis cette adresse.</summary>
        public bool DejaEntreDepuis(long compte, string ip)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT 1 FROM HistoriqueConnexions WHERE Compte = $c AND Ip = $i AND Reussie = 1 LIMIT 1;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$i", ip);
            return q.ExecuteScalar() != null;
        }

        public List<ConnexionLue> Connexions(long compte, int combien, bool reussiesSeulement = false)
        {
            var lignes = new List<ConnexionLue>();
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT Id, Quand, Espace, Reussie, Motif, NomAppareil, Ip, Pays, Ville, Operateur FROM HistoriqueConnexions
                              WHERE Compte = $c" + (reussiesSeulement ? " AND Reussie = 1" : "") + " ORDER BY Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$n", combien);
            using var r = q.ExecuteReader();
            while (r.Read())
                lignes.Add(new ConnexionLue(r.GetInt64(0), L(r.GetString(1)), r.GetString(2), r.GetInt64(3) != 0, r.GetString(4),
                    r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9)));
            return lignes;
        }

        public void NoterEvenement(long compte, DateTime quand, string evenement, string details, string ip)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "INSERT INTO HistoriqueCompte (Compte, Quand, Evenement, Details, Ip) VALUES ($c, $q, $e, $d, $i);";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$q", D(quand));
            q.Parameters.AddWithValue("$e", evenement);
            q.Parameters.AddWithValue("$d", MasquageJournal.Texte(details));
            q.Parameters.AddWithValue("$i", MasquageJournal.Valeur(ip));
            q.ExecuteNonQuery();
        }

        public List<EvenementLu> Evenements(long compte, int combien)
        {
            var lignes = new List<EvenementLu>();
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Id, Quand, Evenement, Details FROM HistoriqueCompte WHERE Compte = $c ORDER BY Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$n", combien);
            using var r = q.ExecuteReader();
            while (r.Read()) lignes.Add(new EvenementLu(r.GetInt64(0), L(r.GetString(1)), r.GetString(2), r.GetString(3)));
            return lignes;
        }

        // ─── Les jetons des liens ───────────────────────────────────────────────────────────

        /// <param name="seul">Vrai : un nouveau lien annule les précédents du même but [A6].</param>
        public void CreerJeton(long compte, string empreinte, string but, string donnee, DateTime quand, DateTime expire, bool seul)
        {
            using var c = Ouvrir();
            using var transaction = c.BeginTransaction();
            if (seul)
            {
                using var annuler = c.CreateCommand();
                annuler.Transaction = transaction;
                annuler.CommandText = "UPDATE JetonsCompte SET UtiliseLe = $q WHERE Compte = $c AND But = $b AND UtiliseLe IS NULL;";
                annuler.Parameters.AddWithValue("$q", D(quand));
                annuler.Parameters.AddWithValue("$c", compte);
                annuler.Parameters.AddWithValue("$b", but);
                annuler.ExecuteNonQuery();
            }
            using var q = c.CreateCommand();
            q.Transaction = transaction;
            q.CommandText = "INSERT INTO JetonsCompte (Empreinte, Compte, But, Donnee, CreeLe, ExpireLe) VALUES ($e, $c, $b, $d, $q, $x);";
            q.Parameters.AddWithValue("$e", empreinte);
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$b", but);
            q.Parameters.AddWithValue("$d", donnee);
            q.Parameters.AddWithValue("$q", D(quand));
            q.Parameters.AddWithValue("$x", D(expire));
            q.ExecuteNonQuery();
            transaction.Commit();
        }

        /// <summary>Utilise un lien, une seule fois : deux clics en même temps n'en font passer qu'un.</summary>
        public (long Compte, string Donnee)? ConsommerJeton(string empreinte, string but, DateTime maintenant)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"UPDATE JetonsCompte SET UtiliseLe = $m
                              WHERE Empreinte = $e AND But = $b AND UtiliseLe IS NULL AND ExpireLe > $m
                              RETURNING Compte, Donnee;";
            q.Parameters.AddWithValue("$m", D(maintenant));
            q.Parameters.AddWithValue("$e", empreinte);
            q.Parameters.AddWithValue("$b", but);
            using var r = q.ExecuteReader();
            return r.Read() ? (r.GetInt64(0), r.GetString(1)) : null;
        }

        /// <summary>Le jeton est-il encore bon, sans l'utiliser ?</summary>
        public bool JetonValide(string empreinte, string but, DateTime maintenant)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT 1 FROM JetonsCompte WHERE Empreinte = $e AND But = $b AND UtiliseLe IS NULL AND ExpireLe > $m LIMIT 1;";
            q.Parameters.AddWithValue("$e", empreinte);
            q.Parameters.AddWithValue("$b", but);
            q.Parameters.AddWithValue("$m", D(maintenant));
            return q.ExecuteScalar() != null;
        }

        // ─── Les défis de connexion ─────────────────────────────────────────────────────────

        /// <summary>Un seul défi par compte : le nouveau remplace l'ancien, et l'ancien code ne vaut plus.</summary>
        public void RemplacerDefi(DefiLu d)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"DELETE FROM DefisConnexion WHERE Compte = $c;
                INSERT INTO DefisConnexion (Empreinte, Compte, Genre, But, CodeEmpreinte, CreeLe, ExpireLe, Essais, Espace, Appareil, NomAppareil, Reste, Ip, Pays, Ville, Operateur, AppareilNouveau)
                VALUES ($e, $c, $g, $b, $ce, $q, $x, $es, $sp, $a, $n, $r, $i, $p, $v, $o, $an);";
            q.Parameters.AddWithValue("$e", d.Empreinte);
            q.Parameters.AddWithValue("$c", d.Compte);
            q.Parameters.AddWithValue("$g", d.Genre);
            q.Parameters.AddWithValue("$b", d.But);
            q.Parameters.AddWithValue("$ce", d.CodeEmpreinte);
            q.Parameters.AddWithValue("$q", D(d.CreeLe));
            q.Parameters.AddWithValue("$x", D(d.ExpireLe));
            q.Parameters.AddWithValue("$es", d.Essais);
            q.Parameters.AddWithValue("$sp", d.Espace);
            q.Parameters.AddWithValue("$a", d.Appareil);
            q.Parameters.AddWithValue("$n", d.NomAppareil);
            q.Parameters.AddWithValue("$r", d.Reste ? 1 : 0);
            q.Parameters.AddWithValue("$i", d.Ip);
            q.Parameters.AddWithValue("$p", d.Pays);
            q.Parameters.AddWithValue("$v", d.Ville);
            q.Parameters.AddWithValue("$o", d.Operateur);
            q.Parameters.AddWithValue("$an", d.AppareilNouveau ? 1 : 0);
            q.ExecuteNonQuery();
        }

        public DefiLu? Defi(string empreinte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT Empreinte, Compte, Genre, But, CodeEmpreinte, CreeLe, ExpireLe, Essais, Espace, Appareil, NomAppareil, Reste, Ip, Pays, Ville, Operateur, AppareilNouveau
                              FROM DefisConnexion WHERE Empreinte = $e;";
            q.Parameters.AddWithValue("$e", empreinte);
            using var r = q.ExecuteReader();
            if (!r.Read()) return null;
            return new DefiLu(r.GetString(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), L(r.GetString(5)), L(r.GetString(6)),
                r.GetInt32(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetInt64(11) != 0, r.GetString(12), r.GetString(13),
                r.GetString(14), r.GetString(15), r.GetInt64(16) != 0);
        }

        /// <summary>Compte un essai AVANT de regarder le code : des essais en parallèle ne passent pas au travers. Les essais restants, ou -1.</summary>
        public int PrendreEssai(string empreinte)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = "UPDATE DefisConnexion SET Essais = Essais - 1 WHERE Empreinte = $e AND Essais > 0 RETURNING Essais;";
            u.Parameters.AddWithValue("$e", empreinte);
            object? reste = u.ExecuteScalar();
            return reste == null ? -1 : Convert.ToInt32(reste);
        }

        /// <summary>Retire le défi. Vrai pour un seul appelant : le même code ne s'utilise pas deux fois.</summary>
        public bool RetirerDefi(string empreinte)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = "DELETE FROM DefisConnexion WHERE Empreinte = $e;";
            u.Parameters.AddWithValue("$e", empreinte);
            return u.ExecuteNonQuery() == 1;
        }

        public void RetirerDefisDuCompte(long compte)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = "DELETE FROM DefisConnexion WHERE Compte = $c;";
            u.Parameters.AddWithValue("$c", compte);
            u.ExecuteNonQuery();
        }

        // ─── La boîte de test des emails ────────────────────────────────────────────────────

        public void AjouterEmail(long compte, DateTime quand, string genre, string destinataire, string sujet, string texte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "INSERT INTO EmailsEnvoyes (Compte, Quand, Genre, Destinataire, Sujet, Texte) VALUES ($c, $q, $g, $d, $s, $t);";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$q", D(quand));
            q.Parameters.AddWithValue("$g", genre);
            q.Parameters.AddWithValue("$d", destinataire);
            q.Parameters.AddWithValue("$s", sujet);
            q.Parameters.AddWithValue("$t", texte);
            q.ExecuteNonQuery();
        }

        /// <summary>Les emails demandés depuis cette date. Les alertes de sécurité ne comptent pas : elles ne doivent pas empêcher le vrai joueur de se rétablir.</summary>
        public int EmailsDepuis(long compte, DateTime depuis)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT COUNT(*) FROM EmailsEnvoyes WHERE Compte = $c AND Quand > $d
                              AND Genre IN ('verification', 'deja-inscrit', 'code-connexion', 'mot-de-passe-oublie', 'nouvelle-adresse');";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$d", D(depuis));
            return Convert.ToInt32(q.ExecuteScalar());
        }

        public List<EmailLu> Emails(int combien, long avant = 0, long compte = 0)
        {
            var lignes = new List<EmailLu>();
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT Id, Compte, Quand, Genre, Destinataire, Sujet, Texte FROM EmailsEnvoyes
                              WHERE ($a = 0 OR Id < $a) AND ($c = 0 OR Compte = $c) ORDER BY Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$a", avant);
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$n", combien);
            using var r = q.ExecuteReader();
            while (r.Read())
                lignes.Add(new EmailLu(r.GetInt64(0), r.GetInt64(1), L(r.GetString(2)), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6)));
            return lignes;
        }
    }
}
