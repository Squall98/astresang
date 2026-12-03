using System.Linq;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-235 (DV.210) : ce qui termine le duel de Marisa, d'après les données du client.
    /// <list type="bullet">
    /// <item>30850 (Marisa, adminName « Adversaire ») : grade 1 invoque le Pichon Orange (181, monstre 8019) et lui
    /// lance (1160, « a,P,U ») le grade 2, qui arme sur lui un 1160 sous « X » (à sa mort), durée 0,
    /// effectTriggerDuration 63 : le grade 3, un 141 « tue » sur « C », le lanceur. Le Pichon Orange mort, Marisa
    /// meurt : c'est la victoire. 30851 (le joueur) est le même : son Pichon Bleu mort, le joueur meurt.</item>
    /// <item>30853 (Pichon Orange) et 30854 (Pichon Bleu) visent « J », les invocations ennemies seulement : Marisa
    /// ne peut pas être touchée ; 30854 porte « HS=2130 » : le Pichon Bleu ne tape que sous Maîtrise.</item>
    /// </list>
    /// Guide (base 3.7, « Obtenir le sort Maîtrise des Invocations ») : « Le but de ce combat est d'éliminer le
    /// Pichon Orange avec votre Pichon Bleu » ; « Le Pichon Bleu ne tape pas si vous ne le contrôlez pas ».
    /// </summary>
    public class EpreuveInvocationsMoteurTests
    {
        private static (FightInstance Combat, Fighter Joueur, Fighter Marisa, Fighter Orange, Fighter Bleu) Duel()
        {
            var fight = new FightInstance(1, 1);
            var joueur = new Fighter { Id = 10, TeamId = 0, CellId = 300, MaxHP = 500, CurrentHP = 500, Level = 50 };
            var marisa = new Fighter { Id = -1, TeamId = 1, CellId = 200, MaxHP = 100, CurrentHP = 100, Level = 25, IsMonster = true, MonsterId = 8021 };
            fight.AddPlayer(joueur); fight.AddOpponent(marisa);
            var orange = new Fighter { Id = -2, TeamId = 1, CellId = 215, MaxHP = 50, CurrentHP = 50, Level = 10, IsMonster = true, MonsterId = 8019, Invocador = marisa.Id };
            fight.Invocar(orange, marisa);
            var bleu = new Fighter { Id = -3, TeamId = 0, CellId = 285, MaxHP = 75, CurrentHP = 75, Level = 10, IsMonster = true, MonsterId = 8020, Invocador = joueur.Id };
            fight.Invocar(bleu, joueur);
            return (fight, joueur, marisa, orange, bleu);
        }

        [Fact]
        public void La_mort_du_Pichon_Orange_est_armee_pour_tout_le_combat_au_nom_de_Marisa()
        {
            var (fight, _, marisa, orange, _) = Duel();
            var g2 = EffectEngine.Resolver(fight, marisa, 30850, 2, orange, EffectEngine.AlLanzar, fight.RoundNumber, celdaApuntada: orange.CellId);
            var armee = Assert.Single(g2, o => o.FilaArmada);
            Assert.Same(orange, armee.Sobre);
            Assert.Equal(marisa.Id, armee.Caster.Id);
            Assert.True(EffectEngine.AttendLaMortToutLeCombat(armee.Efecto));

            FightHandler.EngancharLoPendiente(g2, 30850, 2, marisa.Id, 1);
            var crochet = Assert.Single(orange.Buffs.ActiveSpells, a => a.Hechizo == 30850);
            Assert.Equal(marisa.Id, crochet.Lanzador);
            Assert.True(crochet.Vivo(30), "armée pour une ronde, la ligne tombait avant la mort du Pichon");
        }

        [Fact]
        public void A_la_mort_du_Pichon_Orange_son_grade_3_tue_Marisa_et_celle_du_Pichon_Bleu_le_joueur()
        {
            var (fight, joueur, marisa, orange, bleu) = Duel();
            var g3 = EffectEngine.Resolver(fight, marisa, 30850, 3, orange, EffectEngine.AlLanzar, fight.RoundNumber, celdaApuntada: orange.CellId);
            var tue = Assert.Single(g3);
            Assert.Equal(EffectEngine.MataAlObjetivo, tue.Efecto.EffectId);
            Assert.Same(marisa, tue.Sobre);

            var perdu = EffectEngine.Resolver(fight, joueur, 30851, 3, bleu, EffectEngine.AlLanzar, fight.RoundNumber, celdaApuntada: bleu.CellId);
            Assert.Same(joueur, Assert.Single(perdu).Sobre);
        }

        [Fact]
        public void Les_Pichons_ne_visent_que_les_invocations_ennemies_jamais_Marisa()
        {
            var (_, joueur, marisa, orange, bleu) = Duel();
            string masqueBleu = SpellEffects.De(30854, 1).Single().TargetMask;
            string masqueOrange = SpellEffects.De(30853, 1).Single().TargetMask;
            Assert.Equal("J", masqueBleu);
            Assert.Equal("J", masqueOrange);
            Assert.True(EffectEngine.CumpleLaMascara(bleu, orange, masqueBleu));
            Assert.False(EffectEngine.CumpleLaMascara(bleu, marisa, masqueBleu));
            Assert.True(EffectEngine.CumpleLaMascara(orange, bleu, masqueOrange));
            Assert.False(EffectEngine.CumpleLaMascara(orange, joueur, masqueOrange));
        }

        [Fact]
        public void Le_Pichon_Bleu_ne_tape_que_controle()
        {
            var (fight, joueur, _, _, bleu) = Duel();
            Assert.Equal("HS=2130", SpellCriteria.Of(30854, 1));
            Assert.False(SpellCriteria.Allows(bleu, 30854, 1));

            // 30852 (Maîtrise de l'épreuve) pose le contrôle (2027) et l'état 2130 (950) sur les invocations du lanceur.
            var maitrise = EffectEngine.Resolver(fight, joueur, 30852, 1, joueur, EffectEngine.AlLanzar, fight.RoundNumber, celdaApuntada: joueur.CellId);
            Assert.Contains(maitrise, o => o.Sobre == bleu && o.Efecto.EffectId == 950 && o.Efecto.Value == 2130);
            Assert.Contains(maitrise, o => o.Sobre == bleu && o.Efecto.EffectId == FightHandler.PrendLeControle);

            bleu.Buffs.PonerEstado(2130);
            Assert.True(SpellCriteria.Allows(bleu, 30854, 1));
        }

        [Fact]
        public void Dans_le_duel_ni_arme_ni_sort_d_invocation_hors_condition()
        {
            Assert.True(EpreuveMaitriseInvocations.LancementRefuse(0, lanceurEstInvoque: false, conditionDEtatsTenue: true));
            Assert.False(EpreuveMaitriseInvocations.LancementRefuse(30851, false, true));
            Assert.False(EpreuveMaitriseInvocations.LancementRefuse(30852, false, true));
            Assert.True(EpreuveMaitriseInvocations.LancementRefuse(30854, lanceurEstInvoque: true, conditionDEtatsTenue: false));
            Assert.False(EpreuveMaitriseInvocations.LancementRefuse(30854, true, true));

            var barre = FightSpellLayout.PourLEpreuve(EpreuveMaitriseInvocations.Actuelles!.SortsDuCombat);
            Assert.DoesNotContain(barre.Bar, b => b.Spell == Astresang.Server.Network.FightProtocol.HechizoCuerpoACuerpo);
            Assert.Equal(new[] { 30851, 30852 }, barre.Bar.Select(b => b.Spell).OrderBy(s => s));
        }

        [Fact]
        public void Une_ligne_a_la_mort_ordinaire_garde_sa_duree()
        {
            // Seule la ligne « tout le combat » (63) attend la mort ; une ligne X d'une ronde reste d'une ronde.
            var uneRonde = new SpellEffect { EffectId = 792, Duration = 0, DuracionDelDisparo = 1, Triggers = "X" };
            Assert.Equal(8, EffectEngine.CaducidadDeLaFila(uneRonde, 7, deConducta: false));
            var toutLeCombat = new SpellEffect { EffectId = 1160, Duration = 0, DuracionDelDisparo = 63, Triggers = "X" };
            Assert.Equal(-1, EffectEngine.CaducidadDeLaFila(toutLeCombat, 7, deConducta: false));
            var autreDeclencheur = new SpellEffect { EffectId = 792, Duration = 0, DuracionDelDisparo = 63, Triggers = "TE" };
            Assert.Equal(8, EffectEngine.CaducidadDeLaFila(autreDeclencheur, 7, deConducta: false));
        }
    }
}
