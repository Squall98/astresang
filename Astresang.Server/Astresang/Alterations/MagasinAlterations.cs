using System.Collections.Generic;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Alterations
{
    /// <summary>
    /// Une altération posée sur un personnage. <see cref="Valeur"/> : l'heure de fin en ms (sorte
    /// <see cref="SorteDuree.Heure"/>), sinon ce qui reste (combats, victoires, défaites), 0 si permanente.
    /// <see cref="Source"/> : d'où elle vient (« staff », « malus »…) ; « malus » est tenue par l'icône des sanctions.
    /// </summary>
    public sealed record AlterationPosee(long Personnage, int Alteration, long Debut, SorteDuree Sorte, long Valeur, string Source)
    {
        /// <summary>Si elle est finie à cette heure (ms) : même règle que le client (<c>ba.mno</c>).</summary>
        public bool Expiree(long maintenantMs) => Sorte switch
        {
            SorteDuree.Aucune or SorteDuree.Permanente => false,
            SorteDuree.Heure => Valeur - maintenantMs < 1000,
            _ => Valeur < 1,
        };
    }

    /// <summary>
    /// Le magasin des altérations (étape D1b-286) : la table <c>CharacterAlterations</c> de la base du monde,
    /// créée par le module. Une ligne par personnage et par altération (le client les range ainsi).
    /// </summary>
    internal sealed class MagasinAlterations
    {
        private readonly string _connexion;

        internal MagasinAlterations(string connexion) => _connexion = connexion;

        private static MagasinAlterations? _actuel;

        /// <summary>Celui du serveur (la base du monde) ; les tests en posent un autre.</summary>
        internal static MagasinAlterations Actuel
        {
            get => _actuel ??= Creer(DatabaseManager.WorldConnectionString);
            set => _actuel = value;
        }

        internal static MagasinAlterations Creer(string connexion)
        {
            var m = new MagasinAlterations(connexion);
            m.CreerTables();
            return m;
        }

        internal void CreerTables()
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS CharacterAlterations (
                    Personnage INTEGER NOT NULL,
                    Alteration INTEGER NOT NULL,
                    Debut      INTEGER NOT NULL,
                    Sorte      INTEGER NOT NULL,
                    Valeur     INTEGER NOT NULL,
                    Source     TEXT    NOT NULL DEFAULT '',
                    PRIMARY KEY (Personnage, Alteration));
                CREATE TABLE IF NOT EXISTS GuildOracleActivations (
                    Guilde     INTEGER NOT NULL,
                    Oracle     INTEGER NOT NULL,
                    Achat      TEXT    NOT NULL,
                    Personnage INTEGER NOT NULL,
                    Quand      INTEGER NOT NULL,
                    PRIMARY KEY (Guilde, Oracle, Achat, Personnage));";
            t.ExecuteNonQuery();
        }

        /// <summary>
        /// Étape D1b-287 : note qu'un membre a activé cet oracle pour cet achat (l'échéance de l'achat le désigne :
        /// un nouvel achat la change). Faux s'il l'avait déjà activé : un oracle s'active une fois par membre.
        /// </summary>
        internal bool NoterOracle(long guilde, int oracle, string achat, long personnage, long quand)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"INSERT OR IGNORE INTO GuildOracleActivations (Guilde, Oracle, Achat, Personnage, Quand)
                              VALUES ($g, $o, $a, $p, $q);";
            t.Parameters.AddWithValue("$g", guilde);
            t.Parameters.AddWithValue("$o", oracle);
            t.Parameters.AddWithValue("$a", achat ?? "");
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$q", quand);
            return t.ExecuteNonQuery() > 0;
        }

        /// <summary>Combien de membres ont activé cet oracle pour cet achat.</summary>
        internal int ActivationsOracle(long guilde, int oracle, string achat)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT COUNT(*) FROM GuildOracleActivations WHERE Guilde = $g AND Oracle = $o AND Achat = $a;";
            t.Parameters.AddWithValue("$g", guilde);
            t.Parameters.AddWithValue("$o", oracle);
            t.Parameters.AddWithValue("$a", achat ?? "");
            return System.Convert.ToInt32(t.ExecuteScalar());
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }

        internal List<AlterationPosee> Lire(long personnage)
        {
            var l = new List<AlterationPosee>();
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Alteration, Debut, Sorte, Valeur, Source FROM CharacterAlterations WHERE Personnage = $p ORDER BY Debut, Alteration;";
            t.Parameters.AddWithValue("$p", personnage);
            using var r = t.ExecuteReader();
            while (r.Read())
                l.Add(new AlterationPosee(personnage, r.GetInt32(0), r.GetInt64(1), (SorteDuree)r.GetInt32(2), r.GetInt64(3), r.GetString(4)));
            return l;
        }

        internal void Ecrire(AlterationPosee a)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"INSERT OR REPLACE INTO CharacterAlterations (Personnage, Alteration, Debut, Sorte, Valeur, Source)
                              VALUES ($p, $a, $d, $s, $v, $o);";
            t.Parameters.AddWithValue("$p", a.Personnage);
            t.Parameters.AddWithValue("$a", a.Alteration);
            t.Parameters.AddWithValue("$d", a.Debut);
            t.Parameters.AddWithValue("$s", (int)a.Sorte);
            t.Parameters.AddWithValue("$v", a.Valeur);
            t.Parameters.AddWithValue("$o", a.Source ?? "");
            t.ExecuteNonQuery();
        }

        internal bool Retirer(long personnage, int alteration)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "DELETE FROM CharacterAlterations WHERE Personnage = $p AND Alteration = $a;";
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$a", alteration);
            return t.ExecuteNonQuery() > 0;
        }
    }
}
