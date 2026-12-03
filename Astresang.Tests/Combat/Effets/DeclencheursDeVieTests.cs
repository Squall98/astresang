using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-308 : les déclencheurs de vie « VE » (le porteur perd de la vie), « VA » (il en gagne) et « V »
    /// (sa vie change), jamais codés : 24 lignes de world.db les attendaient. Le cas du banc des monstres : les
    /// Zarbivores (8042 à 8047) restent « Apathiques » (état 6261, sort 31049) tant que « Alertado » (31304, armé
    /// sur eux en « VE|X » par leur comportement 31042) ne part pas ; or 6261 leur interdit tous leurs sorts
    /// (HS!6261). Lit la vraie world.db.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class DeclencheursDeVieTests : IDisposable
    {
        private const int Zarbivore = 8042, Comportement = 31042, Apathique = 6261, Alerte = 6312;

        public DeclencheursDeVieTests()
        {
            ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));
        }

        public void Dispose() => ReglagesServeur.Remplacer(null);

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

        private static SpellEffect Golpe() => new() { EffectId = 99, EffectUid = 1, DiceNum = 30, TargetMask = "A", Triggers = "I" };

        private static async Task<(FightInstance Fight, Fighter Zarbi, Fighter Joueur)> ZarbivoreApathique()
        {
            var fight = new FightInstance(1, 1);
            var zarbi = Combattant(-1, 1, 300, Zarbivore);
            var joueur = Combattant(10, 0, CaseA(300, 1));
            fight.AddOpponent(zarbi); fight.AddPlayer(joueur);
            zarbi.Conducta = (Comportement, 1);
            await FightHandler.AplicarEfectosAsync(null, fight, zarbi, Comportement, 1, zarbi, EffectEngine.AlLanzar,
                                                   zarbi.CellId, tirada: EffectEngine.EfectosSorteados(Comportement, 1, false),
                                                   conducta: true);
            Assert.True(zarbi.Buffs.TieneEstado(Apathique), "le comportement 31042 ne pose pas l'Apathique 6261");
            return (fight, zarbi, joueur);
        }

        [Fact]
        public void Les_codes_sont_ceux_des_lignes_du_jeu()
        {
            Assert.Equal("VE", EffectEngine.AlPerderVida);
            Assert.Equal("VA", EffectEngine.AlGanarVida);
            Assert.Equal("V", EffectEngine.AlCambiarLaVida);
            var alerte = SpellEffects.De(Comportement, 1).Single(e => e.EffectId == 792 && e.DiceNum == 31304);
            Assert.Contains(EffectEngine.AlPerderVida, alerte.Disparadores());
        }

        [Fact]
        public async Task Un_coup_qui_enleve_de_la_vie_declenche_VE_et_V_une_fois()
        {
            var (fight, zarbi, joueur) = await ZarbivoreApathique();
            using var saltos = new Saltos(fight);
            await FightHandler.UnGolpeAsync(null, fight, joueur, 1, Golpe(), 2, zarbi, 30, 0, false);
            Assert.True(zarbi.CurrentHP < zarbi.MaxHP);
            Assert.Single(saltos.Todos, s => s == (zarbi.Id, EffectEngine.AlPerderVida));
            Assert.Single(saltos.Todos, s => s == (zarbi.Id, EffectEngine.AlCambiarLaVida));
        }

        [Fact]
        public async Task Frappe_le_Zarbivore_est_alerte_et_n_est_plus_apathique()
        {
            var (fight, zarbi, joueur) = await ZarbivoreApathique();
            await FightHandler.UnGolpeAsync(null, fight, joueur, 1, Golpe(), 2, zarbi, 30, 0, false);
            Assert.True(zarbi.Buffs.TieneEstado(Alerte), "Alertado (31304) ne pose pas 6312");
            Assert.False(zarbi.Buffs.TieneEstado(Apathique), "Alertado ne retire pas l'Apathique (406 sur 31049)");
            Assert.True(SpellCriteria.Allows(zarbi, 30999, 1), "ses sorts (HS!6261) restent interdits");
        }
    }
}
