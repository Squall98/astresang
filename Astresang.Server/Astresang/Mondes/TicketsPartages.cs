using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Astresang.Launcher;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Mondes
{
    /// <summary>
    /// Les tickets d'entrée d'un monde qui tourne dans un autre processus (étape D1b-04) : le serveur
    /// de connexion de l'officiel les dépose dans auth.db, que les deux mondes partagent, et le monde
    /// de test les reprend. Même règle que les tickets en mémoire : usage unique, 5 minutes, liés à un
    /// compte, un monde et une langue. Seule l'empreinte (SHA-256) du ticket est écrite.
    /// </summary>
    public static class TicketsPartages
    {
        /// <summary>Pour les tests : une autre base que l'auth.db de cette copie.</summary>
        internal static string? CheminEssai;

        private static string Chaine => new SqliteConnectionStringBuilder
        {
            DataSource = CheminEssai ?? Paths.AuthDb,
            Pooling = false,
            DefaultTimeout = 5,
        }.ToString();

        private static SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(Chaine);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE IF NOT EXISTS TicketsMondes (" +
                " Empreinte TEXT PRIMARY KEY, Compte INTEGER NOT NULL, Serveur INTEGER NOT NULL," +
                " Langue TEXT NOT NULL, Cree TEXT NOT NULL);";
            cmd.ExecuteNonQuery();
            return c;
        }

        internal static string Empreinte(string ticket)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket.Trim().ToLowerInvariant())));

        /// <summary>Dépose le ticket pour l'autre monde. Une base en panne : faux (le joueur réessaie).</summary>
        public static bool Deposer(SessionRegistry.Ticket ticket)
        {
            try
            {
                using var c = Ouvrir();
                using var purge = c.CreateCommand();
                purge.CommandText = "DELETE FROM TicketsMondes WHERE Cree < $avant;";
                purge.Parameters.AddWithValue("$avant", DateTime.UtcNow.AddMinutes(-30).ToString("o", CultureInfo.InvariantCulture));
                purge.ExecuteNonQuery();

                using var cmd = c.CreateCommand();
                cmd.CommandText = "INSERT INTO TicketsMondes (Empreinte, Compte, Serveur, Langue, Cree) VALUES ($e, $c, $s, $l, $d);";
                cmd.Parameters.AddWithValue("$e", Empreinte(ticket.Value));
                cmd.Parameters.AddWithValue("$c", ticket.AccountId);
                cmd.Parameters.AddWithValue("$s", ticket.ServerId);
                cmd.Parameters.AddWithValue("$l", ticket.Language);
                cmd.Parameters.AddWithValue("$d", ticket.Created.ToString("o", CultureInfo.InvariantCulture));
                cmd.ExecuteNonQuery();
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Mondes] Ticket du monde {ticket.ServerId} non déposé dans auth.db : {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// « Retour à la liste » : le numéro de monde des jetons de retour, qui ne visent aucun monde
        /// mais le serveur de connexion de l'officiel.
        /// </summary>
        public const int Retour = 0;

        /// <summary>Durée de vie d'un jeton de retour : le jeu le présente dans la seconde qui suit.</summary>
        public static readonly TimeSpan RetourExpiration = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Le monde de test renvoie le jeu à la liste des serveurs (« Changer de serveur ») : le jeu
        /// présentera au serveur de connexion de l'officiel l'id de session donné par le monde de test.
        /// Il est déposé ici pour que l'officiel le reconnaisse (étape D1b-04).
        /// </summary>
        public static bool DeposerRetour(long compte, string idSession)
            => Deposer(new SessionRegistry.Ticket
            {
                Value = idSession,
                AccountId = compte,
                ServerId = Retour,
                Language = "",
                Created = DateTime.UtcNow,
            });

        /// <summary>Le compte d'un jeton de retour déposé par le monde de test (brûlé), ou 0.</summary>
        public static long PrendreRetour(string? valeur)
            => string.IsNullOrWhiteSpace(valeur) ? 0 : Prendre(valeur, Retour, RetourExpiration)?.AccountId ?? 0;

        /// <summary>
        /// Reprend (et brûle) un ticket déposé pour <paramref name="monde"/>. Null s'il n'existe pas,
        /// s'il est périmé ou s'il vise un autre monde : un ticket du monde de test ne fait pas entrer
        /// dans l'officiel.
        /// </summary>
        public static SessionRegistry.Ticket? Prendre(string valeur, int monde, TimeSpan expiration)
        {
            if (string.IsNullOrWhiteSpace(valeur)) return null;
            try
            {
                using var c = Ouvrir();
                using var tx = c.BeginTransaction(System.Data.IsolationLevel.Serializable);
                string empreinte = Empreinte(valeur);

                long compte; int serveur; string langue; DateTime cree;
                using (var lire = c.CreateCommand())
                {
                    lire.Transaction = tx;
                    lire.CommandText = "SELECT Compte, Serveur, Langue, Cree FROM TicketsMondes WHERE Empreinte = $e;";
                    lire.Parameters.AddWithValue("$e", empreinte);
                    using var r = lire.ExecuteReader();
                    if (!r.Read()) return null;
                    compte = r.GetInt64(0);
                    serveur = r.GetInt32(1);
                    langue = r.GetString(2);
                    cree = DateTime.Parse(r.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                }
                if (serveur != monde) return null; // pas brûlé : il reste à son monde

                using (var bruler = c.CreateCommand())
                {
                    bruler.Transaction = tx;
                    bruler.CommandText = "DELETE FROM TicketsMondes WHERE Empreinte = $e;";
                    bruler.Parameters.AddWithValue("$e", empreinte);
                    if (bruler.ExecuteNonQuery() != 1) return null;
                }
                tx.Commit();

                if (DateTime.UtcNow - cree.ToUniversalTime() > expiration) return null;
                return new SessionRegistry.Ticket
                {
                    Value = valeur.Trim(),
                    AccountId = compte,
                    ServerId = serveur,
                    Language = langue,
                    Created = cree.ToUniversalTime(),
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Mondes] Ticket partagé illisible : {ex.Message}");
                return null;
            }
        }
    }
}
