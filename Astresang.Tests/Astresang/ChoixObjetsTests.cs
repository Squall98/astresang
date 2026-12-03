using Astresang.Protocol;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts;

public sealed class ChoixObjetsTests
{
    [Fact]
    public void Le_coffre_du_mercenaire_ouvre_les_options_du_client_et_ne_valide_qu_un_id_de_ce_choix()
    {
        var catalogue = ChoixObjets.Lire(Path.Combine(Astresang.Launcher.Paths.Root, "datos", "objets_choix.json"));
        Assert.Equal(19, catalogue.Count);                                  // 13 + compensation 22 et Ankres 28-32 (D1b-305)
        Assert.Equal(135, catalogue.Values.Sum(c => c.Count(o => o.Genre == ChoixObjets.GenreObjet)) - 5);
        var coffre = new Equipment.ItemEffect(3008, 99, 1, 0);
        int choix = ChoixObjets.ChoixDuModele([coffre, new Equipment.ItemEffect(981, 0, 0, 0)], "");
        Assert.Equal(99, choix);
        var options = catalogue[choix];
        Assert.Equal(new[] { 16525, 8157, 8682 }, options.Select(o => o.Modele));

        var champs = ProtoMessage.Parse(ChoixObjets.Ouverture(choix, options)).Fields;
        Assert.Equal(99, champs.Single(c => c.FieldNumber == 3).VarIntValue);
        Assert.Equal(1, champs.Single(c => c.FieldNumber == 2).VarIntValue);
        Assert.Equal(new long[] { 553, 554, 555 }, champs.Where(c => c.FieldNumber == 1)
            .Select(c => ProtoMessage.Parse(c.BytesValue).Fields.Single(f => f.FieldNumber == 2).VarIntValue));

        // Le client renvoie la position de l'option (vu en jeu : la troisième donne kso = 08 02), absente pour la première.
        byte[] Reponse(int position) => ConnectionProtocol.Push("kso", Pb.New().VarIfNotZero(1, position).Build());
        Assert.Equal(new ChoixObjets.Option(553, 16525, 1), ChoixObjets.LireOption(Reponse(0), options));
        Assert.Equal(new ChoixObjets.Option(554, 8157, 1), ChoixObjets.LireOption(Reponse(1), options));
        Assert.Equal(new ChoixObjets.Option(555, 8682, 1), ChoixObjets.LireOption(Reponse(2), options));
        Assert.Null(ChoixObjets.LireOption(Reponse(3), options));
        Assert.Null(ChoixObjets.LireOption(Reponse(554), options));
    }

    [Fact]
    public void Les_boites_objets_ont_un_lot_complet_et_les_choix_mixtes_restent_hors_catalogue()
    {
        var catalogue = ChoixObjets.Lire(Path.Combine(Astresang.Launcher.Paths.Root, "datos", "objets_choix.json"));
        Assert.All(catalogue[20], o => Assert.Equal(1, o.Quantite));
        Assert.All(catalogue[26], o => Assert.Equal(2, o.Quantite));
        // D1b-305 : la compensation (22) et les Ankres (28 à 32) entrent au catalogue avec leurs options du client
        // (altérations, téléportations) ; sans lecteur de conditions, une Ankre reste fermée comme avant.
        Assert.Contains(22, catalogue.Keys);
        Assert.Contains(28, catalogue.Keys);
        Assert.Equal(0, ChoixObjets.ChoixDuModele([new Equipment.ItemEffect(3008, 28, 0, 0)], "OA=1088&PL>49"));
    }

    [Fact]
    public void Les_bourses_a_montant_explicite_rendent_la_monnaie_et_la_quantite_du_client()
    {
        Equipment.ItemEffect[] Bourse(int reference) => [new(2882, reference, 0, 1), new(981, 0, 0, 0)];
        Assert.Equal(new BoursesObjets.Lot(2629, 22510, 3), BoursesObjets.LotDuModele(27391, Bourse(2629), ""));
        Assert.Equal(new BoursesObjets.Lot(5907, 12736, 250), BoursesObjets.LotDuModele(32081, Bourse(5907), ""));
        Assert.Null(BoursesObjets.LotDuModele(32081, Bourse(2629), ""));
        Assert.Null(BoursesObjets.LotDuModele(30676, Bourse(5004), "Sc=697"));
        Assert.Null(BoursesObjets.LotDuModele(27459, [new(2031, 57, 0, 0), new(2882, 2892, 0, 1)], "OH!57"));
    }

