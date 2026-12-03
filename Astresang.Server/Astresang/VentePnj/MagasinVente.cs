using System;
using System.Collections.Generic;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.VentePnj
{
    /// <summary>
    /// La vente à un PNJ, côté base (étape D1b-29) : retrouver les objets du sac, puis, en une seule
    /// transaction, les retirer et créditer les kamas. Rien n'est écrit si un seul objet manque.
    /// </summary>
    public sealed class MagasinVente
    {
        private readonly string _connexion;

        public MagasinVente(string connexion) => _connexion = connexion;

        private static MagasinVente? _actuel;

        /// <summary>Le magasin de la vraie base (les tests en créent un sur leur propre base).</summary>
        public static MagasinVente Actuel => _actuel ??= new MagasinVente(DatabaseManager.WorldConnectionString);

        /// <summary>
        /// Une ligne de vente : l'objet du sac, combien part, combien il en reste, le prix unitaire.
        /// </summary>
        public sealed record Ligne(long Uid, int Gid, int Quantite, string Effets, int Reste, long PrixUnitaire)
        {
            public long Total => checked(Quantite * PrixUnitaire);
        }

        /// <summary>Pourquoi une demande n'a pas donné de ligne.</summary>
        public sealed record Rejet(long A, long B, string Motif);

        /// <summary>
        /// Les lignes de vente d'une demande. Chaque couple vient du client : un uid et une quantité,
        /// dans un ordre qui dépend du message (kdh : uid puis quantité ; kek : quantité puis uid) ;
        /// on prend pour uid celui des deux qui est un objet du sac de ce personnage, ce qui rend
        /// l'ordre sans importance. Un objet porté, absent, d'un autre, sans prix, ou une quantité
        /// au-delà de la pile : rejeté.
        /// </summary>
        public (List<Ligne> Lignes, List<Rejet> Rejets) Preparer(long personnage,
            IReadOnlyList<(long A, long B)> demandes, Func<int, long> prixUnitaire)
        {
            var lignes = new List<Ligne>();
            var rejets = new List<Rejet>();
            var vus = new HashSet<long>();
            using var c = Ouvrir();
            foreach (var (a, b) in demandes)
            {
                var objet = DansLeSac(c, personnage, a);
                long quantite = b;
                if (objet == null)
                {
                    objet = DansLeSac(c, personnage, b);
                    quantite = a;
                }
                if (objet == null) { rejets.Add(new Rejet(a, b, "pas dans le sac")); continue; }
                if (!vus.Add(objet.Value.Uid)) { rejets.Add(new Rejet(a, b, "objet demandé deux fois")); continue; }
                if (quantite <= 0 || quantite > objet.Value.Quantite) { rejets.Add(new Rejet(a, b, $"quantité {quantite} sur {objet.Value.Quantite}")); continue; }
                long prix = prixUnitaire(objet.Value.Gid);
                if (prix <= 0) { rejets.Add(new Rejet(a, b, $"objet {objet.Value.Gid} sans prix de rachat")); continue; }
                lignes.Add(new Ligne(objet.Value.Uid, objet.Value.Gid, (int)quantite, objet.Value.Effets,
                                     objet.Value.Quantite - (int)quantite, prix));
            }
            return (lignes, rejets);
        }

        /// <summary>
        /// Fait la vente : retire chaque ligne du sac et pose les kamas du personnage à
        /// <paramref name="kamasSession"/> + le total (les kamas de la session font foi, la base peut
        /// avoir du retard). Null si un objet a bougé entre-temps : alors rien n'est écrit.
        /// </summary>
        public long? Appliquer(long personnage, long kamasSession, IReadOnlyList<Ligne> lignes)
        {
            if (lignes.Count == 0) return null;
            long total = 0;
            foreach (var l in lignes) total = checked(total + l.Total);
            long kamas = checked(kamasSession + total);

            using var c = Ouvrir();
            using var tx = c.BeginTransaction();
            foreach (var l in lignes)
            {
                using var t = c.CreateCommand();
                t.Transaction = tx;
                t.CommandText = l.Reste <= 0
                    ? "DELETE FROM CharacterItems WHERE CharacterId = $p AND Uid = $u AND Position = $sac AND Quantity = $q;"
                    : "UPDATE CharacterItems SET Quantity = Quantity - $n WHERE CharacterId = $p AND Uid = $u AND Position = $sac AND Quantity = $q;";
                t.Parameters.AddWithValue("$p", personnage);
                t.Parameters.AddWithValue("$u", l.Uid);
                t.Parameters.AddWithValue("$sac", Equipment.Bag);
                t.Parameters.AddWithValue("$q", l.Quantite + l.Reste);
                t.Parameters.AddWithValue("$n", l.Quantite);
                if (t.ExecuteNonQuery() != 1) { tx.Rollback(); return null; }
            }
            using (var t = c.CreateCommand())
            {
                t.Transaction = tx;
                t.CommandText = "UPDATE Characters SET Kamas = $k WHERE Id = $p;";
                t.Parameters.AddWithValue("$k", kamas);
                t.Parameters.AddWithValue("$p", personnage);
                if (t.ExecuteNonQuery() != 1) { tx.Rollback(); return null; }
            }
            tx.Commit();
            return kamas;
        }

        private static (long Uid, int Gid, int Quantite, string Effets)? DansLeSac(SqliteConnection c, long personnage, long uid)
        {
            if (uid <= 0) return null;
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Gid, Quantity, Effects FROM CharacterItems WHERE CharacterId = $p AND Uid = $u AND Position = $sac;";
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$u", uid);
            t.Parameters.AddWithValue("$sac", Equipment.Bag);
            using var r = t.ExecuteReader();
            if (!r.Read()) return null;
            return (uid, r.GetInt32(0), r.IsDBNull(1) ? 1 : r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2));
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }
    }
}
