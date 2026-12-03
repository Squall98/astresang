using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Transformations
{
    /// <summary>
    /// L'état « transformé » en base (étape D1b-288) : une ligne par personnage dans world.db, table
    /// <c>Transformations</c>, créée par le module (pas par DatabaseManager).
    /// </summary>
    public sealed class MagasinTransformations
    {
        private readonly string _connexion;

        public MagasinTransformations(string connexion) => _connexion = connexion;

        public void CreerTable()
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS Transformations (
                    Personnage   INTEGER PRIMARY KEY,
                    Objet        INTEGER NOT NULL DEFAULT 0,
                    Monstre      INTEGER NOT NULL DEFAULT 0,
                    Apparence    INTEGER NOT NULL DEFAULT 0,
                    Paroles      INTEGER NOT NULL DEFAULT 0,
                    Restrictions TEXT    NOT NULL DEFAULT '',
                    Combats      INTEGER NOT NULL DEFAULT -1,
                    Fin          INTEGER NOT NULL DEFAULT 0,
                    Depuis       INTEGER NOT NULL DEFAULT 0);";
            t.ExecuteNonQuery();
        }

        public EtatTransformation? Lire(long personnage)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Objet, Monstre, Apparence, Paroles, Restrictions, Combats, Fin, Depuis " +
                            "FROM Transformations WHERE Personnage = $p;";
            q.Parameters.AddWithValue("$p", personnage);
            using var r = q.ExecuteReader();
            if (!r.Read()) return null;
            return new EtatTransformation(personnage, r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3),
                                          r.IsDBNull(4) ? "" : r.GetString(4), r.GetInt32(5), r.GetInt64(6), r.GetInt64(7));
        }

        public void Ecrire(EtatTransformation e)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"INSERT OR REPLACE INTO Transformations
                (Personnage, Objet, Monstre, Apparence, Paroles, Restrictions, Combats, Fin, Depuis)
                VALUES ($p, $o, $m, $a, $pa, $r, $c, $f, $d);";
            q.Parameters.AddWithValue("$p", e.Personnage);
            q.Parameters.AddWithValue("$o", e.Objet);
            q.Parameters.AddWithValue("$m", e.Monstre);
            q.Parameters.AddWithValue("$a", e.Apparence);
            q.Parameters.AddWithValue("$pa", e.Paroles);
            q.Parameters.AddWithValue("$r", e.Restrictions ?? "");
            q.Parameters.AddWithValue("$c", e.Combats);
            q.Parameters.AddWithValue("$f", e.Fin);
            q.Parameters.AddWithValue("$d", e.Depuis);
            q.ExecuteNonQuery();
        }

        public void Effacer(long personnage)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "DELETE FROM Transformations WHERE Personnage = $p;";
            q.Parameters.AddWithValue("$p", personnage);
            q.ExecuteNonQuery();
        }

        /// <summary>Les lignes du modèle d'un objet : ItemTemplates.possibleEffects → ItemEffects (world.db).</summary>
        public static List<LigneModele> LignesDuModele(SqliteConnection c, int gid)
        {
            var lignes = new List<LigneModele>();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Data FROM ItemTemplates WHERE Id = $g;";
            t.Parameters.AddWithValue("$g", gid);
            if (t.ExecuteScalar() is not string data) return lignes;
            using var doc = System.Text.Json.JsonDocument.Parse(data);
            if (!doc.RootElement.TryGetProperty("possibleEffects", out var pe) || !pe.TryGetProperty("Array", out var arr))
                return lignes;
            foreach (var x in arr.EnumerateArray())
            {
                if (!x.TryGetProperty("rid", out var rid)) continue;
                using var q = c.CreateCommand();
                q.CommandText = "SELECT EffectId, DiceNum, DiceSide, Value FROM ItemEffects WHERE Rid = $r;";
                q.Parameters.AddWithValue("$r", rid.GetInt64());
                using var r = q.ExecuteReader();
                if (r.Read()) lignes.Add(new LigneModele(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3)));
            }
            return lignes;
        }

        public static string? LookDuMonstre(SqliteConnection c, int monstre)
        {
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Look FROM MonsterTemplates WHERE Id = $m;";
            q.Parameters.AddWithValue("$m", monstre);
            return q.ExecuteScalar() as string;
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }
    }
}
