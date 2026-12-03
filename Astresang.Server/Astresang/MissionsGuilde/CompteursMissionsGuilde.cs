using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>
    /// Compteurs des missions de guilde pour les succès (étape D1b-282). Les critères des succès ne sont pas branchés ici :
    /// ils le seront par D1b-297, qui lira ces compteurs. Tout est relu dans world.db (tables du module), sans cache.
    /// </summary>
    public static class CompteursMissionsGuilde
    {
        private const string FaitesDuPersonnage = @"
            SELECT p.Mission FROM GuildeMissionsParticipants p
            WHERE p.Personnage = $p AND (
                EXISTS (SELECT 1 FROM GuildeMissionsReserve r WHERE r.Guilde = p.Guilde AND r.Semaine = p.Semaine AND r.Mission = p.Mission AND r.Faite = 1)
             OR EXISTS (SELECT 1 FROM GuildeMissionsSpeciales s WHERE s.Guilde = p.Guilde AND s.Semaine = p.Semaine AND s.Mission = p.Mission AND s.Faite = 1));";

        /// <summary>Missions faites auxquelles ce personnage a participé (une par mission et par semaine).</summary>
        public static int MissionsFaitesPar(long personnage)
        {
            int n = 0;
            Lire(FaitesDuPersonnage, personnage, _ => n++);
            return n;
        }

        /// <summary>Les mêmes, rangées par supercatégorie (1 Donjon … 6 Événements).</summary>
        public static IReadOnlyDictionary<int, int> MissionsFaitesParSupercategorie(long personnage)
        {
            var d = ServiceMissionsGuilde.Donnees();
            var parSc = new Dictionary<int, int>();
            Lire(FaitesDuPersonnage, personnage, mission =>
            {
                int sc = d.Missions.TryGetValue(mission, out var m) ? m.Supercategorie : 0;
                parSc[sc] = parSc.TryGetValue(sc, out int k) ? k + 1 : 1;
            });
            return parSc;
        }

        /// <summary>Guildatons remis au sac de ce personnage, toutes semaines (succès <c>NT</c>, étape D1b-297).</summary>
        public static long GuildatonsRemis(long personnage)
            => Scalaire("SELECT COALESCE(SUM(Jetons), 0) FROM GuildeMissionsMembres WHERE Personnage = $p AND Remis = 1;", personnage);

        /// <summary>Missions faites par la guilde, toutes semaines (réserve et missions d'événement).</summary>
        public static int MissionsFaitesGuilde(long guilde)
            => Scalaire(@"SELECT (SELECT COUNT(*) FROM GuildeMissionsReserve WHERE Guilde = $p AND Faite = 1)
                               + (SELECT COUNT(*) FROM GuildeMissionsSpeciales WHERE Guilde = $p AND Faite = 1);", guilde);

        /// <summary>Jalons atteints par la guilde, toutes semaines.</summary>
        public static int JalonsAtteints(long guilde)
            => Scalaire("SELECT COUNT(*) FROM GuildeMissionsJalons WHERE Guilde = $p;", guilde);

        private static int Scalaire(string sql, long p)
        {
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                using var cmd = c.CreateCommand();
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("$p", p);
                return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
            }
        }

        private static void Lire(string sql, long p, Action<int> chaque)
        {
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                using var cmd = c.CreateCommand();
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("$p", p);
                using SqliteDataReader r = cmd.ExecuteReader();
                while (r.Read()) chaque(r.GetInt32(0));
            }
        }
    }
}
