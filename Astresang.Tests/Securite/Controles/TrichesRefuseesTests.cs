using Astresang.Server.Securite.Controles;
using Astresang.World.Content;
using Astresang.World.Maps;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Securite.Controles;

/// <summary>
/// Une triche = un test : chaque message qu'un jeu modifié peut envoyer est refusé par le serveur,
/// et le même geste fait honnêtement passe toujours (la partie normale ne change pas).
/// </summary>
public sealed class TrichesRefuseesTests
{
    // Une case du milieu de la carte et ses voisines, en coordonnées du plateau.
    private static readonly (int X, int Y) Centre = MapGeometry.CellToPoint(300);

    private static int C(int dx, int dy)
    {
        int cell = MapGeometry.PointToCell(Centre.X + dx, Centre.Y + dy);
        Assert.True(cell >= 0, $"Pas de case en ({dx},{dy}) autour de 300.");
        return cell;
    }

    // ─── Sorts ──────────────────────────────────────────────────────────────

    [Fact]
    public void Sort_a_travers_un_mur_refuse()
    {
        var mur = new HashSet<int> { C(2, 0) };
        Assert.False(ControleSorts.Lancer(C(0, 0), C(4, 0), exigeVue: true, enLigne: false, mur).Accepte);
        Assert.True(ControleSorts.Lancer(C(0, 0), C(4, 0), exigeVue: false, enLigne: false, mur).Accepte);
        Assert.True(ControleSorts.Lancer(C(0, 0), C(4, 0), exigeVue: true, enLigne: false, new HashSet<int>()).Accepte);
    }

    [Fact]
    public void Sort_en_ligne_lance_en_biais_refuse()
    {
        Assert.False(ControleSorts.Lancer(C(0, 0), C(3, 2), exigeVue: false, enLigne: true, null).Accepte);
        Assert.True(ControleSorts.Lancer(C(0, 0), C(4, 0), exigeVue: false, enLigne: true, null).Accepte);
        Assert.True(ControleSorts.Lancer(C(0, 0), C(0, -3), exigeVue: false, enLigne: true, null).Accepte);
    }

    // ─── Marche ─────────────────────────────────────────────────────────────

    private static Func<int, bool> Sauf(params int[] murs)
    {
        var interdit = new HashSet<int>(murs);
        return c => MapGeometry.IsValid(c) && !interdit.Contains(c);
    }

    [Fact]
    public void Marche_qui_part_d_une_autre_case_refusee()
    {
        Assert.False(ControleMarche.Chemin(C(0, 0), new[] { C(3, 0), C(5, 0) }, Sauf()).Accepte);
        Assert.True(ControleMarche.Chemin(C(0, 0), new[] { C(0, 0), C(3, 0) }, Sauf()).Accepte);
    }

    [Fact]
    public void Marche_vers_une_case_fermee_ou_un_mur_refusee()
    {
        // Une case entourée de murs : on ne peut pas y aller en marchant.
        var anneau = new List<int>();
        for (int dx = 3; dx <= 5; dx++)
            for (int dy = 3; dy <= 5; dy++)
                if (dx != 4 || dy != 4) anneau.Add(C(dx, dy));

        Assert.False(ControleMarche.Chemin(C(0, 0), new[] { C(0, 0), C(4, 4) }, Sauf(anneau.ToArray())).Accepte);
        Assert.False(ControleMarche.Chemin(C(0, 0), new[] { C(0, 0), C(2, 0) }, Sauf(C(2, 0))).Accepte);
        // Le détour autour d'un mur, lui, passe.
        Assert.True(ControleMarche.Chemin(C(0, 0), new[] { C(0, 0), C(1, 1), C(3, 0) }, Sauf(C(2, 0))).Accepte);
    }

    [Fact]
    public void Marche_en_combat_qui_ne_part_pas_du_combattant_refusee()
    {
        Assert.False(ControleMarche.DepartEnCombat(C(0, 0), C(2, 0)).Accepte);
        Assert.True(ControleMarche.DepartEnCombat(C(0, 0), C(0, 0)).Accepte);
    }

    // ─── Zaaps et zaapis ────────────────────────────────────────────────────

    [Fact]
    public void Zaapi_vers_une_carte_hors_du_reseau_refuse()
    {
        var reseau = new long[] { 100, 101, 102 };
        Assert.False(ControleZaap.Voyage(100, 100, zaapi: true, destination: 999, reseau).Accepte);
        Assert.False(ControleZaap.Voyage(100, 100, zaapi: true, destination: 101, null).Accepte);
        Assert.True(ControleZaap.Voyage(100, 100, zaapi: true, destination: 101, reseau).Accepte);
    }

