using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Handlers
{
    /// <summary>Les sorties et les ingrédients d'une fabrication sont validés ensemble.</summary>
    internal static class FabricationAtelier
    {
        internal sealed record Sortie(RegroupementPiles.Arrivee Arrivee, string Effets, int Quantite);
        internal sealed record Consommation(Equipment.Item Objet, int Quantite, int Reste);
        internal sealed record Resultat(IReadOnlyList<Sortie> Sorties, IReadOnlyList<Consommation> Ingredients, int Signatures);
        internal sealed record Brisage(Consommation Source, IReadOnlyList<(int Rune, Sortie Sortie)> Sorties);

        internal static Resultat? Fabriquer(string connexion, long personnage, int modele, int quantite, int signatures,
            bool empilable, Func<bool, string> fabriquerEffets,
            IReadOnlyDictionary<int, int>? parRecette = null, IReadOnlyList<Equipment.Item>? sac = null,
            bool exigerToutesLesSorties = false, bool coutParLot = false)
        {
            var sorties = new List<Sortie>();
            var ingredients = new List<Consommation>();
            bool enPile = empilable && signatures == 0;
            var uids = new long[enPile ? 1 : quantite];
            for (int i = 0; i < uids.Length; i++) uids[i] = DatabaseManager.NextItemUid();
            try
            {
                using var c = new SqliteConnection(connexion);
                c.Open();
                using var t = c.BeginTransaction();
                int signes = 0;
                int produites = 0;
                for (int i = 0; i < uids.Length; i++)
                {
                    bool signe = i < signatures;
                    int unites = enPile ? quantite : 1;
                    string effets = fabriquerEffets(signe);
                    var arrivee = Ranger(c, t, personnage, modele, uids[i], unites, effets, enPile);
                    if (arrivee == null && enPile)
                        arrivee = Ranger(c, t, personnage, modele, uids[i], unites, effets, false);
                    if (arrivee == null) continue;
                    sorties.Add(new Sortie(arrivee, effets, unites));
                    produites += unites;
                    if (signe) signes++;
                }
                if (produites == 0 || (exigerToutesLesSorties && produites != quantite)) return null;

                if (parRecette != null && sac != null)
                {
                    // Une recette coûte ses ingrédients par unité produite ; un échange (bourse, boîte) coûte une
                    // fois pour tout le lot (relecture D1b-192, E1 : 250 bourses partaient pour un lot de 250).
                    var couts = parRecette.ToDictionary(x => x.Key, x => coutParLot ? x.Value : checked(x.Value * produites));
                    if (signes > 0) couts[Forgemagic.SignatureRune] = signes;
                    foreach (var objet in sac)
                    {
                        if (!couts.TryGetValue(objet.Template, out int besoin) || besoin <= 0) continue;
                        var pris = Consommer(c, t, personnage, objet, Math.Min(besoin, objet.Quantity));
                        if (pris == null) continue;
                        ingredients.Add(pris);
                        couts[objet.Template] -= pris.Quantite;
                    }
                    if (couts.Values.Any(n => n != 0)) return null;
                }

                t.Commit();
                return new Resultat(sorties, ingredients, signes);
            }
            catch (SqliteException ex)
            {
                Console.WriteLine($"[Atelier] Fabrication de {modele} refusée en base : {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Échange UNE unité d'un objet précis du sac contre un lot entier (bourse, boîte à choix), dans une seule
        /// transaction : tout le lot arrive et une seule source part, ou rien ne change (relecture D1b-192, E1).
        /// </summary>
        internal static Resultat? Echanger(string connexion, long personnage, Equipment.Item source, int modele,
            int quantite, bool empilable, Func<bool, string> fabriquerEffets)
            => Fabriquer(connexion, personnage, modele, quantite, signatures: 0, empilable, fabriquerEffets,
                new Dictionary<int, int> { [source.Template] = 1 }, new[] { source }, exigerToutesLesSorties: true,
                coutParLot: true);

        private static RegroupementPiles.Arrivee? Ranger(SqliteConnection c, SqliteTransaction t, long personnage,
            int modele, long uid, int quantite, string effets, bool empiler)
        {
            const int SqliteConstraint = 19;
            const string Pose = "pose_objet";
            t.Save(Pose);
            try
            {
                var arrivee = RegroupementPiles.DansLeSac(c, t, personnage, uid, modele, quantite, effets, empiler);
                t.Release(Pose);
                return arrivee;
            }
            catch (Exception ex) when (ex is InvalidOperationException or SqliteException { SqliteErrorCode: SqliteConstraint })
            {
                t.Rollback(Pose);
                t.Release(Pose);
                Console.WriteLine($"[Atelier] Objet {modele} refusé : {ex.Message}");
                return null;
            }
        }

        internal static Brisage? Briser(string connexion, long personnage, Equipment.Item objet, int quantite,
            Func<int, IReadOnlyDictionary<int, int>> calculerRunes, Func<Forgemagic.Template, string> fabriquerEffets)
        {
            try
            {
                using var c = new SqliteConnection(connexion);
                c.Open();
                using var t = c.BeginTransaction();
                var source = Consommer(c, t, personnage, objet, quantite);
                if (source == null) return null;
                var sorties = new List<(int Rune, Sortie Sortie)>();
                foreach (var (rune, nombre) in calculerRunes(source.Quantite))
                {
                    var modele = Forgemagic.TemplateOf(rune);
                    if (modele == null || nombre <= 0) return null;
                    bool empiler = Forgemagic.Stacks(modele);
                    int unites = empiler ? nombre : 1;
                    for (int i = 0; i < nombre; i += unites)
                    {
                        long uid = DatabaseManager.NextItemUid();
                        string effets = fabriquerEffets(modele);
                        var arrivee = Ranger(c, t, personnage, rune, uid, unites, effets, empiler);
                        if (arrivee == null && empiler) arrivee = Ranger(c, t, personnage, rune, uid, unites, effets, false);
                        if (arrivee == null) return null;
                        sorties.Add((rune, new Sortie(arrivee, effets, unites)));
                    }
                }
                t.Commit();
                return new Brisage(source, sorties);
            }
            catch (Exception ex) when (ex is SqliteException or OverflowException)
            {
                Console.WriteLine($"[Atelier] Objet {objet.Uid} non brisé : {ex.Message}");
                return null;
            }
        }

        private static Consommation? Consommer(SqliteConnection c, SqliteTransaction t, long personnage,
            Equipment.Item objet, int quantite)
        {
            using var q = c.CreateCommand();
            q.Transaction = t;
            q.CommandText = "SELECT Quantity FROM CharacterItems WHERE CharacterId = $p AND Uid = $u AND Gid = $g AND Position = $sac;";
            q.Parameters.AddWithValue("$p", personnage);
            q.Parameters.AddWithValue("$u", objet.Uid);
            q.Parameters.AddWithValue("$g", objet.Template);
            q.Parameters.AddWithValue("$sac", Equipment.Bag);
            if (q.ExecuteScalar() is not long disponible || disponible <= 0 || quantite <= 0) return null;
            int pris = (int)Math.Min(disponible, quantite);
            int reste = checked((int)(disponible - pris));
            q.Parameters.AddWithValue("$n", reste);
            q.CommandText = (reste == 0 ? "DELETE FROM CharacterItems" : "UPDATE CharacterItems SET Quantity = $n") +
                " WHERE CharacterId = $p AND Uid = $u AND Gid = $g AND Position = $sac;";
            return q.ExecuteNonQuery() == 1 ? new Consommation(objet, pris, reste) : null;
        }
    }
}
