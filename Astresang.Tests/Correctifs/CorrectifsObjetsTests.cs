using Astresang.Server;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Petits correctifs des objets (D1a-44) : poids porté, pile partagée avec le coffre, coefficient
/// de brisage gardé au redémarrage. Les bases sont celles de la copie où tournent les tests.
/// </summary>
[Collection("forgemagic")]
public sealed class CorrectifsObjetsTests
{
    [Fact]
    public void Le_poids_porte_compte_chaque_objet_par_sa_quantite()
    {
        var poids = new Dictionary<int, int> { [1] = 5, [2] = 1, [3] = 0 };
        long total = Equipment.PesoDe(new[] { (1, 3), (2, 10), (3, 99) }, gid => poids[gid]);
        Assert.Equal(25, total);
    }

    [Fact]
    public void Le_poids_d_une_vraie_ressource_vient_de_la_base()
    {
        // Le Blé (289) pèse 1 pod chez Ankama ; avant D1a-44 le jeu recevait toujours 0.
        Assert.True(DatabaseManager.GetItemRealWeight(289) > 0);
    }

    [Fact]
    public void Un_objet_porte_qui_s_en_va_ne_donne_plus_ses_bonus()
    {
        var session = Astresang.Server.Network.GameSession.SinSocket();
        using (Astresang.Server.Network.SessionContext.Push(session))
        {
            Equipment.Add(44001, 1, 1, 0, null);   // un objet à l'emplacement 0 (amulette)
            session.State.SetEquippedItem(44001, new EquippedItemInfo { Slot = 0 });
            Assert.True(session.State.GetEquippedItemsCopy().ContainsKey(44001));

            Equipment.Remove(44001, 1);             // détruit, ou rangé au coffre
            Assert.False(session.State.GetEquippedItemsCopy().ContainsKey(44001));
        }
    }

    [Fact]
    public void Une_pile_coupee_avec_le_coffre_prend_un_nouvel_identifiant()
    {
        const long perso = -4401;
        HavenBagStore.Initialize();
        long uid = DatabaseManager.NextItemUid();
        Executer("INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) " +
                 $"VALUES ({perso}, {uid}, 289, 10, 63, '');");
        try
        {
            Assert.True(HavenBagStore.PutIn(perso, uid, 3, out long auCoffre));
            Assert.NotEqual(uid, auCoffre);
            Assert.Equal(7, HavenBagStore.FromInventory(perso, uid)!.Quantity);
            Assert.Equal(3, HavenBagStore.ChestOf(perso).Single(i => i.Uid == auCoffre).Quantity);

            // Toute la pile du coffre ressort : elle garde son identifiant.
            Assert.True(HavenBagStore.TakeOut(perso, auCoffre, 0, out long auSac));
            Assert.Equal(auCoffre, auSac);
            Assert.Equal(3, HavenBagStore.FromInventory(perso, auSac)!.Quantity);
            Assert.Equal(7, HavenBagStore.FromInventory(perso, uid)!.Quantity);
            Assert.Empty(HavenBagStore.ChestOf(perso));
        }
        finally
        {
            Executer($"DELETE FROM CharacterItems WHERE CharacterId = {perso}; " +
                     $"DELETE FROM HavenBagChest WHERE CharacterId = {perso};");
        }
    }

    [Fact]
    public void Le_coefficient_de_brisage_survit_au_redemarrage()
    {
        string? avant = Breaking.Base;
        Breaking.Base = "Data Source=" + Path.Combine(Path.GetTempPath(), $"brisage-{Guid.NewGuid():N}.db");
        try
        {
            Breaking.Forget();
            var maintenant = DateTime.UtcNow;
            Breaking.Broke(900044, 10);
            double apres = Breaking.CoefficientOf(900044, maintenant);
            Assert.True(apres < 0.95);

            // Le redémarrage : la mémoire est vide, la base garde le coefficient.
            Breaking.Forget();
            Assert.Equal(apres, Breaking.CoefficientOf(900044, maintenant), 3);
        }
        finally
        {
            Breaking.Forget();
            Breaking.Base = avant;
        }
    }

    private static void Executer(string sql)
    {
        using var connexion = new SqliteConnection(DatabaseManager.WorldConnectionString);
        connexion.Open();
        using var commande = connexion.CreateCommand();
        commande.CommandText = sql;
        commande.ExecuteNonQuery();
    }
}
