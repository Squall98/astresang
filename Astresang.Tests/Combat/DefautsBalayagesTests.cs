using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Combat;

[Collection("Réglages du serveur")]
public class DefautsBalayagesTests
{
    private static (FightInstance Combat, Fighter Lanceur, Fighter Cible) Duel()
    {
        var combat = new FightInstance(1, 1);
        var lanceur = new Fighter { Id = -1, IsMonster = true, CellId = 300, CurrentHP = 250, MaxHP = 250 };
        var cible = new Fighter { Id = 1, CellId = 301, CurrentHP = 100, MaxHP = 250 };
        combat.AddOpponent(lanceur);
        combat.AddPlayer(cible);
        return (combat, lanceur, cible);
    }

    private static List<Outcome> Appliquer(FightInstance combat, Fighter lanceur, Fighter cible,
                                          int sort, int grade, params SpellEffect[] effets)
        => EffectEngine.ResolveEffects(combat, lanceur, sort, grade, cible, EffectEngine.AlLanzar,
                                       combat.RoundNumber, effets, aimedCell: cible.CellId);

    [Theory]
    [InlineData(1078)]
    [InlineData(2844)]
    public void Dix_bonus_cumules_se_calculent_sur_les_memes_250_pv(int action)
    {
        var (combat, monstre, _) = Duel();
        var effet = new SpellEffect { EffectId = action, DiceNum = 100, Duration = -1,
                                      MaxStack = -1, Triggers = "I", TargetMask = "C" };
        for (int lancement = 1; lancement <= 10; lancement++)
        {
            Appliquer(combat, monstre, monstre, 1, 1, effet);
            Assert.Equal(250 * (1 + lancement), monstre.MaxHP);
            Assert.Equal(monstre.MaxHP, monstre.CurrentHP);
        }
    }

    [Fact]
    public void Bonus_extreme_et_desenvoûtement_n_enroulent_pas_les_pv()
    {
        var (combat, monstre, _) = Duel();
        var effet = new SpellEffect { EffectId = 2844, DiceNum = int.MaxValue, Duration = -1,
                                      MaxStack = -1, Triggers = "I", TargetMask = "C" };
        for (int lancement = 0; lancement < 10; lancement++) Appliquer(combat, monstre, monstre, 1, 1, effet);
        Assert.Equal(int.MaxValue, monstre.MaxHP);
        Assert.Equal(int.MaxValue, monstre.CurrentHP);
        var retrait = Assert.Single(Appliquer(combat, monstre, monstre, 2, 1,
                 new SpellEffect { EffectId = EffectSupport.RemoveSpellEffects, DiceNum = 1, Triggers = "I", TargetMask = "C" }));
        Assert.Equal(10, VidaDeLosEmbrujos.Devolver(monstre, retrait.BuffsQuitados));
        Assert.Equal(250, monstre.MaxHP);
        Assert.Equal(250, monstre.CurrentHP);
    }

    [Fact]
    public void Le_rafraichissement_remplace_le_bonus_et_ne_rend_pas_la_vie_erosionnee()
    {
        var (combat, monstre, _) = Duel();
        var effet = new SpellEffect { EffectId = 1078, DiceNum = 100, Duration = 1, TargetMask = "C" };
        Appliquer(combat, monstre, monstre, 1, 1, effet);
        monstre.CurrentHP -= 50;
        Assert.Equal(10, monstre.Erosionar(50, 20));
        var remplacement = Assert.Single(Appliquer(combat, monstre, monstre, 1, 1, effet));
        Assert.Single(remplacement.Relevados);
        Assert.Equal(250, monstre.VidaBase);
        Assert.Equal(490, monstre.MaxHP);
        Assert.Equal(450, monstre.CurrentHP);
        VidaDeLosEmbrujos.Devolver(monstre, remplacement.Buff);
        Assert.Equal(240, monstre.MaxHP);
        Assert.Equal(200, monstre.CurrentHP);
    }

