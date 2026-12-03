using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Ajouts.Hdv;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Hdv
{
    /// <summary>Étape D1b-66 : historique des ventes, prix moyens, résumé d'absence, niveau max (base d'essai jetable).</summary>
    [Collection("HdvBase")]
    public sealed class HdvHistoriqueTests : IDisposable
    {
        private const long Vendeur = 7, PersoVendeur = 70, Acheteur = 8, PersoAcheteur = 80, Autre = 9, PersoAutre = 90;
        private const int Hdv = 1261;

        private readonly string _chemin = Path.Combine(Path.GetTempPath(), $"hdv66-{Guid.NewGuid():N}.db");
        private readonly string _chaine;
        private readonly Func<string> _avant = MagasinHdv.Chaine;
        private readonly Func<long> _uidAvant = VentesHdv.UidNeuf;
        private long _uid = 910000;

        public HdvHistoriqueTests()
        {
            _chaine = new SqliteConnectionStringBuilder { DataSource = _chemin, Pooling = false }.ToString();
            Sql("CREATE TABLE ItemTemplates (Id INTEGER PRIMARY KEY, NameId INTEGER, Type INTEGER, Data TEXT);" +
                "CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER, Kamas INTEGER NOT NULL DEFAULT 0);" +
                "CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL, Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);" +
                "INSERT INTO ItemTemplates VALUES (289, 0, 34, '{\"level\": 1}'), (2414, 0, 16, '{\"level\": 20}'), (8000, 0, 16, 'pas du json');" +
                $"INSERT INTO Characters VALUES ({PersoVendeur}, {Vendeur}, 100000), ({PersoAcheteur}, {Acheteur}, 100000), ({PersoAutre}, {Autre}, 100000);" +
                $"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ({PersoVendeur}, 5002, 289, 100, 63, '[]');" +
                $"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ({PersoAutre}, 6002, 289, 100, 63, '[]');");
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

        /// <summary>Le vendeur met un lot de <paramref name="lot"/> à <paramref name="prix"/>, l'acheteur l'achète à l'heure <paramref name="quand"/>.</summary>
        private void VendreEtAcheter(long compte, long perso, long uidSac, int lot, long prix, long quand)
        {
            var v = VentesHdv.MettreEnVente(compte, perso, 100000, Hdv, uidSac, lot, prix, 0, 400, quand - 10, quand + 100000);
            Assert.Equal(VentesHdv.Refus.Aucun, v.Refus);
            var a = VentesHdv.Acheter(Acheteur, PersoAcheteur, 100000, v.Offre!.Id, quand);
            Assert.Equal(VentesHdv.Refus.Aucun, a.Refus);
        }

        [Fact]
        public void L_historique_montre_ventes_et_invendus_du_compte_seulement_les_plus_recents_d_abord()
        {
            VendreEtAcheter(Vendeur, PersoVendeur, 5002, 10, 500, 1000);
            VendreEtAcheter(Autre, PersoAutre, 6002, 10, 700, 1100);                       // pas à lui
            VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 100000, Hdv, 5002, 1, 90, 0, 400, 1200, 1300);
            Assert.Single(VentesHdv.RendreInvendus(Vendeur, 1300));                          // invendu rendu à 1300

            var h = VentesHdv.Historique(Vendeur, 0, 500);
            Assert.Equal(2, h.Count);
            Assert.False(h[0].Vendu);                                                        // l'invendu, le plus récent
            Assert.Equal((Hdv, 289, 1, 90L, 1300L), (h[0].Hdv, h[0].Gid, h[0].Quantite, h[0].Prix, h[0].Quand));
            Assert.True(h[1].Vendu);
            Assert.Equal((10, 500L, 1000L), (h[1].Quantite, h[1].Prix, h[1].Quand));

            Assert.Single(VentesHdv.Historique(Vendeur, 1001, 500));                          // fenêtre de jours
            Assert.Single(VentesHdv.Historique(Vendeur, 0, 1));                               // nombre de lignes
            Assert.Empty(VentesHdv.Historique(Acheteur, 0, 500));                             // l'acheteur n'a rien vendu
        }

        [Fact]
        public void Le_prix_moyen_est_par_unite_sur_les_dernieres_ventes_reglables()
        {
            VendreEtAcheter(Vendeur, PersoVendeur, 5002, 10, 500, 1000);   // 50 l'unité
            VendreEtAcheter(Vendeur, PersoVendeur, 5002, 10, 300, 2000);   // 30 l'unité, la plus récente
            VendreEtAcheter(Vendeur, PersoVendeur, 5002, 1, 70, 500);      // 70, la plus ancienne

            Assert.Equal(40, VentesHdv.PrixMoyen(289, 2));                  // (500 + 300) / 20
            Assert.Equal(30, VentesHdv.PrixMoyen(289, 1));
            Assert.Equal(41, VentesHdv.PrixMoyen(289, 20));                 // 870 / 21 = 41,4

            var tous = VentesHdv.PrixMoyens(2);
            Assert.Equal(new Dictionary<int, long> { [289] = 40 }, tous);
            Assert.Equal(30, VentesHdv.PrixMoyens(1)[289]);
            Assert.Equal(0, VentesHdv.PrixMoyen(2414, 20));                 // jamais vendu
        }

        [Fact]
        public void Les_ventes_faites_pendant_l_absence_sont_dites_une_seule_fois()
        {
            Assert.Equal((0, 0L), VentesHdv.VentesPendantAbsence(Vendeur, 100));      // première entrée : rien
            VentesHdv.NoterPresence(Vendeur, 200);                                    // il se déconnecte à 200
            VendreEtAcheter(Vendeur, PersoVendeur, 5002, 10, 500, 300);
            VendreEtAcheter(Vendeur, PersoVendeur, 5002, 1, 60, 400);
            Assert.Equal((2, 560L), VentesHdv.VentesPendantAbsence(Vendeur, 500));    // il revient à 500
            Assert.Equal((0, 0L), VentesHdv.VentesPendantAbsence(Vendeur, 600));      // déjà dit

            // Vendu pendant qu'il jouait (prévenu en direct), puis sortie : rien de plus au retour.
            VendreEtAcheter(Vendeur, PersoVendeur, 5002, 1, 60, 700);
            VentesHdv.NoterPresence(Vendeur, 800);
            Assert.Equal((0, 0L), VentesHdv.VentesPendantAbsence(Vendeur, 900));
        }

        [Fact]
        public void Le_niveau_maximum_de_l_hdv_est_controle_par_le_serveur()
        {
            Assert.Equal(20, MagasinHdv.NiveauDe(2414));
            Assert.Equal(1, MagasinHdv.NiveauDe(289));
            Assert.Equal(0, MagasinHdv.NiveauDe(8000));       // données illisibles
            Assert.Equal(0, MagasinHdv.NiveauDe(4242));       // objet inconnu
            Assert.True(GestesHdv.TropHaut(20, 10));
            Assert.False(GestesHdv.TropHaut(20, 20));
            Assert.False(GestesHdv.TropHaut(0, 10));          // niveau inconnu : laissé passer
            Assert.False(GestesHdv.TropHaut(250, 0));         // pas de plafond
        }

        [Fact]
        public void Kge_met_toujours_en_vente_et_kch_change_toujours_le_prix()
        {
            // Une offre à moi qui porte l'uid 5002, le même qu'un objet du sac (uid redonné après un redémarrage).
            var mienne = new MagasinHdv.Offre(1, Hdv, Vendeur, PersoVendeur, 5002, 289, 10, 500, "[]", 0, 9999);
            var mes = new[] { mienne };
            Assert.Null(GestesHdv.OffreAModifier(false, mes, 5002));          // kge : vendre l'objet du sac
            Assert.Same(mienne, GestesHdv.OffreAModifier(true, mes, 5002));   // kch : changer le prix
            Assert.Null(GestesHdv.OffreAModifier(true, mes, 4242));           // kch sur une offre qui n'est pas à moi
        }
    }

    /// <summary>Les messages de D1b-66, comme le jeu les lit (formes lues par REA dans le client 3.6.10.11).</summary>
    public sealed class HdvMessagesHistoriqueTests
    {
        private static Dictionary<int, List<ProtoField>> Champs(byte[] m)
            => ProtoMessage.Parse(m).Fields.GroupBy(f => f.FieldNumber).ToDictionary(g => g.Key, g => g.ToList());

        [Fact]
        public void Ivi_porte_les_prix_moyens_en_f2_gid_puis_prix()
        {
            var ivi = Champs(ProtocoleHdv.PrixMoyens(new Dictionary<int, long> { [289] = 40, [2414] = 12000, [0] = 5, [17] = 0 }));
            Assert.False(ivi.ContainsKey(1));                 // f1 n'est pas lu par le jeu
            Assert.Equal(2, ivi[2].Count);                    // gid 0 et prix 0 écartés
            var premier = Champs(ivi[2][0].BytesValue);
            Assert.Equal(289, premier[1][0].VarIntValue);
            Assert.Equal(40, premier[2][0].VarIntValue);
        }

        [Fact]
        public void Las_porte_les_lignes_en_f3_avec_date_iso_statut_objet_et_hdv()
        {
            var lignes = new[]
            {
                new VentesHdv.LigneHistorique(1262, 2414, 1, 20000, "[[118, 25, 0, 0]]", 1_763_460_000, true),
                new VentesHdv.LigneHistorique(1261, 289, 10, 500, "[]", 1_763_470_000, false),
            };
            var las = Champs(ProtocoleHdv.HistoriqueVentes(lignes));
            Assert.False(las.ContainsKey(1));
            Assert.Equal(2, las[3].Count);

            var vendu = Champs(las[3][0].BytesValue);
            Assert.Equal(20000, vendu[1][0].VarIntValue);
            Assert.Equal(0, vendu[4][0].VarIntValue);         // 0 = « Vendus »
            Assert.Equal(1262, vendu[6][0].VarIntValue);
            var ldm = Champs(vendu[5][0].BytesValue);
            Assert.Equal(2414, ldm[1][0].VarIntValue);
            Assert.Equal(1, ldm[2][0].VarIntValue);
            Assert.True(ldm.ContainsKey(4));                  // les effets

            var invendu = Champs(las[3][1].BytesValue);
            Assert.Equal(1, invendu[4][0].VarIntValue);       // 1 = « Invendus »
            Assert.Equal(10, Champs(invendu[5][0].BytesValue)[2][0].VarIntValue);

            // La date se relit comme le jeu (DateTime.Parse dans la langue du joueur) et retombe sur la même seconde.
            string date = System.Text.Encoding.UTF8.GetString(vendu[3][0].BytesValue);
            Assert.Equal("2025-11-18T10:00:00Z", date);
            foreach (var culture in new[] { "fr-FR", "es-ES", "en-US" })
            {
                var lu = DateTime.Parse(date, CultureInfo.GetCultureInfo(culture));
                Assert.Equal(1_763_460_000, new DateTimeOffset(lu.ToUniversalTime()).ToUnixTimeSeconds());
            }
        }

        [Fact]
        public void Lar_a_sa_route_et_l_historique_vide_reste_un_message_valide()
        {
            Assert.Empty(ProtocoleHdv.HistoriqueVentes(Array.Empty<VentesHdv.LigneHistorique>()));
            Assert.Contains(new RoutesHdv().Messages(), r => r.Type == Astresang.Protocol.Op.Lar);
        }
    }

    /// <summary>D1b-66 : les phrases de l'HDV sont dans datos\textes_hdv.json, plus dans le code.</summary>
    public sealed class TextesHdvTests
    {
        private static string Fichier()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "datos", TextesHdv.Fichier))) dir = dir.Parent;
            Assert.NotNull(dir);
            return Path.Combine(dir!.FullName, "datos", TextesHdv.Fichier);
        }

        [Fact]
        public void Le_fichier_a_toutes_les_cles_dans_les_trois_langues()
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Fichier()));
            foreach (var langue in new[] { "fr", "es", "en" })
                foreach (var cle in TextesHdv.Cles)
                    Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty(langue).GetProperty(cle).GetString()), $"{langue}.{cle}");
        }

        [Fact]
        public void Les_refus_prennent_leur_phrase_dans_le_fichier_avec_repli()
        {
            string? avant = TextesHdv.CheminForce;
            string essai = Path.Combine(Path.GetTempPath(), $"textes-hdv-{Guid.NewGuid():N}.json");
            try
            {
                File.WriteAllText(essai, "{\"fr\": {\"refus.kamas\": \"Pas assez : {0}\", \"absence\": \"{0} lots, {1} k\"}, \"en\": {}}");
                TextesHdv.CheminForce = essai;
                Assert.Equal("Pas assez : {0}", GestesHdv.Textes.De(VentesHdv.Refus.PasAssezDeKamas, "fr"));
                Assert.Equal("Pas assez : {0}", GestesHdv.Textes.De(VentesHdv.Refus.PasAssezDeKamas, "en"));    // langue vide : le français du fichier
                Assert.Equal("2 lots, 560 k", TextesHdv.Get("fr", "absence", 2, 560L));
                Assert.Equal("Mercadillo: este lote ya no está en venta a ese precio.", GestesHdv.Textes.De(VentesHdv.Refus.PrixChange, "es")); // repli du code
                Assert.Equal("refus.prix", GestesHdv.Textes.Cle(VentesHdv.Refus.OffreAbsente));
                Assert.Equal("impossible", GestesHdv.Textes.Cle(VentesHdv.Refus.Base));
            }
            finally
            {
                TextesHdv.CheminForce = avant;
                try { File.Delete(essai); } catch { }
            }
        }
    }
}
