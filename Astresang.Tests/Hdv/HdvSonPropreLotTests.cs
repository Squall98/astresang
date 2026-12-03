using System;
using System.IO;
using System.Text.Json;
using Astresang.Server.Ajouts.Hdv;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Hdv
{
    /// <summary>
    /// Étape D1b-212 (défaut n° 7) : un compte n'achète jamais son propre lot à l'HDV, quel que soit le
    /// personnage du compte qui achète (base d'essai jetable).
    /// </summary>
    [Collection("HdvBase")]
    public sealed class HdvSonPropreLotTests : IDisposable
    {
        private const long Vendeur = 7, PersoVendeur = 70, AutrePersoVendeur = 71, Acheteur = 8, PersoAcheteur = 80;
        private const int Hdv = 1262;

        private readonly string _chemin = Path.Combine(Path.GetTempPath(), $"hdv212-{Guid.NewGuid():N}.db");
        private readonly string _chaine;
        private readonly Func<string> _avant = MagasinHdv.Chaine;
        private readonly Func<long> _uidAvant = VentesHdv.UidNeuf;
        private long _uid = 900000;

        public HdvSonPropreLotTests()
        {
            _chaine = new SqliteConnectionStringBuilder { DataSource = _chemin, Pooling = false }.ToString();
            Sql("CREATE TABLE ItemTemplates (Id INTEGER PRIMARY KEY, NameId INTEGER, Type INTEGER, Data TEXT);" +
                "CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER, Kamas INTEGER NOT NULL DEFAULT 0);" +
                "CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL, Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);" +
                "INSERT INTO ItemTemplates VALUES (289, 0, 34, '{}');" +
                $"INSERT INTO Characters VALUES ({PersoVendeur}, {Vendeur}, 1000), ({AutrePersoVendeur}, {Vendeur}, 50000), ({PersoAcheteur}, {Acheteur}, 50000);" +
                $"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ({PersoVendeur}, 5002, 289, 10, 63, '[]');" +
                $"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ({PersoAcheteur}, 6002, 289, 10, 63, '[]');");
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
        public void Un_autre_personnage_du_meme_compte_ne_rachete_pas_le_lot()
        {
            var v = VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 5002, 10, 500, 10, 400, 100, 9999);
            Assert.Equal(VentesHdv.Refus.Aucun, v.Refus);

            var a = VentesHdv.Acheter(Vendeur, AutrePersoVendeur, 50000, v.Offre!.Id, 200);
            Assert.Equal(VentesHdv.Refus.SonPropreLot, a.Refus);
            Assert.Equal(1L, Valeur("SELECT COUNT(*) FROM hdv_offres"));                                         // l'offre reste
            Assert.Equal(50000L, Valeur($"SELECT Kamas FROM Characters WHERE Id = {AutrePersoVendeur}"));       // rien payé
            Assert.Equal(0L, Valeur("SELECT COUNT(*) FROM hdv_ventes"));

            // Le vendeur lui-même non plus.
            Assert.Equal(VentesHdv.Refus.SonPropreLot, VentesHdv.Acheter(Vendeur, PersoVendeur, 50000, v.Offre.Id, 200).Refus);

            // Un autre compte, oui.
            Assert.Equal(VentesHdv.Refus.Aucun, VentesHdv.Acheter(Acheteur, PersoAcheteur, 50000, v.Offre.Id, 200).Refus);
        }

        [Fact]
        public void L_offre_visee_prend_celle_d_un_autre_compte_au_meme_prix()
        {
            var a = VentesHdv.MettreEnVente(Vendeur, PersoVendeur, 1000, Hdv, 5002, 10, 500, 10, 400, 100, 9999);
            var b = VentesHdv.MettreEnVente(Acheteur, PersoAcheteur, 50000, Hdv, 6002, 10, 500, 10, 400, 101, 9999);
            Assert.True(a.Offre!.Id < b.Offre!.Id);

            // Sans compte : la première (comme avant). Le compte vendeur : celle de l'autre compte, au même prix.
            Assert.Equal(a.Offre.Id, VentesHdv.OffreVisee(Hdv, a.Offre.Uid, 10, 500, 200)!.Id);
            Assert.Equal(b.Offre.Id, VentesHdv.OffreVisee(Hdv, a.Offre.Uid, 10, 500, 200, Vendeur)!.Id);
            // S'il ne reste que la sienne, elle revient (et l'achat la refusera).
            Assert.Equal(VentesHdv.Refus.Aucun, VentesHdv.Acheter(Vendeur, AutrePersoVendeur, 50000, b.Offre.Id, 200).Refus);
            var seule = VentesHdv.OffreVisee(Hdv, a.Offre.Uid, 10, 500, 200, Vendeur);
            Assert.Equal(a.Offre.Id, seule!.Id);
            Assert.Equal(VentesHdv.Refus.SonPropreLot, VentesHdv.Acheter(Vendeur, AutrePersoVendeur, 50000, seule.Id, 200).Refus);
        }

        [Fact]
        public void Le_refus_a_son_texte_dans_les_trois_langues()
        {
            Assert.Equal("refus.son_lot", GestesHdv.Textes.Cle(VentesHdv.Refus.SonPropreLot));
            foreach (var langue in new[] { "fr", "es", "en" })
                Assert.NotEqual("refus.son_lot", TextesHdv.Get(langue, "refus.son_lot"));

            string fichier = Path.Combine(DossierDatos(), TextesHdv.Fichier);
            using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
            foreach (var langue in new[] { "fr", "es", "en" })
                Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty(langue).GetProperty("refus.son_lot").GetString()));
        }

        private static string DossierDatos()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return Path.Combine(d!.FullName, "datos");
        }
    }
}
