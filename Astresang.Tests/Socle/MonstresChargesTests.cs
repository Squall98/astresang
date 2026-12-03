using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Socle
{
    [CollectionDefinition("Chargement des monstres", DisableParallelization = true)]
    public sealed class CollectionChargementDesMonstres { }

    /// <summary>Charge le catalogue à froid malgré le préchargement de la suite.</summary>
    [Collection("Chargement des monstres")]
    public class MonstresChargesTests
    {
        [Fact]
        public async Task Qui_arrive_pendant_un_chargement_trouve_tous_les_monstres()
        {
            long attendus, dernier;
            using (var c = new SqliteConnection(DatabaseManager.WorldConnectionString))
            {
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT COUNT(*), MAX(rowid) FROM Monsters;";
                using var r = q.ExecuteReader();
                r.Read();
                (attendus, dernier) = (r.GetInt64(0), r.GetInt64(1));
            }

            // Les autres collections sont suspendues pendant cette simulation de démarrage.
            var statut = typeof(MobSpawnManager).GetField("_monstresCharges", ChampsPrives);
            var ancien = Catalogue.GetValue(null);
            var ancienStatut = statut?.GetValue(null);
            Catalogue.SetValue(null, System.Activator.CreateInstance(Catalogue.FieldType));
            statut?.SetValue(null, false);
            try
            {
                var charge = Task.Factory.StartNew(MobSpawnManager.EnsureMonsterData, TaskCreationOptions.LongRunning);
                try
                {
                    Assert.True(SpinWait.SpinUntil(() => charge.IsCompleted || MobSpawnManager.Monstres.Count() > 0, 20000));
                    MobSpawnManager.EnsureMonsterData();
                    Assert.Equal(attendus, MobSpawnManager.Monstres.Count());
                    Assert.True(dernier > 0);
                }
                finally { await charge; }
            }
            finally
            {
                Catalogue.SetValue(null, ancien);
                statut?.SetValue(null, ancienStatut);
            }
        }

        [Fact]
        public void Une_lecture_interrompue_ne_publie_aucune_ligne()
        {
            using var connexion = new SqliteConnection("Data Source=:memory:");
            connexion.Open();
            using var q = connexion.CreateCommand();
            q.CommandText = """
                CREATE TABLE Monsters (Id INTEGER PRIMARY KEY, NameId INTEGER, Look TEXT, Grades TEXT);
                INSERT INTO Monsters VALUES (2147483646, 0, '', '[]'), (2147483647, 0, NULL, '[]');
                """;
            q.ExecuteNonQuery();

            var anciens = (Dictionary<int, MobSpawnManager.MonsterData>)Catalogue.GetValue(null)!;
            Catalogue.SetValue(null, new Dictionary<int, MobSpawnManager.MonsterData>(anciens));
            try
            {
                var charger = typeof(MobSpawnManager).GetMethod("LoadMonsterData", ChampsPrives)!;
                Assert.Throws<TargetInvocationException>(() => charger.Invoke(null, [connexion]));
                Assert.DoesNotContain(MobSpawnManager.Monstres, m => m.Id == 2147483646);
            }
            finally { Catalogue.SetValue(null, anciens); }
        }

        private const BindingFlags ChampsPrives = BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly FieldInfo Catalogue = typeof(MobSpawnManager).GetField("_monsters", ChampsPrives)!;
    }
}
