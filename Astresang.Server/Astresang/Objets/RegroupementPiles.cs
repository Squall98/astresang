using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Un objet qui arrive dans le sac rejoint la pile identique qui y est déjà (étape D1b-98).
    /// </summary>
    /// <remarks>
    /// Vu par le bot (D1a-78) : 16 piles de Blé dans le sac au lieu d'une. La récolte et le butin
    /// (<c>DatabaseManager.AddItemToInventory</c>) empilaient déjà ; <c>Equipment.GrantAsync</c> (récompenses de
    /// quête et de succès, objets donnés par un PNJ, <c>.item</c>) et l'achat chez un marchand PNJ créaient
    /// toujours une ligne neuve. Une pile « identique » : même modèle, dans le sac (63), mêmes effets
    /// (texte des effets égal, vide = « [] »), et un modèle qui s'empile (pas un familier).
    /// Réglage <c>objets.regrouper_piles</c> (oui par défaut) : non = comportement d'avant.
    /// </remarks>
    public static class RegroupementPiles
    {
        public const string Cle = "objets.regrouper_piles";

        /// <summary>Le regroupement est allumé (oui si le réglage manque).</summary>
        public static bool Actif()
        {
            try { return ReglagesServeur.Booleen(Cle); } catch { return true; }
        }

        /// <summary>Deux textes d'effets qui disent la même chose (vide, null et « [] » sont égaux).</summary>
        public static bool MemesEffets(string? a, string? b) => Normal(a) == Normal(b);

        private static string Normal(string? e)
        {
            // D1b-99 : les espaces ne comptent pas (l'HDV écrit les effets sans espaces, VentesHdv.Normaliser).
            string t = string.Concat((e ?? "").Where(ch => !char.IsWhiteSpace(ch)));
            return t.Length == 0 || t == "[]" ? "" : t;
        }

        /// <summary>
        /// L'uid de la pile du sac où ranger <paramref name="gid"/> avec ces effets ; 0 s'il n'y en a pas
        /// (ou si le regroupement est coupé, ou si le modèle ne s'empile pas).
        /// </summary>
        public static long PileDe(long personnage, int gid, string? effets)
            => PileDe(DatabaseManager.WorldConnectionString, personnage, gid, effets);

        internal static long PileDe(string connexion, long personnage, int gid, string? effets)
        {
            if (personnage <= 0 || !Actif() || !Familiers.EmpilageFamiliers.Empilable(gid)) return 0;
            try
            {
                using var c = new SqliteConnection(connexion);
                c.Open();
                return PileDe(c, null, personnage, gid, effets);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Objets] Regroupement de piles : lecture impossible ({ex.Message}).");
            }
            return 0;
        }

        /// <summary>
        /// La même recherche sur une connexion déjà ouverte, dans sa transaction (HDV, échange, banque :
        /// étape D1b-99). Ne regarde ni le réglage ni le modèle : voir <see cref="Regrouper"/>.
        /// <paramref name="sauf"/> : un uid à ne pas prendre (la ligne qui part).
        /// </summary>
        internal static long PileDe(SqliteConnection c, SqliteTransaction? tx, long personnage, int gid, string? effets,
            long sauf = 0, int quantite = 0)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT Uid, Effects FROM CharacterItems WHERE CharacterId = $p AND Gid = $g " +
                              "AND Position = $sac AND Uid <> $sauf AND ($n = 0 OR Quantity BETWEEN 1 AND $max - $n) ORDER BY Uid";
            cmd.Parameters.AddWithValue("$p", personnage);
            cmd.Parameters.AddWithValue("$g", gid);
            cmd.Parameters.AddWithValue("$sac", Equipment.Bag);
            cmd.Parameters.AddWithValue("$sauf", sauf);
            cmd.Parameters.AddWithValue("$n", quantite);
            cmd.Parameters.AddWithValue("$max", int.MaxValue);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string? e = r.IsDBNull(1) ? null : r.GetString(1);
                if (MemesEffets(e, effets)) return r.GetInt64(0);
            }
            return 0;
        }

        /// <summary>Le regroupement s'applique à ce modèle (réglage allumé, et pas un familier qui garde sa ligne).</summary>
        public static bool Regrouper(int gid) => Actif() && Familiers.EmpilageFamiliers.Empilable(gid);

        /// <summary>Ce qui est arrivé dans le sac : la pile (uid), son total, et si elle existait déjà.</summary>
        public sealed record Arrivee(long Uid, int Total, bool Regroupe);

        /// <summary>
        /// Range <paramref name="quantite"/> × <paramref name="gid"/> dans le sac, dans la transaction donnée
        /// (étape D1b-99 : achat et retrait à l'HDV, retrait de banque, échange ; suite : retrait du coffre de guilde
        /// et d'un coffre de maison) : sur la pile identique du sac
        /// si <paramref name="regrouper"/> et qu'elle existe, sinon une ligne neuve sous <paramref name="uidNeuf"/>.
        /// </summary>
        internal static Arrivee DansLeSac(SqliteConnection c, SqliteTransaction tx, long personnage, long uidNeuf, int gid,
                                          int quantite, string? effets, bool regrouper, long sauf = 0)
        {
            if (quantite <= 0) throw new InvalidOperationException("La quantité à ranger doit être positive.");
            long pile = regrouper ? PileDe(c, tx, personnage, gid, effets, sauf, quantite) : 0;
            if (pile != 0)
            {
                using var u = c.CreateCommand();
                u.Transaction = tx;
                u.CommandText = "UPDATE CharacterItems SET Quantity = Quantity + $n WHERE CharacterId = $p AND Uid = $u; " +
                                "SELECT Quantity FROM CharacterItems WHERE CharacterId = $p AND Uid = $u AND changes() = 1;";
                u.Parameters.AddWithValue("$n", quantite);
                u.Parameters.AddWithValue("$p", personnage);
                u.Parameters.AddWithValue("$u", pile);
                if (u.ExecuteScalar() is not long total) throw new InvalidOperationException($"Pile {pile} non mise à jour.");
                return new Arrivee(pile, checked((int)total), true);
            }
            using var t = c.CreateCommand();
            t.Transaction = tx;
            t.CommandText = "INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ($p, $u, $g, $n, $sac, $e);";
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$u", uidNeuf);
            t.Parameters.AddWithValue("$g", gid);
            t.Parameters.AddWithValue("$n", quantite);
            t.Parameters.AddWithValue("$sac", Equipment.Bag);
            t.Parameters.AddWithValue("$e", (object?)effets ?? DBNull.Value);
            if (t.ExecuteNonQuery() != 1) throw new InvalidOperationException($"Objet {uidNeuf} non inséré.");
            return new Arrivee(uidNeuf, quantite, false);
        }

        /// <summary>
        /// Après <see cref="DansLeSac"/>, dans la session de celui qui reçoit (SessionContext) : le sac en mémoire
        /// suit la base, et rend le message pour le jeu. Pile existante : <c>ivj</c> avec son nouveau total
        /// (<c>iua</c> sur un uid déjà affiché AJOUTE sa quantité : 37 − 10 affichait 64, D1b-17) ;
        /// ligne neuve : <c>iua</c> avec l'objet entier.
        /// </summary>
        public static byte[] Suivre(Arrivee a, int gid, int quantite, string? effets)
        {
            if (a.Regroupe)
            {
                Equipment.ActualiserPile(a.Uid, gid, a.Total, effets);
                try { GameState.SetInventory(DatabaseManager.LoadInventory(Network.SessionContext.State.CharacterId)); } catch { }
                return PilesAffichees.Total(a.Uid, a.Total);
            }
            Equipment.Add(a.Uid, gid, quantite, Equipment.Bag, effets);
            return PilesAffichees.Arrivee(new HavenBagStore.StoredItem { Uid = a.Uid, Gid = gid, Quantity = quantite, Effects = effets ?? "" },
                                          dejaAffichee: false);
        }

        /// <summary>Ajoute <paramref name="quantite"/> à la pile ; rend le nouveau total, ou -1 si rien n'a été écrit.</summary>
        public static int Ajouter(long personnage, long uid, int quantite)
            => Ajouter(DatabaseManager.WorldConnectionString, personnage, uid, quantite);

        internal static int Ajouter(string connexion, long personnage, long uid, int quantite)
        {
            if (quantite <= 0) return -1;
            try
            {
                using var c = new SqliteConnection(connexion);
                c.Open();
                var cmd = c.CreateCommand();
                cmd.CommandText = "UPDATE CharacterItems SET Quantity = Quantity + $q WHERE CharacterId = $p AND Uid = $u " +
                                  "AND Position = $sac AND Quantity <= $max - $q; SELECT Quantity FROM CharacterItems WHERE CharacterId = $p AND Uid = $u AND changes() > 0;";
                cmd.Parameters.AddWithValue("$q", quantite);
                // D1b-129b : une pile tient en 32 bits. Au-delà, rien n'est écrit ici et l'appelant fait une autre pile
                // (avant : l'addition restait en base, la relecture échouait, et l'achat posait en plus une ligne neuve).
                cmd.Parameters.AddWithValue("$max", int.MaxValue);
                cmd.Parameters.AddWithValue("$p", personnage);
                cmd.Parameters.AddWithValue("$u", uid);
                cmd.Parameters.AddWithValue("$sac", Equipment.Bag);
                object? total = cmd.ExecuteScalar();
                return total == null || total is DBNull ? -1 : Convert.ToInt32(total);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Objets] Regroupement de piles : écriture impossible ({ex.Message}).");
                return -1;
            }
        }
    }

    /// <summary>Le réglage du regroupement (module « Objets »).</summary>
    internal sealed class ReglagesRegroupementPiles : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(RegroupementPiles.Cle, "Objets",
                "Un objet qui arrive dans le sac (quête, succès, PNJ, .item, achat chez un marchand ou à l'HDV, retrait de l'HDV, de la banque, du coffre de guilde ou d'un coffre de maison, échange) rejoint la pile identique déjà présente (même objet, mêmes effets). Non = une nouvelle pile à chaque fois.",
                true);
        }
    }
}
