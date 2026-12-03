using System;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.XpGuilde
{
    /// <summary>
    /// Ce que l'XP donnée garde dans world.db : la part choisie par chaque personnage (table
    /// <c>GuildeXpDonnee</c>, à elle), et l'XP et le niveau des guildes et de chaque membre dans les
    /// colonnes qui existaient déjà (<c>Guilds.Experience</c>, <c>Guilds.Level</c>,
    /// <c>GuildMembers.Experience</c> = tout ce que ce membre a apporté).
    /// </summary>
    internal static class MagasinXpGuilde
    {
        private static readonly object _verrou = new();

        private static SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(GuildStore.ConnectionStringOverride ?? DatabaseManager.WorldConnectionString);
            c.Open();
            GuildStore.EnsureTables(c);
            var cmd = c.CreateCommand();
            cmd.CommandText = @"CREATE TABLE IF NOT EXISTS GuildeXpDonnee (
                                    Personnage INTEGER PRIMARY KEY,
                                    Pourcent INTEGER NOT NULL DEFAULT 0
                                );";
            cmd.ExecuteNonQuery();
            return c;
        }

        /// <summary>La part que ce personnage donne, en % (0 s'il n'a rien choisi).</summary>
        internal static int Pourcent(long personnage)
        {
            using var c = Ouvrir();
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Pourcent FROM GuildeXpDonnee WHERE Personnage = $p;";
            cmd.Parameters.AddWithValue("$p", personnage);
            object v = cmd.ExecuteScalar();
            return v is long l ? (int)l : 0;
        }

        internal static void FixerPourcent(long personnage, int pourcent)
        {
            using var c = Ouvrir();
            var cmd = c.CreateCommand();
            cmd.CommandText = @"INSERT INTO GuildeXpDonnee (Personnage, Pourcent) VALUES ($p, $v)
                                ON CONFLICT(Personnage) DO UPDATE SET Pourcent = $v;";
            cmd.Parameters.AddWithValue("$p", personnage);
            cmd.Parameters.AddWithValue("$v", pourcent);
            cmd.ExecuteNonQuery();
        }

        /// <summary>Le résultat d'un don : le niveau avant et après, et l'XP de la guilde après.</summary>
        internal readonly record struct Don(long Guilde, int NiveauAvant, int NiveauApres, long XpGuilde, long Recu);

        /// <summary>
        /// Ajoute <paramref name="recu"/> à la guilde et au membre, recalcule le niveau, en une seule
        /// transaction (deux combats qui finissent ensemble ne se marchent pas dessus).
        /// </summary>
        internal static Don Ajouter(long guilde, long personnage, long recu, ReglesXpGuilde regles)
        {
            lock (_verrou)
            {
                using var c = Ouvrir();
                using var t = c.BeginTransaction();
                var lire = c.CreateCommand();
                lire.Transaction = t;
                lire.CommandText = "SELECT Level, Experience FROM Guilds WHERE Id = $g;";
                lire.Parameters.AddWithValue("$g", guilde);
                int niveauAvant;
                long xp;
                using (var r = lire.ExecuteReader())
                {
                    if (!r.Read()) return new Don(guilde, 0, 0, 0, 0);
                    niveauAvant = r.GetInt32(0);
                    xp = r.GetInt64(1);
                }

                long nouvelle = regles.Plafonner(xp + Math.Max(0, recu));
                long ajoute = nouvelle - xp;
                // Jamais redescendre : une table de paliers changée ne retire pas un niveau gagné.
                int niveauApres = Math.Max(niveauAvant, regles.NiveauPour(nouvelle));

                var ecrire = c.CreateCommand();
                ecrire.Transaction = t;
                ecrire.CommandText = @"UPDATE Guilds SET Experience = $x, Level = $n WHERE Id = $g;
                                       UPDATE GuildMembers SET Experience = Experience + $a
                                        WHERE CharacterId = $p AND GuildId = $g;";
                ecrire.Parameters.AddWithValue("$x", nouvelle);
                ecrire.Parameters.AddWithValue("$n", niveauApres);
                ecrire.Parameters.AddWithValue("$g", guilde);
                ecrire.Parameters.AddWithValue("$a", Math.Max(0, ajoute));
                ecrire.Parameters.AddWithValue("$p", personnage);
                ecrire.ExecuteNonQuery();
                t.Commit();
                return new Don(guilde, niveauAvant, niveauApres, nouvelle, ajoute);
            }
        }
    }
}
