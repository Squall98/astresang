using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-97 (défaut trouvé par D1a-77, cas agression-0002/0003) : le Touflage qui s'en va en
    /// marchant (effet 760) quittait le cache Equipment et la base, mais restait dans le sac de session
    /// (GameState.GetInventoryCopy), que lit l'immunité des agressifs (Guetteur.FaitsDuPersonnage).
    /// Le personnage restait protégé jusqu'à sa reconnexion.
    /// </summary>
    /// <remarks>
    /// Lignes écrites pour un personnage qui n'existe pas (9 097 000 001) dans la base des tests, effacées
    /// à la fin, comme <c>EmpilageFamiliersTests</c>. Même collection que les tests qui changent les réglages
    /// (la marche ne fait rien si « objets.usage » est coupé).
    /// </remarks>
    [Collection("Réglages du serveur")]
    public sealed class TouflageMarcheTests : IDisposable
    {
        private const long Perso = 9_097_000_001;
        private const int Touflage = 9910;
        private const int Pain = 289;

        public TouflageMarcheTests()
        {
            Nettoyer();
            DisparaitEnMarchant.Declarer(Touflage, true);
            DisparaitEnMarchant.Declarer(Pain, false);
        }

        public void Dispose() => Nettoyer();

        private static void Executer(string sql)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private static void Nettoyer() => Executer($"DELETE FROM CharacterItems WHERE CharacterId = {Perso};");

        private static long Poser(int gid, int quantite)
        {
            long uid = DatabaseManager.NextItemUid();
            Executer($"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ({Perso}, {uid}, {gid}, {quantite}, {Equipment.Bag}, '[]');");
            Equipment.Add(uid, gid, quantite, Equipment.Bag, "[]");
            return uid;
        }

        [Fact]
        public async Task Le_Touflage_parti_en_marchant_quitte_aussi_le_sac_de_session()
        {
            var s = GameSession.SinSocket();
            s.BindAccount(9_097_000, 1);
            s.State.CharacterId = Perso;
            using (SessionContext.Push(s))
            {
                long touflage = Poser(Touflage, 1);
                long pain = Poser(Pain, 3);
                GameState.SetInventory(DatabaseManager.LoadInventory(Perso));   // comme à la connexion
                Assert.Contains(GameState.GetInventoryCopy(), i => i.ItemId == Touflage);

                await DisparaitEnMarchant.ApresMarcheAsync(new MemoryStream());

                var sac = GameState.GetInventoryCopy();
                Assert.DoesNotContain(sac, i => i.ItemId == Touflage);         // plus d'immunité
                Assert.Equal(3, Assert.Single(sac, i => i.Uid == pain).Quantity);
                Assert.Null(Equipment.ByUid(touflage));
                Assert.DoesNotContain(DatabaseManager.LoadInventory(Perso), i => i.ItemId == Touflage);
            }
        }

        [Fact]
        public async Task Sans_Touflage_la_marche_ne_touche_pas_au_sac_de_session()
        {
            var s = GameSession.SinSocket();
            s.BindAccount(9_097_000, 1);
            s.State.CharacterId = Perso;
            using (SessionContext.Push(s))
            {
                long pain = Poser(Pain, 3);
                var avant = DatabaseManager.LoadInventory(Perso);
                GameState.SetInventory(avant);
                var memeObjet = GameState.GetInventoryCopy().Single();

                await DisparaitEnMarchant.ApresMarcheAsync(new MemoryStream());

                // Pas de relecture : c'est le même objet en mémoire, pas une copie relue.
                Assert.Same(memeObjet, Assert.Single(GameState.GetInventoryCopy()));
                Assert.Equal(pain, memeObjet.Uid);
            }
        }
    }
}
