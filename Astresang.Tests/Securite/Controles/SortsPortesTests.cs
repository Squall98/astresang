using Astresang.Server.Managers;
using Astresang.Server.Securite.Controles;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Securite.Controles;

/// <summary>
/// Étape D1b-54 : un sort que le combattant ne porte pas est refusé ; tout ce que le jeu lui donne
/// (sa classe, la variante qu'il a choisie, un sort appris auprès d'un PNJ, le coup d'arme, les
/// sorts d'une invocation qu'il joue, les joueurs d'essai du banc) passe toujours.
/// </summary>
public sealed class SortsPortesTests
{
    private const int Sram = 4;
    private const int Arsenic = 12907;        // la base de la paire 288
    private const int Toxines = 12933;        // sa variante (le cas du bot de D1a-65)
    private const int CaptureDAmes = 413;     // appris auprès d'un PNJ (datos/sorts_apprenables.json)
    private const int SortDeMonstre = 31594;  // le « sort de loin » du banc, d'aucune classe

    private static Fighter Personnage() => new() { Id = 1, Level = 200, MaxAP = 12, CurrentAP = 12 };

    private static IReadOnlyCollection<int>? Portes(Fighter f, IReadOnlyDictionary<int, int> choix, int race = Sram)
        => ControleSortsPortes.SortsPortes(f, race, () =>
            FightSpellLayout.Build(SpellTable.KnownFor(race, f.Level, choix), new Dictionary<int, int>())
                .Spells.Select(s => s.Spell));

    [Fact]
    public void Variante_non_choisie_refusee_et_la_base_passe()
    {
        var portes = Portes(Personnage(), new Dictionary<int, int>());

        Assert.False(ControleSortsPortes.Porte(Toxines, portes).Accepte);
        Assert.True(ControleSortsPortes.Porte(Arsenic, portes).Accepte);
    }

    [Fact]
    public void Variante_choisie_passe_et_la_base_est_refusee()
    {
        int paire = SpellTable.PairOf(Toxines)!.Id;
        var portes = Portes(Personnage(), new Dictionary<int, int> { [paire] = Toxines });

        Assert.True(ControleSortsPortes.Porte(Toxines, portes).Accepte);
        Assert.False(ControleSortsPortes.Porte(Arsenic, portes).Accepte);
    }

    [Fact]
    public void Sort_d_une_autre_classe_ou_d_un_monstre_refuse()
    {
        var portes = Portes(Personnage(), new Dictionary<int, int>());
        int dUnIop = SpellTable.KnownFor(8, 200, new Dictionary<int, int>()).First().SpellId;

        Assert.DoesNotContain(dUnIop, portes!);
        Assert.False(ControleSortsPortes.Porte(dUnIop, portes).Accepte);
        Assert.False(ControleSortsPortes.Porte(SortDeMonstre, portes).Accepte);
    }

    [Fact]
    public void Sort_appris_aupres_d_un_PNJ_passe_seulement_une_fois_appris()
    {
        var sans = Portes(Personnage(), new Dictionary<int, int>());
        var avec = Portes(Personnage(), new Dictionary<int, int> { [SpellTable.CleDeSortAppris(CaptureDAmes)] = CaptureDAmes });

        Assert.False(ControleSortsPortes.Porte(CaptureDAmes, sans).Accepte);
        Assert.True(ControleSortsPortes.Porte(CaptureDAmes, avec).Accepte);
    }

    [Fact]
    public void Coup_d_arme_toujours_accepte()
    {
        Assert.True(ControleSortsPortes.Porte(ControleSortsPortes.CoupDArme, new HashSet<int>()).Accepte);
        Assert.True(ControleSortsPortes.Porte(ControleSortsPortes.CoupDArme, Portes(Personnage(), new Dictionary<int, int>())).Accepte);
    }

    [Fact]
    public void Invocation_jouee_lance_ses_sorts_et_rien_d_autre()
    {
        var tymobot = new Fighter { Id = -5, Invocador = 1, MaxMP = 3, HechizosDeInvocado = new[] { (5432, 1), (5433, 2) } };
        var portes = Portes(tymobot, new Dictionary<int, int>());

        Assert.True(ControleSortsPortes.Porte(5433, portes).Accepte);
        Assert.False(ControleSortsPortes.Porte(Arsenic, portes).Accepte);   // pas les sorts de son maître
    }

    [Fact]
    public void Monstre_pris_en_main_garde_ses_propres_sorts()
    {
        // Le Pantin de Dramak ou un Bras de Kabahal : un monstre (ses sorts dans SpellIds) dont le joueur devient l'invocateur.
        var pantin = new Fighter { Id = -9, IsMonster = true, Invocador = 1, MaxMP = 3, SpellIds = { 7001 } };

        Assert.True(ControleSortsPortes.Porte(7001, Portes(pantin, new Dictionary<int, int>())).Accepte);
    }

    [Fact]
    public void Sans_liste_connue_rien_n_est_compare()
    {
        // Invocation sans sort, et session sans classe (banc de rejeu) : un manque de données n'empêche pas de jouer.
        var vide = new Fighter { Id = -6, Invocador = 1, MaxMP = 3 };
        Assert.Null(Portes(vide, new Dictionary<int, int>()));
        Assert.Null(Portes(Personnage(), new Dictionary<int, int>(), race: 0));
        Assert.True(ControleSortsPortes.Porte(SortDeMonstre, null).Accepte);
    }

    [Fact]
    public void Joueur_d_essai_du_banc_lance_les_sorts_qu_on_lui_a_donnes()
    {
        var essai = new Fighter { Id = 2, Level = 100, SpellIds = { 161, 163, 164 } };
        var portes = Portes(essai, new Dictionary<int, int>());

        Assert.True(ControleSortsPortes.Porte(163, portes).Accepte);
        Assert.False(ControleSortsPortes.Porte(Toxines, portes).Accepte);
    }
}
