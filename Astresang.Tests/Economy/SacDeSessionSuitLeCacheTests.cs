using System;
using System.Linq;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Étape D1b-119 (lot J01B, INV-266) : le sac de session (<c>GameState.GetInventoryCopy</c>, que lisent
    /// l'immunité des agressifs, les zones de quête, la fiche et le combat) suit le cache <see cref="Equipment"/>
    /// à chaque retrait, ajout et déplacement. Avant, un objet détruit, déposé en banque, vendu, mis à l'HDV ou
    /// donné en échange quittait le cache mais restait dans le sac jusqu'à la reconnexion.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class SacDeSessionSuitLeCacheTests : IDisposable
    {
        private const long Perso = 9_119_000_001;

        public SacDeSessionSuitLeCacheTests() => Nettoyer();
        public void Dispose() => Nettoyer();

        private static void Nettoyer()
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"DELETE FROM CharacterItems WHERE CharacterId = {Perso};";
            cmd.ExecuteNonQuery();
        }

        private static IDisposable Session()
        {
            var s = GameSession.SinSocket();
            s.BindAccount(9_119_000, 1);
            s.State.CharacterId = Perso;
            return SessionContext.Push(s);
        }

        private static PlayerItem? Ligne(long uid) => GameState.GetInventoryCopy().SingleOrDefault(i => i.Uid == uid);

        [Fact]
        public void Un_retrait_partiel_puis_total_suit_dans_le_sac()
        {
            using (Session())
            {
                Equipment.Add(7_119_000_001, 289, 10, Equipment.Bag, "[]");
                Assert.Equal(10, Ligne(7_119_000_001)!.Quantity);

                Equipment.Remove(7_119_000_001, 4);   // banque, échange, vente : une partie
                Assert.Equal(6, Ligne(7_119_000_001)!.Quantity);
                Assert.Equal(6, Equipment.ByUid(7_119_000_001)!.Quantity);

                Equipment.Remove(7_119_000_001, 6);   // le reste
                Assert.Null(Ligne(7_119_000_001));
                Assert.Null(Equipment.ByUid(7_119_000_001));
            }
        }

        [Fact]
        public void Un_objet_porte_detruit_quitte_le_sac_et_les_bonus_de_combat()
        {
            using (Session())
            {
                Equipment.Add(7_119_000_002, 9910, 1, 0, "[[125,50,0,0]]");   // porté (amulette)
                Equipment.RememberWorn(7_119_000_002, 0, Equipment.ByUid(7_119_000_002)!.Effects);
                Assert.Equal(0, Ligne(7_119_000_002)!.Position);

                Equipment.Remove(7_119_000_002, 1);
                Assert.Null(Ligne(7_119_000_002));
                Assert.False(SessionContext.State.GetEquippedItemsCopy().ContainsKey(7_119_000_002));
            }
        }

        [Fact]
        public void Un_deplacement_change_la_place_dans_le_sac()
        {
            using (Session())
            {
                Equipment.Add(7_119_000_003, 9910, 1, Equipment.Bag, "[]");
                Assert.True(Equipment.Move(7_119_000_003, 0));
                Assert.Equal(0, Ligne(7_119_000_003)!.Position);
                Assert.True(Equipment.Move(7_119_000_003, Equipment.Bag));
                Assert.Equal(Equipment.Bag, Ligne(7_119_000_003)!.Position);
            }
        }

        [Fact]
        public void Une_ligne_du_sac_absente_du_cache_part_quand_meme()
        {
            using (Session())
            {
                // Le cache a raté sa lecture (LoadFrom avale son erreur) : seul le sac a l'objet.
                GameState.SetInventory(new() { new PlayerItem { Uid = 7_119_000_004, ItemId = 9910, Quantity = 3, Position = Equipment.Bag } });
                Equipment.Remove(7_119_000_004, 2);
                Assert.Equal(1, Ligne(7_119_000_004)!.Quantity);
                Equipment.Remove(7_119_000_004, 1);
                Assert.Null(Ligne(7_119_000_004));
            }
        }

        [Fact]
        public void Remplacer_une_entree_du_cache_laisse_une_seule_ligne()
        {
            using (Session())
            {
                // Comme PilesAffichees.Suivre (butin) : Remove puis Add sur le même uid.
                Equipment.Add(7_119_000_005, 289, 2, Equipment.Bag, "[]");
                Equipment.Remove(7_119_000_005, int.MaxValue);
                Equipment.Add(7_119_000_005, 289, 7, Equipment.Bag, "[]");
                Assert.Equal(7, Assert.Single(GameState.GetInventoryCopy(), i => i.Uid == 7_119_000_005).Quantity);

                // Une pile qui grandit dans le cache grandit dans le sac.
                Equipment.Add(7_119_000_005, 289, 3, Equipment.Bag, "[]");
                Assert.Equal(10, Ligne(7_119_000_005)!.Quantity);
            }
        }

        [Fact]
        public void Un_objet_cree_n_a_qu_une_ligne_dans_le_sac()
        {
            using (Session())
            {
                var objet = Equipment.Create(289, 4, Array.Empty<Equipment.ItemEffect>());
                Assert.NotNull(objet);
                Assert.Equal(4, Assert.Single(GameState.GetInventoryCopy(), i => i.Uid == objet!.Uid).Quantity);
            }
        }
    }
}
