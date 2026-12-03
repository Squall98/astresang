using System;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.DiscordDuJeu
{
    /// <summary>Un lien Discord ↔ compte, actif (<see cref="RetireLe"/> vide) ou retiré (DP-24b : vu par le staff).</summary>
    public sealed record LienDiscord(string DiscordId, long Compte, DateTime LieLe, DateTime? RetireLe);

    /// <summary>
    /// Le lien facultatif entre un compte de jeu et un compte Discord (décision 2.7), dans <c>auth.db</c> (étape DP-24) :
    /// l'espace joueur fabrique un code à usage unique, le joueur le tape avec <c>/lier</c> sur Discord. Rien ne s'efface :
    /// un lien retiré garde sa date de fin. Un compte Discord a un seul lien actif, un compte de jeu aussi.
    /// </summary>
    public sealed class MagasinLiensDiscord
    {
        /// <summary>Lettres sans ambiguïté (ni 0/O, ni 1/I/L) : le code se recopie à la main.</summary>
        private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        public const int LongueurCode = 8;

        private readonly string _connexion;
        private readonly Func<DateTime> _horloge;

        public MagasinLiensDiscord(string connexion, Func<DateTime>? horloge = null)
        {
            _connexion = connexion;
            _horloge = horloge ?? (() => DateTime.UtcNow);
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS LiensDiscord (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    DiscordId TEXT NOT NULL,
                    Compte INTEGER NOT NULL,
                    LieLe TEXT NOT NULL,
                    RetireLe TEXT);
                CREATE INDEX IF NOT EXISTS IX_LiensDiscord_Discord ON LiensDiscord(DiscordId, RetireLe);
                CREATE INDEX IF NOT EXISTS IX_LiensDiscord_Compte ON LiensDiscord(Compte, RetireLe);
                CREATE TABLE IF NOT EXISTS CodesLienDiscord (
                    Code TEXT PRIMARY KEY,
                    Compte INTEGER NOT NULL,
                    CreeLe TEXT NOT NULL,
                    ExpireLe TEXT NOT NULL,
                    UtiliseLe TEXT);";
            t.ExecuteNonQuery();
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }

        private static string Date(DateTime d) => d.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        /// <summary>Un identifiant Discord : un nombre (« snowflake ») de 17 à 20 chiffres.</summary>
        public static bool IdentifiantValide(string? id)
            => id is { Length: >= 15 and <= 21 } && ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _);

        /// <summary>Un code neuf pour ce compte, valable <paramref name="minutes"/> ; les anciens non utilisés de ce compte tombent.</summary>
        public string CreerCode(long compte, int minutes)
        {
            if (compte <= 0) throw new ArgumentOutOfRangeException(nameof(compte));
            var maintenant = _horloge();
            Span<char> lettres = stackalloc char[LongueurCode];
            for (int i = 0; i < lettres.Length; i++) lettres[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            string code = new string(lettres);

            using var c = Ouvrir();
            using var tr = c.BeginTransaction();
            using (var vieux = c.CreateCommand())
            {
                vieux.Transaction = tr;
                vieux.CommandText = "UPDATE CodesLienDiscord SET ExpireLe = $le WHERE Compte = $c AND UtiliseLe IS NULL AND ExpireLe > $le";
                vieux.Parameters.AddWithValue("$c", compte);
                vieux.Parameters.AddWithValue("$le", Date(maintenant));
                vieux.ExecuteNonQuery();
            }
            using (var neuf = c.CreateCommand())
            {
                neuf.Transaction = tr;
                neuf.CommandText = "INSERT INTO CodesLienDiscord (Code, Compte, CreeLe, ExpireLe) VALUES ($code, $c, $le, $exp)";
                neuf.Parameters.AddWithValue("$code", code);
                neuf.Parameters.AddWithValue("$c", compte);
                neuf.Parameters.AddWithValue("$le", Date(maintenant));
                neuf.Parameters.AddWithValue("$exp", Date(maintenant.AddMinutes(Math.Max(1, minutes))));
                neuf.ExecuteNonQuery();
            }
            tr.Commit();
            return code;
        }

        /// <summary>
        /// Lie ce compte Discord au compte du code (une seule fois, avant expiration). Les liens précédents de l'un et de
        /// l'autre sont retirés. Rend le compte de jeu lié, ou 0 si le code ne vaut rien.
        /// </summary>
        public long Lier(string discordId, string? code)
        {
            if (!IdentifiantValide(discordId)) return 0;
            string propre = (code ?? "").Trim().ToUpperInvariant().Replace("-", "").Replace(" ", "");
            if (propre.Length != LongueurCode) return 0;
            string maintenant = Date(_horloge());

            using var c = Ouvrir();
            using var tr = c.BeginTransaction();
            long compte;
            using (var lire = c.CreateCommand())
            {
                lire.Transaction = tr;
                lire.CommandText = "UPDATE CodesLienDiscord SET UtiliseLe = $le WHERE Code = $code AND UtiliseLe IS NULL AND ExpireLe > $le RETURNING Compte";
                lire.Parameters.AddWithValue("$code", propre);
                lire.Parameters.AddWithValue("$le", maintenant);
                compte = lire.ExecuteScalar() is long n ? n : 0;
            }
            if (compte <= 0) return 0;
            using (var retirer = c.CreateCommand())
            {
                retirer.Transaction = tr;
                retirer.CommandText = "UPDATE LiensDiscord SET RetireLe = $le WHERE RetireLe IS NULL AND (DiscordId = $d OR Compte = $c)";
                retirer.Parameters.AddWithValue("$le", maintenant);
                retirer.Parameters.AddWithValue("$d", discordId);
                retirer.Parameters.AddWithValue("$c", compte);
                retirer.ExecuteNonQuery();
            }
            using (var lier = c.CreateCommand())
            {
                lier.Transaction = tr;
                lier.CommandText = "INSERT INTO LiensDiscord (DiscordId, Compte, LieLe) VALUES ($d, $c, $le)";
                lier.Parameters.AddWithValue("$d", discordId);
                lier.Parameters.AddWithValue("$c", compte);
                lier.Parameters.AddWithValue("$le", maintenant);
                lier.ExecuteNonQuery();
            }
            tr.Commit();
            return compte;
        }

        /// <summary>Le compte de jeu lié à ce compte Discord, ou 0.</summary>
        public long Compte(string? discordId)
        {
            if (!IdentifiantValide(discordId)) return 0;
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Compte FROM LiensDiscord WHERE DiscordId = $d AND RetireLe IS NULL ORDER BY Id DESC LIMIT 1";
            cmd.Parameters.AddWithValue("$d", discordId);
            return cmd.ExecuteScalar() is long n ? n : 0;
        }

        /// <summary>Le compte Discord lié à ce compte de jeu, ou null (pour l'espace joueur et le panel).</summary>
        public string? Discord(long compte)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT DiscordId FROM LiensDiscord WHERE Compte = $c AND RetireLe IS NULL ORDER BY Id DESC LIMIT 1";
            cmd.Parameters.AddWithValue("$c", compte);
            return cmd.ExecuteScalar() as string;
        }

        /// <summary>Le lien actif de ce compte de jeu (identifiant Discord complet et date), ou null : pour le staff (DP-24b).</summary>
        public LienDiscord? Lien(long compte)
        {
            foreach (var l in Historique(compte))
                if (l.RetireLe == null) return l;
            return null;
        }

        /// <summary>Tous les liens de ce compte, le plus récent d'abord (rien ne s'efface).</summary>
        public System.Collections.Generic.IReadOnlyList<LienDiscord> Historique(long compte)
        {
            var l = new System.Collections.Generic.List<LienDiscord>();
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT DiscordId, Compte, LieLe, RetireLe FROM LiensDiscord WHERE Compte = $c ORDER BY Id DESC LIMIT 50";
            cmd.Parameters.AddWithValue("$c", compte);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                l.Add(new LienDiscord(r.GetString(0), r.GetInt64(1), Lue(r.GetString(2)) ?? DateTime.MinValue, r.IsDBNull(3) ? null : Lue(r.GetString(3))));
            return l;
        }

        private static DateTime? Lue(string s)
            => DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d.ToUniversalTime() : null;

        /// <summary>Retire le lien de ce compte Discord. Vrai s'il y en avait un.</summary>
        public bool Retirer(string? discordId)
        {
            if (!IdentifiantValide(discordId)) return false;
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE LiensDiscord SET RetireLe = $le WHERE DiscordId = $d AND RetireLe IS NULL";
            cmd.Parameters.AddWithValue("$le", Date(_horloge()));
            cmd.Parameters.AddWithValue("$d", discordId);
            return cmd.ExecuteNonQuery() > 0;
        }

        public int CompterLiens()
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM LiensDiscord WHERE RetireLe IS NULL";
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }
}
