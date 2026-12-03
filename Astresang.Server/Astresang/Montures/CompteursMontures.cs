using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>
    /// Les compteurs des succès de l'élevage (étape D1b-294), pour le branchement des succès (étape D1b-297) : naissances du
    /// personnage, en tout et par génération, et accouplements. Table <c>RidesCompteurs</c> de world.db, créée par le module ;
    /// un compteur ne baisse jamais (une monture vendue ou extraite reste comptée).
    /// </summary>
    internal static class CompteursMontures
    {
        public const string Naissances = "naissances";
        public const string Accouplements = "accouplements";
        /// <summary>Clé des naissances d'une génération : <c>naissances.g&lt;n&gt;</c>.</summary>
        public static string NaissancesGeneration(int generation) => "naissances.g" + generation;

        /// <summary>Clé des naissances d'un modèle de monture, pour les succès <c>EB</c> (étape D1b-297) : <c>naissances.m&lt;n&gt;</c>.</summary>
        public static string NaissancesModele(int modele) => "naissances.m" + modele;

        /// <summary>Le modèle d'une clé <c>naissances.m&lt;n&gt;</c>, sinon null.</summary>
        internal static int? ModeleDe(string cle)
            => cle.StartsWith("naissances.m", System.StringComparison.Ordinal)
               && int.TryParse(cle.AsSpan("naissances.m".Length), out int m) ? m : null;

        internal const string Schema = @"
CREATE TABLE IF NOT EXISTS RidesCompteurs (
    Personnage INTEGER NOT NULL,
    Cle TEXT NOT NULL,
    Valeur INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (Personnage, Cle)
);";

        private static void Creer(SqliteConnection c, SqliteTransaction? tx)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = Schema;
            cmd.ExecuteNonQuery();
        }

        /// <summary>Compte un accouplement et ses naissances (générations des petits), dans la transaction donnée.</summary>
        internal static void Compter(long perso, IEnumerable<int> generations, SqliteConnection c, SqliteTransaction tx)
            => Compter(perso, generations.Select(g => (g, 0)), c, tx);

        /// <summary>
        /// Compte un accouplement et ses naissances, par génération et par modèle (0 : modèle inconnu, non compté à part),
        /// dans la transaction donnée.
        /// </summary>
        internal static void Compter(long perso, IEnumerable<(int Generation, int Modele)> petits, SqliteConnection c, SqliteTransaction tx)
        {
            Creer(c, tx);
            var ajouts = new Dictionary<string, int> { [Accouplements] = 1 };
            foreach (var (g, modele) in petits)
            {
                ajouts[Naissances] = ajouts.GetValueOrDefault(Naissances) + 1;
                string cle = NaissancesGeneration(g);
                ajouts[cle] = ajouts.GetValueOrDefault(cle) + 1;
                if (modele > 0) ajouts[NaissancesModele(modele)] = ajouts.GetValueOrDefault(NaissancesModele(modele)) + 1;
            }
            foreach (var (cle, n) in ajouts)
            {
                var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO RidesCompteurs (Personnage, Cle, Valeur) VALUES ($p, $c, $n)
                                    ON CONFLICT(Personnage, Cle) DO UPDATE SET Valeur = Valeur + $n;";
                cmd.Parameters.AddWithValue("$p", perso);
                cmd.Parameters.AddWithValue("$c", cle);
                cmd.Parameters.AddWithValue("$n", n);
                cmd.ExecuteNonQuery();
            }
        }

        /// <summary>Un compteur du personnage (0 s'il n'existe pas).</summary>
        internal static long Lire(long perso, string cle)
        {
            using var c = MagasinMontures.Ouvrir();
            Creer(c, null);
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Valeur FROM RidesCompteurs WHERE Personnage = $p AND Cle = $c;";
            cmd.Parameters.AddWithValue("$p", perso);
            cmd.Parameters.AddWithValue("$c", cle);
            return cmd.ExecuteScalar() is long l ? l : 0;
        }

        /// <summary>Tous les compteurs du personnage (clé → valeur).</summary>
        internal static Dictionary<string, long> Tous(long perso)
        {
            using var c = MagasinMontures.Ouvrir();
            Creer(c, null);
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Cle, Valeur FROM RidesCompteurs WHERE Personnage = $p ORDER BY Cle;";
            cmd.Parameters.AddWithValue("$p", perso);
            var d = new Dictionary<string, long>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) d[r.GetString(0)] = r.GetInt64(1);
            return d;
        }

        /// <summary>La plus haute génération née chez le personnage (0 : aucune naissance).</summary>
        internal static int GenerationMax(long perso)
            => Tous(perso).Keys.Where(k => k.StartsWith("naissances.g"))
                          .Select(k => int.TryParse(k.AsSpan("naissances.g".Length), out int g) ? g : 0)
                          .DefaultIfEmpty(0).Max();
    }
}
