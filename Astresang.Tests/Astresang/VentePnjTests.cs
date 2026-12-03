using System;
using System.Collections.Generic;
using System.IO;
using Astresang.Server.Ajouts.VentePnj;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Étape D1b-29 : vendre aux PNJ marchands.</summary>
    /// <remarks>Les crochets de <see cref="PrixRachat"/> sont statiques et partagés avec RachatParJetonsTests : même collection (D1b-270w).</remarks>
    [Collection("PrixRachat")]
    public sealed class VentePnjTests : IDisposable
    {
        private readonly string _fichier = Path.Combine(Path.GetTempPath(), $"vente-pnj-{Guid.NewGuid():N}.db");
        private readonly string _connexion;

        public VentePnjTests()
        {
            _connexion = new SqliteConnectionStringBuilder { DataSource = _fichier, Pooling = false }.ToString();
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText =
                "CREATE TABLE CharacterItems (Uid INTEGER PRIMARY KEY, CharacterId INTEGER, Gid INTEGER, Quantity INTEGER, Position INTEGER, Effects TEXT);" +
                "CREATE TABLE Characters (Id INTEGER PRIMARY KEY, Kamas INTEGER);" +
                "INSERT INTO Characters VALUES (7, 100);" +
                $"INSERT INTO CharacterItems VALUES (970000001, 7, 289, 10, {Equipment.Bag}, '[]');" +   // pile de 10
                $"INSERT INTO CharacterItems VALUES (970000002, 7, 2411, 1, 0, '[]');" +                 // porté
                $"INSERT INTO CharacterItems VALUES (970000003, 8, 289, 5, {Equipment.Bag}, '[]');";     // à un autre
            t.ExecuteNonQuery();
        }

        public void Dispose()
        {
            PrixRachat.Oublier();
            NpcShops.SetCatalogueForTests(99001);
            NpcShops.SetForTests(987654, null, null);
            try { File.Delete(_fichier); } catch { }
        }

        [Theory]
        [InlineData(1000, null, 100)]   // 10 % du prix
        [InlineData(1009, null, 100)]   // arrondi en dessous
        [InlineData(5, null, 1)]        // 1 kama au moins
        [InlineData(0, null, 0)]        // sans prix : ne se vend pas
        [InlineData(1000, 1L, 1)]       // jamais au-dessus du prix d'achat chez un PNJ
        [InlineData(1000, 50L, 50)]
        [InlineData(1000, 5000L, 100)]
        [InlineData(1000, 0L, 0)]       // vendu 0 kama par un PNJ : rachat 0
        public void Le_prix_est_dix_pour_cent_plafonne_au_prix_d_achat(long modele, long? achat, long attendu)
            => Assert.Equal(attendu, PrixRachat.Unitaire(modele, achat));

        [Fact]
        public void Acheter_puis_revendre_ne_cree_jamais_de_kamas_quel_que_soit_le_reglage()
        {
            NpcShops.SetCatalogueForTests(99001, 987654);
            NpcShops.SetForTests(987654, measured: 1, official: 5000);
            PrixRachat.LireModele = _ => 5000;
            foreach (bool officiel in new[] { true, false })
            {
                long achat = NpcShops.PriceOf(987654, officiel);
                long rachat = PrixRachat.Unitaire(PrixRachat.PrixDuModele(987654), NpcShops.SoldForKamas(987654) ? achat : null);
                Assert.True(rachat <= achat, $"officiel={officiel} : rachat {rachat} > achat {achat}");
            }
            Assert.True(NpcShops.SoldForKamas(987654));
            Assert.False(NpcShops.SoldForKamas(987653));
        }

        [Fact]
        public void Le_prix_du_modele_se_lit_dans_le_json()
        {
            Assert.Equal(1200, PrixRachat.PrixDansLeJson("{\"id\":1,\"price\":1200}"));
            Assert.Equal(12, PrixRachat.PrixDansLeJson("{\"price\":12.7}"));
            Assert.Equal(0, PrixRachat.PrixDansLeJson("{\"id\":1}"));
            Assert.Equal(0, PrixRachat.PrixDansLeJson("pas du json"));
        }

        [Fact]
        public void Les_deux_messages_se_lisent()
        {
            // kdh { f1: 970000001, f2: 3 }
            byte[] kdh = { 0x08, 0x81, 0x8D, 0xC4, 0xCE, 0x03, 0x10, 0x03 };
            Assert.Equal(new List<(long, long)> { (970000001, 3) }, VentesPnj.LireUn(kdh));

            // kem { f2: kek { f1: 3, f2: 970000001 }, f2: kek { f1: 1, f2: 5 } }
            byte[] kek1 = { 0x08, 0x03, 0x10, 0x81, 0x8D, 0xC4, 0xCE, 0x03 };
            byte[] kek2 = { 0x08, 0x01, 0x10, 0x05 };
            var kem = new List<byte> { 0x12, (byte)kek1.Length };
            kem.AddRange(kek1);
            kem.Add(0x12); kem.Add((byte)kek2.Length);
            kem.AddRange(kek2);
            Assert.Equal(new List<(long, long)> { (970000001, 3), (5, 1) }, VentesPnj.LirePlusieurs(kem.ToArray()));
        }

        [Fact]
        public void Une_vente_retire_l_objet_et_credite_les_kamas_en_une_fois()
        {
            var m = new MagasinVente(_connexion);
            // L'ordre du couple ne compte pas : (quantité, uid) marche aussi.
            var (lignes, rejets) = m.Preparer(7, new[] { (3L, 970000001L) }, _ => 25);
            Assert.Empty(rejets);
            var l = Assert.Single(lignes);
            Assert.Equal((970000001L, 289, 3, 7, 75L), (l.Uid, l.Gid, l.Quantite, l.Reste, l.Total));

            Assert.Equal(175, m.Appliquer(7, 100, lignes));
            Assert.Equal(7L, Scalar("SELECT Quantity FROM CharacterItems WHERE Uid = 970000001;"));
            Assert.Equal(175L, Scalar("SELECT Kamas FROM Characters WHERE Id = 7;"));

            // Rejouer la même vente : la pile a changé, rien n'est écrit.
            Assert.Null(m.Appliquer(7, 175, lignes));
            Assert.Equal(175L, Scalar("SELECT Kamas FROM Characters WHERE Id = 7;"));

            // Toute la pile : la ligne disparaît.
            (lignes, _) = m.Preparer(7, new[] { (970000001L, 7L) }, _ => 25);
            Assert.Equal(350, m.Appliquer(7, 175, lignes));
            Assert.Null(Scalar("SELECT Quantity FROM CharacterItems WHERE Uid = 970000001;"));
        }

        [Fact]
        public void Objet_porte_d_un_autre_sans_prix_ou_trop_nombreux_est_refuse()
        {
            var m = new MagasinVente(_connexion);
            var (lignes, rejets) = m.Preparer(7, new[]
            {
                (970000002L, 1L),   // porté
                (970000003L, 1L),   // à un autre personnage
                (970000001L, 11L),  // plus que la pile
                (970000001L, 0L),   // rien
            }, _ => 25);
            Assert.Empty(lignes);
            Assert.Equal(4, rejets.Count);

            (lignes, rejets) = m.Preparer(7, new[] { (970000001L, 1L) }, _ => 0);
            Assert.Empty(lignes);
            Assert.Single(rejets);

            (lignes, rejets) = m.Preparer(7, new[] { (970000001L, 1L), (970000001L, 1L) }, _ => 25);
            Assert.Single(lignes);
            Assert.Single(rejets);
        }

        private object? Scalar(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            var r = t.ExecuteScalar();
            return r is DBNull ? null : r;
        }
    }
}
