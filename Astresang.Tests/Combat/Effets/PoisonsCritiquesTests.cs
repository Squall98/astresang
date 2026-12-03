using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-115 : un sort lancé en coup critique arme les lignes de la liste CRITIQUE, qui ont
    /// leurs propres identifiants (Arsenic 12907 grade 3 : poison 208229 en normal, 208230 en
    /// critique). Tout ce qui retrouve les lignes armées d'un accroche doit lire cette liste-là :
    /// le désenvoûtement (le bot l'a vu : le poison critique tiquait encore après « DIS »), la liste
    /// des déclencheurs qu'un combattant attend, les lignes qui partent à un déclencheur.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class PoisonsCritiquesTests
    {
        private const int Arsenico = 12907;
        private const int Grado = 3;
        private const int VenenoNormal = 208229;
        private const int VenenoCritico = 208230;

        private static Fighter Fighter(long id, int team, int cell, int initiative) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 5000, CurrentHP = 5000, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, Initiative = initiative,
        };

        private static (FightInstance Fight, Fighter Me, Fighter Target) Fight()
        {
            var fight = new FightInstance(1, 1);
            var me = Fighter(10, 0, 301, 1000);
            var target = Fighter(-1, 1, 300, 1);
            fight.AddPlayer(me);
            fight.AddOpponent(target);
            fight.StartFight();
            if (fight.CurrentFighter != me) fight.NextTurn();
            Assert.Same(me, fight.CurrentFighter);
            return (fight, me, target);
        }

        private static void Cast(FightInstance fight, Fighter me, Fighter target, bool critico)
        {
            var outcomes = EffectEngine.Resolver(fight, me, Arsenico, Grado, target, EffectEngine.AlLanzar,
                                                 fight.RoundNumber, celdaApuntada: target.CellId, critico: critico);
            FightHandler.EngancharLoPendiente(outcomes, Arsenico, Grado, me.Id, fight.RoundNumber, critico: critico);
        }

        private static Task Fire(FightInstance fight, Fighter bearer, string trigger)
            => (Task)typeof(FightHandler)
                .GetMethod("EngancheAsync", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { (NetworkStream)null, fight, bearer, trigger });

        private static List<string> DisparadoresQueEspera(Fighter quien)
            => ((IEnumerable<string>)typeof(FightHandler)
                .GetMethod("DisparadoresQueEspera", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { quien })).ToList();

        private static void Dispel(FightInstance fight, Fighter me, Fighter target)
        {
            var dispel = new SpellEffect { EffectId = EffectEngine.Desembrujar, EffectUid = 7, TargetMask = "A", Triggers = "I" };
            EffectEngine.ResolveEffects(fight, me, 1, 1, target, EffectEngine.AlLanzar, fight.RoundNumber, new[] { dispel },
                                        aimedCell: target.CellId);
        }

        private static Buffs.ActiveSpell Enganche(Fighter target)
            => Assert.Single(target.Buffs.ActiveSpells, e => e.Filas != null && e.Hechizo == Arsenico);

        [Fact]
        public void Les_deux_listes_ont_bien_leur_propre_ligne_de_poison()
        {
            Assert.Contains(SpellEffects.De(Arsenico, Grado), f => f.EffectUid == VenenoNormal && f.Dispellable == 1);
            Assert.Contains(SpellEffects.Criticos(Arsenico, Grado), f => f.EffectUid == VenenoCritico && f.Dispellable == 1);
            Assert.DoesNotContain(SpellEffects.De(Arsenico, Grado), f => f.EffectUid == VenenoCritico);
        }

        [Fact]
        public void Un_lancer_critique_arme_la_ligne_critique()
        {
            var (fight, me, target) = Fight();
            Cast(fight, me, target, critico: true);

            var enganche = Enganche(target);
            Assert.True(enganche.Critico);
            Assert.Contains(VenenoCritico, enganche.Filas);
            Assert.DoesNotContain(VenenoNormal, enganche.Filas);
        }

        [Fact]
        public async Task Un_desenvoutement_retire_le_poison_pose_en_critique()
        {
            var (fight, me, target) = Fight();
            Cast(fight, me, target, critico: true);
            Enganche(target);

            Dispel(fight, me, target);

            Assert.DoesNotContain(target.Buffs.ActiveSpells, e => e.Filas != null && e.Hechizo == Arsenico);
            await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
            Assert.Equal(5000, target.CurrentHP);
        }

        [Fact]
        public void Le_retrait_des_poisons_compte_le_poison_critique()
        {
            var (fight, me, target) = Fight();
            Cast(fight, me, target, critico: true);

            Assert.Equal(1, EffectEngine.QuitarLosVenenos(target));
            Assert.Equal(0, EffectEngine.QuitarLosVenenos(target));
        }

        [Fact]
        public async Task Le_desenvoutement_retire_toujours_le_poison_normal()
        {
            var (fight, me, target) = Fight();
            Cast(fight, me, target, critico: false);
            Assert.False(Enganche(target).Critico);

            Dispel(fight, me, target);

            Assert.DoesNotContain(target.Buffs.ActiveSpells, e => e.Filas != null && e.Hechizo == Arsenico);
            await Fire(fight, target, EffectEngine.AlEmpezarElTurno);
            Assert.Equal(5000, target.CurrentHP);
        }

        [Fact]
        public async Task Sans_desenvoutement_le_poison_critique_tique_au_debut_du_tour()
        {
            var (fight, me, target) = Fight();
            Cast(fight, me, target, critico: true);

            await Fire(fight, target, EffectEngine.AlEmpezarElTurno);

            Assert.True(target.CurrentHP < 5000);
        }

        // ─── La famille : ce qui retrouve les lignes armées par leur identifiant ─────────────────

        [Fact]
        public void Les_lignes_d_un_accroche_critique_sont_lues_dans_la_liste_critique()
        {
            var (fight, me, target) = Fight();
            Cast(fight, me, target, critico: true);

            var filas = EffectEngine.FilasDelEnganche(Enganche(target));

            Assert.Contains(filas, f => f.EffectUid == VenenoCritico);
            Assert.DoesNotContain(filas, f => f.EffectUid == VenenoNormal);
        }

        [Fact]
        public void Les_lignes_d_un_accroche_normal_restent_la_liste_normale()
        {
            var (fight, me, target) = Fight();
            Cast(fight, me, target, critico: false);

            var filas = EffectEngine.FilasDelEnganche(Enganche(target));

            Assert.Contains(filas, f => f.EffectUid == VenenoNormal);
            Assert.DoesNotContain(filas, f => f.EffectUid == VenenoCritico);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Le_porteur_attend_le_debut_de_tour_du_poison_critique_comme_du_normal(bool critico)
        {
            var (fight, me, target) = Fight();
            Cast(fight, me, target, critico);

            Assert.Contains(EffectEngine.AlEmpezarElTurno, DisparadoresQueEspera(target));
        }

        [Fact]
        public void La_duree_d_un_accroche_critique_se_lit_sur_ses_lignes_critiques()
        {
            // Arsenic dure autant en critique qu'en normal : la durée lue sur la liste critique est
            // la même, et le paramètre ne change rien pour un sort sans liste critique.
            Assert.Equal(EffectEngine.CaducidadDelEnganche(Arsenico, Grado, 1),
                         EffectEngine.CaducidadDelEnganche(Arsenico, Grado, 1, critico: true));
            Assert.Equal(EffectEngine.CaducidadDelEnganche(0, 1, 1),
                         EffectEngine.CaducidadDelEnganche(0, 1, 1, critico: true));
        }
    }
}
