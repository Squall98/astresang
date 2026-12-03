using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Prereglages;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Objets;

/// <summary>
/// Ce qu'un déplacement d'équipement écrit (étape D1b-134) : tout ou rien en base, une seule unité portée,
/// et l'unité retirée qui rejoint sa pile.
/// </summary>
/// <remarks>
/// Avant : l'occupant partait au sac avant de savoir si l'objet demandé était au joueur, et équiper un
/// exemplaire d'une pile portait toute la ligne. L'unité portée garde l'uid de la ligne (préréglages,
/// raccourcis) ; le reste part au sac par <see cref="RegroupementPiles"/>, comme la pile posée sur la table
/// de forge (D1b-101). Retirée, elle rejoint la pile identique, sauf si un préréglage la cite par son uid.
/// </remarks>
internal static class DeplacementEquipement
{
    /// <summary>Le reste de la pile, parti au sac.</summary>
    internal sealed record Reste(RegroupementPiles.Arrivee Arrivee, int Gid, int Quantite, string? Effets);

    /// <summary>Ce qui a été écrit : le reste, s'il y en a un.</summary>
    internal sealed record Ecrit(Reste? Reste);

    /// <summary>
    /// L'objet du joueur : celui du cache, sinon sa ligne en base, remise dans le cache pour que tous les
    /// contrôles la voient. Null : pas à lui.
    /// </summary>
    internal static Equipment.Item? Objet(long uid)
    {
        var connu = Equipment.ByUid(uid);
        if (connu != null) return connu;

        long perso = SessionContext.State.CharacterId;
        if (perso <= 0) return null;
        try
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            if (Lire(c, null, perso, uid) is not { } ligne) return null;
            return Equipment.Add(uid, ligne.Gid, ligne.Quantite, ligne.Place, ligne.Effets);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Équipement] Objet {uid} illisible en base : {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Dans une transaction : les occupants au sac, l'objet à sa place, et d'une pile une seule unité portée.
    /// Null : la ligne n'est pas au joueur ou l'écriture échoue ; rien n'a alors changé.
    /// </summary>
    internal static Ecrit? Ecrire(long uid, int place, IReadOnlyCollection<Equipment.Item> evinces)
    {
        long perso = SessionContext.State.CharacterId;
        if (perso <= 0) return null;
        try
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            if (Lire(c, null, perso, uid) is not { } ligne) return null;

            bool separer = Equipment.IsWorn(place) && ligne.Quantite > 1;
            // Pris avant la transaction : ils lisent la même base par leur propre connexion.
            long uidNeuf = separer ? DatabaseManager.NextItemUid() : 0;
            bool regrouper = separer && RegroupementPiles.Regrouper(ligne.Gid);

            using var tx = c.BeginTransaction();
            foreach (var evince in evinces)
                Executer(c, tx, "UPDATE CharacterItems SET Position = $n WHERE Uid = $u AND CharacterId = $p;",
                         perso, evince.Uid, Equipment.Bag);

            int ecrites = Executer(c, tx,
                "UPDATE CharacterItems SET Position = $n, Quantity = $apres " +
                "WHERE Uid = $u AND CharacterId = $p AND COALESCE(Quantity, 1) = $avant;",
                perso, uid, place, ("$avant", ligne.Quantite), ("$apres", separer ? 1 : ligne.Quantite));
            if (ecrites != 1)
            {
                tx.Rollback();
                return null;
            }

            Reste? reste = null;
            if (separer)
            {
                var arrivee = RegroupementPiles.DansLeSac(c, tx, perso, uidNeuf, ligne.Gid, ligne.Quantite - 1,
                                                          ligne.Effets, regrouper, sauf: uid);
                reste = new Reste(arrivee, ligne.Gid, ligne.Quantite - 1, ligne.Effets);
            }
            tx.Commit();
            return new Ecrit(reste);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Équipement] Objet {uid} : déplacement non écrit, rien ne change ({ex.Message}).");
            return null;
        }
    }

    // ─── Étape D1b-155 : la même règle pour un ensemble, dans la transaction de l'ensemble ─────────────

    /// <summary>
    /// Ce qu'il faut prendre avant la transaction pour porter une pièce d'une pile : l'uid du reste et le
    /// regroupement (ils lisent la base par leur propre connexion). Null : rien à séparer (une seule unité,
    /// ou la pièce ne va pas sur un emplacement porté).
    /// </summary>
    internal sealed record Partage(long UidNeuf, bool Regrouper);

    /// <summary>Une pièce portée qui a quitté sa pile : le reste à ranger au sac (0 : la ligne n'avait plus qu'une unité).</summary>
    internal sealed record Separation(long Uid, int Gid, int Reste, string? Effets, Partage Partage);

    internal static Partage? PreparerPartage(Equipment.Item objet, int place)
        => Equipment.IsWorn(place) && objet.Quantity > 1
            ? new Partage(DatabaseManager.NextItemUid(), RegroupementPiles.Regrouper(objet.Template))
            : null;

    /// <summary>
    /// Premier temps, dans la transaction de l'appelant : une seule unité de la ligne à sa place, si la ligne
    /// est toujours là où on l'attend avec la même quantité. Null : rien d'écrit, l'appelant annule tout.
    /// </summary>
    internal static Separation? PoserUneUnite(SqliteConnection c, SqliteTransaction tx, long perso, long uid,
                                              int place, int avant, Partage partage)
    {
        if (Lire(c, tx, perso, uid) is not { } ligne || ligne.Place != avant) return null;
        int ecrites = Executer(c, tx,
            "UPDATE CharacterItems SET Position = $n, Quantity = 1 " +
            "WHERE Uid = $u AND CharacterId = $p AND Position = $avant AND COALESCE(Quantity, 1) = $q;",
            perso, uid, place, ("$avant", avant), ("$q", ligne.Quantite));
        if (ecrites != 1) return null;
        return new Separation(uid, ligne.Gid, Math.Max(0, ligne.Quantite - 1), ligne.Effets, partage);
    }

    /// <summary>
    /// Second temps, une fois toutes les pièces de l'ensemble à leur place (sinon le reste pourrait rejoindre
    /// une ligne du sac que l'ensemble porte juste après) : le reste au sac. Null : il n'y avait rien à ranger.
    /// </summary>
    internal static Reste? RangerLeReste(SqliteConnection c, SqliteTransaction tx, long perso, Separation s)
    {
        if (s.Reste <= 0) return null;
        var arrivee = RegroupementPiles.DansLeSac(c, tx, perso, s.Partage.UidNeuf, s.Gid, s.Reste, s.Effets,
                                                  s.Partage.Regrouper, sauf: s.Uid);
        return new Reste(arrivee, s.Gid, s.Reste, s.Effets);
    }

    /// <summary>Le reste de la pile dans les deux inventaires, et le message pour le jeu.</summary>
    internal static byte[] SuivreLeReste(Reste reste)
        => RegroupementPiles.Suivre(reste.Arrivee, reste.Gid, reste.Quantite, reste.Effets);

    /// <summary>
    /// Un objet qui vient de quitter son emplacement rejoint la pile identique du sac. Rend les messages
    /// pour le jeu (la ligne qui part, le total de la pile) ; vide s'il garde sa ligne.
    /// </summary>
    internal static List<byte[]> RangerDansSaPile(Equipment.Item objet)
    {
        var messages = new List<byte[]>();
        long perso = SessionContext.State.CharacterId;
        if (perso <= 0 || objet.Position != Equipment.Bag || Equipment.ByUid(objet.Uid) == null) return messages;
        if (!RegroupementPiles.Regrouper(objet.Template)) return messages;
        try
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            if (Lire(c, null, perso, objet.Uid) is not { } ligne) return messages;
            long pile = RegroupementPiles.PileDe(c, null, perso, ligne.Gid, ligne.Effets, sauf: objet.Uid);
            if (pile == 0 || CiteParUnPrereglage(perso, objet.Uid)) return messages;

            RegroupementPiles.Arrivee arrivee;
            using (var tx = c.BeginTransaction())
            {
                int parties = Executer(c, tx,
                    "DELETE FROM CharacterItems WHERE Uid = $u AND CharacterId = $p AND Position = $n;",
                    perso, objet.Uid, Equipment.Bag);
                if (parties != 1) return messages;
                arrivee = RegroupementPiles.DansLeSac(c, tx, perso, objet.Uid, ligne.Gid, ligne.Quantite,
                                                      ligne.Effets, regrouper: true);
                tx.Commit();
            }
            if (!arrivee.Regroupe) return messages;   // la pile a bougé entre-temps : la ligne est revenue sous son uid

            Equipment.Remove(objet.Uid, objet.Quantity);
            messages.Add(ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(objet.Uid)));
            messages.Add(RegroupementPiles.Suivre(arrivee, ligne.Gid, ligne.Quantite, ligne.Effets));
            Console.WriteLine($"[Équipement] L'objet {objet.Uid} rejoint la pile {arrivee.Uid} ({arrivee.Total}).");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Équipement] Objet {objet.Uid} : rangement dans sa pile impossible ({ex.Message}).");
        }
        return messages;
    }

    private static bool CiteParUnPrereglage(long perso, long uid)
    {
        try { return MagasinPrereglages.De(perso).Any(p => p.Objets.Any(o => o.Uid == uid)); }
        catch (Exception ex)
        {
            // Dans le doute la ligne reste : une pile de moins vaut mieux qu'un préréglage cassé.
            Console.WriteLine($"[Équipement] Préréglages illisibles, l'objet {uid} garde sa ligne : {ex.Message}");
            return true;
        }
    }

    private static (int Gid, int Quantite, int Place, string? Effets)? Lire(SqliteConnection c, SqliteTransaction? tx,
                                                                           long perso, long uid)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Gid, Quantity, Position, Effects FROM CharacterItems WHERE Uid = $u AND CharacterId = $p;";
        cmd.Parameters.AddWithValue("$u", uid);
        cmd.Parameters.AddWithValue("$p", perso);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return (r.GetInt32(0), r.IsDBNull(1) ? 1 : r.GetInt32(1), r.IsDBNull(2) ? Equipment.Bag : r.GetInt32(2),
                r.IsDBNull(3) ? null : r.GetString(3));
    }

    private static int Executer(SqliteConnection c, SqliteTransaction tx, string sql, long perso, long uid, int n,
                                params (string Nom, int Valeur)[] autres)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$p", perso);
        cmd.Parameters.AddWithValue("$u", uid);
        cmd.Parameters.AddWithValue("$n", n);
        foreach (var (nom, valeur) in autres) cmd.Parameters.AddWithValue(nom, valeur);
        return cmd.ExecuteNonQuery();
    }
}
