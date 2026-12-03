using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Étape D1b-236 : maxStack d'un grade à l'autre du même sort. Scararmure 28976 du Scarabosse Doré (7808) : le grade
/// impair pose +51 % de résistance, le grade pair +1 % ; avec maxStack = 1, le pair remplace l'impair. Avant, leurs
/// EffectUid différents les gardaient tous deux et le boss restait à 100 % de résistance pour toujours.
/// </summary>
public sealed class EmpilageEntreGradesTests
{
    private static Buff Ligne(int grade, int uid, int cuanto, int maxStack = 1, int carac = 54)
        => new() { EffectId = 210, EffectUid = uid, Caracteristica = carac, Cuanto = cuanto, HechizoOrigen = 28976,
                   NivelOrigen = grade, Quien = -1, MaxStacks = maxStack };

    [Fact]
    public void Le_grade_pair_remplace_le_grade_impair_a_maxStack_un()
    {
        var b = new Buffs(); int n = 0;
        b.Poner(Ligne(1, 374503, 51), () => ++n);
        b.Poner(Ligne(2, 374504, 1), () => ++n);
        var restes = b.Puestos;
        Assert.Single(restes);
        Assert.Equal(1, restes[0].Cuanto);
        Assert.Single(b.Relevados);
    }

    [Fact]
    public void Deux_lignes_du_meme_grade_aux_uid_differents_restent()
    {
        var b = new Buffs(); int n = 0;
        b.Poner(Ligne(1, 100, 10), () => ++n);
        b.Poner(Ligne(1, 101, 20), () => ++n);
        Assert.Equal(2, b.Puestos.Count);
    }

    [Fact]
    public void Un_autre_grade_sur_une_autre_caracteristique_reste()
    {
        var b = new Buffs(); int n = 0;
        b.Poner(Ligne(1, 374503, 51, carac: 54), () => ++n);
        b.Poner(Ligne(2, 374504, 1, carac: 55), () => ++n);
        Assert.Equal(2, b.Puestos.Count);
    }

    [Fact]
    public void Sans_limite_les_grades_s_empilent_toujours()
    {
        var b = new Buffs(); int n = 0;
        b.Poner(Ligne(1, 374503, 51, maxStack: -1), () => ++n);
        b.Poner(Ligne(2, 374504, 1, maxStack: -1), () => ++n);
        Assert.Equal(2, b.Puestos.Count);
    }

    /// <summary>
    /// Étape D1b-275e : Penacho 12059 du Corbeau Noir 5682. Le grade 1 pose 988 (5 tours) et l'Invulnérable 56
    /// (10 tours) ; le grade 2, à chaque début de tour, pose 990. Un état d'un autre grade ne relève pas un autre
    /// état : sans ça, les lignes 988 et 56 partaient sans leurs états, et le 56 restait tout le combat.
    /// </summary>
    private static Buff Etat(int grade, int uid, int etat, int caduca)
        => new() { EffectId = 950, EffectUid = uid, Estado = etat, HechizoOrigen = 12059, NivelOrigen = grade,
                   Quien = -1, MaxStacks = 1, CaducaEnRonda = caduca };

    [Fact]
    public void Un_etat_d_un_autre_grade_ne_releve_pas_un_autre_etat()
    {
        var b = new Buffs(); int n = 0;
        b.PonerEstado(988); b.Poner(Etat(1, 1, 988, 6), () => ++n);
        b.PonerEstado(56); b.Poner(Etat(1, 2, 56, 11), () => ++n);
        b.PonerEstado(990); b.Poner(Etat(2, 3, 990, -1), () => ++n);
        Assert.Equal(3, b.Puestos.Count);
        Assert.Empty(b.Relevados);
        // Et le 56 tombe à sa ronde.
        b.Barrer(11);
        Assert.False(b.TieneEstado(56));
        Assert.False(b.TieneEstado(988));
        Assert.True(b.TieneEstado(990));
    }

    [Fact]
    public void Le_meme_etat_d_un_autre_grade_se_releve_toujours()
    {
        var b = new Buffs(); int n = 0;
        b.Poner(Etat(1, 1, 988, 6), () => ++n);
        b.Poner(Etat(2, 2, 988, 9), () => ++n);
        Assert.Single(b.Puestos);
        Assert.Single(b.Relevados);
    }
}
