using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Echange
{
    /// <summary>
    /// L'écriture d'un échange dans la base du monde (étape D1b-14) : objets et kamas des deux côtés
    /// en UNE transaction SQLite. Si quoi que ce soit manque au moment d'écrire, rien n'est écrit.
    ///
    /// Une pile donnée entière change seulement de propriétaire (même ligne, même uid, mêmes effets,
    /// lignes cachées comprises) ; une pile partagée laisse le reste au donneur et la part donnée
    /// arrive chez l'autre sous un uid neuf, avec la même chaîne d'effets. Étape D1b-99 : si celui qui reçoit
    /// a déjà la pile identique dans son sac (même modèle, mêmes effets), ce qu'il reçoit s'y ajoute.
    /// </summary>
    public sealed class StockEchange
    {
        private readonly string _connexion;
        public StockEchange(string connexion) => _connexion = connexion;

        private static StockEchange? _actuel;
        public static StockEchange Actuel
        {
            get => _actuel ??= new StockEchange(DatabaseManager.WorldConnectionString);
            set => _actuel = value;
        }

        public Func<long> UidNeuf { get; set; } = DatabaseManager.NextItemUid;

        public sealed record Resultat(long KamasA, long KamasB, IReadOnlyList<ObjetTransfere> RecusParA, IReadOnlyList<ObjetTransfere> RecusParB);

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }

        /// <summary>Les effets d'un objet du sac, tels qu'en base (pour la garde).</summary>
        public string? Effets(long perso, long uid)
        {
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Effects FROM CharacterItems WHERE CharacterId = $p AND Uid = $u;";
            t.Parameters.AddWithValue("$p", perso);
            t.Parameters.AddWithValue("$u", uid);
            return t.ExecuteScalar() as string;
        }

        /// <summary>
        /// L'offre lue en base : chaque objet dans le sac du joueur, en quantité suffisante. Null si
        /// un seul manque (vendu, détruit, porté entre-temps).
        /// </summary>
        public List<ObjetTransfere>? Lire(long perso, IReadOnlyDictionary<long, int> offre)
        {
            var sortie = new List<ObjetTransfere>();
            using var c = Ouvrir();
            foreach (var (uid, n) in offre)
            {
                using var t = c.CreateCommand();
                t.CommandText = "SELECT Gid, Quantity, Effects FROM CharacterItems WHERE CharacterId = $p AND Uid = $u AND Position = $sac;";
                t.Parameters.AddWithValue("$p", perso);
                t.Parameters.AddWithValue("$u", uid);
                t.Parameters.AddWithValue("$sac", Equipment.Bag);
                using var r = t.ExecuteReader();
                if (!r.Read()) return null;
                int a = r.IsDBNull(1) ? 1 : r.GetInt32(1);
                if (n <= 0 || n > a) return null;
                sortie.Add(new ObjetTransfere(uid, r.GetInt32(0), n, r.IsDBNull(2) ? null : r.GetString(2)));
            }
            return sortie;
        }

        /// <summary>
        /// Fait l'échange. <paramref name="kamasDeA"/>, <paramref name="kamasDeB"/> : les kamas en session
        /// (la base peut avoir du retard), réécrits avec le résultat. Null : rien n'a été écrit.
        /// </summary>
        public Resultat? Transferer(long a, long kamasDeA, IReadOnlyList<ObjetTransfere> objetsA, long donneA,
                                    long b, long kamasDeB, IReadOnlyList<ObjetTransfere> objetsB, long donneB)
        {
            if (donneA < 0 || donneB < 0 || donneA > kamasDeA || donneB > kamasDeB) return null;

            // Les uid neufs avant la transaction : leur donneur lit la même base.
            var neufs = new Dictionary<long, long>();
            foreach (var (o, quantiteEnBase) in Quantites(a, objetsA).Concat(Quantites(b, objetsB)))
                if (o.Quantite < quantiteEnBase) neufs[o.Uid] = UidNeuf();

            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            try
            {
                var recusParB = Donner(c, tx, a, b, objetsA, neufs);
                var recusParA = Donner(c, tx, b, a, objetsB, neufs);
                if (recusParA == null || recusParB == null) { tx.Rollback(); return null; }

                // checked : deux fortunes proches de 2^63 ne débordent pas vers un solde négatif (durcissement D1b-141).
                long finA = checked(kamasDeA - donneA + donneB), finB = checked(kamasDeB - donneB + donneA);
                Kamas(c, tx, a, finA);
                Kamas(c, tx, b, finB);
                tx.Commit();
                return new Resultat(finA, finB, recusParA, recusParB);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Échange] Écriture refusée : {ex.Message}");
                try { tx.Rollback(); } catch { }
                return null;
            }
        }

        private IEnumerable<(ObjetTransfere, int)> Quantites(long perso, IReadOnlyList<ObjetTransfere> objets)
        {
            using var c = Ouvrir();
            var liste = new List<(ObjetTransfere, int)>();
            foreach (var o in objets)
            {
                using var t = c.CreateCommand();
                t.CommandText = "SELECT Quantity FROM CharacterItems WHERE CharacterId = $p AND Uid = $u;";
                t.Parameters.AddWithValue("$p", perso);
                t.Parameters.AddWithValue("$u", o.Uid);
                liste.Add((o, t.ExecuteScalar() is long q ? (int)q : 0));
            }
            return liste;
        }

        private static List<ObjetTransfere>? Donner(SqliteConnection c, SqliteTransaction tx, long de, long vers,
                                                     IReadOnlyList<ObjetTransfere> objets, IReadOnlyDictionary<long, long> neufs)
        {
            var recus = new List<ObjetTransfere>();
            foreach (var o in objets)
            {
                if (neufs.TryGetValue(o.Uid, out long neuf))
                {
                    using (var t = c.CreateCommand())
                    {
                        t.Transaction = tx;
                        t.CommandText = "UPDATE CharacterItems SET Quantity = Quantity - $n WHERE CharacterId = $de AND Uid = $u AND Position = $sac AND Quantity > $n;";
                        t.Parameters.AddWithValue("$n", o.Quantite);
                        t.Parameters.AddWithValue("$de", de);
                        t.Parameters.AddWithValue("$u", o.Uid);
                        t.Parameters.AddWithValue("$sac", Equipment.Bag);
                        if (t.ExecuteNonQuery() != 1) return null;
                    }
                    // D1b-99 : la part reçue rejoint la pile identique du sac de celui qui reçoit.
                    var a = RegroupementPiles.DansLeSac(c, tx, vers, neuf, o.Gid, o.Quantite, o.Effets,
                                                        RegroupementPiles.Regrouper(o.Gid));
                    recus.Add(o with { Uid = a.Uid });
                }
                else if (RegroupementPiles.Regrouper(o.Gid)
                    && RegroupementPiles.PileDe(c, tx, vers, o.Gid, o.Effets, quantite: o.Quantite) != 0)
                {
                    // D1b-99 : la pile entière donnée rejoint celle de celui qui reçoit (avant : deux piles chez lui).
                    using (var t = c.CreateCommand())
                    {
                        t.Transaction = tx;
                        t.CommandText = "DELETE FROM CharacterItems WHERE CharacterId = $de AND Uid = $u AND Position = $sac AND Quantity = $n;";
                        t.Parameters.AddWithValue("$de", de);
                        t.Parameters.AddWithValue("$u", o.Uid);
                        t.Parameters.AddWithValue("$n", o.Quantite);
                        t.Parameters.AddWithValue("$sac", Equipment.Bag);
                        if (t.ExecuteNonQuery() != 1) return null;
                    }
                    var arrivee = RegroupementPiles.DansLeSac(c, tx, vers, o.Uid, o.Gid, o.Quantite, o.Effets, regrouper: true);
                    recus.Add(o with { Uid = arrivee.Uid });
                }
                else
                {
                    using var t = c.CreateCommand();
                    t.Transaction = tx;
                    t.CommandText = "UPDATE CharacterItems SET CharacterId = $vers, Position = $sac WHERE CharacterId = $de AND Uid = $u AND Position = $sac AND Quantity = $n;";
                    t.Parameters.AddWithValue("$vers", vers);
                    t.Parameters.AddWithValue("$de", de);
                    t.Parameters.AddWithValue("$u", o.Uid);
                    t.Parameters.AddWithValue("$n", o.Quantite);
                    t.Parameters.AddWithValue("$sac", Equipment.Bag);
                    if (t.ExecuteNonQuery() != 1) return null;
                    recus.Add(o);
                }
            }
            return recus;
        }

        private static void Kamas(SqliteConnection c, SqliteTransaction tx, long perso, long kamas)
        {
            using var t = c.CreateCommand();
            t.Transaction = tx;
            t.CommandText = "UPDATE Characters SET Kamas = $k WHERE Id = $p;";
            t.Parameters.AddWithValue("$k", kamas);
            t.Parameters.AddWithValue("$p", perso);
            t.ExecuteNonQuery();
        }
    }
}
