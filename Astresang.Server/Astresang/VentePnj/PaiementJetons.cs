using System;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.VentePnj
{
    /// <summary>
    /// Le paiement en jetons chez un PNJ (étape D1b-129b). Avant, l'objet était donné d'abord, puis les jetons
    /// retirés par <c>DestroyCharacterItem</c> sans lire son résultat ; et quand la pile de la base en avait moins
    /// que le prix (sac en mémoire en retard sur la base), la ligne entière partait : l'objet était donné pour
    /// moins que son prix. Ici le retrait se fait d'abord, seulement si la base a assez de jetons.
    /// </summary>
    public static class PaiementJetons
    {
        /// <summary>Ce qui a été retiré : <see cref="Ok"/> faux, rien n'a bougé.</summary>
        public sealed record Retrait(bool Ok, int Gid, string? Effets);

        private static readonly Retrait Rien = new(false, 0, null);

        /// <summary>Retire <paramref name="quantite"/> jetons de la pile <paramref name="uid"/> du sac, en une transaction.</summary>
        public static Retrait Retirer(string connexion, long personnage, long uid, int quantite)
        {
            if (quantite <= 0) return Rien;
            using var c = new SqliteConnection(connexion);
            c.Open();
            using var tx = c.BeginTransaction();

            using var lire = c.CreateCommand();
            lire.Transaction = tx;
            lire.CommandText = "SELECT Gid, Quantity, Effects FROM CharacterItems WHERE CharacterId = $p AND Uid = $u AND Position = $sac;";
            lire.Parameters.AddWithValue("$p", personnage);
            lire.Parameters.AddWithValue("$u", uid);
            lire.Parameters.AddWithValue("$sac", Equipment.Bag);
            int gid;
            long tient;
            string? effets;
            using (var r = lire.ExecuteReader())
            {
                if (!r.Read()) return Rien;
                gid = r.GetInt32(0);
                tient = r.GetInt64(1);
                effets = r.IsDBNull(2) ? null : r.GetString(2);
            }
            if (tient < quantite) return Rien;

            using var ecrire = c.CreateCommand();
            ecrire.Transaction = tx;
            ecrire.CommandText = tient == quantite
                ? "DELETE FROM CharacterItems WHERE CharacterId = $p AND Uid = $u;"
                : "UPDATE CharacterItems SET Quantity = Quantity - $n WHERE CharacterId = $p AND Uid = $u;";
            ecrire.Parameters.AddWithValue("$p", personnage);
            ecrire.Parameters.AddWithValue("$u", uid);
            ecrire.Parameters.AddWithValue("$n", quantite);
            if (ecrire.ExecuteNonQuery() != 1) return Rien;
            tx.Commit();
            return new Retrait(true, gid, effets);
        }

        /// <summary>Rend les jetons d'un achat qui n'a pas pu se faire : sur la pile si elle existe encore, sinon une ligne sous le même uid.</summary>
        public static bool Rendre(string connexion, long personnage, long uid, int quantite, Retrait retrait)
        {
            if (!retrait.Ok || quantite <= 0) return false;
            if (Objets.RegroupementPiles.Ajouter(connexion, personnage, uid, quantite) > 0) return true;
            try
            {
                using var c = new SqliteConnection(connexion);
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = "INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ($p, $u, $g, $n, $sac, $e);";
                t.Parameters.AddWithValue("$p", personnage);
                t.Parameters.AddWithValue("$u", uid);
                t.Parameters.AddWithValue("$g", retrait.Gid);
                t.Parameters.AddWithValue("$n", quantite);
                t.Parameters.AddWithValue("$sac", Equipment.Bag);
                t.Parameters.AddWithValue("$e", (object?)retrait.Effets ?? DBNull.Value);
                return t.ExecuteNonQuery() == 1;
            }
            catch (SqliteException e)
            {
                Console.WriteLine($"[PNJ] Jetons {uid} non rendus : {e.Message}");
                return false;
            }
        }
    }
}
