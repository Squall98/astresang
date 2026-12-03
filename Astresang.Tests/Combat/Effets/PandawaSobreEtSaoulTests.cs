using System.Reflection;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets;

/// <summary>
/// Étape D1b-247 : les sorts du Pandawa lisent l'état de leur lanceur, Sobre (3531) ou Saoul (498), dans le masque
/// de leurs lignes (« g,A,*E3531 » : la ligne ne part que si le lanceur est Sobre). C'est le passif de classe,
/// « La Chopine de Pandawa » (12830), qui le rend Sobre avant le premier tour : 12830 → 32177 → 24037 (950 3531).
/// Le banc des sorts ne lui posait pas ce passif ; ses sorts n'y faisaient donc rien. Et le vrai combat le posait au
/// grade 1, alors que ses grades s'ouvrent avec le niveau (1, 10, 77, 120, 144, 187). Tout est lu dans la vraie world.db.
/// </summary>
[Collection("Réglages du serveur")]
public sealed class PandawaSobreEtSaoulTests
{
    private const int Pandawa = 12;
    private const int LaChopine = 12830;
    private const int Sobre = 3531;
    private const int Schnaps = 12782;
    private const int Brassage = 12816;
    private const int BrassageInitial = 25598;

    private static int Case(int x, int y = 0) => MapGeometry.PointToCell(x, y);

    [Theory]
    [InlineData(LaChopine, 1, 1)]
    [InlineData(LaChopine, 10, 2)]
    [InlineData(LaChopine, 100, 3)]
    [InlineData(LaChopine, 200, 6)]
    [InlineData(21978, 200, 1)]   // Sram : deux grades ouverts au niveau 1, pas rangés par niveau
    [InlineData(20488, 200, 1)]   // Tymador : un seul grade
    public void Le_passif_de_classe_prend_le_grade_que_le_niveau_ouvre(int passif, int niveau, int attendu)
        => Assert.Equal(attendu, ClassPassives.PassiveGrade(passif, niveau));

    [Fact]
    public void Au_banc_le_lanceur_d_un_sort_pandawa_porte_le_passif_et_le_sort_initial_de_sa_classe()
    {
        var lanceur = new Fighter { Id = 1, Level = 200 };
        BancRejeu.PorterLaClasse(lanceur, new CasDeSort { Sort = Brassage, Grade = 1, Niveau = 200 });

        Assert.Contains(LaChopine, lanceur.Buffs.Actitudes);
        Assert.Equal(6, lanceur.Buffs.GradoDeActitud(LaChopine));
        Assert.Contains(BrassageInitial, lanceur.Buffs.Actitudes);
        Assert.Equal(LaChopine, lanceur.Buffs.Actitudes[^1]);
    }

    [Fact]
    public void Au_banc_un_sort_commun_ne_recoit_aucun_passif()
    {
        var lanceur = new Fighter { Id = 1, Level = 200 };
        BancRejeu.PorterLaClasse(lanceur, new CasDeSort { Sort = 0, Grade = 1, Niveau = 200 });

        Assert.Empty(lanceur.Buffs.Actitudes);
    }

    private static (FightInstance Combat, Fighter Lanceur, Fighter Cible) Combat()
    {
        var combat = new FightInstance(247001, 1) { Dado = new DadoDeCombate(247) };
        var lanceur = new Fighter
        {
            Id = 1, CellId = Case(20), Initiative = 100, Level = 200, MaxHP = 3000, CurrentHP = 3000,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, Agility = 200,
        };
        lanceur.SpellIds.Add(Schnaps);
        lanceur.SpellGrades[Schnaps] = 3;
        var cible = new Fighter { Id = 2, CellId = Case(23), MaxHP = 3000, CurrentHP = 3000 };
        combat.AddPlayer(lanceur);
        combat.AddOpponent(cible);
        combat.StartFight();
        return (combat, lanceur, cible);
    }

    private static async Task JouerAsync(FightInstance combat, Fighter joueur, Func<Task> geste)
    {
        var session = GameSession.SinSocket();
        using var contexte = SessionContext.Push(session);
        session.State.CharacterId = joueur.Id;
        session.State.IsInFight = true;
        FightHandler.RejeuInstaller(combat);
        try { await geste(); }
        finally { FightHandler.RejeuRetirer(combat); }
    }

    private static Task CascadeAsync(FightInstance combat, Fighter joueur)
    {
        var cascade = typeof(FightHandler).GetMethod("CascadaDePasivosAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        return JouerAsync(combat, joueur, () => (Task)cascade.Invoke(null, [SessionContext.Current.Stream!, combat])!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Schnaps_ne_frappe_que_le_pandawa_rendu_sobre_par_son_passif(bool avecLePassif)
    {
        var (combat, lanceur, cible) = Combat();
        if (avecLePassif) lanceur.Buffs.PonerActitud(LaChopine, ClassPassives.PassiveGrade(LaChopine, lanceur.Level));
        await CascadeAsync(combat, lanceur);
        Assert.Equal(avecLePassif, lanceur.Buffs.TieneEstado(Sobre));

        int avant = cible.CurrentHP;
        await JouerAsync(combat, lanceur, () => FightHandler.CastAsync(null!, BancRejeu.TrameDeSort(cible.CellId, Schnaps)));

        Assert.Equal(avecLePassif, cible.CurrentHP < avant);
    }
}