    [Theory]
    [InlineData(29145, 2, 282, 13870)]
    [InlineData(25597, 2, 282, 12816)]
    [InlineData(32401, 3, 798, 13697)]
    [InlineData(25820, 1, 798, 25802)]
    public void Le_modificateur_vise_le_sort_nomme(int sort, int grade, int action, int modifie)
    {
        var (combat, monstre, _) = Duel();
        if (sort == 25820) monstre.Buffs.PonerEstado(4187);
        var effet = Assert.Single(SpellEffects.De(sort, grade), e => e.EffectId == action);
        var resultat = Assert.Single(Appliquer(combat, monstre, monstre, sort, grade, effet));
        Assert.False(resultat.SoloParaElPanel);
        Assert.Equal(modifie, resultat.Buff.HechizoAfectado);
        Assert.Equal(1, monstre.Buffs.DelHechizo(modifie, (SpellAspect)action, combat.RoundNumber));
        Assert.Equal(0, monstre.Buffs.DelHechizo(modifie + 1, (SpellAspect)action, combat.RoundNumber));
        var actif = new FightHandler.ModificadoresDelHechizo(monstre, modifie, combat.RoundNumber);
        Assert.Equal(action == 282, actif.PorteeModifiable);
        Assert.Equal(action == 798, actif.CibleVisibleRequise);
    }

