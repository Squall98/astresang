using System.Collections.Generic;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Alignements
{
    internal static class MagasinAlignements
    {
        internal static void Initialiser(SqliteConnection connexion)
        {
            using var sql = connexion.CreateCommand();
            sql.CommandText = """
                CREATE TABLE IF NOT EXISTS CharacterAlignments (
                    CharacterId INTEGER PRIMARY KEY,
                    Side INTEGER NOT NULL,
                    Honor INTEGER NOT NULL,
                    Wings INTEGER NOT NULL,
                    ChangedAt INTEGER NOT NULL,
                    LastHonorAt INTEGER NOT NULL DEFAULT 0
                );
                -- Relecture D1b-192 (E2) : les étapes de quête de cité déjà payées, gardées quand le journal du camp
                -- est effacé par un changement de camp (une récompense ne se touche pas deux fois).
                CREATE TABLE IF NOT EXISTS CharacterQuestRewards (
                    CharacterId INTEGER NOT NULL,
                    StepId INTEGER NOT NULL,
                    PRIMARY KEY (CharacterId, StepId)
                );
                """;
            sql.ExecuteNonQuery();
        }

        internal static EtatAlignement Lire(SqliteConnection connexion, long personnage, SqliteTransaction? tx = null)
        {
            // Intégration (groupe 22) : une base qui n'est pas passée par DatabaseManager.Initialize (bases de test,
            // base ancienne) n'a pas encore la table ; la lecture la crée au lieu de faire échouer le chargement.
            if (tx == null) Initialiser(connexion);
            using var sql = connexion.CreateCommand();
            sql.Transaction = tx;
            sql.CommandText = "SELECT Side, Honor, Wings, ChangedAt, LastHonorAt FROM CharacterAlignments WHERE CharacterId = $id;";
            sql.Parameters.AddWithValue("$id", personnage);
            using var ligne = sql.ExecuteReader();
            return ligne.Read() ? new(ligne.GetInt32(0), ligne.GetInt32(1), ligne.GetBoolean(2), ligne.GetInt64(3),
                DernierGainHonneur: ligne.GetInt64(4)) : EtatAlignement.Neutre;
        }

        /// <summary>L'étape a-t-elle déjà payé sa récompense à ce personnage avant un changement de camp ?</summary>
        internal static bool EtapeDejaPayee(SqliteConnection connexion, long personnage, int etape)
        {
            using var sql = connexion.CreateCommand();
            sql.CommandText = "SELECT 1 FROM CharacterQuestRewards WHERE CharacterId = $id AND StepId = $etape;";
            sql.Parameters.AddWithValue("$id", personnage);
            sql.Parameters.AddWithValue("$etape", etape);
            return sql.ExecuteScalar() != null;
        }

        /// <param name="etapesPayees">Les étapes des quêtes abandonnées dont la récompense est déjà versée : leur trace
        /// est écrite dans la même transaction que l'effacement du journal (relecture D1b-192, E2).</param>
        internal static List<MagasinObjetsDeQuete.Retrait>? Changer(SqliteConnection connexion, long personnage,
            EtatAlignement avant, EtatAlignement apres, DonneesAlignement.Milice? recrutement = null,
            long? solde = null, IReadOnlyList<int>? quetesAbandonnees = null, IReadOnlyList<int>? etapesPayees = null)
        {
            using var tx = connexion.BeginTransaction();
            if (Lire(connexion, personnage, tx) != (avant with { Niveau = 0, Rang = 0 })) return null;

            using var sql = connexion.CreateCommand();
            sql.Transaction = tx;
            sql.Parameters.AddWithValue("$id", personnage);
            sql.CommandText = "SELECT 1 FROM Characters WHERE Id = $id;";
            if (sql.ExecuteScalar() == null) return null;

            var retraits = new List<MagasinObjetsDeQuete.Retrait>();
            if (recrutement != null)
            {
                var retire = MagasinObjetsDeQuete.Retirer(tx, personnage,
                    new[] { (recrutement.Objet, recrutement.Quantite) }, consommer: true, sacSeulement: true);
                if (retire == null) return null;
                retraits = retire;
            }

            if (solde is long kamas)
            {
                if (kamas < 0) return null;
                sql.Parameters.AddWithValue("$kamas", kamas);
                sql.CommandText = "UPDATE Characters SET Kamas = $kamas WHERE Id = $id;";
                if (sql.ExecuteNonQuery() != 1) return null;
            }

            if (etapesPayees is { Count: > 0 })
            {
                var etape = sql.Parameters.Add("$etape", SqliteType.Integer);
                sql.CommandText = "INSERT OR IGNORE INTO CharacterQuestRewards (CharacterId, StepId) VALUES ($id, $etape);";
                foreach (int payee in etapesPayees)
                {
                    etape.Value = payee;
                    sql.ExecuteNonQuery();
                }
            }

            if (quetesAbandonnees is { Count: > 0 })
            {
                var quete = sql.Parameters.Add("$quete", SqliteType.Integer);
                sql.CommandText = "DELETE FROM CharacterQuests WHERE CharacterId = $id AND QuestId = $quete;";
                foreach (int abandonnee in quetesAbandonnees)
                {
                    quete.Value = abandonnee;
                    sql.ExecuteNonQuery();
                }
            }

            sql.CommandText = """
                INSERT INTO CharacterAlignments (CharacterId, Side, Honor, Wings, ChangedAt, LastHonorAt)
                VALUES ($id, $camp, $honneur, $ailes, $date, $gain)
                ON CONFLICT(CharacterId) DO UPDATE SET
                    Side = $camp, Honor = $honneur, Wings = $ailes, ChangedAt = $date, LastHonorAt = $gain;
                """;
            sql.Parameters.AddWithValue("$camp", apres.Camp);
            sql.Parameters.AddWithValue("$honneur", apres.Honneur);
            sql.Parameters.AddWithValue("$ailes", apres.Ailes);
            sql.Parameters.AddWithValue("$date", apres.DernierChangement);
            sql.Parameters.AddWithValue("$gain", apres.DernierGainHonneur);
            sql.ExecuteNonQuery();
            tx.Commit();
            return retraits;
        }
    }
}
