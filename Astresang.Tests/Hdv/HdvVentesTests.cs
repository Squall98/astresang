using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Ajouts.Hdv;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Hdv
{
    /// <summary>Étape D1b-13 : vendre, acheter, retirer à l'HDV (base d'essai jetable).</summary>
    [Collection("HdvBase")]
    public sealed class HdvVentesTests : IDisposable
    {
        // Une ligne cachée de forgemagie (effet -1, le reliquat) et une signature : elles doivent survivre telles quelles.
        private const string EffetsCaches = "[[118, 25, 0, 0], [-1, 4250, 0, 0], [988, 0, 0, 0, \"Artisan\"]]";
        private const long Vendeur = 7, PersoVendeur = 70, Acheteur = 8, PersoAcheteur = 80;
        private const int Hdv = 1262;

        private readonly string _chemin = Path.Combine(Path.GetTempPath(), $"hdv13-{Guid.NewGuid():N}.db");
        private readonly string _chaine;
        private readonly Func<string> _avant = MagasinHdv.Chaine;
        private readonly Func<long> _uidAvant = VentesHdv.UidNeuf;
        private long _uid = 900000;

        public HdvVentesTests()
        {
            _chaine = new SqliteConnectionStringBuilder { DataSource = _chemin, Pooling = false }.ToString();
            Sql("CREATE TABLE ItemTemplates (Id INTEGER PRIMARY KEY, NameId INTEGER, Type INTEGER, Data TEXT);" +
                "CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER, Kamas INTEGER NOT NULL DEFAULT 0);" +
                "CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL, Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);" +
                "INSERT INTO ItemTemplates VALUES (2414, 0, 16, '{}'), (289, 0, 34, '{}');" +
                $"INSERT INTO Characters VALUES ({PersoVendeur}, {Vendeur}, 1000), ({PersoAcheteur}, {Acheteur}, 50000);" +
                $"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ({PersoVendeur}, 5001, 2414, 1, 63, '{EffetsCaches.Replace("'", "''")}');" +
                $"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ({PersoVendeur}, 5002, 289, 37, 63, '[]');");
            MagasinHdv.Chaine = () => _chaine;
            VentesHdv.UidNeuf = () => ++_uid;
        }

        public void Dispose()
        {
            MagasinHdv.Chaine = _avant;
            VentesHdv.UidNeuf = _uidAvant;
            SqliteConnection.ClearAllPools();
            try { File.Delete(_chemin); } catch { }
        }

        private void Sql(string sql)
        {
            using var c = new SqliteConnection(_chaine);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            t.ExecuteNonQuery();
        }

        private object? Valeur(string sql)
        {
            using var c = new SqliteConnection(_chaine);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            return t.ExecuteScalar();
        }

        [Fact]
        public void Un_objet_a_lignes_cachees_vendu_puis_achete_arrive_identique()
        {
            var v = VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 5001, 1, 20000, GestesHdv.Taxe(20000, 2), 400, 100, 100 + 3600);
            Assert.Equal(VentesHdv.Refus.Aucun, v.Refus);
            Assert.Equal(5001, v.Offre!.Uid);                                   // pile entière : même uid
            Assert.Equal(600, v.KamasApres);                                    // taxe 2 % = 400, perdue
            Assert.Equal(0L, Valeur($"SELECT COUNT(*) FROM CharacterItems WHERE Uid = 5001"));
            Assert.Equal(EffetsCaches, (string)Valeur("SELECT Effets FROM hdv_offres")!);

            var visee = VentesHdv.OffreVisee(Hdv, 5001, 1, 20000, 200);
            Assert.NotNull(visee);
            var a = VentesHdv.Acheter(Acheteur, PersoAcheteur, 50000, visee!.Id, 200);
            Assert.Equal(VentesHdv.Refus.Aucun, a.Refus);
            Assert.True(a.Vente > 0);
            Assert.Equal(a.Vente, Valeur("SELECT Id FROM hdv_ventes;"));
            Assert.Equal(30000, a.KamasApres);
            Assert.Equal(EffetsCaches, (string)Valeur($"SELECT Effects FROM CharacterItems WHERE CharacterId = {PersoAcheteur} AND Uid = {a.UidRecu}")!);
            Assert.Equal(20000L, Valeur($"SELECT Kamas FROM BanqueKamas WHERE Compte = {Vendeur}"));   // vendeur payé en banque
            Assert.Equal(30000L, Valeur($"SELECT Kamas FROM Characters WHERE Id = {PersoAcheteur}"));
            Assert.Equal(0L, Valeur("SELECT COUNT(*) FROM hdv_offres"));
            Assert.Equal(20000, VentesHdv.PrixMoyen(2414, 20));

            // La même offre ne s'achète pas deux fois.
            Assert.Equal(VentesHdv.Refus.OffreAbsente, VentesHdv.Acheter(Acheteur, PersoAcheteur, 30000, visee.Id, 200).Refus);
        }

        [Fact]
        public void Une_part_de_pile_prend_un_uid_neuf_et_revient_au_sac_quand_on_la_retire()
        {
            var v = VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 5002, 10, 500, 10, 400, 100, 9999);
            Assert.Equal(VentesHdv.Refus.Aucun, v.Refus);
            Assert.Equal(900001, v.Offre!.Uid);
            Assert.Equal(27, v.ResteDansLeSac);
            Assert.Equal(27L, Valeur("SELECT Quantity FROM CharacterItems WHERE Uid = 5002"));

            // Changer le prix (taxe de modification), puis retirer.
            var m = VentesHdv.ChangerPrix(Vendeur, PersoVendeur, v.KamasApres, Hdv, 900001, 450, 5);
            Assert.Equal(VentesHdv.Refus.Aucun, m.Refus);
            Assert.Equal(985, m.KamasApres);
            Assert.Equal(450L, Valeur("SELECT Prix FROM hdv_offres"));
            Assert.Equal(VentesHdv.Refus.OffreAbsente, VentesHdv.Retirer(Acheteur, PersoAcheteur, Hdv, 900001).Refus);   // pas la sienne

            // D1b-99 : les 10 retirés rejoignent les 27 restés dans le sac (une seule pile).
            var r = VentesHdv.Retirer(Vendeur, PersoVendeur, Hdv, 900001);
            Assert.Equal(VentesHdv.Refus.Aucun, r.Refus);
            Assert.True(r.Regroupe);
            Assert.Equal(5002, r.UidRecu);
            Assert.Equal(37, r.Total);
            Assert.Equal(37L, Valeur("SELECT Quantity FROM CharacterItems WHERE Uid = 5002"));
            Assert.Equal(0L, Valeur("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 900001"));
            Assert.Equal(0L, Valeur("SELECT COUNT(*) FROM hdv_offres"));
        }

        [Fact]
        public void Places_kamas_et_quantite_sont_controles()
        {
            Assert.Equal(VentesHdv.Refus.PlusDePlace, VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 5002, 1, 10, 1, 0, 100, 999).Refus);
            Assert.Equal(VentesHdv.Refus.PasAssezDeKamas, VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 3, Hdv, 5002, 1, 1000, 20, 400, 100, 999).Refus);
            Assert.Equal(VentesHdv.Refus.QuantiteInvalide, VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 5002, 100, 10, 1, 400, 100, 999).Refus);
            Assert.Equal(VentesHdv.Refus.ObjetAbsent, VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 4242, 1, 10, 1, 400, 100, 999).Refus);
            Assert.Equal(VentesHdv.Refus.ObjetAbsent, VentesHdv.MettreEnVente(Acheteur, PersoAcheteur, 1000, Hdv, 5002, 1, 10, 1, 400, 100, 999).Refus);
            Assert.Equal(37L, Valeur("SELECT Quantity FROM CharacterItems WHERE Uid = 5002"));   // rien n'a bougé
            Assert.Equal(1000L, Valeur($"SELECT Kamas FROM Characters WHERE Id = {PersoVendeur}"));
        }

        [Fact]
        public void L_achat_vise_la_moins_chere_au_prix_vu_et_refuse_si_le_prix_a_monte()
        {
            VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 5002, 10, 600, 0, 400, 100, 9999);
            VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 5002, 10, 400, 0, 400, 100, 9999);
            var ligne = MagasinHdv.OffresDe(Hdv, 289, 200).First();              // la ligne montrée au jeu
            Assert.Equal(400, ligne.Prix);
            Assert.Equal(400, VentesHdv.OffreVisee(Hdv, ligne.Uid, 10, 400, 200)!.Prix);
            Assert.Null(VentesHdv.OffreVisee(Hdv, ligne.Uid, 10, 300, 200));     // plus cher que ce qu'il a vu
            Assert.Null(VentesHdv.OffreVisee(Hdv, ligne.Uid, 100, 0, 200));      // pas de lot de 100
            Assert.Equal(VentesHdv.Refus.PasAssezDeKamas, VentesHdv.Acheter(Acheteur, PersoAcheteur, 399, ligne.Id, 200).Refus);
        }

        [Fact]
        public void Les_invendus_reviennent_en_banque_identiques()
        {
            VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 5001, 1, 20000, 0, 400, 100, 500);
            Assert.Empty(VentesHdv.RendreInvendus(Vendeur, 499));
            var rendues = VentesHdv.RendreInvendus(Vendeur, 500);
            Assert.Single(rendues);
            Assert.Equal(EffetsCaches, (string)Valeur($"SELECT Effets FROM BanqueObjets WHERE Compte = {Vendeur} AND Uid = 5001")!);
            Assert.Equal(0L, Valeur("SELECT COUNT(*) FROM hdv_offres"));
        }

        [Fact]
        public void Un_uid_redonne_entre_temps_n_ecrase_rien_au_retour()
        {
            VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 5001, 1, 20000, 0, 400, 100, 9999);
            // Après un redémarrage, le donneur d'uid a redonné 5001 à un autre objet.
            Sql($"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ({PersoAcheteur}, 5001, 289, 1, 63, '[]');");
            var r = VentesHdv.Retirer(Vendeur, PersoVendeur, Hdv, 5001);
            Assert.Equal(VentesHdv.Refus.Aucun, r.Refus);
            Assert.NotEqual(5001, r.UidRecu);
            Assert.Equal(EffetsCaches, (string)Valeur($"SELECT Effects FROM CharacterItems WHERE Uid = {r.UidRecu}")!);
        }

        [Fact]
        public void La_taxe_s_arrondit_au_kama_superieur()
        {
            Assert.Equal(1, GestesHdv.Taxe(1, 2));
            Assert.Equal(400, GestesHdv.Taxe(20000, 2));
            Assert.Equal(0, GestesHdv.Taxe(20000, 0));
        }

        // ─── Étape D1b-47 : l'HDV demande à DatabaseManager.UidPris si un uid est libre ───

        [Fact]
        public void Un_uid_pris_par_le_coffre_du_havre_sac_n_est_pas_redonne_au_retrait()
        {
            VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 5001, 1, 20000, 0, 400, 100, 9999);
            Sql("CREATE TABLE HavenBagChest (Id INTEGER PRIMARY KEY AUTOINCREMENT, Uid INTEGER NOT NULL);" +
                "INSERT INTO HavenBagChest (Uid) VALUES (5001);");
            var r = VentesHdv.Retirer(Vendeur, PersoVendeur, Hdv, 5001);
            Assert.Equal(VentesHdv.Refus.Aucun, r.Refus);
            Assert.NotEqual(5001, r.UidRecu);
            Assert.Equal(EffetsCaches, (string)Valeur($"SELECT Effects FROM CharacterItems WHERE Uid = {r.UidRecu}")!);
            Assert.Equal(1L, Valeur("SELECT COUNT(*) FROM HavenBagChest WHERE Uid = 5001"));
        }

        [Fact]
        public void Un_uid_porte_par_une_autre_offre_n_est_pas_redonne_a_l_achat()
        {
            var v = VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 5001, 1, 20000, 0, 400, 100, 9999);
            // Une autre offre porte le même uid (cas anormal, base reprise) : l'acheteur reçoit un uid neuf.
            Sql("INSERT INTO hdv_offres (Hdv, Compte, Personnage, Uid, Gid, Quantite, Prix, Effets, MiseEnVente, Expire) " +
                $"VALUES ({Hdv}, {Vendeur}, {PersoVendeur}, 5001, 289, 1, 99999, '[]', 100, 9999);");
            var a = VentesHdv.Acheter(Acheteur, PersoAcheteur, 50000, v.Offre!.Id, 200);
            Assert.Equal(VentesHdv.Refus.Aucun, a.Refus);
            Assert.NotEqual(5001, a.UidRecu);
            Assert.Equal(1L, Valeur("SELECT COUNT(*) FROM hdv_offres WHERE Uid = 5001"));
        }

        [Fact]
        public void Un_retrait_ordinaire_garde_son_uid_sans_en_depenser_un_neuf()
        {
            Sql("CREATE TABLE IF NOT EXISTS HavenBagChest (Id INTEGER PRIMARY KEY AUTOINCREMENT, Uid INTEGER NOT NULL);");
            VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 5001, 1, 20000, 0, 400, 100, 9999);
            long avant = _uid;
            var r = VentesHdv.Retirer(Vendeur, PersoVendeur, Hdv, 5001);
            Assert.Equal(VentesHdv.Refus.Aucun, r.Refus);
            Assert.Equal(5001, r.UidRecu);
            Assert.Equal(avant, _uid);
        }
    }

    /// <summary>Les messages de D1b-13, comme le jeu les lit.</summary>
    public sealed class HdvMessagesVenteTests
    {
        private static Dictionary<int, List<ProtoField>> Champs(byte[] m)
            => ProtoMessage.Parse(m).Fields.GroupBy(f => f.FieldNumber).ToDictionary(g => g.Key, g => g.ToList());

        [Fact]
        public void Kes_porte_l_objet_le_prix_et_les_heures()
        {
            var o = new MagasinHdv.Offre(1, 1261, 7, 70, 900001, 289, 10, 500, "[]", 0, 7200);
            var kes = Champs(ProtocoleHdv.OffreEnVente(o, 0));
            var kfa = Champs(kes[1][0].BytesValue);
            Assert.Equal(900001, kfa[1][0].VarIntValue);   // uid
            Assert.Equal(289, kfa[3][0].VarIntValue);      // gid
            Assert.Equal(10, kfa[4][0].VarIntValue);
            Assert.Equal(500, kes[2][0].VarIntValue);
            Assert.Equal(7200, kes[4][0].VarIntValue);     // secondes
            Assert.Equal(900001, Champs(ProtocoleHdv.OffreSortie(900001))[1][0].VarIntValue);
        }

        [Fact]
        public void Kcq_porte_le_prix_moyen_et_les_meilleurs_prix_en_f5()
        {
            var kcq = Champs(ProtocoleHdv.PrixVendeur(289, 12, new long[] { 15, 120, 0, 0 }));
            Assert.Equal(289, kcq[3][0].VarIntValue);
            Assert.Equal(12, kcq[4][0].VarIntValue);
            Assert.True(Champs(kcq[5][0].BytesValue).ContainsKey(1));
        }

        [Fact]
        public void Les_demandes_de_vente_d_achat_et_de_retrait_se_lisent()
        {
            Assert.Equal((5002L, 500L, 10), ProtocoleHdv.LireUidPrixQuantite(Pb.New().Var(1, 5002).Var(2, 500).Var(3, 10).Build()));
            // kge relevé en jeu le 08/11/2026 : « Mettre en vente » d'un chapeau à 5 000 kamas.
            Assert.Equal((5000L, 777001L, 1), ProtocoleHdv.LirePrixUidQuantite(new byte[] { 0x08, 0x88, 0x27, 0x10, 0xA9, 0xB6, 0x2F, 0x18, 0x01 }));
            Assert.Equal((-10L, 900001L), ProtocoleHdv.LireDeplacement(Pb.New().Var(1, -10).Var(2, 900001).Build()));
        }
    }
}