    [Fact]
    public void Voyage_sans_fenetre_de_zaap_ouverte_refuse()
    {
        Assert.False(ControleZaap.Voyage(0, 100, zaapi: false, destination: 500, null).Accepte);
        Assert.False(ControleZaap.Voyage(200, 100, zaapi: false, destination: 500, null).Accepte);
        Assert.True(ControleZaap.Voyage(100, 100, zaapi: false, destination: 500, null).Accepte);
    }

    // ─── Quêtes ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(QuestCatalogue.BeatInOneFight)]
    [InlineData(QuestCatalogue.BeatAnywhere)]
    [InlineData(QuestCatalogue.BeatOnMap)]
    [InlineData(1)]
    [InlineData(QuestCatalogue.ShowItems)]
    [InlineData(QuestCatalogue.BringItems)]
    [InlineData(9)]
    [InlineData(12)]
    [InlineData(QuestCatalogue.DiscoverMap)]
    [InlineData(QuestCatalogue.DiscoverArea)]
    public void Objectif_que_le_serveur_compte_lui_meme_refuse_du_client(int type)
    {
        Assert.False(ControleQuetes.ObjectifDitParLeClient(type, compteParLeServeur: false).Accepte);
    }

    [Fact]
    public void Objectif_texte_libre_reste_valide_par_le_client_sauf_s_il_est_compte_par_le_serveur()
    {
        Assert.True(ControleQuetes.ObjectifDitParLeClient(QuestCatalogue.FreeText, compteParLeServeur: false).Accepte);
        Assert.False(ControleQuetes.ObjectifDitParLeClient(QuestCatalogue.FreeText, compteParLeServeur: true).Accepte);
    }

    // ─── Montagne de kamas (et toute récompense de dialogue) ────────────────

    [Fact]
    public void Montagne_de_kamas_sans_parler_au_pnj_refusee()
    {
        Assert.False(ControleDialogue.Recompense(0, new long[] { 70285, 70286 }, 70285).Accepte);
        Assert.False(ControleDialogue.Recompense(1234, new long[] { 70286 }, 70285).Accepte);
        Assert.True(ControleDialogue.Recompense(1234, new long[] { 70285, 70286 }, 70285).Accepte);
    }

    // ─── Même personnage connecté deux fois ─────────────────────────────────

    [Fact]
    public void Meme_personnage_deux_fois_l_ancienne_connexion_part()
    {
        Guid ancienne = Guid.NewGuid(), autre = Guid.NewGuid(), moi = Guid.NewGuid();
        var sessions = new List<(Guid Id, long Personnage)> { (ancienne, 7), (autre, 8), (moi, 0) };
        var fermees = new List<Guid>();

        bool ok = ControleConnexion.LibererLaPlace(7, moi, () => sessions.ToList(),
            id => { fermees.Add(id); sessions.RemoveAll(s => s.Id == id); }, TimeSpan.FromSeconds(2));

        Assert.True(ok);
        Assert.Equal(new[] { ancienne }, fermees);
        Assert.DoesNotContain(sessions, s => s.Personnage == 7);
    }

    [Fact]
    public void Meme_personnage_deux_fois_refuse_si_l_ancienne_ne_part_pas()
    {
        Guid ancienne = Guid.NewGuid(), moi = Guid.NewGuid();
        var sessions = new List<(Guid Id, long Personnage)> { (ancienne, 7), (moi, 0) };

        bool ok = ControleConnexion.LibererLaPlace(7, moi, () => sessions.ToList(), _ => { },
                                                   TimeSpan.FromMilliseconds(200));
        Assert.False(ok);
    }

    // ─── Équipement ─────────────────────────────────────────────────────────

    private const int Amulette = 1, Anneau = 9, Chapeau = 16, Dofus = 23;

    [Fact]
    public void Chapeau_dans_l_emplacement_d_un_anneau_refuse()
    {
        var rien = Array.Empty<(int, int)>();
        Assert.False(ControleEquipement.Poser(2, Chapeau, 500, rien, enCombat: false).Accepte);
        Assert.False(ControleEquipement.Poser(6, Amulette, 501, rien, enCombat: false).Accepte);
        Assert.True(ControleEquipement.Poser(6, Chapeau, 500, rien, enCombat: false).Accepte);
        Assert.True(ControleEquipement.Poser(0, Amulette, 501, rien, enCombat: false).Accepte);
        Assert.True(ControleEquipement.Poser(63, Chapeau, 500, rien, enCombat: false).Accepte);
    }

