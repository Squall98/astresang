using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Une écriture en base qu'un effet d'usage fait DANS la transaction qui retire l'objet (relecture D1b-189) :
    /// vrai si elle a écrit ce qu'il fallait ; faux ou une exception annulent tout, l'objet reste.
    /// </summary>
    public delegate bool EcritureUsage(SqliteConnection cx, SqliteTransaction tx, long perso, int modele, long montant);

    /// <summary>
    /// Retirer un objet et écrire ce qu'il donne en une seule transaction SQLite (relecture D1b-189, 177-1).
    /// </summary>
    /// <remarks>
    /// Avant, l'objet partait sur sa propre connexion, puis le déblocage s'écrivait sur une autre : une base qui
    /// refusait l'écriture laissait le joueur sans l'objet et sans le déblocage (et un visage à deux têtes
    /// pouvait n'en donner qu'une). Ici : contrôle de possession, écritures, retrait, puis validation ; le
    /// moindre refus annule tout et l'objet reste dans le sac.
    /// </remarks>
    public static class RetraitAvecEcritures
    {
        /// <param name="quantite">Exemplaires retirés (0 : l'objet reste, seules les écritures se font).</param>
        public static bool Valider(string connexion, long perso, long uid, int quantite,
                                   IReadOnlyList<Func<SqliteConnection, SqliteTransaction, bool>> ecritures)
        {
            SqliteConnection? cx = null;
            SqliteTransaction? tx = null;
            try
            {
                cx = new SqliteConnection(connexion);
                cx.Open();
                tx = cx.BeginTransaction();

                using (var lire = cx.CreateCommand())
                {
                    lire.Transaction = tx;
                    lire.CommandText = "SELECT Quantity FROM CharacterItems WHERE Uid = $uid AND CharacterId = $id;";
                    lire.Parameters.AddWithValue("$uid", uid);
                    lire.Parameters.AddWithValue("$id", perso);
                    if (lire.ExecuteScalar() is not long tient || tient <= 0) { tx.Rollback(); return false; }

                    foreach (var ecrire in ecritures)
                        if (!ecrire(cx, tx)) { tx.Rollback(); return false; }

                    if (quantite > 0)
                    {
                        using var retirer = cx.CreateCommand();
                        retirer.Transaction = tx;
                        if (quantite >= tient)
                            retirer.CommandText = "DELETE FROM CharacterItems WHERE Uid = $uid AND CharacterId = $id;";
                        else
                        {
                            retirer.CommandText = "UPDATE CharacterItems SET Quantity = Quantity - $n WHERE Uid = $uid AND CharacterId = $id;";
                            retirer.Parameters.AddWithValue("$n", quantite);
                        }
                        retirer.Parameters.AddWithValue("$uid", uid);
                        retirer.Parameters.AddWithValue("$id", perso);
                        if (retirer.ExecuteNonQuery() == 0) { tx.Rollback(); return false; }
                    }
                }

                tx.Commit();
                return true;
            }
            catch (Exception ex)
            {
                try { tx?.Rollback(); } catch { }
                Console.WriteLine($"[Objets] Objet {uid} gardé : la base a refusé l'usage ({ex.Message}).");
                return false;
            }
            finally
            {
                tx?.Dispose();
                cx?.Dispose();
            }
        }
    }
}
