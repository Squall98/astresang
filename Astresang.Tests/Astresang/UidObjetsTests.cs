using System;
using System.IO;
using System.Linq;
using Astresang.Server;
using Astresang.Server.Ajouts.Banque;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-46 : un uid d'objet n'est jamais redonné, où que l'objet soit rangé (sac, banque,
    /// HDV, coffre du havre-sac), et le retrait de banque ne double ni n'écrase aucun objet.
    /// </summary>
    public sealed class UidObjetsTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "astresang-uid-" + Guid.NewGuid().ToString("N"));
        private readonly string _connexion;
        private long _uid = 9_000_000;

        private const long Compte = 11, Alice = 101, Bob = 201;

        public UidObjetsTests()
        {
            Directory.CreateDirectory(_dossier);
            _connexion = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            Executer(@"
                CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER NOT NULL, Kamas INTEGER DEFAULT 0);
                CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL UNIQUE,
                    Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);
                INSERT INTO Characters VALUES (101, 11, 0), (201, 22, 0);
                INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES
                    (101, 1000000001, 44, 1, 63, '[]'),
                    (201, 1000000002, 300, 5, 63, '[]');");
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private void Executer(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            t.ExecuteNonQuery();
        }

        private long Nombre(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            return (long)t.ExecuteScalar()!;
        }

        private long PlusGrand()
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            return DatabaseManager.MayorUidEnUso(c);
        }

        /// <summary>Les tables de la banque, de l'HDV et du coffre, comme le serveur les crée.</summary>
        private void TablesDeRangement()
        {
            StockBanque.Creer(_connexion);
            Executer(@"
                CREATE TABLE hdv_offres (Id INTEGER PRIMARY KEY AUTOINCREMENT, Hdv INTEGER NOT NULL, Compte INTEGER NOT NULL,
                    Personnage INTEGER NOT NULL, Uid INTEGER NOT NULL, Gid INTEGER NOT NULL, Quantite INTEGER NOT NULL,
                    Prix INTEGER NOT NULL, Effets TEXT NOT NULL DEFAULT '[]', MiseEnVente INTEGER NOT NULL, Expire INTEGER NOT NULL);
                CREATE TABLE HavenBagChest (Uid INTEGER PRIMARY KEY, CharacterId INTEGER NOT NULL, Gid INTEGER NOT NULL,
                    Quantity INTEGER NOT NULL DEFAULT 1, Effects TEXT);");
        }

        private StockBanque Banque() { var s = StockBanque.Creer(_connexion); s.UidNeuf = () => ++_uid; return s; }

        [Fact]
        public void Les_quatre_rangements_sont_dans_la_liste()
        {
            var tables = DatabaseManager.TablesDObjets.Select(t => t.Table).ToList();
            Assert.Contains("CharacterItems", tables);
            Assert.Contains("BanqueObjets", tables);
            Assert.Contains("hdv_offres", tables);
            Assert.Contains("HavenBagChest", tables);
        }

        [Fact]
        public void Sans_les_tables_de_rangement_seuls_les_sacs_comptent()
        {
            Assert.Equal(1000000002, PlusGrand());
        }

        [Fact]
        public void Un_objet_en_banque_en_vente_ou_au_coffre_compte_pour_le_plus_grand_uid()
        {
            TablesDeRangement();
            Executer("INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite, Effets) VALUES (1000000500, 11, 44, 1, '[]');");
            Assert.Equal(1000000500, PlusGrand());
            Executer("INSERT INTO HavenBagChest (Uid, CharacterId, Gid, Quantity, Effects) VALUES (1000000600, 101, 44, 1, '[]');");
            Assert.Equal(1000000600, PlusGrand());
            Executer("INSERT INTO hdv_offres (Hdv, Compte, Personnage, Uid, Gid, Quantite, Prix, MiseEnVente, Expire) " +
                     "VALUES (1, 11, 101, 1000000700, 44, 1, 100, 0, 0);");
            Assert.Equal(1000000700, PlusGrand());
            // Hors de ce que le client sait garder (32 bits) : ignoré, comme avant.
            Executer($"INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite, Effets) VALUES ({(long)int.MaxValue + 5}, 11, 44, 1, '[]');");
            Assert.Equal(1000000700, PlusGrand());
        }

        [Fact]
        public void Apres_un_redemarrage_le_premier_uid_donne_est_neuf()
        {
            // Avant le redémarrage : un objet en banque et un en vente, au-dessus de tous les sacs.
            TablesDeRangement();
            var b = Banque();
            Assert.Equal(1000000001, b.Deposer(Compte, Alice, 1000000001, 0));
            Executer("INSERT INTO hdv_offres (Hdv, Compte, Personnage, Uid, Gid, Quantite, Prix, MiseEnVente, Expire) " +
                     "VALUES (1, 22, 201, 1000000002, 300, 5, 100, 0, 0);");
            Executer("DELETE FROM CharacterItems WHERE Uid = 1000000002;");
            Assert.Equal(0, Nombre("SELECT COUNT(*) FROM CharacterItems"));

            // Le redémarrage : le donneur repart du plus grand uid en base (ce que fait NextItemUid).
            long premier = Math.Max(PlusGrand(), 1_000_000_000L) + 1;
            Assert.Equal(1000000003, premier);
            Assert.Equal(0, Nombre($"SELECT COUNT(*) FROM BanqueObjets WHERE Uid = {premier}") +
                            Nombre($"SELECT COUNT(*) FROM hdv_offres WHERE Uid = {premier}"));
        }

        [Fact]
        public void Le_retrait_de_banque_ne_reprend_pas_un_uid_deja_porte()
        {
            // Avant D1b-46 : l'épée d'Alice part en banque, le serveur redémarre et redonne son uid
            // aux 5 objets de Bob. Le retrait doit rendre l'épée sous un uid neuf, sans toucher Bob.
            TablesDeRangement();
            var b = Banque();
            Executer("INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite, Effets) VALUES (1000000002, 11, 44, 1, '[[118,25,0,0]]');");

            long arrive = b.Retirer(Compte, Alice, 1000000002, 0);

            Assert.NotEqual(0, arrive);
            Assert.NotEqual(1000000002, arrive);
            Assert.Equal(0, Nombre("SELECT COUNT(*) FROM BanqueObjets"));
            Assert.Equal(1, Nombre("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 1000000002 AND CharacterId = 201 AND Gid = 300 AND Quantity = 5"));
            Assert.Equal(1, Nombre($"SELECT COUNT(*) FROM CharacterItems WHERE Uid = {arrive} AND CharacterId = 101 AND Gid = 44 AND Effects = '[[118,25,0,0]]'"));
            Assert.Equal(3, Nombre("SELECT COUNT(*) FROM CharacterItems"));
        }

        [Fact]
        public void Un_retrait_ordinaire_garde_son_uid()
        {
            TablesDeRangement();
            var b = Banque();
            Assert.Equal(1000000001, b.Deposer(Compte, Alice, 1000000001, 0));
            Assert.Equal(1000000001, b.Retirer(Compte, Alice, 1000000001, 0));
            Assert.Equal(1, Nombre("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 1000000001"));
            Assert.Equal(0, Nombre("SELECT COUNT(*) FROM BanqueObjets"));
            Assert.Equal(9_000_000, _uid); // aucun uid neuf dépensé
        }

        [Fact]
        public void Le_depot_ne_reprend_pas_un_uid_deja_en_vente_ou_en_banque()
        {
            TablesDeRangement();
            var b = Banque();
            Executer("INSERT INTO hdv_offres (Hdv, Compte, Personnage, Uid, Gid, Quantite, Prix, MiseEnVente, Expire) " +
                     "VALUES (1, 22, 201, 1000000001, 300, 1, 100, 0, 0);");

            long arrive = b.Deposer(Compte, Alice, 1000000001, 0);

            Assert.NotEqual(0, arrive);
            Assert.NotEqual(1000000001, arrive);
            Assert.Equal(1, Nombre($"SELECT COUNT(*) FROM BanqueObjets WHERE Uid = {arrive} AND Gid = 44"));
            Assert.Equal(1, Nombre("SELECT COUNT(*) FROM hdv_offres WHERE Uid = 1000000001"));
            Assert.Equal(0, Nombre("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 1000000001"));
        }

        [Fact]
        public void Uid_pris_regarde_toutes_les_tables_sauf_celle_de_depart()
        {
            TablesDeRangement();
            Executer("INSERT INTO HavenBagChest (Uid, CharacterId, Gid, Quantity, Effects) VALUES (1000000900, 101, 44, 1, '[]');");
            using var c = new SqliteConnection(_connexion);
            c.Open();
            Assert.True(DatabaseManager.UidPris(c, 1000000900));
            Assert.False(DatabaseManager.UidPris(c, 1000000900, sauf: "HavenBagChest"));
            Assert.True(DatabaseManager.UidPris(c, 1000000001));
            Assert.False(DatabaseManager.UidPris(c, 1000000001, sauf: "CharacterItems"));
            Assert.False(DatabaseManager.UidPris(c, 42));
        }

        [Fact]
        public void Un_nouveau_rangement_s_inscrit_et_compte()
        {
            Assert.Throws<ArgumentException>(() => DatabaseManager.InscrireTableDObjets("Coffre; DROP TABLE x"));
            DatabaseManager.InscrireTableDObjets("CoffreEssaiD1b46", "UidObjet");
            DatabaseManager.InscrireTableDObjets("CoffreEssaiD1b46", "UidObjet"); // deux fois : une seule entrée
            Assert.Single(DatabaseManager.TablesDObjets, t => t.Table == "CoffreEssaiD1b46");
            Executer("CREATE TABLE CoffreEssaiD1b46 (UidObjet INTEGER); INSERT INTO CoffreEssaiD1b46 VALUES (1500000000);");
            Assert.Equal(1500000000, PlusGrand());
        }
    }
}
