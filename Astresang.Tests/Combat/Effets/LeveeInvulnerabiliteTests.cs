using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets;

/// <summary>
/// D1b-309c : les règles du serveur qui manquaient pour qu'un boss perde son Invulnérable (56) comme le client
/// le décrit. (1) La ligne d'un sort de comportement qui écoute tout le combat (effectTriggerDuration 63) reste
/// accrochée tout le combat : le Tourment du Psikopompe (3614, « 952 de 56 sous MPA »). (2) Le monstre qui porte
/// le 56 lance d'abord le sort qui le lui ôte : Assimilation d'énergies de Coldbru'Selas (8551), Glouton du
/// YeCh'Ti (2191).
/// </summary>
[Collection("MapManager")]
public sealed class LeveeInvulnerabiliteTests
{
    private const int Centre = 300;

    private static int CellAt(int from, int distance)
        => Enumerable.Range(0, 560).First(c => MapGeometry.Distance(from, c) == distance);

    [Fact]
    public void Le_tourment_du_psikopompe_ecoute_tout_le_combat()
    {
        var fila = SpellEffects.De(3614, 1).First(e => e.EffectId == 952 && e.Triggers == "MPA");
        Assert.Equal(-1, EffectEngine.CaducidadDeLaFila(fila, 1, deConducta: true));
        // Hors d'un sort de comportement, rien ne change.
        Assert.NotEqual(-1, EffectEngine.CaducidadDeLaFila(fila, 1, deConducta: false));
    }

    [Theory]
    [InlineData(4816, 8551)]
    [InlineData(2906, 2191)]
    public void Le_sort_qui_leve_son_invulnerable_est_reconnu(int monstre, int sort)
    {
        MobSpawnManager.EnsureMonsterData();
        var groupe = MobSpawnManager.ComposeOffMap(new[] { (monstre, 1) })!;
        var boss = FightHandler.BuildMonsterFighter(groupe.Members[0], -1, Centre);
        var sorts = FightHandler.TacticsOf(boss);
        Assert.Contains(sorts, s => s.Id == sort && s.LeveSonInvulnerable);
        Assert.DoesNotContain(sorts, s => s.Id != sort && s.LeveSonInvulnerable);
    }

    private static (MonsterTactics.Board, Fighter, MonsterTactics.Spell[]) Plateau()
    {
        var monstre = new Fighter { Id = -1, TeamId = 1, CellId = Centre, MaxHP = 1000, CurrentHP = 1000, CurrentAP = 6, CurrentMP = 0, Level = 100, IsMonster = true };
        var joueur = new Fighter { Id = 1, TeamId = 0, CellId = CellAt(Centre, 1), MaxHP = 1000, CurrentHP = 1000, CurrentAP = 6, CurrentMP = 3, Level = 200 };
        var sorts = new[]
        {
            new MonsterTactics.Spell { Id = 1, Grade = 1, Cost = 3, MinRange = 1, MaxRange = 1, Damage = 300 },
            new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = 2, MinRange = 1, MaxRange = 1, LeveSonInvulnerable = true },
        };
        return (new MonsterTactics.Board { Fighters = new[] { monstre, joueur } }, monstre, sorts);
    }

    [Fact]
    public void Invulnerable_il_lance_d_abord_ce_qui_le_lui_ote()
    {
        var (plateau, monstre, sorts) = Plateau();
        monstre.Buffs.PonerEstado(56);
        Assert.Equal(2, MonsterTactics.Next(plateau, monstre, sorts)!.Spell.Id);
    }

    [Fact]
    public void Vulnerable_il_frappe()
    {
        var (plateau, monstre, sorts) = Plateau();
        Assert.Equal(1, MonsterTactics.Next(plateau, monstre, sorts)!.Spell.Id);
    }
}
