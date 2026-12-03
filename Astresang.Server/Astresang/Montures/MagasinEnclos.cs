using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>
    /// La table <c>Enclos</c> de world.db (étape D1b-293) : les jauges des enclos de chaque personnage. Créée par le module
    /// (avec la table <c>Rides</c>, <see cref="MagasinMontures.Ouvrir"/>), jamais par <c>DatabaseManager</c>.
    /// </summary>
    internal static class MagasinEnclos
    {
        internal const string Schema = @"
CREATE TABLE IF NOT EXISTS Enclos (
    Personnage INTEGER NOT NULL,
    Numero INTEGER NOT NULL,
    Jauges TEXT NOT NULL DEFAULT '0,0,0,0,0,0',
    Actives TEXT NOT NULL DEFAULT '',
    DernierTick INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (Personnage, Numero)
);";

        private static string Texte(IEnumerable<int> l) => string.Join(",", l.Select(x => x.ToString(CultureInfo.InvariantCulture)));

        private static List<int> Entiers(string? s)
            => (s ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(x => int.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0).ToList();

        /// <summary>L'enclos d'un personnage ; un enclos jamais touché a ses jauges vides.</summary>
        internal static EtatEnclos Lire(long personnage, int numero)
        {
            using var c = MagasinMontures.Ouvrir();
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Jauges, Actives, DernierTick FROM Enclos WHERE Personnage = $p AND Numero = $n;";
            cmd.Parameters.AddWithValue("$p", personnage);
            cmd.Parameters.AddWithValue("$n", numero);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return new EtatEnclos { Personnage = personnage, Numero = numero };
            var v = Entiers(r.GetString(0));
            while (v.Count < 6) v.Add(0);
            return new EtatEnclos
            {
                Personnage = personnage, Numero = numero, Valeurs = v.Take(6).ToArray(),
                Actives = Entiers(r.GetString(1)).Where(j => j is >= 1 and <= 6).Distinct().ToList(), DernierTick = r.GetInt64(2),
            };
        }

        internal static void Ecrire(EtatEnclos e, SqliteConnection? cx = null, SqliteTransaction? tx = null)
        {
            using var propre = cx == null ? MagasinMontures.Ouvrir() : null;
            var c = cx ?? propre!;
            var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO Enclos (Personnage, Numero, Jauges, Actives, DernierTick) VALUES ($p, $n, $j, $a, $t)
                                ON CONFLICT(Personnage, Numero) DO UPDATE SET Jauges = $j, Actives = $a, DernierTick = $t;";
            cmd.Parameters.AddWithValue("$p", e.Personnage);
            cmd.Parameters.AddWithValue("$n", e.Numero);
            cmd.Parameters.AddWithValue("$j", Texte(e.Valeurs));
            cmd.Parameters.AddWithValue("$a", Texte(e.Actives));
            cmd.Parameters.AddWithValue("$t", e.DernierTick);
            cmd.ExecuteNonQuery();
        }

        /// <summary>Les enclos qui ont une jauge active (ceux que le tick fait avancer).</summary>
        internal static List<(long Personnage, int Numero)> Actifs()
        {
            using var c = MagasinMontures.Ouvrir();
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Personnage, Numero FROM Enclos WHERE Actives <> '';";
            var l = new List<(long, int)>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) l.Add((r.GetInt64(0), r.GetInt32(1)));
            return l;
        }

        /// <summary>L'enclos et ses montures écrits ensemble (après des ticks).</summary>
        internal static void EcrireAvancee(EtatEnclos e, IEnumerable<Monture> montures)
        {
            using var c = MagasinMontures.Ouvrir();
            using var tx = c.BeginTransaction();
            Ecrire(e, c, tx);
            foreach (var m in montures) MagasinMontures.Ecrire(m, c, tx);
            tx.Commit();
        }
    }
}
