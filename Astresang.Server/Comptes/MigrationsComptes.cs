using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Comptes
{
    /// <summary>
    /// Ce que les comptes ajoutent à <c>auth.db</c> (étape DP-07). Une seule ligne d'appel dans
    /// <c>DatabaseManager</c>. Tout est en ajout : aucun compte existant ne perd quoi que ce soit, et
    /// un compte d'avant (sans email) continue d'entrer. Chaque migration est faite une fois, notée
    /// dans <c>AstresangMigrations</c> ; on en ajoute à la fin de la liste, on ne réécrit pas les passées.
    /// </summary>
    public static class MigrationsComptes
    {
        private static readonly (string Nom, string Sql)[] Liste =
        {
            ("comptes-1-colonnes", ""),
            ("comptes-2-tables", @"
                CREATE TABLE IF NOT EXISTS Sessions (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Compte INTEGER NOT NULL,
                    Empreinte TEXT NOT NULL UNIQUE,
                    Espace TEXT NOT NULL,
                    Appareil TEXT NOT NULL DEFAULT '',
                    NomAppareil TEXT NOT NULL DEFAULT '',
                    Ip TEXT NOT NULL DEFAULT '',
                    Pays TEXT NOT NULL DEFAULT '',
                    Ville TEXT NOT NULL DEFAULT '',
                    CreeLe TEXT NOT NULL,
                    VuLe TEXT NOT NULL,
                    ExpireLe TEXT NOT NULL,
                    GlisseMinutes INTEGER NOT NULL DEFAULT 0,
                    RevoqueLe TEXT
                );
                CREATE INDEX IF NOT EXISTS SessionsParCompte ON Sessions (Compte);

                CREATE TABLE IF NOT EXISTS AppareilsConfiance (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Compte INTEGER NOT NULL,
                    Empreinte TEXT NOT NULL,
                    Nom TEXT NOT NULL DEFAULT '',
                    PremierVu TEXT NOT NULL,
                    DernierVu TEXT NOT NULL,
                    DerniereIp TEXT NOT NULL DEFAULT '',
                    UNIQUE (Compte, Empreinte)
                );
                CREATE INDEX IF NOT EXISTS AppareilsParEmpreinte ON AppareilsConfiance (Empreinte);

                CREATE TABLE IF NOT EXISTS HistoriqueConnexions (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Compte INTEGER NOT NULL,
                    Quand TEXT NOT NULL,
                    Espace TEXT NOT NULL,
                    Reussie INTEGER NOT NULL,
                    Motif TEXT NOT NULL DEFAULT '',
                    NomAppareil TEXT NOT NULL DEFAULT '',
                    Ip TEXT NOT NULL DEFAULT '',
                    Pays TEXT NOT NULL DEFAULT '',
                    Ville TEXT NOT NULL DEFAULT '',
                    Operateur TEXT NOT NULL DEFAULT ''
                );
                CREATE INDEX IF NOT EXISTS ConnexionsParCompte ON HistoriqueConnexions (Compte, Id);

                CREATE TABLE IF NOT EXISTS HistoriqueCompte (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Compte INTEGER NOT NULL,
                    Quand TEXT NOT NULL,
                    Evenement TEXT NOT NULL,
                    Details TEXT NOT NULL DEFAULT '',
                    Ip TEXT NOT NULL DEFAULT ''
                );
                CREATE INDEX IF NOT EXISTS EvenementsParCompte ON HistoriqueCompte (Compte, Id);

                CREATE TABLE IF NOT EXISTS JetonsCompte (
                    Empreinte TEXT PRIMARY KEY,
                    Compte INTEGER NOT NULL,
                    But TEXT NOT NULL,
                    Donnee TEXT NOT NULL DEFAULT '',
                    CreeLe TEXT NOT NULL,
                    ExpireLe TEXT NOT NULL,
                    UtiliseLe TEXT
                );
                CREATE INDEX IF NOT EXISTS JetonsParCompte ON JetonsCompte (Compte, But);

                CREATE TABLE IF NOT EXISTS DefisConnexion (
                    Empreinte TEXT PRIMARY KEY,
                    Compte INTEGER NOT NULL UNIQUE,
                    Genre TEXT NOT NULL,
                    But TEXT NOT NULL DEFAULT '',
                    CodeEmpreinte TEXT NOT NULL DEFAULT '',
                    CreeLe TEXT NOT NULL,
                    ExpireLe TEXT NOT NULL,
                    Essais INTEGER NOT NULL,
                    Espace TEXT NOT NULL,
                    Appareil TEXT NOT NULL DEFAULT '',
                    NomAppareil TEXT NOT NULL DEFAULT '',
                    Reste INTEGER NOT NULL DEFAULT 0,
                    Ip TEXT NOT NULL DEFAULT '',
                    Pays TEXT NOT NULL DEFAULT '',
                    Ville TEXT NOT NULL DEFAULT '',
                    Operateur TEXT NOT NULL DEFAULT '',
                    AppareilNouveau INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS EmailsEnvoyes (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Compte INTEGER NOT NULL,
                    Quand TEXT NOT NULL,
                    Genre TEXT NOT NULL,
                    Destinataire TEXT NOT NULL,
                    Sujet TEXT NOT NULL,
                    Texte TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS EmailsParCompte ON EmailsEnvoyes (Compte, Genre, Id);

                CREATE TABLE IF NOT EXISTS Restrictions (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Compte INTEGER NOT NULL,
                    Genre TEXT NOT NULL,
                    Debut TEXT NOT NULL,
                    Fin TEXT,
                    Motif TEXT NOT NULL DEFAULT '',
                    Source TEXT NOT NULL DEFAULT '',
                    LeveeLe TEXT,
                    LeveePar TEXT NOT NULL DEFAULT ''
                );
                CREATE INDEX IF NOT EXISTS RestrictionsParCompte ON Restrictions (Compte, Genre);
            "),
            ("droits-1", @"
                ALTER TABLE Accounts ADD COLUMN RoleStaff INTEGER;
                CREATE TABLE IF NOT EXISTS RolesStaff (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Cle TEXT NOT NULL UNIQUE,
                    Nom TEXT NOT NULL,
                    Niveau INTEGER NOT NULL,
                    Rang INTEGER NOT NULL,
                    HorsStaff INTEGER NOT NULL DEFAULT 0,
                    Systeme INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS RoleDroits (
                    Role INTEGER NOT NULL,
                    Droit TEXT NOT NULL,
                    PRIMARY KEY (Role, Droit)
                );
                CREATE TABLE IF NOT EXISTS DroitsParCompte (
                    Compte INTEGER NOT NULL,
                    Droit TEXT NOT NULL,
                    Accorde INTEGER NOT NULL,
                    Motif TEXT NOT NULL DEFAULT '',
                    Par TEXT NOT NULL DEFAULT '',
                    Quand TEXT NOT NULL,
                    PRIMARY KEY (Compte, Droit)
                );
                CREATE TABLE IF NOT EXISTS ReglesDroits (
                    Droit TEXT PRIMARY KEY,
                    DoubleValidation INTEGER NOT NULL DEFAULT 0,
                    TresGrave INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS CumulDons (
                    Compte INTEGER NOT NULL,
                    Jour TEXT NOT NULL,
                    Kamas INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (Compte, Jour)
                );
                CREATE TABLE IF NOT EXISTS DemandesValidation (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Droit TEXT NOT NULL,
                    Action TEXT NOT NULL,
                    Cible TEXT NOT NULL DEFAULT '',
                    Resume TEXT NOT NULL DEFAULT '',
                    Demandeur INTEGER NOT NULL,
                    NomDemandeur TEXT NOT NULL DEFAULT '',
                    Origine TEXT NOT NULL,
                    CreeLe TEXT NOT NULL,
                    ExpireLe TEXT NOT NULL,
                    Etat TEXT NOT NULL,
                    Valideur INTEGER NOT NULL DEFAULT 0,
                    NomValideur TEXT NOT NULL DEFAULT '',
                    TraiteeLe TEXT,
                    Motif TEXT NOT NULL DEFAULT ''
                );
                CREATE INDEX IF NOT EXISTS DemandesParEtat ON DemandesValidation (Etat, Id);
            "),
        };

        /// <summary>Les colonnes ajoutées à <c>Accounts</c> : nom et déclaration.</summary>
        private static readonly (string Nom, string Declaration)[] Colonnes =
        {
            ("Email", "TEXT"),
            ("EmailCanonique", "TEXT"),
            ("EmailRessemblance", "TEXT"),
            ("EmailVerifieLe", "TEXT"),
            ("EmailEnAttente", "TEXT"),
            ("ExceptionEmail", "INTEGER NOT NULL DEFAULT 0"),
            ("PseudoCanon", "TEXT"),
            ("Etat", "TEXT NOT NULL DEFAULT 'actif'"),
            ("EtatMotif", "TEXT NOT NULL DEFAULT ''"),
            ("EtatDepuis", "TEXT"),
            ("TotpChiffre", "TEXT"),
            ("TotpEnAttente", "TEXT"),
            ("TotpDernierPas", "INTEGER"),
            ("TotpActiveLe", "TEXT"),
            ("RecupEmpreinte", "TEXT"),
            ("MulticompteAutorise", "INTEGER NOT NULL DEFAULT 0"),
            ("VpnAutorise", "INTEGER NOT NULL DEFAULT 0"),
            ("CodeChaqueIp", "INTEGER NOT NULL DEFAULT 0"),
            ("IndiceIpMobile", "INTEGER NOT NULL DEFAULT 0"),
            ("CompteJoueur", "INTEGER"),
            ("Foyer", "INTEGER"),
            ("CreeLe", "TEXT"),
            ("DerniereConnexion", "TEXT"),
            ("MotDePasseChangeLe", "TEXT"),
            ("EmailChangeLe", "TEXT"),
            ("ToutDeconnecteLe", "TEXT"),
        };

        public static void Appliquer(SqliteConnection connexion)
        {
            using (var creer = connexion.CreateCommand())
            {
                creer.CommandText = "CREATE TABLE IF NOT EXISTS AstresangMigrations (Name TEXT PRIMARY KEY, AppliedAt TEXT NOT NULL);";
                creer.ExecuteNonQuery();
            }

            foreach (var (nom, sql) in Liste)
            {
                if (Faite(connexion, nom)) continue;
                using var transaction = connexion.BeginTransaction();

                if (nom == "comptes-1-colonnes") AjouterColonnes(connexion, transaction);
                else Executer(connexion, transaction, sql);

                using (var noter = connexion.CreateCommand())
                {
                    noter.Transaction = transaction;
                    noter.CommandText = "INSERT INTO AstresangMigrations (Name, AppliedAt) VALUES ($n, $q);";
                    noter.Parameters.AddWithValue("$n", nom);
                    noter.Parameters.AddWithValue("$q", DateTimeOffset.UtcNow.ToString("O"));
                    noter.ExecuteNonQuery();
                }
                transaction.Commit();
                Console.WriteLine($"[Comptes] Migration {nom} faite.");
            }
        }

        private static void AjouterColonnes(SqliteConnection connexion, SqliteTransaction transaction)
        {
            var existantes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var mirar = connexion.CreateCommand())
            {
                mirar.Transaction = transaction;
                mirar.CommandText = "PRAGMA table_info(Accounts);";
                using var lector = mirar.ExecuteReader();
                while (lector.Read()) existantes.Add(lector.GetString(1));
            }

            foreach (var (nom, declaration) in Colonnes)
                if (!existantes.Contains(nom))
                    Executer(connexion, transaction, $"ALTER TABLE Accounts ADD COLUMN {nom} {declaration};");

            // Le pseudo unique, sans majuscules : le plus ancien garde le sien si deux comptes d'avant
            // ont le même. L'autre reste sans clé d'unicité : on ne change le nom de personne ici.
            Executer(connexion, transaction, @"
                UPDATE Accounts SET PseudoCanon = LOWER(TRIM(Nickname))
                WHERE Id IN (SELECT MIN(Id) FROM Accounts GROUP BY LOWER(TRIM(Nickname)));
                CREATE UNIQUE INDEX IF NOT EXISTS AccountsPseudoUnique ON Accounts (PseudoCanon) WHERE PseudoCanon IS NOT NULL;
                CREATE UNIQUE INDEX IF NOT EXISTS AccountsEmailUnique ON Accounts (EmailCanonique)
                    WHERE EmailCanonique IS NOT NULL AND ExceptionEmail = 0;
                CREATE INDEX IF NOT EXISTS AccountsRessemblance ON Accounts (EmailRessemblance);
                CREATE INDEX IF NOT EXISTS AccountsEmailCanonique ON Accounts (EmailCanonique);");
        }

        private static bool Faite(SqliteConnection connexion, string nom)
        {
            using var regarder = connexion.CreateCommand();
            regarder.CommandText = "SELECT 1 FROM AstresangMigrations WHERE Name = $n LIMIT 1;";
            regarder.Parameters.AddWithValue("$n", nom);
            return regarder.ExecuteScalar() != null;
        }

        private static void Executer(SqliteConnection connexion, SqliteTransaction transaction, string sql)
        {
            using var commande = connexion.CreateCommand();
            commande.Transaction = transaction;
            commande.CommandText = sql;
            commande.ExecuteNonQuery();
        }
    }
}
