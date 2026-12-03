using System;
using System.Collections.Generic;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Combat
{
    /// <summary>
    /// Étape D1b-302 (décision de la conversation principale, 1/12) : le combat contre le Dopeul d'un temple,
    /// lancé par la réponse du maître des Dopeuls, se fait une fois par jour (heure française) et par
    /// personnage, pour chaque Dopeul, comme sur le jeu officiel (supposée, web). Le jour est compté au
    /// lancement du combat, gagné ou perdu.
    /// </summary>
    internal sealed class ReglagesDopeuls : IDeclareReglages
    {
        public const string Module = "Combats";
        public const string UnCombatParJour = "dopeul.un_combat_par_jour";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(UnCombatParJour, Module,
                "Un seul combat par jour (heure française) et par personnage contre le Dopeul de chaque temple " +
                "(comme le jeu officiel, supposée) ; éteint : sans limite.", true);
        }
    }

    /// <summary>
    /// Les combats de Dopeul lancés : une ligne par personnage et par Dopeul, avec le jour (heure française).
    ///
    ///   DopeulsCombats (Personnage, Monstre, Jour 'aaaa-mm-jj')
    /// </summary>
    internal sealed class DopeulsDuJour
    {
        private readonly string _connexion;

        internal DopeulsDuJour(string connexion) => _connexion = connexion;

        private static DopeulsDuJour? _actuel;

        /// <summary>Celui du serveur (la base du monde) ; les tests en posent un autre.</summary>
        internal static DopeulsDuJour Actuel
        {
            get => _actuel ??= Creer(DatabaseManager.WorldConnectionString);
            set => _actuel = value;
        }

        internal static DopeulsDuJour Creer(string connexion)
        {
            var m = new DopeulsDuJour(connexion);
            using var c = m.Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS DopeulsCombats (
                    Personnage INTEGER NOT NULL,
                    Monstre    INTEGER NOT NULL,
                    Jour       TEXT    NOT NULL,
                    PRIMARY KEY (Personnage, Monstre));";
            t.ExecuteNonQuery();
            return m;
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }

        /// <summary>Le jour français d'un instant UTC, en clé 'aaaa-mm-jj'.</summary>
        internal static string Cle(DateTime utc) =>
            Horaires.Horaires.EnFrance(utc).Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// Le combat peut-il partir ? Oui : il est noté pour ce jour. Non (déjà fait ce jour-là, réglage
        /// allumé) : rien n'est noté. Réglage éteint : toujours oui, noté quand même.
        /// </summary>
        internal bool Prendre(long personnage, int monstre, DateTime utc)
        {
            string jour = Cle(utc);
            using var c = Ouvrir();
            if (ReglagesServeur.Booleen(ReglagesDopeuls.UnCombatParJour))
            {
                using var lire = c.CreateCommand();
                lire.CommandText = "SELECT Jour FROM DopeulsCombats WHERE Personnage = $p AND Monstre = $m;";
                lire.Parameters.AddWithValue("$p", personnage);
                lire.Parameters.AddWithValue("$m", monstre);
                if (lire.ExecuteScalar() as string == jour) return false;
            }
            using var t = c.CreateCommand();
            t.CommandText = "INSERT OR REPLACE INTO DopeulsCombats (Personnage, Monstre, Jour) VALUES ($p, $m, $j);";
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$m", monstre);
            t.Parameters.AddWithValue("$j", jour);
            t.ExecuteNonQuery();
            return true;
        }
    }
}
