using Astresang.Launcher;
using Astresang.Server.Ajouts.Expeditions;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.World;

public sealed class ExpeditionsHomerTests : IDisposable
{
    private const long Membre = 1;
    private const int Niveau = 200;
    private readonly SqliteConnection _base;
    private readonly CatalogueExpeditions _catalogue;
    private readonly ContratsExpedition _contrats;
    private readonly DialogueHomer _homer;

    public ExpeditionsHomerTests()
    {
        string connexion = $"Data Source=expeditions-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        _base = new SqliteConnection(connexion);
        _base.Open();
        Ecrire("""
            CREATE TABLE GuildMembers (CharacterId INTEGER PRIMARY KEY, GuildId INTEGER, JoinedUtcMs INTEGER);
            INSERT INTO GuildMembers VALUES (1, 10, 1000), (2, 10, 2000);
            """);
        _catalogue = CatalogueExpeditions.Lire(Paths.ContentFile(CatalogueExpeditions.Fichier));
        _contrats = new ContratsExpedition(connexion);
        _contrats.Initialiser();
        _homer = new DialogueHomer(_catalogue, _contrats, DonjonDeTest, CarteDeTest);
    }

    private long Hall => _catalogue.Halls[0].Carte;

    [Fact]
    public void Les_soixante_contrats_entrent_sur_leur_reference_client()
    {
        var ids = Enumerable.Range(143, 20).Concat(Enumerable.Range(166, 40));
        Assert.Equal(ids, _catalogue.Expeditions.Select(e => e.Donjon));
        Assert.Equal(7, _catalogue.Halls.Length);
        Assert.Equal(112, _catalogue.PosesHomer().Select(s => s.Carte).Distinct().Count());
        var accueil = _homer.Accueil(Membre, Hall);
        var offres = _homer.Repondre(Membre, Niveau, Hall, accueil.Message, _catalogue.DemanderOffres).Page!;
        Assert.Equal(_catalogue.Expeditions.Select(e => e.Selection), offres.Reponses);

        foreach (var expedition in _catalogue.Expeditions)
        {
            var confirmation = Choisir(expedition);
            Assert.Contains(expedition.Commencer, confirmation.Reponses);
            Assert.Equal(expedition.Contrat, _contrats.Lire(Membre)?.Contrat);
            var entree = Repondre(Hall, confirmation, expedition.Commencer);
            Assert.Equal(expedition.Salles[0], entree.Destination);
            Assert.Equal(expedition.Salles[0].Carte, _contrats.Lire(Membre)?.Salle);
            Assert.Equal($"PD{expedition.Donjon}", expedition.ParametreRetour);
        }

        Assert.Equal(239602689, _catalogue.Donjon(144)!.Salles[0].Carte);
        Assert.Equal(239605255, _catalogue.Donjon(153)!.Salles[0].Carte);
        Assert.Equal(239605258, _catalogue.Donjon(157)!.Salles[0].Carte);
        Assert.Equal(239618589, _catalogue.Donjon(199)!.Salles[0].Carte);
    }

    [Fact]
    public void Le_contrat_survit_a_la_sortie_et_se_consomme_sur_la_derniere_victoire()
    {
        var expedition = _catalogue.Donjon(173)!;
        var confirmation = Choisir(expedition);
        Assert.DoesNotContain(expedition.Reprendre, confirmation.Reponses);
        var premiere = Repondre(Hall, confirmation, expedition.Commencer).Destination!;
        Assert.Equal(239607837, premiere.Carte);
        Assert.Equal(367, premiere.Arrivee);

        var seconde = _homer.Victoire(Membre, premiere.Carte)!;
        Assert.Equal(expedition.Salles[1], seconde);
        Assert.Equal(seconde.Carte, _contrats.Lire(Membre)?.Salle);
        Assert.Null(_homer.Victoire(Membre, premiere.Carte));
        Assert.Equal(Hall, _homer.RetourSurDefaite(Membre, seconde.Carte)?.Carte);
        var sortie = Repondre(seconde.Carte, _homer.Accueil(Membre, seconde.Carte), _catalogue.Quitter);
        Assert.Equal(Hall, sortie.Destination?.Carte);

        confirmation = Choisir(expedition);
        Assert.Contains(expedition.Reprendre, confirmation.Reponses);
        var reprise = Repondre(Hall, confirmation, expedition.Reprendre).Page!;
        Assert.Equal(expedition.MessageRetour, reprise.Message);
        var question = ConnectionProtocol.BuildNpcQuestion(reprise.Message, reprise.Reponses, null, [reprise.Parametre!]);
        var champ = Assert.Single(ProtoMessage.Parse(question).Fields, f => f.FieldNumber == 3);
        // D1b-191 : « $map#1 » attend une carte ; la salle gardée, pas « PD173 » (affiché « [0,0] » en jeu).
        Assert.Equal(seconde.Carte.ToString(), System.Text.Encoding.UTF8.GetString(champ.BytesValue));
        Assert.Equal(seconde, Repondre(Hall, reprise, expedition.Retourner).Destination);

        Assert.Equal(Hall, _homer.Victoire(Membre, seconde.Carte)?.Carte);
        Assert.Null(_contrats.Lire(Membre));
        Assert.Null(_homer.Victoire(Membre, seconde.Carte));
        Assert.DoesNotContain(expedition.Reprendre, Choisir(expedition).Reponses);
    }

