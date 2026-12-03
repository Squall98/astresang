using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.Droits
{
    /// <summary>Un rôle tel que la base le connaît : ses cases, son niveau pour le launcher, sa place dans le staff.</summary>
    public sealed record RoleStaff(long Id, string Cle, string Nom, int Niveau, int Rang, bool HorsStaff, bool Systeme,
                                   IReadOnlySet<string> Droits);

    /// <summary>Un droit donné ou retiré à une personne, en dehors de son rôle : rare et journalisé [S2.22].</summary>
    public sealed record ExceptionDroit(long Compte, string Droit, bool Accorde, string Motif, string Par, DateTime Quand);

    /// <summary>Pour un droit : s'il faut un deuxième membre du staff, et si la 2FA est redemandée.</summary>
    public sealed record RegleDroit(string Droit, bool Double, bool TresGrave);

    /// <summary>Un membre du staff, pour la page de l'équipe.</summary>
    public sealed record MembreEquipe(long Compte, string Login, string Pseudo, int Niveau, long? Role, string? DerniereConnexion, bool DeuxFa, bool CompteTest);

    /// <summary>Tout le SQL des rôles et des droits, dans <c>auth.db</c> (tables : migration « droits-1 »).</summary>
    public sealed class MagasinDroits
    {
        private readonly string _conexion;

        public MagasinDroits(string conexion) => _conexion = conexion;

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_conexion);
            c.Open();
            return c;
        }

        private static SqliteCommand Sql(SqliteConnection c, string texte, params (string Nom, object? Valeur)[] champs)
        {
            var q = c.CreateCommand();
            q.CommandText = texte;
            foreach (var (nom, valeur) in champs) q.Parameters.AddWithValue(nom, valeur ?? DBNull.Value);
            return q;
        }

        /// <summary>
        /// Remplit la base avec la matrice de départ, une seule fois pour les rôles : après, c'est la page
        /// du panel qui décide. Un droit ajouté plus tard à la liste reçoit juste sa règle.
        /// </summary>
        public void Semer()
        {
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            using (var compte = Sql(c, "SELECT COUNT(*) FROM RolesStaff;"))
            {
                compte.Transaction = t;
                if ((long)compte.ExecuteScalar()! == 0)
                {
                    foreach (var role in MatriceDepart.Roles)
                    {
                        using var creer = Sql(c, @"INSERT INTO RolesStaff (Cle, Nom, Niveau, Rang, HorsStaff, Systeme)
                                                   VALUES ($c, $n, $v, $r, $h, 1); SELECT last_insert_rowid();",
                            ("$c", role.Cle), ("$n", role.Nom), ("$v", role.Niveau), ("$r", role.Rang), ("$h", role.HorsStaff ? 1 : 0));
                        creer.Transaction = t;
                        long id = (long)creer.ExecuteScalar()!;
                        foreach (var droit in MatriceDepart.Droits.Where(d => MatriceDepart.Coche(d, role)))
                        {
                            using var cocher = Sql(c, "INSERT INTO RoleDroits (Role, Droit) VALUES ($r, $d);", ("$r", id), ("$d", droit.Id));
                            cocher.Transaction = t;
                            cocher.ExecuteNonQuery();
                        }
                    }
                }
            }

            foreach (var droit in MatriceDepart.Droits)
            {
                using var regle = Sql(c, "INSERT OR IGNORE INTO ReglesDroits (Droit, DoubleValidation, TresGrave) VALUES ($d, $v, $g);",
                    ("$d", droit.Id), ("$v", droit.DoubleValidation ? 1 : 0), ("$g", MatriceDepart.TresGraves.Contains(droit.Id) ? 1 : 0));
                regle.Transaction = t;
                regle.ExecuteNonQuery();
            }
            t.Commit();
        }

        // ─── Les rôles ──────────────────────────────────────────────────────────────────────

        public List<RoleStaff> Roles()
        {
            using var c = Ouvrir();
            var cases = new Dictionary<long, HashSet<string>>();
            using (var q = Sql(c, "SELECT Role, Droit FROM RoleDroits;"))
            using (var r = q.ExecuteReader())
                while (r.Read())
                {
                    if (!cases.TryGetValue(r.GetInt64(0), out var liste)) cases[r.GetInt64(0)] = liste = new HashSet<string>();
                    liste.Add(r.GetString(1));
                }

            var roles = new List<RoleStaff>();
            using (var q = Sql(c, "SELECT Id, Cle, Nom, Niveau, Rang, HorsStaff, Systeme FROM RolesStaff ORDER BY Rang DESC, Id;"))
            using (var r = q.ExecuteReader())
                while (r.Read())
                    roles.Add(new RoleStaff(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetInt32(4),
                        r.GetInt64(5) != 0, r.GetInt64(6) != 0,
                        cases.TryGetValue(r.GetInt64(0), out var siennes) ? siennes : new HashSet<string>()));
            return roles;
        }

        public RoleStaff? Role(long id) => Roles().FirstOrDefault(r => r.Id == id);
        public RoleStaff? RoleParCle(string cle) => Roles().FirstOrDefault(r => r.Cle == cle);

        public long CreerRole(string cle, string nom, int niveau, int rang, bool horsStaff, IEnumerable<string> droits)
        {
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            using var creer = Sql(c, @"INSERT INTO RolesStaff (Cle, Nom, Niveau, Rang, HorsStaff, Systeme)
                                       VALUES ($c, $n, $v, $r, $h, 0); SELECT last_insert_rowid();",
                ("$c", cle), ("$n", nom), ("$v", niveau), ("$r", rang), ("$h", horsStaff ? 1 : 0));
            creer.Transaction = t;
            long id = (long)creer.ExecuteScalar()!;
            EcrireCases(c, t, id, droits);
            t.Commit();
            return id;
        }

        public void RenommerRole(long id, string nom)
        {
            using var c = Ouvrir();
            using var u = Sql(c, "UPDATE RolesStaff SET Nom = $n WHERE Id = $i;", ("$n", nom), ("$i", id));
            u.ExecuteNonQuery();
        }

        public void ChangerCases(long id, IEnumerable<string> droits)
        {
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            using (var vider = Sql(c, "DELETE FROM RoleDroits WHERE Role = $r;", ("$r", id)))
            {
                vider.Transaction = t;
                vider.ExecuteNonQuery();
            }
            EcrireCases(c, t, id, droits);
            t.Commit();
        }

        private static void EcrireCases(SqliteConnection c, SqliteTransaction t, long id, IEnumerable<string> droits)
        {
            foreach (string droit in droits.Distinct())
            {
                using var cocher = Sql(c, "INSERT INTO RoleDroits (Role, Droit) VALUES ($r, $d);", ("$r", id), ("$d", droit));
                cocher.Transaction = t;
                cocher.ExecuteNonQuery();
            }
        }

        public void RetirerRole(long id)
        {
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            foreach (string sql in new[] { "DELETE FROM RoleDroits WHERE Role = $r;", "DELETE FROM RolesStaff WHERE Id = $r AND Systeme = 0;" })
            {
                using var u = Sql(c, sql, ("$r", id));
                u.Transaction = t;
                u.ExecuteNonQuery();
            }
            t.Commit();
        }

        public int Membres(long role)
        {
            using var c = Ouvrir();
            using var q = Sql(c, "SELECT COUNT(*) FROM Accounts WHERE RoleStaff = $r;", ("$r", role));
            return Convert.ToInt32(q.ExecuteScalar());
        }

        // ─── Les comptes ────────────────────────────────────────────────────────────────────

        /// <summary>Le niveau et le rôle choisi d'un compte. Faux s'il n'existe pas.</summary>
        public bool LireCompte(long compte, out int niveau, out long? role)
        {
            niveau = 1;
            role = null;
            using var c = Ouvrir();
            using var q = Sql(c, "SELECT Role, RoleStaff FROM Accounts WHERE Id = $i;", ("$i", compte));
            using var r = q.ExecuteReader();
            if (!r.Read()) return false;
            niveau = r.GetInt32(0);
            role = r.IsDBNull(1) ? null : r.GetInt64(1);
            return true;
        }

        /// <summary>L'étiquette « compte de test » d'un compte (le bot testeur) : faux s'il n'existe pas.</summary>
        public bool EstCompteTest(long compte)
        {
            using var c = Ouvrir();
            using var q = Sql(c, "SELECT CompteTest FROM Accounts WHERE Id = $i;", ("$i", compte));
            object? v = q.ExecuteScalar();
            return v != null && v != DBNull.Value && Convert.ToInt64(v) != 0;
        }

        /// <summary>Pose le rôle et le niveau qui va avec, ensemble : le launcher et le mod lisent le niveau.</summary>
        public bool PoserRole(long compte, long? role, int niveau)
        {
            using var c = Ouvrir();
            using var u = Sql(c, "UPDATE Accounts SET RoleStaff = $r, Role = $n WHERE Id = $i;", ("$r", role), ("$n", niveau), ("$i", compte));
            return u.ExecuteNonQuery() > 0;
        }

        /// <summary>Tous ceux qui ont un rôle : le staff, et les rôles hors staff comme Bêta-testeur.</summary>
        public List<MembreEquipe> Equipe()
        {
            var lignes = new List<MembreEquipe>();
            using var c = Ouvrir();
            using var q = Sql(c, @"SELECT Id, Login, Nickname, Role, RoleStaff, DerniereConnexion, TotpChiffre, CompteTest
                                   FROM Accounts WHERE Role > 1 OR RoleStaff IS NOT NULL ORDER BY Role DESC, Id;");
            using var r = q.ExecuteReader();
            while (r.Read())
                lignes.Add(new MembreEquipe(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3),
                    r.IsDBNull(4) ? null : r.GetInt64(4), r.IsDBNull(5) ? null : r.GetString(5),
                    !r.IsDBNull(6) && r.GetString(6).Length > 0, r.GetInt64(7) != 0));
            return lignes;
        }

        // ─── Les exceptions par personne ────────────────────────────────────────────────────

        public List<ExceptionDroit> Exceptions(long compte)
        {
            var lignes = new List<ExceptionDroit>();
            using var c = Ouvrir();
            using var q = Sql(c, "SELECT Compte, Droit, Accorde, Motif, Par, Quand FROM DroitsParCompte WHERE Compte = $c;", ("$c", compte));
            using var r = q.ExecuteReader();
            while (r.Read())
                lignes.Add(new ExceptionDroit(r.GetInt64(0), r.GetString(1), r.GetInt64(2) != 0, r.GetString(3), r.GetString(4), Restrictions.LireDate(r.GetString(5))));
            return lignes;
        }

        public void PoserException(long compte, string droit, bool accorde, string motif, string par, DateTime quand)
        {
            using var c = Ouvrir();
            using var u = Sql(c, @"INSERT INTO DroitsParCompte (Compte, Droit, Accorde, Motif, Par, Quand) VALUES ($c, $d, $a, $m, $p, $q)
                                   ON CONFLICT (Compte, Droit) DO UPDATE SET Accorde = $a, Motif = $m, Par = $p, Quand = $q;",
                ("$c", compte), ("$d", droit), ("$a", accorde ? 1 : 0), ("$m", motif), ("$p", par), ("$q", Restrictions.Date(quand)));
            u.ExecuteNonQuery();
        }

        public int RetirerExceptions(long compte, string? droit = null)
        {
            using var c = Ouvrir();
            using var u = droit == null
                ? Sql(c, "DELETE FROM DroitsParCompte WHERE Compte = $c;", ("$c", compte))
                : Sql(c, "DELETE FROM DroitsParCompte WHERE Compte = $c AND Droit = $d;", ("$c", compte), ("$d", droit));
            return u.ExecuteNonQuery();
        }

        // ─── Les règles de validation ───────────────────────────────────────────────────────

        public List<RegleDroit> Regles()
        {
            var lignes = new List<RegleDroit>();
            using var c = Ouvrir();
            using var q = Sql(c, "SELECT Droit, DoubleValidation, TresGrave FROM ReglesDroits;");
            using var r = q.ExecuteReader();
            while (r.Read()) lignes.Add(new RegleDroit(r.GetString(0), r.GetInt64(1) != 0, r.GetInt64(2) != 0));
            return lignes;
        }

        public RegleDroit? Regle(string droit)
        {
            using var c = Ouvrir();
            using var q = Sql(c, "SELECT Droit, DoubleValidation, TresGrave FROM ReglesDroits WHERE Droit = $d;", ("$d", droit));
            using var r = q.ExecuteReader();
            return r.Read() ? new RegleDroit(r.GetString(0), r.GetInt64(1) != 0, r.GetInt64(2) != 0) : null;
        }

        public void ChangerRegle(string droit, bool doubleValidation, bool tresGrave)
        {
            using var c = Ouvrir();
            using var u = Sql(c, @"INSERT INTO ReglesDroits (Droit, DoubleValidation, TresGrave) VALUES ($d, $v, $g)
                                   ON CONFLICT (Droit) DO UPDATE SET DoubleValidation = $v, TresGrave = $g;",
                ("$d", droit), ("$v", doubleValidation ? 1 : 0), ("$g", tresGrave ? 1 : 0));
            u.ExecuteNonQuery();
        }

        // ─── Le cumul des dons du jour ──────────────────────────────────────────────────────

        public long CumulDons(long compte, string jour)
        {
            using var c = Ouvrir();
            using var q = Sql(c, "SELECT Kamas FROM CumulDons WHERE Compte = $c AND Jour = $j;", ("$c", compte), ("$j", jour));
            return Convert.ToInt64(q.ExecuteScalar() ?? 0L);
        }

        public void AjouterAuCumul(long compte, string jour, long kamas)
        {
            using var c = Ouvrir();
            using var u = Sql(c, @"INSERT INTO CumulDons (Compte, Jour, Kamas) VALUES ($c, $j, $k)
                                   ON CONFLICT (Compte, Jour) DO UPDATE SET Kamas = Kamas + $k;",
                ("$c", compte), ("$j", jour), ("$k", kamas));
            u.ExecuteNonQuery();
        }

        // ─── Les demandes de double validation ──────────────────────────────────────────────

        private const string ChampsDemande = "Id, Droit, Action, Cible, Resume, Demandeur, NomDemandeur, Origine, CreeLe, ExpireLe, Etat, Valideur, NomValideur, TraiteeLe, Motif";

        private static DemandeValidation LireDemande(SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
            r.GetInt64(5), r.GetString(6), r.GetString(7), Restrictions.LireDate(r.GetString(8)), Restrictions.LireDate(r.GetString(9)), r.GetString(10),
            r.GetInt64(11), r.GetString(12), r.IsDBNull(13) ? null : Restrictions.LireDate(r.GetString(13)), r.GetString(14));

        public long CreerDemande(string droit, string action, string cible, string resume, long demandeur, string nom, string origine, DateTime quand, DateTime expire)
        {
            using var c = Ouvrir();
            using var q = Sql(c, @"INSERT INTO DemandesValidation (Droit, Action, Cible, Resume, Demandeur, NomDemandeur, Origine, CreeLe, ExpireLe, Etat)
                                   VALUES ($d, $a, $c, $r, $u, $n, $o, $q, $x, $e); SELECT last_insert_rowid();",
                ("$d", droit), ("$a", action), ("$c", cible), ("$r", resume), ("$u", demandeur), ("$n", nom), ("$o", origine),
                ("$q", Restrictions.Date(quand)), ("$x", Restrictions.Date(expire)), ("$e", EtatDemande.EnAttente));
            return (long)q.ExecuteScalar()!;
        }

        public DemandeValidation? Demande(long id)
        {
            using var c = Ouvrir();
            using var q = Sql(c, $"SELECT {ChampsDemande} FROM DemandesValidation WHERE Id = $i;", ("$i", id));
            using var r = q.ExecuteReader();
            return r.Read() ? LireDemande(r) : null;
        }

        public List<DemandeValidation> Demandes(string etat, int combien = 200)
        {
            var lignes = new List<DemandeValidation>();
            using var c = Ouvrir();
            using var q = Sql(c, $"SELECT {ChampsDemande} FROM DemandesValidation WHERE Etat = $e ORDER BY Id DESC LIMIT $n;", ("$e", etat), ("$n", combien));
            using var r = q.ExecuteReader();
            while (r.Read()) lignes.Add(LireDemande(r));
            return lignes;
        }

        public List<DemandeValidation> DemandesRecentes(int combien)
        {
            var lignes = new List<DemandeValidation>();
            using var c = Ouvrir();
            using var q = Sql(c, $"SELECT {ChampsDemande} FROM DemandesValidation WHERE Etat <> $e ORDER BY Id DESC LIMIT $n;", ("$e", EtatDemande.EnAttente), ("$n", combien));
            using var r = q.ExecuteReader();
            while (r.Read()) lignes.Add(LireDemande(r));
            return lignes;
        }

        /// <summary>Change l'état, seulement depuis celui qu'on croit : deux membres du staff ne valident pas la même demande.</summary>
        public bool ChangerEtat(long id, string depuis, string vers, long valideur, string nomValideur, DateTime quand, string motif)
        {
            using var c = Ouvrir();
            using var u = Sql(c, @"UPDATE DemandesValidation SET Etat = $v, Valideur = $u, NomValideur = $n, TraiteeLe = $q, Motif = $m
                                   WHERE Id = $i AND Etat = $d;",
                ("$v", vers), ("$u", valideur), ("$n", nomValideur), ("$q", Restrictions.Date(quand)), ("$m", motif), ("$i", id), ("$d", depuis));
            return u.ExecuteNonQuery() == 1;
        }

        /// <summary>Change l'état sans toucher au nom de celui qui a validé : une demande validée puis jouée.</summary>
        public bool Avancer(long id, string depuis, string vers)
        {
            using var c = Ouvrir();
            using var u = Sql(c, "UPDATE DemandesValidation SET Etat = $v WHERE Id = $i AND Etat = $d;", ("$v", vers), ("$i", id), ("$d", depuis));
            return u.ExecuteNonQuery() == 1;
        }
    }
}