    [Fact]
    public void Le_renvoi_est_pose_avec_ses_declencheurs_et_son_grade_maximum()
    {
        var (combat, monstre, _) = Duel();
        var cible = new Fighter { Id = -2, IsMonster = true, CellId = 287, CurrentHP = 250, MaxHP = 250 };
        combat.AddOpponent(cible);
        var effet = Assert.Single(SpellEffects.De(3620, 1), e => e.EffectId == 106);
        Appliquer(combat, monstre, cible, 3620, 1, effet);
        var renvoi = Assert.Single(cible.Buffs.Puestos);
        Assert.Equal(100, renvoi.Cuanto);
        Assert.Equal(6, renvoi.Cara);
        Assert.Equal("APA|D", renvoi.Disparador);
        Assert.Empty(cible.Buffs.ActiveSpells);
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 7, false)]
    [InlineData(0, 1, false)]
    public async Task Le_renvoi_detourne_les_degats_d_un_sort_eligible(int sort, int grade, bool renvoye)
    {
        var (combat, monstre, cible) = Duel();
        var renvoi = new SpellEffect { EffectId = 106, DiceSide = 6, Value = 100, Duration = 1,
                                      Triggers = "APA|D", TargetMask = "C" };
        Appliquer(combat, cible, cible, 3620, 1, renvoi);
        using var lancer = combat.EmpezarLaTirada(monstre.Id, sort);
        await FightHandler.UnGolpeAsync(null!, combat, monstre, sort, new SpellEffect { EffectId = 97 },
                                       1, cible, 40, 0, false, grade: grade);
        Assert.Equal(renvoye ? 210 : 250, monstre.CurrentHP);
        Assert.Equal(renvoye ? 100 : 60, cible.CurrentHP);
    }

    [Theory]
    [InlineData(168, 1, true)]
    [InlineData(169, 23, false)]
    public void Le_renvoi_de_3620_respecte_les_declencheurs_des_retraits(int action, int stat, bool renvoye)
    {
        var (combat, monstre, cible) = Duel();
        Appliquer(combat, cible, cible, 3620, 1, new SpellEffect { EffectId = 106, DiceSide = 6, Value = 100,
            Duration = 1, Triggers = "APA|D", TargetMask = "C" });
        monstre.MaxAP = cible.MaxAP = 6;
        monstre.MaxMP = cible.MaxMP = 3;
        Appliquer(combat, monstre, cible, 1, 1,
                  new SpellEffect { EffectId = action, DiceNum = 2, Duration = 1, TargetMask = "A" });
        Assert.Equal(renvoye ? -2 : 0, monstre.Buffs.De(stat, combat.RoundNumber));
        Assert.Equal(renvoye ? 0 : -2, cible.Buffs.De(stat, combat.RoundNumber));
    }

    [Theory]
    [InlineData(271, 1)]
    [InlineData(271, 5)]
    [InlineData(411, 6)]
    public void Le_vol_de_kamas_est_une_action_et_non_un_envoûtement(int sort, int grade)
    {
        var (combat, monstre, cible) = Duel();
        var effet = Assert.Single(SpellEffects.De(sort, grade), e => e.EffectId == 130);
        var resultat = Assert.Single(Appliquer(combat, monstre, cible, sort, grade, effet));
        Assert.InRange(resultat.KamasAVoler, effet.DiceNum, effet.DiceSide);
        Assert.False(resultat.SoloParaElPanel);
        Assert.Null(resultat.Buff);
        Assert.Empty(cible.Buffs.Puestos);
    }

    [Fact]
    public void Un_vol_de_kamas_est_borne_au_solde_et_persiste_le_debit()
    {
        using var connexion = new SqliteConnection("Data Source=:memory:");
        connexion.Open();
        using var commande = connexion.CreateCommand();
        commande.CommandText = "CREATE TABLE Characters (Id INTEGER PRIMARY KEY, Kamas INTEGER NOT NULL);" +
                               "INSERT INTO Characters VALUES (1, 12), (2, 50);";
        commande.ExecuteNonQuery();
        Assert.Equal((5L, 7L), FightHandler.DebiterKamasDeCombat(connexion, 1, 5));
        Assert.Equal((7L, 0L), FightHandler.DebiterKamasDeCombat(connexion, 1, 20));
        Assert.Equal((0L, 0L), FightHandler.DebiterKamasDeCombat(connexion, 1, 20));
        Assert.Equal((0L, 0L), FightHandler.DebiterKamasDeCombat(connexion, 3, 20));
        commande.CommandText = "SELECT SUM(Kamas) FROM Characters;";
        Assert.Equal(50L, (long)commande.ExecuteScalar()!);
    }

    [Fact]
    public void La_cible_visible_distingue_case_vide_ennemi_invisible_et_allie()
    {
        var (combat, lanceur, cible) = Duel();
        Assert.False(MonsterTactics.CibleVisible(lanceur, null!));
        Assert.True(MonsterTactics.CibleVisible(lanceur, cible));
        cible.Buffs.Poner(new Buff { EffectId = EffectSupport.Visibility }, combat.SiguienteEmbrujo);
        Assert.False(MonsterTactics.CibleVisible(lanceur, cible));
        Assert.True(MonsterTactics.CibleVisible(cible, cible));
    }

    [Theory]
    [InlineData(12858, 16)]
    [InlineData(13836, 18)]
    public void Le_soin_du_meilleur_element_guerit_selon_la_caracteristique(int sort, int minimum)
    {
        var (combat, _, cible) = Duel();
        var soigneur = new Fighter { Id = 2, CurrentHP = 10, MaxHP = 10, CellId = 287,
                                     Strength = 50, Agility = 300 };
        combat.AddPlayer(soigneur);
        var effet = Assert.Single(SpellEffects.De(sort, 1), e => e.EffectId == 3002);
        var resultats = EffectEngine.ResolveEffects(combat, soigneur, sort, 1, cible, EffectEngine.AlLanzar,
            combat.RoundNumber, new[] { effet }, aimedCell: cible.CellId, rollEffect: _ => minimum);
        Assert.Equal(4 * minimum, Assert.Single(resultats, r => r.Sobre == cible).Cura);
        Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(3002, 0, 2));
    }

    [Theory]
    [InlineData(1, 118, 10, 400)]
    [InlineData(5, 123, 13, 400)]
    [InlineData(1, 128, 23, 1)]
    [InlineData(1, 414, 84, 100)]
    public void Le_grade_a_zero_ne_cree_pas_de_bonus_et_le_grade_pair_garde_sa_valeur(
        int grade, int action, int caracteristique, int bonus)
    {
        var (combat, monstre, _) = Duel();
        var zero = Assert.Single(SpellEffects.De(28978, grade), e => e.EffectId == action);
        Assert.Empty(Appliquer(combat, monstre, monstre, 28978, grade, zero));
        var positif = Assert.Single(SpellEffects.De(28978, grade + 1), e => e.EffectId == action);
        Assert.Single(Appliquer(combat, monstre, monstre, 28978, grade + 1, positif));
        Assert.Equal(bonus, monstre.Buffs.De(caracteristique, combat.RoundNumber));
    }
}