    [Fact]
    public void Les_reponses_exigent_la_bonne_page_le_niveau_et_l_adhesion()
    {
        var expedition = _catalogue.Donjon(199)!;
        Assert.DoesNotContain(_catalogue.DemanderOffres, _homer.Accueil(3, Hall).Reponses);
        Assert.Null(_homer.Repondre(3, Niveau, Hall, _catalogue.MessageOffres, expedition.Selection).Page);
        Assert.Null(_contrats.Lire(3));
        Assert.Null(_homer.Repondre(Membre, Niveau, Hall, expedition.Confirmation, expedition.Commencer).Destination);

        var confirmation = Choisir(expedition);
        var refuse = _homer.Repondre(Membre, 1, Hall, confirmation.Message, expedition.Commencer);
        Assert.Null(refuse.Destination);
        Assert.NotEmpty(refuse.Avis!);
        Assert.Equal(0, _contrats.Lire(Membre)?.Salle);
        Assert.Null(_contrats.Lire(2));

        var actif = _contrats.Lire(Membre)!;
        Ecrire("UPDATE GuildMembers SET JoinedUtcMs = 3000 WHERE CharacterId = 1;");
        Assert.Null(_contrats.Lire(Membre));
        Assert.Null(Repondre(Hall, confirmation, expedition.Commencer).Destination);
        Assert.False(_contrats.Consommer(actif));
        Assert.NotEqual(actif.Jeton, ChoisirEtLire(expedition).Jeton);
    }

    [Fact]
    public void Seul_un_contrat_valide_dans_sa_salle_permet_de_combattre()
    {
        // Relecture D1b-197 (H3) : l'adhésion perdue ou une autre salle ferment le combat d'expédition.
        var expedition = _catalogue.Donjon(173)!;
        long salle = expedition.Salles[0].Carte;
        Assert.True(_homer.PeutCombattre(Membre, Hall));
        Assert.False(_homer.PeutCombattre(Membre, salle));
        Repondre(Hall, Choisir(expedition), expedition.Commencer);
        Assert.True(_homer.PeutCombattre(Membre, salle));
        Assert.False(_homer.PeutCombattre(Membre, expedition.Salles[1].Carte));
        Assert.False(_homer.PeutCombattre(2, salle));
        Ecrire("UPDATE GuildMembers SET JoinedUtcMs = 3000 WHERE CharacterId = 1;");
        Assert.False(_homer.PeutCombattre(Membre, salle));
    }

    [Fact]
    public void Une_coupure_apres_l_ecriture_du_contrat_se_remet_en_ordre_a_la_reconnexion()
    {
        // Relecture D1b-197 (M1) : contrat avancé ou consommé, position restée sur l'ancienne salle.
        var expedition = _catalogue.Donjon(173)!;
        var premiere = Repondre(Hall, Choisir(expedition), expedition.Commencer).Destination!;
        Assert.Null(_homer.RemiseEnOrdre(Membre, premiere.Carte));
        Assert.Null(_homer.RemiseEnOrdre(Membre, Hall));
        var seconde = _homer.Victoire(Membre, premiere.Carte)!;
        Assert.Equal(Hall, _homer.RemiseEnOrdre(Membre, premiere.Carte)?.Carte);
        Assert.Equal(seconde.Carte, _contrats.Lire(Membre)?.Salle); // la salle gardée reste à reprendre
        Assert.Null(_homer.RemiseEnOrdre(Membre, seconde.Carte));
        Assert.Equal(Hall, _homer.Victoire(Membre, seconde.Carte)?.Carte);
        Assert.Equal(Hall, _homer.RemiseEnOrdre(Membre, seconde.Carte)?.Carte);
    }

    [Fact]
    public void La_connexion_remet_en_ordre_la_salle_d_expedition()
    {
        var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
        while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "Astresang.sln"))) carpeta = carpeta.Parent;
        Assert.Contains("DialogueHomer.Monde.RemiseEnOrdre(", File.ReadAllText(
            Path.Combine(carpeta!.FullName, "Astresang.Server", "Managers", "DatabaseManager.cs")));
    }

    [Fact]
    public void Chaque_chemin_d_engagement_verifie_le_contrat()
    {
        var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
        while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "Astresang.sln"))) carpeta = carpeta.Parent;
        string combat = File.ReadAllText(Path.Combine(carpeta!.FullName, "Astresang.Server", "Handlers", "FightHandler.cs"));
        // L'attaque (hqa), l'engagement commun et chaque membre du groupe qui suit (+ la définition) ;
        // le repli global de l'interaction (hoy) écarte les groupes des salles d'autres cartes.
        Assert.True(combat.Split("ExpeditionPermet(").Length - 1 >= 4);
        Assert.Contains("MobSpawnManager.CarteDuGroupe(", combat);
    }

    private DialogueHomer.Page Choisir(CatalogueExpeditions.Expedition expedition)
        => _homer.Repondre(Membre, Niveau, Hall, _catalogue.MessageOffres, expedition.Selection).Page!;

    private ContratsExpedition.Actif ChoisirEtLire(CatalogueExpeditions.Expedition expedition)
    {
        Choisir(expedition);
        return _contrats.Lire(Membre)!;
    }

    private DialogueHomer.Suite Repondre(long carte, DialogueHomer.Page page, long reponse)
        => _homer.Repondre(Membre, Niveau, carte, page.Message, reponse);

    private bool CarteDeTest(long carte) => _catalogue.Hall(carte) != null || _catalogue.DeLaSalle(carte) != null;

    private DungeonManager.Dungeon? DonjonDeTest(int id)
    {
        var expedition = _catalogue.Donjon(id);
        if (expedition == null) return null;
        var donjon = new DungeonManager.Dungeon { Id = id, MinLevel = 180 };
        donjon.Rooms.AddRange(expedition.Salles.Select(s => s.Carte));
        return donjon;
    }

    private void Ecrire(string instruction)
    {
        using var commande = _base.CreateCommand();
        commande.CommandText = instruction;
        commande.ExecuteNonQuery();
    }

    public void Dispose() => _base.Dispose();
}
