using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Staff;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-233s : le déclencheur « CC », le porteur fait un coup critique (texte du client de 5952 Azul
    /// Turquesa et 11357 Pluma de Buhorado). Il part une fois par lancer critique, sort ou arme, joueur ou monstre,
    /// après le lancer. Le cas d'Armada l'Invincible (4274) : Gravelinas (6294) le rend Invulnérable (56) et arme
    /// sur ses ennemis « CC|CDCAC », qui lance 6294 grade 3 (952 sur 56, « A,F4274 »). Lit la vraie world.db.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class DeclencheurCritiqueTests : IDisposable
    {
        private const int Armada = 4274, Gravelinas = 6294, Invulnerable = 56;
        private const int Koulosse = 670, SortAvecCritique = 604;
        private const long CompteStaff = 701, PersoStaff = 9201;

        private readonly ServiceReglages _reglages;

        public DeclencheurCritiqueTests()
        {
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            ModeEssai.Vider();
            SortImpose.Vider();
            ModeEssai.StaffEssai = c => c == CompteStaff;
        }

        public void Dispose()
        {
            SortImpose.Vider();
            ModeEssai.Vider();
            ModeEssai.StaffEssai = null;
            ReglagesServeur.Remplacer(null);
        }

        private static Fighter Combattant(long id, int team, int cell, int monstre = 0) => new()
        {
            Id = id, Name = "F" + id, TeamId = team, CellId = cell, MaxHP = 100000, CurrentHP = 100000, Level = 200,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, MonsterId = monstre,
        };

        private static int CaseA(int depuis, int distance)
            => Enumerable.Range(0, 560).First(c => MapGeometry.Distance(depuis, c) == distance);

        private sealed class Saltos : IDisposable
        {
            private readonly FightInstance _fight;
            public List<(long Quien, string Cual)> Todos { get; } = new();
            public Saltos(FightInstance fight) { _fight = fight; FightEvents.Salta += Anotar; }
            private void Anotar(FightInstance fight, Fighter quien, string cual) { if (fight == _fight) Todos.Add((quien.Id, cual)); }
            public void Dispose() => FightEvents.Salta -= Anotar;
        }

        /// <summary>Le sort de comportement lancé au début du combat (LanzarLaConductaAsync) : ses lignes armées.</summary>
        private static Task Comportement(FightInstance fight, Fighter monstre, int sort)
        {
            monstre.Conducta = (sort, 1);
            return FightHandler.AplicarEfectosAsync(null, fight, monstre, sort, 1, monstre, EffectEngine.AlLanzar,
                                                    monstre.CellId, tirada: EffectEngine.EfectosSorteados(sort, 1, false),
                                                    conducta: true);
        }

        private static SpellEffect Golpe() => new() { EffectId = 99, EffectUid = 1, DiceNum = 30, TargetMask = "A", Triggers = "I" };

        [Fact]
        public void CC_est_le_declencheur_des_lignes_du_client()
        {
            Assert.Equal("CC", EffectEngine.AlGolpeCritico);
            var turquesa = SpellEffects.De(5952, 1).Single(e => e.EffectId == 792);
            Assert.Contains(EffectEngine.AlGolpeCritico, turquesa.Disparadores());
            var gravelinas = SpellEffects.De(Gravelinas, 1).Single(e => e.EffectId == 792 && e.TargetMask == "A");
            Assert.Contains(EffectEngine.AlGolpeCritico, gravelinas.Disparadores());
            Assert.Contains(EffectEngine.CausaDanoDeArma, gravelinas.Disparadores());
        }

        // ─── Le monstre : le lancer de l'IA (sort imposé) ──────────────────────

        private static (FightInstance Combat, Fighter Boss, Fighter Moi) UnCombatDeKoulosse()
        {
            var stats = DatabaseManager.GetMonsterGradeStats(Koulosse, 0);
            Assert.NotNull(stats);
            var boss = new Fighter
            {
                Id = -1, Name = "Koulosse", TeamId = 1, CellId = 301, IsMonster = true, MonsterId = Koulosse,
                Level = stats!.Level, MaxHP = stats.LifePoints, MaxAP = stats.ActionPoints, MaxMP = stats.MovementPoints,
                SpellIds = stats.SpellIds, SpellGrades = stats.SpellGrades,
            };
            boss.CurrentHP = boss.MaxHP; boss.CurrentAP = boss.MaxAP; boss.CurrentMP = boss.MaxMP;
            var moi = Combattant(PersoStaff, 0, 400);
            var combat = new FightInstance(233, 1);
            combat.AddOpponent(boss); combat.AddPlayer(moi);
            return (combat, boss, moi);
        }

        private async Task<List<(long Quien, string Cual)>> LeKoulosseLance(bool critique)
        {
            Assert.True(_reglages.Changer(ReglagesModeEssai.Ouvert, "true", "test").Ok);
            // Critique sûr : 10 % du sort + 100 du monstre ; jamais : critique des monstres coupé, aucun 287.
            Assert.True(_reglages.Changer(ReglagesCritiquesMonstres.Cle, critique ? "true" : "false", "test").Ok);
            var (combat, boss, _) = UnCombatDeKoulosse();
            if (critique) boss.CriticalBonus = 100;
            var dits = new List<string>();
            var c = new ContexteCommande(null!, ".fairelancer", $"{Koulosse} {SortAvecCritique} moi", CompteStaff, PersoStaff, "fr",
                                         t => { dits.Add(t); return Task.CompletedTask; });
            await ModuleSortImpose.LancerAsync(c, _ => combat);
            using var saltos = new Saltos(combat);
            await FightHandler.SortImposeAsync(null!, combat, boss, FightHandler.TacticsOf(boss, combat.RoundNumber), null);
            Assert.Equal(1, boss.LanzadosEsteTurno[SortAvecCritique]);
            return saltos.Todos;
        }

        [Fact]
        public async Task Le_lancer_critique_d_un_monstre_declenche_CC_sur_lui()
        {
            var saltos = await LeKoulosseLance(critique: true);
            Assert.Single(saltos, s => s == (-1L, EffectEngine.AlGolpeCritico));
        }

        [Fact]
        public async Task Le_lancer_normal_d_un_monstre_ne_declenche_pas_CC()
        {
            var saltos = await LeKoulosseLance(critique: false);
            Assert.DoesNotContain(saltos, s => s.Cual == EffectEngine.AlGolpeCritico);
        }

        // ─── Armada l'Invincible ────────────────────────────────────────────

        private static async Task<(FightInstance Fight, Fighter Armada, Fighter Joueur)> ArmadaInvulnerable(int distance)
        {
            var fight = new FightInstance(1, 1);
            var armada = Combattant(-1, 1, 300, Armada);
            var joueur = Combattant(10, 0, CaseA(300, distance));
            fight.AddOpponent(armada); fight.AddPlayer(joueur);
            await Comportement(fight, armada, Gravelinas);
            Assert.True(armada.Buffs.TieneEstado(Invulnerable), "Gravelinas ne pose pas l'Invulnérable");
            return (fight, armada, joueur);
        }

        [Fact]
        public async Task Un_coup_normal_laisse_Armada_invulnerable()
        {
            var (fight, armada, joueur) = await ArmadaInvulnerable(1);
            using var saltos = new Saltos(fight);
            await FightHandler.UnGolpeAsync(null, fight, joueur, 1, Golpe(), 2, armada, 30, 0, false);
            Assert.DoesNotContain(saltos.Todos, s => s.Cual == EffectEngine.AlGolpeCritico);
            Assert.True(armada.Buffs.TieneEstado(Invulnerable));
        }

        /// <summary>Le lancer critique comme CastAsync : son coup (critique, sans CC), puis le CC du lancer.</summary>
        private static async Task UnLancerCritique(FightInstance fight, Fighter joueur, Fighter armada)
        {
            await FightHandler.UnGolpeAsync(null, fight, joueur, 1, Golpe(), 2, armada, 30, 0, true);
            Assert.True(armada.Buffs.TieneEstado(Invulnerable), "le coup lui-même ne lève rien");
            await FightHandler.DispararElCriticoAsync(null, fight, joueur, armada);
        }

        [Fact]
        public async Task Un_critique_du_joueur_au_contact_leve_l_invulnerable_d_Armada()
        {
            var (fight, armada, joueur) = await ArmadaInvulnerable(1);
            using var saltos = new Saltos(fight);
            await UnLancerCritique(fight, joueur, armada);
            Assert.Contains((joueur.Id, EffectEngine.AlGolpeCritico), saltos.Todos);
            Assert.False(armada.Buffs.TieneEstado(Invulnerable), "le critique ne lève pas l'Invulnérable 56");
        }

        [Fact]
        public async Task Un_critique_de_loin_part_mais_la_croix_de_6294_grade_3_n_atteint_pas_Armada()
        {
            // 6294 grade 3 : le 952 est en croix de 1 (forme 88) autour du porteur, Armada doit être au contact.
            var (fight, armada, joueur) = await ArmadaInvulnerable(4);
            using var saltos = new Saltos(fight);
            await UnLancerCritique(fight, joueur, armada);
            Assert.Contains((joueur.Id, EffectEngine.AlGolpeCritico), saltos.Todos);
            Assert.True(armada.Buffs.TieneEstado(Invulnerable));
        }
    }
}
