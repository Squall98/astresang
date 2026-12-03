using System;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Handlers;

public static partial class FightHandler
{
    private static async Task VolerDesKamasAsync(FightInstance combat, Fighter lanceur, Fighter cible, int demande)
    {
        // Les deux sorts du catalogue contenant l'action 130 appartiennent à des monstres.
        if (combat.EstUnRejeu || !_activeFights.TryGetValue(combat.FightId, out var actif) || actif != combat ||
            !combat.Reglas.ReparteBotin || !lanceur.IsMonster || lanceur.TeamId == cible.TeamId ||
            cible.IsMonster || cible.EsInvocado || cible.EsIlusion || cible.Id <= 0) return;

        long montant;
        long solde;
        try
        {
            using var connexion = new SqliteConnection(DatabaseManager.WorldConnectionString);
            connexion.Open();
            (montant, solde) = DebiterKamasDeCombat(connexion, cible.Id, demande);
        }
        catch (SqliteException ex)
        {
            Program.LogDebug($"[Combat] Vol de kamas sur {cible.Id} non enregistré : {ex.SqliteErrorCode}.");
            return;
        }
        if (montant == 0) return;

        var session = SessionRegistry.FindByCharacter(cible.Id);
        if (session != null) session.State.Kamas = solde;
        Program.LogDebug($"[Combat] {lanceur.Id} vole {montant} kamas à {cible.Id}.");
        if (session != null)
        {
            try { await session.SendAsync(ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(solde))); }
            catch (Exception ex) when (ex is System.IO.IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                Program.LogDebug($"[Combat] Mise à jour de la bourse indisponible pour {cible.Id}.");
            }
        }
    }

    internal static (long Montant, long Solde) DebiterKamasDeCombat(SqliteConnection connexion, long cible, int demande)
    {
        using var transaction = connexion.BeginTransaction();
        using var commande = connexion.CreateCommand();
        commande.Transaction = transaction;
        commande.CommandText = "SELECT Kamas FROM Characters WHERE Id = $cible;";
        commande.Parameters.AddWithValue("$cible", cible);
        if (commande.ExecuteScalar() is not long solde || solde <= 0 || demande <= 0) return (0, 0);

        long montant = Math.Min(solde, demande);
        long restant = solde - montant;
        commande.CommandText = "UPDATE Characters SET Kamas = $restant WHERE Id = $cible;";
        commande.Parameters.AddWithValue("$restant", restant);
        commande.ExecuteNonQuery();
        transaction.Commit();
        return (montant, restant);
    }
}