    [Fact]
    public void La_transaction_prend_le_coffre_identifie_et_une_confirmation_rejouee_ne_donne_rien()
    {
        string connexion = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        using var baseEssai = new SqliteConnection(connexion);
        baseEssai.Open();
        using var q = baseEssai.CreateCommand();
        q.CommandText = """
            CREATE TABLE CharacterItems (CharacterId INTEGER, Uid INTEGER PRIMARY KEY, Gid INTEGER,
                Quantity INTEGER, Position INTEGER, Effects TEXT);
            INSERT INTO CharacterItems VALUES (42, 4, 34284, 1, 63, ''), (42, 5, 34284, 3, 63, '');
            """;
        q.ExecuteNonQuery();
        var source = new Equipment.Item { Uid = 4, Template = 34284, Quantity = 1, Position = Equipment.Bag };

        FabricationAtelier.Resultat? Echanger()
            => FabricationAtelier.Fabriquer(connexion, 42, 8157, 1, 0, true, _ => "[]",
                new Dictionary<int, int> { [source.Template] = 1 }, [source], exigerToutesLesSorties: true);

        Assert.NotNull(Echanger());
        Assert.Null(Echanger());
        q.CommandText = "SELECT SUM(Quantity) FROM CharacterItems WHERE CharacterId = 42 AND Gid = 8157;";
        Assert.Equal(1L, q.ExecuteScalar());
        q.CommandText = "SELECT SUM(Quantity) FROM CharacterItems WHERE CharacterId = 42 AND Gid = 34284;";
        Assert.Equal(3L, q.ExecuteScalar());
    }

    // Relecture D1b-192 (E1) : un lot de plusieurs unités (bourse de 3 ou de 250, boîte de 2) ne coûte qu'UNE source.
    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(250, true)]
    public void Un_lot_de_plusieurs_unites_arrive_entier_et_ne_prend_qu_une_source(int lot, bool empilable)
    {
        string connexion = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        using var baseEssai = new SqliteConnection(connexion);
        baseEssai.Open();
        using var q = baseEssai.CreateCommand();
        q.CommandText = """
            CREATE TABLE CharacterItems (CharacterId INTEGER, Uid INTEGER PRIMARY KEY, Gid INTEGER,
                Quantity INTEGER, Position INTEGER, Effects TEXT);
            INSERT INTO CharacterItems VALUES (42, 4, 27391, 1, 63, ''), (42, 5, 27391, 5, 63, '');
            """;
        q.ExecuteNonQuery();
        long Total(string filtre)
        {
            q.CommandText = $"SELECT COALESCE(SUM(Quantity), 0) FROM CharacterItems WHERE CharacterId = 42 AND {filtre};";
            return (long)q.ExecuteScalar()!;
        }

        // Une bourse seule suffit : elle part, tout le lot arrive.
        var seule = new Equipment.Item { Uid = 4, Template = 27391, Quantity = 1, Position = Equipment.Bag };
        var remise = Assert.IsType<FabricationAtelier.Resultat>(
            FabricationAtelier.Echanger(connexion, 42, seule, 22510, lot, empilable, _ => "[]"));
        Assert.Equal(1, Assert.Single(remise.Ingredients).Quantite);
        Assert.Equal(lot, remise.Sorties.Sum(s => s.Quantite));
        Assert.Equal(0L, Total("Uid = 4"));
        Assert.Equal((long)lot, Total("Gid = 22510"));

        // Une pile de 5 : une seule bourse retirée, les 4 autres restent.
        var pile = new Equipment.Item { Uid = 5, Template = 27391, Quantity = 5, Position = Equipment.Bag };
        var seconde = Assert.IsType<FabricationAtelier.Resultat>(
            FabricationAtelier.Echanger(connexion, 42, pile, 22510, lot, empilable, _ => "[]"));
        var prise = Assert.Single(seconde.Ingredients);
        Assert.Equal((1, 4), (prise.Quantite, prise.Reste));
        Assert.Equal(4L, Total("Uid = 5"));
        Assert.Equal(2L * lot, Total("Gid = 22510"));
    }

    [Fact]
    public void Une_remise_partielle_garde_la_bourse_et_ne_cree_aucune_recompense()
    {
        string connexion = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        using var baseEssai = new SqliteConnection(connexion);
        baseEssai.Open();
        using var q = baseEssai.CreateCommand();
        q.CommandText = """
            CREATE TABLE CharacterItems (CharacterId INTEGER, Uid INTEGER PRIMARY KEY, Gid INTEGER,
                Quantity INTEGER, Position INTEGER, Effects TEXT);
            INSERT INTO CharacterItems VALUES (42, 4, 27391, 1, 63, '');
            CREATE TRIGGER limite_avant_insertion BEFORE INSERT ON CharacterItems
            WHEN NEW.Gid = 22510 AND EXISTS (SELECT 1 FROM CharacterItems WHERE Gid = 22510)
            BEGIN SELECT RAISE(ABORT, 'seconde ligne refusée'); END;
            """;
        q.ExecuteNonQuery();
        var source = new Equipment.Item { Uid = 4, Template = 27391, Quantity = 1, Position = Equipment.Bag };

        Assert.Null(FabricationAtelier.Echanger(connexion, 42, source, 22510, 3, false, _ => "[]"));
        q.CommandText = "SELECT Gid FROM CharacterItems WHERE CharacterId = 42;";
        using var lecteur = q.ExecuteReader();
        Assert.True(lecteur.Read());
        Assert.Equal(27391, lecteur.GetInt32(0));
        Assert.False(lecteur.Read());
    }
}
