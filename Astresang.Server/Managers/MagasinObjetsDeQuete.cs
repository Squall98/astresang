using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Objets;
using Astresang.World.Quests;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Managers
{
    /// <summary>Associe les mouvements du sac à une transition précise du journal de quête.</summary>
    internal static class MagasinObjetsDeQuete
    {
        internal sealed record Don(int Gid, int Quantite, string Effets, long Uid, bool Regrouper);
        internal sealed record Retrait(long Uid, int Quantite, int Reste);
        internal sealed record Arrivee(Don Don, RegroupementPiles.Arrivee Stock);
        internal sealed record Mouvements(List<Retrait> Retraits, List<Arrivee> Arrivees);

        internal static Mouvements? Enregistrer(string connexion, long personnage, QuestRun? avant, QuestRun apres,
            IReadOnlyList<(int Item, int Count)> exigences, bool consommer, IReadOnlyList<Don> dons)
        {
            using var c = new SqliteConnection(connexion);
            c.Open();
            using var tx = c.BeginTransaction();
            if (!ProgressionAttendue(tx, personnage, apres.QuestId, avant)) return null;

            var retraits = Retirer(tx, personnage, exigences, consommer);
            if (retraits == null) return null;

            var arrivees = new List<Arrivee>();
            foreach (var don in dons)
            {
                var stock = RegroupementPiles.DansLeSac(c, tx, personnage, don.Uid, don.Gid, don.Quantite, don.Effets, don.Regrouper);
                arrivees.Add(new Arrivee(don, stock));
            }

            DatabaseManager.EnregistrerProgression(tx, personnage, new DatabaseManager.QuestRow(
                apres.QuestId, apres.StepId, QuestLog.Pack(apres), apres.Finished));
            tx.Commit();
            return new Mouvements(retraits, arrivees);
        }

        internal static List<Retrait>? Retirer(SqliteTransaction tx, long personnage,
            IReadOnlyList<(int Item, int Count)> exigences, bool consommer, bool sacSeulement = false)
        {
            var c = tx.Connection!;
            var retraits = new List<Retrait>();
            foreach (var groupe in exigences.GroupBy(x => x.Item))
            {
                int reste = groupe.Sum(x => x.Count);
                using var lire = c.CreateCommand();
                lire.Transaction = tx;
                lire.CommandText = @"SELECT Uid, Quantity FROM CharacterItems
                                     WHERE CharacterId = $p AND Gid = $g AND Quantity > 0"
                    + (sacSeulement ? " AND COALESCE(Position, $sac) = $sac" : "") + " ORDER BY Uid;";
                lire.Parameters.AddWithValue("$p", personnage);
                lire.Parameters.AddWithValue("$g", groupe.Key);
                if (sacSeulement) lire.Parameters.AddWithValue("$sac", Equipment.Bag);
                using var lignes = lire.ExecuteReader();
                while (reste > 0 && lignes.Read())
                {
                    int quantite = lignes.GetInt32(1);
                    int prendre = Math.Min(reste, quantite);
                    reste -= prendre;
                    if (consommer) retraits.Add(new Retrait(lignes.GetInt64(0), prendre, quantite - prendre));
                }
                if (reste != 0) return null;
            }

            foreach (var retrait in retraits)
            {
                using var ecrire = c.CreateCommand();
                ecrire.Transaction = tx;
                ecrire.CommandText = retrait.Reste == 0
                    ? "DELETE FROM CharacterItems WHERE CharacterId = $p AND Uid = $uid;"
                    : "UPDATE CharacterItems SET Quantity = $reste WHERE CharacterId = $p AND Uid = $uid;";
                ecrire.Parameters.AddWithValue("$p", personnage);
                ecrire.Parameters.AddWithValue("$uid", retrait.Uid);
                if (retrait.Reste > 0) ecrire.Parameters.AddWithValue("$reste", retrait.Reste);
                if (ecrire.ExecuteNonQuery() != 1) return null;
            }

            return retraits;
        }

        private static bool ProgressionAttendue(SqliteTransaction tx, long personnage, int quete, QuestRun? avant)
        {
            using var lire = tx.Connection!.CreateCommand();
            lire.Transaction = tx;
            lire.CommandText = @"SELECT StepId, Objectives, Completed FROM CharacterQuests
                                WHERE CharacterId = $p AND QuestId = $q;";
            lire.Parameters.AddWithValue("$p", personnage);
            lire.Parameters.AddWithValue("$q", quete);
            using var row = lire.ExecuteReader();
            if (!row.Read()) return avant == null;
            if (avant == null || row.GetInt32(0) != avant.StepId || row.GetBoolean(2) != avant.Finished) return false;

            var actuelle = new QuestRun(quete, avant.StepId);
            QuestLog.Unpack(row.IsDBNull(1) ? "" : row.GetString(1), actuelle);
            return actuelle.Done.SetEquals(avant.Done) && actuelle.Counted.Count == avant.Counted.Count
                && actuelle.Counted.All(x => avant.Counted.TryGetValue(x.Key, out int n) && n == x.Value)
                && actuelle.Seen.Count == avant.Seen.Count   // étape D1b-235 : cibles « N différents »
                && actuelle.Seen.All(x => avant.Seen.TryGetValue(x.Key, out var v) && v.SetEquals(x.Value));
        }
    }
}
