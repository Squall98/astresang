using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-233v : les lignes de la zone Combat qui n'étaient pas encore prouvées (poisons, Gloutage),
    /// verrouillées sur les lignes du catalogue, sans bot.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class CombatRestesTests
    {
        private const int Picadura = 325;           // monstre : un poison 4 sous TB, trois fois
        private const int VenenoInsidioso = 4828;   // Maza : 98 A sous TB, effectTriggerDuration 63
        private const int Epidemia = 12943;         // Sram : 98 A sous TE sur la cible, et 98 A en anneau C2,1 autour
        private const int EpidemiaPropagada = 12956; // le poison qu'Épidémie pose, puis propage
        private const int Glotoneria = 1164;        // Gloutoblop : 141 a,A,f1184…f1181 (pas un Blop)
        private const int Vertebra = 13800;         // Ouginak : son poison vit dans 14730 (dispellable 2)
        private const int VertebraHijo = 14730;
        private const int Arsenico = 12907;         // Sram : poison dispellable 1
        private const int Centre = 300;

        private static Fighter Combattant(long id, int team, int cell, int initiative, int monstre = 0) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 5000, CurrentHP = 5000, Level = 100, MonsterId = monstre,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, Initiative = initiative,
        };

        private static int CaseA(int distance, int saut = 0)
            => Enumerable.Range(0, 560).Where(c => MapGeometry.Distance(Centre, c) == distance).Skip(saut).First();

        private static void Cast(FightInstance fight, Fighter caster, int spell, int grade, Fighter target)
        {
            var outcomes = EffectEngine.Resolver(fight, caster, spell, grade, target, EffectEngine.AlLanzar,
                                                 fight.RoundNumber, celdaApuntada: target.CellId);
            FightHandler.EngancharLoPendiente(outcomes, spell, grade, caster.Id, fight.RoundNumber);
        }

        private static void NextTurn(FightInstance fight)
        {
            var quien = fight.NextTurn();
            var leToca = typeof(FightHandler).GetMethod("LeTocaCaer", BindingFlags.NonPublic | BindingFlags.Static);
            foreach (var f in fight.Todos)
            {
                f.Buffs.Barrer(fight.RoundNumber, b => (bool)leToca.Invoke(null, new object[] { fight, quien, b }));
            }
        }

        private static Task Fire(FightInstance fight, Fighter bearer, string trigger)
            => (Task)typeof(FightHandler)
                .GetMethod("EngancheAsync", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { (NetworkStream)null, fight, bearer, trigger });

        private static void Dispel(FightInstance fight, Fighter me, Fighter target)
        {
            var dispel = new SpellEffect { EffectId = EffectEngine.Desembrujar, EffectUid = 7, TargetMask = "A", Triggers = "I" };
            EffectEngine.ResolveEffects(fight, me, 1, 1, target, EffectEngine.AlLanzar, fight.RoundNumber, new[] { dispel },
                                        aimedCell: target.CellId);
        }

        /// <summary>Un joueur qui joue AVANT le monstre ; on s'arrête au tour du monstre (le joueur a déjà joué).</summary>
        private static (FightInstance Fight, Fighter Joueur, Fighter Monstre) JoueurAvantLeMonstre()
        {
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, 301, 1000);
            var monstre = Combattant(-1, 1, 300, 1);
            fight.AddPlayer(joueur);
            fight.AddOpponent(monstre);
            fight.StartFight();
            Assert.Same(joueur, fight.CurrentFighter);
            NextTurn(fight);
            Assert.Same(monstre, fight.CurrentFighter);
            return (fight, joueur, monstre);
        }

        // ─── Un poison de monstre sur une cible qui joue avant lui ───────────────────

        [Fact]
        public async Task Un_poison_de_monstre_atteint_une_cible_qui_joue_avant_lui_trois_fois()
        {
            var (fight, joueur, monstre) = JoueurAvantLeMonstre();
            Cast(fight, monstre, Picadura, 1, joueur);
            Assert.Contains(joueur.Buffs.ActiveSpells, e => e.Hechizo == Picadura && e.Filas != null);

            var tirs = new List<bool>();
            for (int ronde = 0; ronde < 5; ronde++)
            {
                NextTurn(fight);                             // ronde suivante : le joueur
                Assert.Same(joueur, fight.CurrentFighter);
                int avant = joueur.CurrentHP;
                await Fire(fight, joueur, EffectEngine.AlEmpezarElTurno);
                tirs.Add(joueur.CurrentHP < avant);
                NextTurn(fight);                             // puis le monstre
            }

            Assert.Equal(new[] { true, true, true, false, false }, tirs);
        }

        // ─── La ligne « 63 » : jusqu'à la fin du combat ──────────────────────────────

        [Fact]
        public void La_ligne_63_de_Veneno_Insidioso_est_une_duree_sans_fin()
        {
            var poison = Assert.Single(SpellEffects.De(VenenoInsidioso, 1), e => e.EffectId == 98);
            Assert.Equal(SpellEffect.DisparoSinFin, poison.DuracionDelDisparo);
            Assert.Equal(-1, EffectEngine.CaducidadDeLaFila(poison, 1, deConducta: false));
        }

        [Fact]
        public async Task La_ligne_63_part_a_chaque_tour_de_la_cible_jusqu_a_la_fin_du_combat()
        {
            var (fight, joueur, monstre) = JoueurAvantLeMonstre();
            joueur.MaxHP = joueur.CurrentHP = 100000;
            Cast(fight, monstre, VenenoInsidioso, 1, joueur);

            var tirs = new List<bool>();
            for (int ronde = 0; ronde < 10; ronde++)
            {
                NextTurn(fight);
                int avant = joueur.CurrentHP;
                await Fire(fight, joueur, EffectEngine.AlEmpezarElTurno);
                tirs.Add(joueur.CurrentHP < avant);
                NextTurn(fight);
            }

            Assert.All(tirs, Assert.True);
        }

        // ─── Épidémie : le poison passe aux ennemis autour de la cible ───────────────

        [Fact]
        public async Task Epidemie_propage_son_poison_aux_ennemis_autour_de_la_cible_a_la_fin_de_son_tour()
        {
            var fight = new FightInstance(1, 1);
            var sram = Combattant(10, 0, CaseA(4), 1000);
            var allie = Combattant(11, 0, CaseA(1, 1), 900);
            var cible = Combattant(-1, 1, Centre, 1);
            var voisin = Combattant(-2, 1, CaseA(1, 0), 1);
            var aDeux = Combattant(-3, 1, CaseA(2, 0), 1);
            var loin = Combattant(-4, 1, CaseA(6, 0), 1);
            fight.AddPlayer(sram);
            fight.AddPlayer(allie);
            foreach (var m in new[] { cible, voisin, aDeux, loin }) fight.AddOpponent(m);
            fight.StartFight();
            while (fight.CurrentFighter != sram) fight.NextTurn();

            Cast(fight, sram, Epidemia, 1, cible);
            Assert.Equal(5000, cible.CurrentHP);   // rien au lancer
            Assert.DoesNotContain(voisin.Buffs.ActiveSpells, e => e.Hechizo == EpidemiaPropagada);

            // Fin du tour de la cible : son poison part, et 12956 grade 3 le pose (12956 grade 1, H,I,M,D en C2,1)
            // sur les ennemis du Sram à une ou deux cases d'elle.
            await Fire(fight, cible, EffectEngine.AlAcabarElTurno);

            Assert.True(cible.CurrentHP < 5000, "la cible");
            foreach (var touche in new[] { voisin, aDeux })
            {
                Assert.Contains(touche.Buffs.ActiveSpells, e => e.Hechizo == EpidemiaPropagada && e.Filas != null && e.Lanzador == sram.Id);
                Assert.Equal(5000, touche.CurrentHP);            // le poison attend SA fin de tour
            }
            foreach (var epargne in new[] { loin, allie, sram })
                Assert.DoesNotContain(epargne.Buffs.ActiveSpells, e => e.Hechizo == EpidemiaPropagada);

            await Fire(fight, voisin, EffectEngine.AlAcabarElTurno);
            Assert.InRange(5000 - voisin.CurrentHP, 32, 36);
            Assert.Equal(5000, loin.CurrentHP);
            Assert.Equal(5000, allie.CurrentHP);
        }

        // ─── Gloutage : tue d'un coup ce qui n'est pas un Blop ───────────────────────

        [Fact]
        public async Task Gloutage_tue_d_un_coup_un_joueur_et_epargne_un_Blop()
        {
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, Centre, 1);
            var glouto = Combattant(-1, 1, CaseA(1, 0), 1000, monstre: 1182);
            var blop = Combattant(-2, 1, CaseA(3, 0), 1, monstre: 1184);
            fight.AddPlayer(joueur);
            fight.AddOpponent(glouto);
            fight.AddOpponent(blop);
            fight.StartFight();

            await FightHandler.AplicarEfectosAsync(null, fight, glouto, Glotoneria, 1, joueur, EffectEngine.AlLanzar, joueur.CellId);
            Assert.False(joueur.IsAlive);

            await FightHandler.AplicarEfectosAsync(null, fight, glouto, Glotoneria, 1, blop, EffectEngine.AlLanzar, blop.CellId);
            Assert.True(blop.IsAlive);
        }

        // ─── Le désenvoûtement : Arsenic part, Vertèbre de rang 2 (dispellable 2) reste ─────

        /// <summary>
        /// Vertèbre 13800 lance 14730 grade 1 (dispellable 1) sur une cible sans l'état 516, et 14730
        /// grade 2 (dispellable 2) sur une cible qui le porte. Un désenvoûtement retire Arsenic et le
        /// grade 1 ; le grade 2 reste.
        /// </summary>
        [Theory]
        [InlineData(true, true)]
        [InlineData(false, false)]
        public void Un_desenvoutement_retire_Arsenic_et_laisse_le_poison_de_Vertebre_dispellable_2(bool etat516, bool reste)
        {
            var fight = new FightInstance(1, 1);
            var me = Combattant(10, 0, 301, 1000);
            var target = Combattant(-1, 1, 300, 1);
            fight.AddPlayer(me);
            fight.AddOpponent(target);
            fight.StartFight();
            while (fight.CurrentFighter != me) fight.NextTurn();
            if (etat516) target.Buffs.PonerEstado(516);

            Cast(fight, me, Arsenico, 3, target);
            Cast(fight, me, Vertebra, 1, target);
            Assert.Contains(target.Buffs.ActiveSpells, e => e.Filas != null && e.Hechizo == Arsenico);
            Assert.Contains(target.Buffs.ActiveSpells, e => e.Filas != null && e.Hechizo == VertebraHijo && e.Grado == (etat516 ? 2 : 1));

            Dispel(fight, me, target);

            Assert.DoesNotContain(target.Buffs.ActiveSpells, e => e.Filas != null && e.Hechizo == Arsenico);
            Assert.Equal(reste, target.Buffs.ActiveSpells.Any(e => e.Filas != null && e.Hechizo == VertebraHijo));
        }
    }
}
