using Astresang.Launcher;
using Astresang.Server.Ajouts.Expeditions;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.World;

/// <summary>
/// Étape D1b-208, suggestion n° 6 : un refus d'Homer dit toujours pourquoi (au chat), avec un texte
/// tiré de <c>world/expeditions.json</c>. Le cas vu : Homer sans guilde ne disait rien.
/// </summary>
public sealed class HomerDitPourquoiTests : IDisposable
{
    private const long Membre = 1;
    private const long SansGuilde = 3;
    private const int Niveau = 200;
    private readonly SqliteConnection _base;
    private readonly CatalogueExpeditions _catalogue;
    private readonly ContratsExpedition _contrats;
    private readonly DialogueHomer _homer;

    public HomerDitPourquoiTests()
    {
        string connexion = $"Data Source=homer-refus-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        _base = new SqliteConnection(connexion);
        _base.Open();
        using (var c = _base.CreateCommand())
        {
            c.CommandText = """
                CREATE TABLE GuildMembers (CharacterId INTEGER PRIMARY KEY, GuildId INTEGER, JoinedUtcMs INTEGER);
                INSERT INTO GuildMembers VALUES (1, 10, 1000);
                """;
            c.ExecuteNonQuery();
        }
        _catalogue = CatalogueExpeditions.Lire(Paths.ContentFile(CatalogueExpeditions.Fichier));
        _contrats = new ContratsExpedition(connexion);
        _contrats.Initialiser();
        _homer = new DialogueHomer(_catalogue, _contrats, DonjonDeTest, carte => _catalogue.Hall(carte) != null || _catalogue.DeLaSalle(carte) != null);
    }

    private long Hall => _catalogue.Halls[0].Carte;

    [Fact]
    public void Sans_guilde_homer_dit_pourquoi()
    {
        var expedition = _catalogue.Donjon(199)!;
        var refus = _homer.Repondre(SansGuilde, Niveau, Hall, _catalogue.MessageOffres, expedition.Selection);
        Assert.Null(refus.Page);
        Assert.False(string.IsNullOrWhiteSpace(refus.Avis));
    }

    [Fact]
    public void Sans_contrat_choisi_homer_dit_pourquoi()
    {
        var expedition = _catalogue.Donjon(199)!;
        var refus = _homer.Repondre(Membre, Niveau, Hall, expedition.Confirmation, expedition.Commencer);
        Assert.Null(refus.Destination);
        Assert.False(string.IsNullOrWhiteSpace(refus.Avis));
    }

    [Fact]
    public void Une_reponse_inconnue_dit_pourquoi()
    {
        var refus = _homer.Repondre(Membre, Niveau, Hall, _catalogue.MessageAccueil, 999_999);
        Assert.False(string.IsNullOrWhiteSpace(refus.Avis));
    }

    [Fact]
    public void La_fin_des_explications_n_est_pas_un_refus()
    {
        var derniere = _catalogue.Explications[^1];
        var fin = _homer.Repondre(Membre, Niveau, Hall, derniere.Message, derniere.Reponse);
        Assert.Null(fin.Page);
        Assert.True(string.IsNullOrEmpty(fin.Avis));
    }

    [Fact]
    public void Sans_guilde_l_accueil_dit_deja_pourquoi_et_pas_au_membre()
    {
        Assert.Equal(_catalogue.Refus("sans_guilde"), _homer.AvisAccueil(SansGuilde, Hall));
        Assert.Null(_homer.AvisAccueil(Membre, Hall));
    }

    [Theory]
    [InlineData("sans_guilde")]
    [InlineData("hors_hall")]
    [InlineData("aucun_hall")]
    [InlineData("sans_contrat")]
    [InlineData("indisponible")]
    [InlineData("contrat")]
    [InlineData("reponse")]
    public void Chaque_raison_a_son_texte_dans_le_fichier(string raison)
        => Assert.False(string.IsNullOrWhiteSpace(_catalogue.TextesRefus.GetValueOrDefault(raison)));

    [Fact]
    public void Plus_aucun_return_default_muet_dans_le_dialogue_d_homer()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
        string code = File.ReadAllText(Path.Combine(d!.FullName, "Astresang.Server", "Astresang", "Expeditions", "DialogueHomer.cs"));
        Assert.DoesNotContain("return default;", code);
    }

    private DungeonManager.Dungeon? DonjonDeTest(int id)
    {
        var expedition = _catalogue.Donjon(id);
        if (expedition == null) return null;
        var donjon = new DungeonManager.Dungeon { Id = id, MinLevel = 180 };
        donjon.Rooms.AddRange(expedition.Salles.Select(s => s.Carte));
        return donjon;
    }

    public void Dispose() => _base.Dispose();
}
