using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Forge;

/// <summary>
/// Un objet d'une pile posé sur la table de forgemagie (étape D1b-101) : seule l'unité forgée quitte la pile.
/// </summary>
/// <remarks>
/// Vu au rejeu final (D1a-78) : poser 1 ceinture d'une pile de 3 (<c>kcr { f1: 1, f2: uid }</c>) mettait la ligne
/// entière sur la table, et chaque rune réécrivait la ligne avec sa quantité : « Fusionner tout » forgeait les
/// 3 ceintures pour le prix d'une. Comme sur l'officiel, la table ne prend qu'un objet ; à la première rune qui
/// le change, la ligne posée garde 1 (l'objet forgé, toujours sur la table sous le même uid) et le reste repart au
/// sac avec ses effets d'avant la pose : sur la pile identique du sac s'il y en a une (regroupement des piles,
/// <see cref="RegroupementPiles"/>), sinon sur une ligne neuve. Le jeu reçoit <c>ivj</c> (la ligne posée, 1) puis
/// <c>iua</c> pour une ligne neuve, ou <c>ivj</c> avec le total de la pile qui grandit (<see cref="PilesAffichees"/>).
/// Une pile posée puis retirée sans rune ne bouge pas (elle garde son état de forge : sa ligne annoncée ne se
/// retire pas au hasard en reposant l'objet).
/// </remarks>
public static class PileSurLaTable
{
    /// <summary>Ce qui a été séparé : la ligne posée (qui garde 1) et où est parti le reste.</summary>
    public sealed record Separation(long Pose, RegroupementPiles.Arrivee Reste, int Gid, int Quantite, string Effets, bool DansUneBoite = false);

    /// <summary>
    /// Les effets à rendre au reste de la pile : ceux d'avant la pose (la préparation de la forge lisible les a
    /// changés sur toute la ligne), sinon ceux de la ligne telle qu'elle est.
    /// </summary>
    public static string EffetsDuReste(long uidPose, (long Uid, string Effets)? avantLaPose, IReadOnlyList<Equipment.ItemEffect> effetsActuels)
        => avantLaPose is { } a && a.Uid == uidPose ? a.Effets : Forgemagic.Serialize(effetsActuels);

    /// <summary>
    /// En base, dans une transaction : la ligne <paramref name="uid"/> (qui a <paramref name="quantite"/>) passe à 1,
    /// et <paramref name="quantite"/> − 1 rejoignent la pile identique du sac (sauf elle) ou une ligne neuve sous
    /// <paramref name="uidNeuf"/>. Null si la ligne n'est plus là avec cette quantité (rien n'est écrit).
    /// </summary>
    internal static Separation? Separer(string connexion, long personnage, long uid, int gid, int quantite,
                                        string effetsDuReste, bool regrouper, long uidNeuf)
    {
        if (quantite <= 1 || personnage <= 0) return null;
        try
        {
            using var c = new SqliteConnection(connexion);
            c.Open();
            using var tx = c.BeginTransaction();
            using (var u = c.CreateCommand())
            {
                u.Transaction = tx;
                u.CommandText = "UPDATE CharacterItems SET Quantity = 1 WHERE CharacterId = $p AND Uid = $u AND Quantity = $q AND Position = $sac;";
                u.Parameters.AddWithValue("$p", personnage);
                u.Parameters.AddWithValue("$u", uid);
                u.Parameters.AddWithValue("$q", quantite);
                u.Parameters.AddWithValue("$sac", Equipment.Bag);
                if (u.ExecuteNonQuery() != 1) { tx.Rollback(); return null; }
            }
            var reste = RegroupementPiles.DansLeSac(c, tx, personnage, uidNeuf, gid, quantite - 1, effetsDuReste, regrouper, sauf: uid);
            bool rangee = !reste.Regroupe && RangerCommeLaPile(c, tx, uid, reste.Uid);
            tx.Commit();
            return new Separation(uid, reste, gid, quantite - 1, effetsDuReste, rangee);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Forge] Pile {uid} : séparation impossible ({ex.Message}).");
            return null;
        }
    }

    /// <summary>
    /// La ligne neuve reste dans l'onglet du joueur où était la pile (étape D1b-129, INV-323) ; sans cela le
    /// reste d'une pile coupée sortait de sa boîte de rangement. Rend vrai si elle y a été rangée.
    /// </summary>
    private static bool RangerCommeLaPile(SqliteConnection c, SqliteTransaction tx, long pile, long neuve)
    {
        using var existe = c.CreateCommand();
        existe.Transaction = tx;
        existe.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'boites_objets';";
        if (Convert.ToInt64(existe.ExecuteScalar()) == 0) return false;

        using var ranger = c.CreateCommand();
        ranger.Transaction = tx;
        ranger.CommandText = "INSERT OR IGNORE INTO boites_objets (Uuid, Uid) SELECT Uuid, $neuve FROM boites_objets WHERE Uid = $pile;";
        ranger.Parameters.AddWithValue("$neuve", neuve);
        ranger.Parameters.AddWithValue("$pile", pile);
        return ranger.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// Avant qu'une rune réécrive l'objet de la table : s'il est une pile, la sépare (dans la session de son
    /// propriétaire, <see cref="SessionContext"/>) et rend les messages pour son jeu ; vide s'il n'y avait rien à faire.
    /// </summary>
    public static List<byte[]> AvantLaRune(Equipment.Item objet, (long Uid, string Effets)? avantLaPose)
    {
        var messages = new List<byte[]>();
        if (objet.Quantity <= 1) return messages;
        long perso = SessionContext.State.CharacterId;
        string effets = EffetsDuReste(objet.Uid, avantLaPose, objet.Effects);
        var s = Separer(DatabaseManager.WorldConnectionString, perso, objet.Uid, objet.Template, objet.Quantity, effets,
                        RegroupementPiles.Regrouper(objet.Template), DatabaseManager.NextItemUid());
        if (s == null) return messages;

        objet.Quantity = 1;
        var ancienne = GameState.GetInventoryItem(objet.Uid);
        if (ancienne != null) ancienne.Quantity = 1;
        messages.Add(PilesAffichees.Total(objet.Uid, 1));
        messages.Add(RegroupementPiles.Suivre(s.Reste, s.Gid, s.Quantite, s.Effets));
        try { GameState.SetInventory(DatabaseManager.LoadInventory(perso)); } catch { }
        // La liste des onglets part après l'objet neuf, sinon le jeu ne connaît pas encore son uid.
        if (s.DansUneBoite)
            messages.Add(ConnectionProtocol.Push(Boites.ServiceBoites.Liste, Boites.ServiceBoites.ContenuPour(perso)));

        Console.WriteLine($"[Forge] Pile {objet.Uid} sur la table : 1 forgé, {s.Quantite} au sac " +
                          (s.Reste.Regroupe ? $"(pile {s.Reste.Uid}, {s.Reste.Total})." : $"(ligne neuve {s.Reste.Uid})."));
        return messages;
    }
}
