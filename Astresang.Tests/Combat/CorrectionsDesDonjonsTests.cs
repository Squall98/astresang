using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-120, les trois premières corrections du tri des donjons (D1b-126) : la fin d'un combat où il ne
    /// reste que des invocations, ce qu'un monstre pose en mourant, l'échéance au tour de son lanceur.
    /// Les sorts sont ceux du catalogue.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class CorrectionsDesDonjonsTests
    {
        private const int Eclat = 5667, PretresseDuKao = 5666, Escorte = 5668, PassifDeLEclat = 11993, PassifDeLaPretresse = 12311;
        private const int PremierEclat = 1094, DeuxiemeEclat = 1095, TroisiemeEclat = 1096, Invulnerable = 56;
        private const int Levitrof = 3655, MarqueDuLevitrof = 4521;
        private const int Terristocrate = 3747, BombeIllicale = 3745, PassifDeLaBombe = 4773;
        private const int SortQuiTue = 990110;
        private const int Centre = 300;

        private static Fighter Combattant(long id, int team, int cell, int monstre = 0, bool joue = true) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 5000, CurrentHP = 5000, Level = 200, MonsterId = monstre,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, JuegaTurno = joue,
        };

        private static int CaseA(int distance, int saut = 0)
            => Enumerable.Range(0, 560).Where(c => MapGeometry.Distance(Centre, c) == distance).Skip(saut).First();

        private static Task Prive(string nom, params object?[] arguments)
            => (Task)typeof(FightHandler).GetMethod(nom, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, arguments)!;

        private static Task Lancer(FightInstance fight, Fighter lanceur, int sort, Fighter cible)
            => Prive("LanzarPorOrdenAsync", null, fight, lanceur, sort, 1, cible, cible.CellId, EffectEngine.AlLanzar,
                     SpellEffects.De(sort, 1), false, -1, false, false);

        private static Task Tuer(FightInstance fight, Fighter tueur, Fighter cible)
            => FightHandler.AplicarEfectosAsync(null, fight, tueur, SortQuiTue, 1, cible, EffectEngine.AlLanzar, cible.CellId,
                tirada: new[]
                {
                    new SpellEffect
                    {
                        EffectId = EffectEngine.MataAlObjetivo, EffectUid = 990110, TargetMask = "a,A", Triggers = "I",
                        Forma = 'P', Tamano = 1,
                    },
                });

        private static void ALaRondeSuivante(FightInstance fight)
            => typeof(FightInstance).GetProperty(nameof(FightInstance.RoundNumber))!.SetValue(fight, fight.RoundNumber + 1);

        private static Task DebutDuTourDe(FightInstance fight, Fighter qui)
        {
            int place = fight.TurnOrder.IndexOf(qui);
            Assert.True(place >= 0, "il ne joue pas");
            typeof(FightInstance).GetProperty(nameof(FightInstance.CurrentTurnIndex))!.SetValue(fight, place);
            return Prive("ApplyDuePendingAsync", null, fight);
        }

        private static (FightInstance Fight, Fighter Joueur, Fighter Boss) Combat()
        {
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, Centre);
            var boss = Combattant(-1, 1, CaseA(4));
            fight.AddPlayer(joueur);
            fight.AddOpponent(boss);
            return (fight, joueur, boss);
        }

        private static Fighter Invoque(FightInstance fight, Fighter par, long id, int saut, bool joue = true, int monstre = 0)
        {
            var invocation = Combattant(id, par.TeamId, CaseA(6, saut), monstre, joue);
            invocation.IsMonster = true;
            fight.Invocar(invocation, par);
            return invocation;
        }

        // ─── 1 · il ne reste que des invocations ─────────────────────────────────

        [Fact]
        public void Tant_que_l_ecran_de_fin_attend_l_ordre_des_tours_continue()
        {
            var (fight, _, boss) = Combat();
            var reste = Invoque(fight, boss, -2, 0);
            boss.CurrentHP = 0;

            fight.CheckFightEnd();

            Assert.True(fight.SigueVivo(FightInstance.Rojos));
            Assert.NotEqual(FightState.Ended, fight.State);
            reste.CurrentHP = 0;
            fight.CheckFightEnd();
            Assert.Equal(FightState.Ended, fight.State);
        }

        [Fact]
        public async Task La_mort_du_boss_fait_tomber_les_invocations_de_ses_invocations()
        {
            var (fight, joueur, boss) = Combat();
            var premiere = Invoque(fight, boss, -2, 0);
            var seconde = Invoque(fight, premiere, -3, 1);
            var troisieme = Invoque(fight, seconde, -4, 2, joue: false);

            await Tuer(fight, joueur, boss);

            Assert.False(boss.IsAlive);
            Assert.All(new[] { premiere, seconde, troisieme }, f => Assert.False(f.IsAlive));
            Assert.False(fight.SigueVivo(FightInstance.Rojos));
        }

        [Fact]
        public async Task La_mort_d_une_invocation_fait_tomber_les_siennes()
        {
            var (fight, joueur, boss) = Combat();
            var premiere = Invoque(fight, boss, -2, 0);
            var seconde = Invoque(fight, premiere, -3, 1);
            var voisine = Invoque(fight, boss, -4, 2);

            await Tuer(fight, joueur, premiere);

            Assert.False(seconde.IsAlive);
            Assert.True(boss.IsAlive && voisine.IsAlive);
        }

        [Fact]
        public async Task Une_invocation_dont_l_invocateur_est_deja_mort_tombe_avec_le_boss()
        {
            var (fight, joueur, boss) = Combat();
            var partie = Invoque(fight, boss, -2, 0);
            partie.CurrentHP = 0;
            var remplacante = Invoque(fight, partie, -3, 1);     // née après la chute (405)

            await Tuer(fight, joueur, boss);

            Assert.False(remplacante.IsAlive);
        }

        [Fact]
        public async Task Une_invocation_controlee_par_un_joueur_tombe_avec_son_invocateur_d_avant()
        {
            var (fight, joueur, boss) = Combat();
            var bras = Invoque(fight, boss, -2, 0);
            bras.Buffs.Poner(new Buff
            {
                EffectId = FightHandler.PrendLeControle, Quien = joueur.Id, EmpiezaEnRonda = 1, CaducaEnRonda = -1,
            }, fight.SiguienteEmbrujo);
            Assert.Same(joueur, FightHandler.DonnerLeControle(fight, bras, _ => true));

            await Tuer(fight, joueur, boss);

            Assert.False(bras.IsAlive);
        }

        [Fact]
        public async Task Ce_qu_une_invocation_invoque_en_mourant_prend_sa_place()
        {
            var (fight, _, boss) = Combat();
            var mourante = Invoque(fight, boss, -2, 0);
            await Prive("AlMorirAsync", null, fight, mourante, null);
            var releve = Invoque(fight, mourante, -3, 1);        // ce que son déclencheur X invoque
            mourante.CurrentHP = 0;

            await Prive("CaenSusInvocadosAsync", null, fight, mourante);

            Assert.True(releve.IsAlive);
            Assert.True(releve.JuegaTurno);
            fight.RebuildTurnOrderKeepingCurrent();
            Assert.Contains(releve, fight.TurnOrder);
        }

        // ─── 2 · ce qu'un monstre pose en mourant ────────────────────────────────

        [Fact]
        public async Task Trois_Eclats_tues_liberent_la_Pretresse_du_Kao()
        {
            var (fight, joueur, pretresse) = Combat();
            pretresse.MonsterId = PretresseDuKao;
            var escorte = Combattant(-5, 1, CaseA(5), Escorte);
            fight.AddOpponent(escorte);
            var eclats = Enumerable.Range(0, 3).Select(i => Invoque(fight, pretresse, -10 - i, i, joue: false, monstre: Eclat)).ToList();
            await Lancer(fight, pretresse, PassifDeLaPretresse, pretresse);
            foreach (var eclat in eclats) await Lancer(fight, eclat, PassifDeLEclat, eclat);
            Assert.True(pretresse.Buffs.TieneEstado(Invulnerable) && escorte.Buffs.TieneEstado(Invulnerable));

            await Tuer(fight, joueur, eclats[0]);
            Assert.True(pretresse.Buffs.TieneEstado(PremierEclat), "le compteur du premier Éclat est parti avec lui");
            await Tuer(fight, joueur, eclats[1]);
            Assert.True(pretresse.Buffs.TieneEstado(DeuxiemeEclat), "le compteur du deuxième Éclat est parti avec lui");
            await Tuer(fight, joueur, eclats[2]);

            Assert.True(pretresse.Buffs.TieneEstado(TroisiemeEclat));
            Assert.False(pretresse.Buffs.TieneEstado(Invulnerable));
            Assert.False(escorte.Buffs.TieneEstado(Invulnerable));     // ce pour quoi la règle existe
        }

        // ─── 3 · l'échéance au tour de son lanceur ───────────────────────────────

        [Fact]
        public async Task La_marque_du_Levitrof_attend_le_tour_du_Levitrof()
        {
            var (fight, joueur, levitrof) = Combat();
            levitrof.MonsterId = Levitrof;
            await Lancer(fight, levitrof, MarqueDuLevitrof, joueur);
            Assert.Contains(joueur.Buffs.Puestos, b => b.Pendiente);
            ALaRondeSuivante(fight);

            await DebutDuTourDe(fight, joueur);
            Assert.True(joueur.IsAlive, "il n'a pas eu son tour");
            await DebutDuTourDe(fight, levitrof);

            Assert.False(joueur.IsAlive);
        }

        [Fact]
        public async Task La_Bombe_Illicale_attend_le_tour_du_Terristocrate()
        {
            var (fight, joueur, maitre) = Combat();
            maitre.MonsterId = Terristocrate;
            var bombe = Invoque(fight, maitre, -2, 0, joue: false, monstre: BombeIllicale);
            bombe.CellId = CaseA(1);
            await Lancer(fight, bombe, PassifDeLaBombe, bombe);
            ALaRondeSuivante(fight);

            await DebutDuTourDe(fight, joueur);
            Assert.True(bombe.IsAlive && joueur.IsAlive, "il n'a pas pu s'écarter");
            await DebutDuTourDe(fight, maitre);

            Assert.False(bombe.IsAlive);
            Assert.False(joueur.IsAlive);
        }

        [Fact]
        public async Task L_echeance_d_un_lanceur_mort_tombe_au_tour_suivant()
        {
            var (fight, joueur, levitrof) = Combat();
            fight.AddOpponent(Combattant(-3, 1, CaseA(5)));
            levitrof.MonsterId = Levitrof;
            await Lancer(fight, levitrof, MarqueDuLevitrof, joueur);
            levitrof.CurrentHP = 0;
            ALaRondeSuivante(fight);

            await DebutDuTourDe(fight, joueur);

            Assert.False(joueur.IsAlive);
        }

        [Theory]
        [InlineData(true)]      // l'invocateur qui ne joue pas est vivant : au tour du sien
        [InlineData(false)]     // il est mort : au tour de n'importe qui
        public void Un_lanceur_qui_ne_joue_pas_rend_la_main_au_premier_qui_joue(bool invocateurVivant)
        {
            var (fight, joueur, boss) = Combat();
            var totem = Invoque(fight, boss, -2, 0, joue: false);
            var petit = Invoque(fight, totem, -3, 1, joue: false);
            if (!invocateurVivant) totem.CurrentHP = 0;
            var tombe = typeof(FightHandler).GetMethod("LeTocaCaer", BindingFlags.NonPublic | BindingFlags.Static)!;
            bool Au(Fighter qui) => (bool)tombe.Invoke(null, new object[] { fight, qui, new Buff { Quien = petit.Id } })!;

            Assert.True(Au(boss), "sa ligne ne tombe au tour de personne");
            Assert.Equal(!invocateurVivant, Au(joueur));
        }
    }
}
