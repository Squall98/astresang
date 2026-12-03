using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Objets;
using Microsoft.Data.Sqlite;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Hdv
{
    /// <summary>
    /// L'écriture des ventes de l'HDV (étape D1b-13) dans <c>world.db</c> : chaque geste est UNE
    /// transaction SQLite, et rien n'est écrit si une seule condition manque au moment d'écrire
    /// (objet parti, offre déjà achetée, kamas insuffisants). La garde des transactions est appelée
    /// avant, par <see cref="ServiceHdv"/>.
    ///
    /// L'objet voyage avec sa chaîne d'effets telle qu'en base, lignes cachées comprises (réserve
    /// de puits, signatures) : sac → offre → sac (achat ou retrait) ou banque (invendu), toujours
    /// recopiée à l'identique. Une pile mise en vente entière garde son uid ; une part de pile en
    /// prend un neuf. Les kamas d'une vente vont à la banque du compte vendeur, même déconnecté
    /// (comme l'officiel) ; la taxe de mise en vente est perdue (jamais rendue).
    /// </summary>
    public static class VentesHdv
    {
        /// <summary>Un seul geste d'HDV à la fois sur le serveur : deux acheteurs ne prennent jamais la même offre.</summary>
        private static readonly object Verrou = new();

        /// <summary>Le donneur d'uid neuf (les tests le remplacent).</summary>
        internal static Func<long> UidNeuf { get; set; } = DatabaseManager.NextItemUid;

        public enum Refus { Aucun, ObjetAbsent, QuantiteInvalide, PasAssezDeKamas, PlusDePlace, OffreAbsente, PrixChange, Base, SonPropreLot }

        public sealed record MiseEnVente(Refus Refus, MagasinHdv.Offre? Offre = null, long KamasApres = 0, int ResteDansLeSac = 0);
        /// <summary>D1b-99 : <c>Regroupe</c> = l'objet a rejoint la pile identique du sac (uid <c>UidRecu</c>, <c>Total</c> = sa quantité).</summary>
        public sealed record Achat(Refus Refus, MagasinHdv.Offre? Offre = null, long UidRecu = 0, long KamasApres = 0, int Total = 0, bool Regroupe = false)
        {
            public long Vente { get; init; }
        }
        public sealed record Retrait(Refus Refus, MagasinHdv.Offre? Offre = null, long UidRecu = 0, int Total = 0, bool Regroupe = false);
        public sealed record ObjetDuSac(long Uid, int Gid, int Quantite, string Effets);

        /// <summary>Un objet du sac (pas porté), tel qu'en base ; null s'il n'y est pas.</summary>
        public static ObjetDuSac? DansLeSac(long personnage, long uid)
        {
            using var c = MagasinHdv.Ouvrir();
            return DansLeSac(c, null, personnage, uid);
        }

        private static ObjetDuSac? DansLeSac(SqliteConnection c, SqliteTransaction? tx, long personnage, long uid)
        {
            using var t = c.CreateCommand();
            t.Transaction = tx;
            t.CommandText = "SELECT Gid, Quantity, Effects FROM CharacterItems WHERE CharacterId = $p AND Uid = $u AND Position = $sac;";
            t.Parameters.AddWithValue("$p", personnage);
            t.Parameters.AddWithValue("$u", uid);
            t.Parameters.AddWithValue("$sac", Equipment.Bag);
            using var r = t.ExecuteReader();
            return r.Read() ? new ObjetDuSac(uid, r.GetInt32(0), r.IsDBNull(1) ? 1 : r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2)) : null;
        }

        /// <summary>
        /// Mettre en vente un lot de <paramref name="quantite"/> pris dans le sac. <paramref name="kamas"/> :
        /// ceux de la session (la base peut avoir du retard), réécrits moins la taxe.
        /// </summary>
        public static MiseEnVente MettreEnVente(long compte, long personnage, long kamas, int hdv, long uidSac, int quantite,
                                                long prix, long taxe, int placesMax, long maintenant, long expire)
        {
            if (quantite <= 0 || prix <= 0) return new(Refus.QuantiteInvalide);
            if (taxe < 0 || kamas < taxe) return new(Refus.PasAssezDeKamas);
            lock (Verrou)
            {
                try
                {
                    using var c = MagasinHdv.Ouvrir();
                    var o = DansLeSac(c, null, personnage, uidSac);
                    if (o == null) return new(Refus.ObjetAbsent);
                    if (quantite > o.Quantite) return new(Refus.QuantiteInvalide);
                    if (Compter(c, "SELECT COUNT(*) FROM hdv_offres WHERE Compte = $c AND Hdv = $h;", ("$c", compte), ("$h", hdv)) >= placesMax)
                        return new(Refus.PlusDePlace);
                    bool entiere = quantite == o.Quantite;
                    long uidOffre = entiere ? uidSac : UidNeuf();

                    using var tx = c.BeginTransaction();
                    int n = Executer(c, tx, entiere
                            ? "DELETE FROM CharacterItems WHERE CharacterId = $p AND Uid = $u AND Position = $sac AND Quantity = $n;"
                            : "UPDATE CharacterItems SET Quantity = Quantity - $n WHERE CharacterId = $p AND Uid = $u AND Position = $sac AND Quantity > $n;",
                        ("$p", personnage), ("$u", uidSac), ("$sac", Equipment.Bag), ("$n", quantite));
                    if (n != 1) { tx.Rollback(); return new(Refus.ObjetAbsent); }
                    var offre = new MagasinHdv.Offre(0, hdv, compte, personnage, uidOffre, o.Gid, quantite, prix,
                                                     string.IsNullOrEmpty(o.Effets) ? "[]" : o.Effets, maintenant, expire);
                    long id = Inserer(c, tx, offre);
                    Executer(c, tx, "UPDATE Characters SET Kamas = $k WHERE Id = $p;", ("$k", kamas - taxe), ("$p", personnage));
                    tx.Commit();
                    return new(Refus.Aucun, offre with { Id = id }, kamas - taxe, o.Quantite - quantite);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[HDV] Mise en vente refusée par la base : {ex.Message}");
                    return new(Refus.Base);
                }
            }
        }

        /// <summary>Changer le prix d'une de ses offres, contre la taxe de modification.</summary>
        public static MiseEnVente ChangerPrix(long compte, long personnage, long kamas, int hdv, long uidOffre, long prix, long taxe)
        {
            if (prix <= 0) return new(Refus.QuantiteInvalide);
            if (taxe < 0 || kamas < taxe) return new(Refus.PasAssezDeKamas);
            lock (Verrou)
            {
                try
                {
                    using var c = MagasinHdv.Ouvrir();
                    var offre = OffreDuCompte(c, compte, hdv, uidOffre);
                    if (offre == null) return new(Refus.OffreAbsente);
                    using var tx = c.BeginTransaction();
                    Executer(c, tx, "UPDATE hdv_offres SET Prix = $x WHERE Id = $i;", ("$x", prix), ("$i", offre.Id));
                    Executer(c, tx, "UPDATE Characters SET Kamas = $k WHERE Id = $p;", ("$k", kamas - taxe), ("$p", personnage));
                    tx.Commit();
                    return new(Refus.Aucun, offre with { Prix = prix }, kamas - taxe);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[HDV] Changement de prix refusé par la base : {ex.Message}");
                    return new(Refus.Base);
                }
            }
        }

        /// <summary>Retirer une de ses offres : l'objet revient dans le sac du personnage, identique. La taxe n'est pas rendue.</summary>
        public static Retrait Retirer(long compte, long personnage, int hdv, long uidOffre)
        {
            lock (Verrou)
            {
                try
                {
                    using var c = MagasinHdv.Ouvrir();
                    var offre = OffreDuCompte(c, compte, hdv, uidOffre);
                    if (offre == null) return new(Refus.OffreAbsente);
                    long uid = UidLibre(c, offre);
                    bool regrouper = RegroupementPiles.Regrouper(offre.Gid);
                    using var tx = c.BeginTransaction();
                    if (Executer(c, tx, "DELETE FROM hdv_offres WHERE Id = $i;", ("$i", offre.Id)) != 1) { tx.Rollback(); return new(Refus.OffreAbsente); }
                    var a = DansLeSacDe(c, tx, personnage, uid, offre, regrouper);
                    tx.Commit();
                    return new(Refus.Aucun, offre, a.Uid, a.Total, a.Regroupe);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[HDV] Retrait refusé par la base : {ex.Message}");
                    return new(Refus.Base);
                }
            }
        }

        /// <summary>
        /// L'offre que l'acheteur vise : le jeu renvoie l'uid de la ligne (mêmes objet et effets) et la
        /// taille du lot ; on prend la moins chère de ces offres, pas plus chère que le prix vu.
        /// </summary>
        /// <remarks>
        /// Étape D1b-212 (n° 7) : <paramref name="compteAcheteur"/> (0 : personne) passe après les autres comptes.
        /// Si une offre d'un autre compte va au prix vu, c'est elle ; s'il ne reste que les siennes, la sienne
        /// revient, et <see cref="Acheter"/> la refuse (<see cref="Refus.SonPropreLot"/>).
        /// </remarks>
        public static MagasinHdv.Offre? OffreVisee(int hdv, long uidLigne, int quantite, long prixVu, long maintenant, long compteAcheteur = 0)
        {
            using var c = MagasinHdv.Ouvrir();
            return OffreVisee(c, hdv, uidLigne, quantite, prixVu, maintenant, compteAcheteur);
        }

        private static MagasinHdv.Offre? OffreVisee(SqliteConnection c, int hdv, long uidLigne, int quantite, long prixVu, long maintenant,
                                                   long compteAcheteur = 0)
        {
            var ligne = Lire(c, "Hdv = $h AND Uid = $u AND Expire > $m", ("$h", hdv), ("$u", uidLigne), ("$m", maintenant)).FirstOrDefault();
            if (ligne == null) return null;
            string effets = Normaliser(ligne.Effets);
            var possibles = Lire(c, "Hdv = $h AND Gid = $g AND Quantite = $q AND Expire > $m ORDER BY Prix, Id",
                                 ("$h", hdv), ("$g", ligne.Gid), ("$q", quantite), ("$m", maintenant))
                            .Where(o => Normaliser(o.Effets) == effets && (prixVu <= 0 || o.Prix <= prixVu)).ToList();
            return possibles.FirstOrDefault(o => compteAcheteur <= 0 || o.Compte != compteAcheteur) ?? possibles.FirstOrDefault();
        }

        /// <summary>
        /// Acheter une offre : l'objet arrive dans le sac de l'acheteur (même chaîne d'effets), ses kamas
        /// baissent du prix, ceux de la banque du vendeur montent d'autant, la vente est notée.
        /// </summary>
        public static Achat Acheter(long compte, long personnage, long kamas, long idOffre, long maintenant)
        {
            lock (Verrou)
            {
                try
                {
                    using var c = MagasinHdv.Ouvrir();
                    var offre = Lire(c, "Id = $i AND Expire > $m", ("$i", idOffre), ("$m", maintenant)).FirstOrDefault();
                    if (offre == null) return new(Refus.OffreAbsente);
                    // Étape D1b-212 (n° 7) : jamais son propre lot, quel que soit le personnage du compte.
                    if (offre.Compte == compte) return new(Refus.SonPropreLot);
                    if (kamas < offre.Prix) return new(Refus.PasAssezDeKamas);
                    long uid = UidLibre(c, offre);
                    bool regrouper = RegroupementPiles.Regrouper(offre.Gid);
                    using var tx = c.BeginTransaction();
                    if (Executer(c, tx, "DELETE FROM hdv_offres WHERE Id = $i;", ("$i", offre.Id)) != 1) { tx.Rollback(); return new(Refus.OffreAbsente); }
                    var a = DansLeSacDe(c, tx, personnage, uid, offre, regrouper);
                    Executer(c, tx, "UPDATE Characters SET Kamas = $k WHERE Id = $p;", ("$k", kamas - offre.Prix), ("$p", personnage));
                    Executer(c, tx, "INSERT INTO BanqueKamas (Compte, Kamas) VALUES ($c, $k) ON CONFLICT(Compte) DO UPDATE SET Kamas = Kamas + $k;",
                             ("$c", offre.Compte), ("$k", offre.Prix));
                    Executer(c, tx, @"INSERT INTO hdv_ventes (Hdv, Vendeur, VendeurPerso, Acheteur, AcheteurPerso, Gid, Quantite, Prix, Effets, Quand)
                                      VALUES ($h, $v, $vp, $a, $ap, $g, $q, $x, $e, $d);",
                             ("$h", offre.Hdv), ("$v", offre.Compte), ("$vp", offre.Personnage), ("$a", compte), ("$ap", personnage),
                             ("$g", offre.Gid), ("$q", offre.Quantite), ("$x", offre.Prix), ("$e", offre.Effets), ("$d", maintenant));
                    using var vente = c.CreateCommand();
                    vente.Transaction = tx;
                    vente.CommandText = "SELECT last_insert_rowid();";
                    long idVente = (long)vente.ExecuteScalar()!;
                    tx.Commit();
                    return new(Refus.Aucun, offre, a.Uid, kamas - offre.Prix, a.Total, a.Regroupe) { Vente = idVente };
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[HDV] Achat refusé par la base : {ex.Message}");
                    return new(Refus.Base);
                }
            }
        }

        /// <summary>
        /// Les offres expirées d'un compte reviennent dans sa banque, identiques (taxe non rendue). Rend
        /// les offres rendues.
        /// </summary>
        public static List<MagasinHdv.Offre> RendreInvendus(long compte, long maintenant)
        {
            var rendues = new List<MagasinHdv.Offre>();
            lock (Verrou)
            {
                try
                {
                    using var c = MagasinHdv.Ouvrir();
                    foreach (var offre in Lire(c, "Compte = $c AND Expire <= $m ORDER BY Id", ("$c", compte), ("$m", maintenant)))
                    {
                        long uid = UidLibre(c, offre);
                        using var tx = c.BeginTransaction();
                        if (Executer(c, tx, "DELETE FROM hdv_offres WHERE Id = $i;", ("$i", offre.Id)) != 1) { tx.Rollback(); continue; }
                        Executer(c, tx, "INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite, Effets) VALUES ($u, $c, $g, $n, $e);",
                                 ("$u", uid), ("$c", compte), ("$g", offre.Gid), ("$n", offre.Quantite), ("$e", offre.Effets));
                        // D1b-66 : l'invendu reste dans l'historique (onglet « Invendus »).
                        Executer(c, tx, @"INSERT INTO hdv_invendus (Hdv, Compte, Personnage, Gid, Quantite, Prix, Effets, Quand)
                                          VALUES ($h, $c, $p, $g, $n, $x, $e, $d);",
                                 ("$h", offre.Hdv), ("$c", compte), ("$p", offre.Personnage), ("$g", offre.Gid), ("$n", offre.Quantite),
                                 ("$x", offre.Prix), ("$e", offre.Effets), ("$d", maintenant));
                        tx.Commit();
                        rendues.Add(offre with { Uid = uid });
                    }
                }
                catch (Exception ex) { Console.WriteLine($"[HDV] Retour des invendus : {ex.Message}"); }
            }
            return rendues;
        }

        /// <summary>Le prix moyen d'une unité sur les dernières ventes de cet objet (tous HDV), 0 sans vente.</summary>
        public static long PrixMoyen(int gid, int dernieres)
        {
            using var c = MagasinHdv.Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Prix, Quantite FROM hdv_ventes WHERE Gid = $g ORDER BY Quand DESC, Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$g", gid);
            q.Parameters.AddWithValue("$n", dernieres);
            using var r = q.ExecuteReader();
            long prix = 0, unites = 0;
            while (r.Read()) { prix += r.GetInt64(0); unites += Math.Max(1, r.GetInt64(1)); }
            return unites == 0 ? 0 : (long)Math.Round((double)prix / unites);
        }

        /// <summary>
        /// D1b-66 : le prix moyen d'une unité de chaque objet déjà vendu (ses <paramref name="dernieres"/>
        /// dernières ventes, tous HDV) ; le jeu le montre dans la colonne « Prix moyen » de l'onglet Acheter.
        /// </summary>
        public static Dictionary<int, long> PrixMoyens(int dernieres)
        {
            var prix = new Dictionary<int, long>();
            using var c = MagasinHdv.Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT Gid, SUM(Prix), SUM(MAX(1, Quantite)) FROM (
                                  SELECT Gid, Prix, Quantite, ROW_NUMBER() OVER (PARTITION BY Gid ORDER BY Quand DESC, Id DESC) AS Rang
                                  FROM hdv_ventes)
                              WHERE Rang <= $n GROUP BY Gid ORDER BY Gid;";
            q.Parameters.AddWithValue("$n", Math.Max(1, dernieres));
            using var r = q.ExecuteReader();
            while (r.Read())
            {
                long unites = r.GetInt64(2);
                if (unites > 0) prix[r.GetInt32(0)] = (long)Math.Round((double)r.GetInt64(1) / unites);
            }
            return prix;
        }

        /// <summary>Une ligne de l'historique d'un vendeur : un lot vendu, ou rendu invendu.</summary>
        public sealed record LigneHistorique(int Hdv, int Gid, int Quantite, long Prix, string Effets, long Quand, bool Vendu);

        /// <summary>
        /// D1b-66 : l'historique d'un compte (ventes et invendus depuis <paramref name="depuis"/>), les plus
        /// récents d'abord, au plus <paramref name="max"/> lignes.
        /// </summary>
        public static List<LigneHistorique> Historique(long compte, long depuis, int max)
        {
            var lignes = new List<LigneHistorique>();
            using var c = MagasinHdv.Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT Hdv, Gid, Quantite, Prix, Effets, Quand, 1 AS Vendu, Id FROM hdv_ventes WHERE Vendeur = $c AND Quand >= $d
                              UNION ALL
                              SELECT Hdv, Gid, Quantite, Prix, Effets, Quand, 0 AS Vendu, Id FROM hdv_invendus WHERE Compte = $c AND Quand >= $d
                              ORDER BY 6 DESC, 8 DESC LIMIT $n;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$d", depuis);
            q.Parameters.AddWithValue("$n", Math.Max(1, max));
            using var r = q.ExecuteReader();
            while (r.Read())
                lignes.Add(new LigneHistorique(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt64(3),
                                               r.IsDBNull(4) ? "[]" : r.GetString(4), r.GetInt64(5), r.GetInt64(6) == 1));
            return lignes;
        }

        /// <summary>
        /// D1b-66 : à l'entrée en jeu, les ventes faites depuis la dernière présence du compte (nombre de lots,
        /// kamas), puis la présence est notée. Rien à la toute première entrée (aucune présence connue).
        /// </summary>
        public static (int Lots, long Kamas) VentesPendantAbsence(long compte, long maintenant)
        {
            lock (Verrou)
            {
                using var c = MagasinHdv.Ouvrir();
                long? depuis;
                using (var q = c.CreateCommand())
                {
                    q.CommandText = "SELECT Quand FROM hdv_vu WHERE Compte = $c;";
                    q.Parameters.AddWithValue("$c", compte);
                    depuis = q.ExecuteScalar() is long l ? l : null;
                }
                (int, long) resume = (0, 0);
                if (depuis is long d)
                {
                    var ventes = VentesDepuis(compte, d);
                    resume = (ventes.Count, ventes.Sum(v => v.Prix));
                }
                NoterPresence(c, compte, maintenant);
                return resume;
            }
        }

        /// <summary>D1b-66 : le compte est là (sortie du monde) ; les ventes d'avant lui ont déjà été dites.</summary>
        public static void NoterPresence(long compte, long maintenant)
        {
            lock (Verrou)
            {
                using var c = MagasinHdv.Ouvrir();
                NoterPresence(c, compte, maintenant);
            }
        }

        private static void NoterPresence(SqliteConnection c, long compte, long maintenant)
        {
            using var t = c.CreateCommand();
            t.CommandText = "INSERT INTO hdv_vu (Compte, Quand) VALUES ($c, $m) ON CONFLICT(Compte) DO UPDATE SET Quand = MAX(Quand, $m);";
            t.Parameters.AddWithValue("$c", compte);
            t.Parameters.AddWithValue("$m", maintenant);
            t.ExecuteNonQuery();
        }

        /// <summary>Les ventes d'un compte depuis une date (pour le prévenir à son retour).</summary>
        public static List<(int Gid, int Quantite, long Prix, long Quand)> VentesDepuis(long compte, long depuis)
        {
            var liste = new List<(int, int, long, long)>();
            using var c = MagasinHdv.Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Gid, Quantite, Prix, Quand FROM hdv_ventes WHERE Vendeur = $c AND Quand > $d ORDER BY Quand;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$d", depuis);
            using var r = q.ExecuteReader();
            while (r.Read()) liste.Add((r.GetInt32(0), r.GetInt32(1), r.GetInt64(2), r.GetInt64(3)));
            return liste;
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────────

        internal static string Normaliser(string? effets) => string.IsNullOrWhiteSpace(effets) ? "[]" : effets.Replace(" ", "");

        private static MagasinHdv.Offre? OffreDuCompte(SqliteConnection c, long compte, int hdv, long uid)
            => Lire(c, "Compte = $c AND Hdv = $h AND Uid = $u", ("$c", compte), ("$h", hdv), ("$u", uid)).FirstOrDefault();

        /// <summary>
        /// L'uid de l'offre s'il n'est porté par aucun autre objet rangé, sinon un neuf. Étape D1b-47 :
        /// la liste des rangements est celle de <see cref="DatabaseManager.UidPris"/> (sacs, banque,
        /// coffre du havre-sac, et tout rangement inscrit par <c>InscrireTableDObjets</c>), plus les
        /// autres offres de l'HDV (la table de départ est exclue de <c>UidPris</c>, pas les autres lignes).
        /// </summary>
        private static long UidLibre(SqliteConnection c, MagasinHdv.Offre offre)
        {
            bool pris = DatabaseManager.UidPris(c, offre.Uid, sauf: MagasinHdv.TableOffres)
                        || Compter(c, $"SELECT COUNT(*) FROM {MagasinHdv.TableOffres} WHERE Uid = $u AND Id <> $i;",
                                   ("$u", offre.Uid), ("$i", offre.Id)) > 0;
            return pris ? UidNeuf() : offre.Uid;
        }

        /// <summary>
        /// L'objet de l'offre dans le sac : sur la pile identique s'il y en a une (étape D1b-99 : avant, une pile
        /// neuve à chaque achat ou retrait), sinon une ligne neuve sous <paramref name="uid"/>.
        /// </summary>
        private static RegroupementPiles.Arrivee DansLeSacDe(SqliteConnection c, SqliteTransaction tx, long personnage, long uid,
                                                             MagasinHdv.Offre o, bool regrouper)
            => RegroupementPiles.DansLeSac(c, tx, personnage, uid, o.Gid, o.Quantite, o.Effets, regrouper);

        private static long Inserer(SqliteConnection c, SqliteTransaction tx, MagasinHdv.Offre o)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO hdv_offres (Hdv, Compte, Personnage, Uid, Gid, Quantite, Prix, Effets, MiseEnVente, Expire)
                                VALUES ($h, $c, $p, $u, $g, $q, $x, $e, $d, $f); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$h", o.Hdv);
            cmd.Parameters.AddWithValue("$c", o.Compte);
            cmd.Parameters.AddWithValue("$p", o.Personnage);
            cmd.Parameters.AddWithValue("$u", o.Uid);
            cmd.Parameters.AddWithValue("$g", o.Gid);
            cmd.Parameters.AddWithValue("$q", o.Quantite);
            cmd.Parameters.AddWithValue("$x", o.Prix);
            cmd.Parameters.AddWithValue("$e", o.Effets);
            cmd.Parameters.AddWithValue("$d", o.MiseEnVente);
            cmd.Parameters.AddWithValue("$f", o.Expire);
            return (long)cmd.ExecuteScalar()!;
        }

        private static int Executer(SqliteConnection c, SqliteTransaction tx, string sql, params (string, object)[] p)
        {
            using var t = c.CreateCommand();
            t.Transaction = tx;
            t.CommandText = sql;
            foreach (var (n, v) in p) t.Parameters.AddWithValue(n, v);
            return t.ExecuteNonQuery();
        }

        private static long Compter(SqliteConnection c, string sql, params (string, object)[] p)
        {
            using var t = c.CreateCommand();
            t.CommandText = sql;
            foreach (var (n, v) in p) t.Parameters.AddWithValue(n, v);
            return t.ExecuteScalar() is long l ? l : 0;
        }

        private static List<MagasinHdv.Offre> Lire(SqliteConnection c, string ou, params (string, object)[] p)
        {
            var liste = new List<MagasinHdv.Offre>();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Id, Hdv, Compte, Personnage, Uid, Gid, Quantite, Prix, Effets, MiseEnVente, Expire FROM hdv_offres WHERE " + ou + ";";
            foreach (var (n, v) in p) q.Parameters.AddWithValue(n, v);
            using var r = q.ExecuteReader();
            while (r.Read())
                liste.Add(new MagasinHdv.Offre(r.GetInt64(0), r.GetInt32(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt32(5),
                                                r.GetInt32(6), r.GetInt64(7), r.GetString(8), r.GetInt64(9), r.GetInt64(10)));
            return liste;
        }
    }
}
