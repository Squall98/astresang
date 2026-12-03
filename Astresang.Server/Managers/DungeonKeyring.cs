using System;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// The free entry the keyring gives: one per dungeon, back 48 hours after it was used (24 with
    /// the VIP).
    /// </summary>
    /// <remarks>
    /// Étape D1a-23, décisions S4.12 et RF.43 : <b>48 h par donjon, 24 h avec le VIP</b>, réglables
    /// (<c>trousseau.recharge_heures</c>, <c>trousseau.recharge_vip_heures</c>).
    ///
    /// The client's own help text, translation 1189621, says something else -- "una entrada gratis
    /// en cada mazmorra, una vez por semana [...] se reinicia todos los martes" -- and this class
    /// used to follow it. That was Ankama's rule from 2.45 to 2.69; Astresang's is the cahier's
    /// (6.4), and it is a rolling delay, not a fixed weekday: whoever enters on Wednesday at 20:00
    /// gets the door back on Friday at 20:00.
    ///
    /// Still per dungeon and not per keyring: using it on one door does not close the others.
    ///
    /// Stored in its own table, <c>TrousseauRecharges</c>, with the moment the door opens again.
    /// The old <c>CharacterKeyring</c> held a week key and is no longer read; it was empty on every
    /// base this was written against.
    ///
    /// The divine-dimension exception needs no code. Whether a dungeon takes the keyring is in the
    /// game's own data as <c>availableOnKeyring</c> — 107 of the 187 do — and
    /// <see cref="DungeonManager.Dungeon.OnKeyring"/> already carries it.
    /// </remarks>
    public static class DungeonKeyring
    {
        /// <summary>
        /// Si ce personnage a le VIP. Le VIP n'existe pas encore (S11, RF.43) : toujours non.
        /// </summary>
        public static bool EstVip(long characterId) => false;

        /// <summary>Le délai de recharge pour ce joueur, d'après les réglages.</summary>
        public static TimeSpan Recharge(bool vip)
            => TimeSpan.FromHours(Reglages.ReglagesServeur.Entier(
                vip ? "trousseau.recharge_vip_heures" : "trousseau.recharge_heures"));

        /// <summary>
        /// D1b-237 (DV.18x) : le délai pour une entrée faite maintenant. Par défaut comme l'officiel
        /// (<c>trousseau.recharge_le_mardi</c> à oui) : la porte rouvre au prochain mardi, à l'heure
        /// <c>trousseau.mardi_heure</c> ; à non, le délai glissant en heures d'avant (D1a-23).
        /// </summary>
        public static TimeSpan Recharge(bool vip, DateTime now)
        {
            bool mardi = true;
            int heure = 7;
            try
            {
                mardi = Reglages.ReglagesServeur.Booleen("trousseau.recharge_le_mardi");
                heure = (int)Reglages.ReglagesServeur.Entier("trousseau.mardi_heure");
            }
            catch { }
            return mardi ? ProchainMardi(now, heure) - now : Recharge(vip);
        }

        /// <summary>Le prochain mardi à <paramref name="heure"/>, strictement après <paramref name="now"/>.</summary>
        public static DateTime ProchainMardi(DateTime now, int heure)
        {
            var jour = now.Date.AddHours(Math.Clamp(heure, 0, 23));
            int jours = ((int)DayOfWeek.Tuesday - (int)jour.DayOfWeek + 7) % 7;
            var t = jour.AddDays(jours);
            return t <= now ? t.AddDays(7) : t;
        }

        /// <summary>Quand la porte rouvre, pour une entrée faite à <paramref name="used"/>.</summary>
        public static DateTime AvailableAgain(DateTime used, TimeSpan recharge) => used + recharge;

        /// <summary>
        /// Whether this character still has the keyring's free entry for this dungeon now.
        /// </summary>
        /// <remarks>
        /// A database that cannot be read answers YES. The alternative is a player locked out of
        /// content by a logging failure, which is a worse outcome than a free extra entry.
        /// </remarks>
        public static bool FreeEntryLeft(long characterId, int dungeonId, DateTime now)
            => FreeEntryLeft(DatabaseManager.WorldConnectionString, characterId, dungeonId, now);

        internal static bool FreeEntryLeft(string connectionString, long characterId, int dungeonId, DateTime now)
        {
            var back = NextFreeEntry(connectionString, characterId, dungeonId);
            return back == null || now >= back.Value;
        }

        /// <summary>When the free entry comes back, or null when it is there already.</summary>
        public static DateTime? NextFreeEntry(long characterId, int dungeonId)
            => NextFreeEntry(DatabaseManager.WorldConnectionString, characterId, dungeonId);

        internal static DateTime? NextFreeEntry(string connectionString, long characterId, int dungeonId)
        {
            if (characterId <= 0 || dungeonId <= 0) return null;

            try
            {
                using var connection = Open(connectionString);
                using var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT DisponibleLe FROM TrousseauRecharges WHERE CharacterId = $c AND DungeonId = $d;";
                command.Parameters.AddWithValue("$c", characterId);
                command.Parameters.AddWithValue("$d", dungeonId);

                return command.ExecuteScalar() is string s
                       && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)
                    ? when
                    : null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Donjon] Lecture du trousseau impossible : {ex.Message}");
                return null;
            }
        }

        /// <summary>Writes down that the free entry has been used now.</summary>
        public static void SpendFreeEntry(long characterId, int dungeonId, DateTime now)
            => SpendFreeEntry(DatabaseManager.WorldConnectionString, characterId, dungeonId, now,
                              Recharge(EstVip(characterId), now));

        internal static void SpendFreeEntry(string connectionString, long characterId, int dungeonId,
                                            DateTime now, TimeSpan recharge)
        {
            if (characterId <= 0 || dungeonId <= 0) return;

            try
            {
                using var connection = Open(connectionString);
                using var command = connection.CreateCommand();
                command.CommandText =
                    "INSERT INTO TrousseauRecharges (CharacterId, DungeonId, DisponibleLe) VALUES ($c, $d, $w) " +
                    "ON CONFLICT (CharacterId, DungeonId) DO UPDATE SET DisponibleLe = $w;";
                command.Parameters.AddWithValue("$c", characterId);
                command.Parameters.AddWithValue("$d", dungeonId);
                command.Parameters.AddWithValue("$w",
                    AvailableAgain(now, recharge).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Donjon] Écriture du trousseau impossible : {ex.Message}");
            }
        }

        /// <summary>La base, avec la table créée au premier usage (rien à toucher dans DatabaseManager).</summary>
        private static SqliteConnection Open(string connectionString)
        {
            var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var create = connection.CreateCommand();
            create.CommandText =
                "CREATE TABLE IF NOT EXISTS TrousseauRecharges (" +
                " CharacterId INTEGER NOT NULL, DungeonId INTEGER NOT NULL, DisponibleLe TEXT NOT NULL," +
                " PRIMARY KEY (CharacterId, DungeonId));";
            create.ExecuteNonQuery();
            return connection;
        }

        /// <summary>« 31 h 05 » : le temps qui reste, pour le dire au joueur.</summary>
        public static string Remaining(DateTime now, DateTime back)
        {
            var left = back - now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            int minutes = (int)Math.Ceiling(left.TotalMinutes);
            return $"{minutes / 60} h {minutes % 60:00}";
        }
    }
}