    [Fact]
    public void Emplacement_des_montures_d_apres_le_client_sans_rien_fermer()
    {
        // D1b-136 : table refaite depuis le client (super-type 12) ; les certificats 97, 196, 207 restent montables.
        var rien = Array.Empty<(int, int)>();
        Assert.True(ControleEquipement.Poser(8, 332, 900, rien, enCombat: false).Accepte);   // muldo
        Assert.True(ControleEquipement.Poser(8, 97, 901, rien, enCombat: false).Accepte);    // certificat de dragodinde
        Assert.False(ControleEquipement.Poser(8, Chapeau, 500, rien, enCombat: false).Accepte);
    }

    [Fact]
    public void Deux_fois_le_meme_anneau_ou_le_meme_dofus_refuse()
    {
        Assert.False(ControleEquipement.Poser(4, Anneau, 700, new[] { (2, 700) }, enCombat: false).Accepte);
        Assert.True(ControleEquipement.Poser(4, Anneau, 701, new[] { (2, 700) }, enCombat: false).Accepte);
        Assert.False(ControleEquipement.Poser(12, Dofus, 800, new[] { (9, 800) }, enCombat: false).Accepte);
        // Le même anneau remis dans son propre emplacement n'est pas un doublon.
        Assert.True(ControleEquipement.Poser(2, Anneau, 700, new[] { (2, 700) }, enCombat: false).Accepte);
    }

    [Fact]
    public void Changer_d_equipement_pendant_le_combat_refuse()
    {
        Assert.False(ControleEquipement.Poser(6, Chapeau, 500, Array.Empty<(int, int)>(), enCombat: true).Accepte);
        Assert.False(ControleEquipement.Poser(63, Chapeau, 500, Array.Empty<(int, int)>(), enCombat: true).Accepte);
    }

    [Fact]
    public void Objet_dont_les_conditions_ne_sont_pas_remplies_refuse()
    {
        Criterion.Resolver perso = c => c.Code switch
        {
            "CS" => Criterion.Compare(c.Operator, 50, c.Value),
            "PL" => Criterion.Compare(c.Operator, 20, c.Value),
            _ => Answer.Unknown,
        };

        Assert.False(ControleEquipement.Conditions("CS>100", perso).Accepte);
        Assert.False(ControleEquipement.Conditions("PL>30&CS>10", perso).Accepte);
        Assert.True(ControleEquipement.Conditions("CS>10", perso).Accepte);
        Assert.True(ControleEquipement.Conditions("", perso).Accepte);
        // Ce que le serveur ne sait pas juger ne bloque pas un joueur honnête.
        Assert.True(ControleEquipement.Conditions("Qo=123", perso).Accepte);
    }

    // ─── Ressources et portes cliquées de loin ──────────────────────────────

    [Fact]
    public void Ressource_ou_porte_cliquee_de_loin_refusee()
    {
        Assert.False(ControleInteractifs.APortee(C(0, 0), C(7, 0)).Accepte);
        Assert.False(ControleInteractifs.APortee(C(0, 0), C(2, 2)).Accepte);
        Assert.True(ControleInteractifs.APortee(C(0, 0), C(1, 0)).Accepte);
        Assert.True(ControleInteractifs.APortee(C(0, 0), C(1, 1)).Accepte);
    }

    [Fact]
    public void Ressource_sans_case_marchable_a_cote_se_prend_au_plus_pres_mais_pas_de_loin()
    {
        // Rien de marchable à moins de 4 pas de la ressource (cas mesuré au Pré d'Incarnam).
        int ressource = C(0, 0);
        Func<int, bool> marchable = c => MapGeometry.IsValid(c) && ControleInteractifs.Ecart(c, ressource) >= 4;

        Assert.True(ControleInteractifs.APortee(C(4, 0), ressource, marchable).Accepte);
        Assert.False(ControleInteractifs.APortee(C(7, 0), ressource, marchable).Accepte);
        // Avec une case marchable à côté, la marge disparaît.
        Assert.False(ControleInteractifs.APortee(C(4, 0), ressource, Sauf()).Accepte);
    }
}

public sealed class MarchableTests
{
    [Fact]
    public void Les_bords_rognes_de_la_carte_restent_marchables_par_la_carte_de_combat()
    {
        const long carte = 990000001;
        try
        {
            Astresang.Server.MapManager.WalkableCells[carte] = new List<int> { 300 };
            Astresang.Server.MapManager.FightWalkableCells[carte] = new HashSet<int> { 15 };
            Assert.True(ControleMarche.Marchable(carte, 300));
            Assert.True(ControleMarche.Marchable(carte, 15));
            Assert.False(ControleMarche.Marchable(carte, 301));
            Assert.True(ControleMarche.Marchable(carte + 1, 301));   // carte sans données : on ne juge pas
        }
        finally
        {
            Astresang.Server.MapManager.WalkableCells.Remove(carte);
            Astresang.Server.MapManager.FightWalkableCells.Remove(carte);
        }
    }
}
