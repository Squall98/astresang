using System;
using System.Linq;
using Astresang.Server;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Étape D1b-119 (lot J01B, INV-331 et INV-307) : une pile entière qui passe du sac au coffre du havre-sac
    /// (et retour) garde son uid seulement s'il n'est porté par aucun autre objet rangé ailleurs, comme la banque
    /// et le coffre de guilde. Avant, l'uid restait tel quel et le « ON CONFLICT(Uid) » ajoutait la quantité à la
    /// ligne qui le portait déjà, même celle d'un autre personnage ou d'un autre objet (copie).
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class CoffreHavreSacUidTests : IDisposable
    {
        private const long Perso = -11901, Autre = -11902;

        public CoffreHavreSacUidTests()
        {
            HavenBagStore.Initialize();
            Nettoyer();
        }

        public void Dispose() => Nettoyer();

        private static object? Executer(string sql)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            return cmd.ExecuteScalar();
        }

        private static void Nettoyer() =>
            Executer($"DELETE FROM CharacterItems WHERE CharacterId IN ({Perso}, {Autre}); " +
                     $"DELETE FROM HavenBagChest WHERE CharacterId IN ({Perso}, {Autre});");

        private static long Nombre(string sql) => Convert.ToInt64(Executer(sql) ?? 0L);

        [Fact]
        public void Une_pile_entiere_dont_l_uid_est_deja_au_coffre_d_un_autre_prend_un_uid_neuf()
        {
            long uid = DatabaseManager.NextItemUid();
            Executer($"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ({Perso}, {uid}, 289, 10, 63, '');");
            // Base abîmée : le même uid est déjà dans le coffre d'un autre personnage, pour un autre objet.
            Executer($"INSERT INTO HavenBagChest (Uid, CharacterId, Gid, Quantity, Effects) VALUES ({uid}, {Autre}, 1519, 2, '');");

            Assert.True(HavenBagStore.PutIn(Perso, uid, 0, out long auCoffre));
            Assert.NotEqual(uid, auCoffre);
            Assert.Equal(10, HavenBagStore.ChestOf(Perso).Single(i => i.Uid == auCoffre).Quantity);
            // Le coffre de l'autre n'a pas bougé : 2 et non 12.
            Assert.Equal(2, Nombre($"SELECT Quantity FROM HavenBagChest WHERE Uid = {uid} AND CharacterId = {Autre};"));
            Assert.Equal(0, Nombre($"SELECT COUNT(*) FROM CharacterItems WHERE CharacterId = {Perso};"));
        }

        [Fact]
        public void Une_pile_entiere_qui_ressort_vers_un_uid_deja_dans_un_sac_prend_un_uid_neuf()
        {
            long uid = DatabaseManager.NextItemUid();
            Executer($"INSERT INTO HavenBagChest (Uid, CharacterId, Gid, Quantity, Effects) VALUES ({uid}, {Perso}, 289, 5, '');");
            Executer($"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ({Autre}, {uid}, 1519, 1, 63, '');");

            Assert.True(HavenBagStore.TakeOut(Perso, uid, 0, out long auSac));
            Assert.NotEqual(uid, auSac);
            Assert.Equal(5, HavenBagStore.FromInventory(Perso, auSac)!.Quantity);
            Assert.Equal(1, Nombre($"SELECT Quantity FROM CharacterItems WHERE Uid = {uid} AND CharacterId = {Autre};"));
            Assert.Empty(HavenBagStore.ChestOf(Perso));
        }

        [Fact]
        public void Sans_doublon_la_pile_entiere_garde_son_uid_et_rien_ne_se_cree()
        {
            long uid = DatabaseManager.NextItemUid();
            Executer($"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ({Perso}, {uid}, 289, 4, 63, '');");
            for (int n = 0; n < 50; n++)   // 50 allers-retours : la somme ne bouge pas
            {
                Assert.True(HavenBagStore.PutIn(Perso, uid, 0, out long auCoffre));
                Assert.Equal(uid, auCoffre);
                Assert.True(HavenBagStore.TakeOut(Perso, uid, 0, out long auSac));
                Assert.Equal(uid, auSac);
            }
            Assert.Equal(4, Nombre($"SELECT SUM(Quantity) FROM CharacterItems WHERE CharacterId = {Perso};"));
            Assert.Equal(0, Nombre($"SELECT COUNT(*) FROM HavenBagChest WHERE CharacterId = {Perso};"));
        }
    }
}
