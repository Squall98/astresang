using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Combat;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>Étape D1b-120, lot J03, 2e partie : zone déplacée, double qui explose, vie perdue sans coup, capture d'âme.</summary>
    [Collection("Réglages du serveur")]
    public class LotJ03Tests
    {
        private const int BondMalefique = 21565, HellMina = 107;
        private const int CaptureDAmesSort = 413, EtatPierre = 2768, EtatChercheur = 2;
        private const int PetitePierre = 9686, PassifPetitePierre = 21714;
        private const int BouftouRoyal = 147, AmeDuBouftouRoyal = 33684;
        private const long SalleDuBouftouRoyal = 121374211;

        private static Fighter Combattant(long id, int team, int cell, int monstre = 0, int hp = 5000) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = hp, CurrentHP = hp, Level = 100, MonsterId = monstre,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1,
        };

        private static int CaseA(int depuis, int distance)
            => Enumerable.Range(0, 560).First(c => MapGeometry.Distance(depuis, c) == distance);

        private static Task ParOrdre(FightInstance fight, Fighter lanceur, int sort, int grade, Fighter cible, int cellule)
        {
            var methode = typeof(FightHandler).GetMethod("LanzarPorOrdenAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            return (Task)methode.Invoke(null, new object[]
            {
                null!, fight, lanceur, sort, grade, cible, cellule, EffectEngine.AlLanzar,
                SpellEffects.De(sort, grade), false, -1, false, false,
            })!;
        }

        // ─── G018 : les cibles d'une zone déplacées ──────────────────────────────

        [Fact]
        public async Task Les_cibles_poussees_hors_de_la_zone_prennent_quand_meme_le_coup()
        {
            var fight = new FightInstance(1, 1);
            const int visee = 300;
            var mina = Combattant(-1, 1, CaseA(visee, 4), HellMina);
            var pousse = Combattant(10, 0, MapGeometry.GetNeighbors(visee).First());
            fight.AddOpponent(mina);
            fight.AddPlayer(pousse);
            int avant = pousse.CellId;

            await ParOrdre(fight, mina, BondMalefique, 1, null!, visee);

            Assert.NotEqual(avant, pousse.CellId);          // poussé hors de la croix
            Assert.True(pousse.CurrentHP < 5000, "le coup est tombé dans le vide");
        }

        [Fact]
        public async Task Un_coup_de_zone_ne_rattrape_pas_qui_n_y_etait_pas()
        {
            var fight = new FightInstance(1, 1);
            const int visee = 300;
            var mina = Combattant(-1, 1, CaseA(visee, 4), HellMina);
            var loin = Combattant(10, 0, CaseA(visee, 9));
            fight.AddOpponent(mina);
            fight.AddPlayer(loin);

            await ParOrdre(fight, mina, BondMalefique, 1, null!, visee);

            Assert.Equal(5000, loin.CurrentHP);
        }

        // ─── G019 : le double du Supervizœuf ─────────────────────────────────────

        [Fact]
        public void Le_sort_du_double_du_Superviseur_est_le_seul_reglage_de_depart()
        {
            Assert.True(ReglagesMortsVolontaires.NoEsMatado(31091));
            Assert.False(ReglagesMortsVolontaires.NoEsMatado(31090));
            Assert.False(ReglagesMortsVolontaires.NoEsMatado(0));
        }

        [Theory]
        [InlineData(true, false)]    // il explose de lui-même : pas de malus
        [InlineData(false, true)]    // tué : le boss prend 20 % de plus
        public async Task Le_malus_du_boss_ne_vient_que_du_double_tue(bool deLuiMeme, bool malus)
        {
            var fight = new FightInstance(1, 1);
            var boss = Combattant(-1, 1, 300, 8052);
            var doublure = Combattant(-2, 1, CaseA(300, 5), 8052, hp: 500);
            doublure.Invocador = boss.Id;
            var joueur = Combattant(10, 0, CaseA(300, 9));
            fight.AddOpponent(boss);
            fight.AddOpponent(doublure);
            fight.AddPlayer(joueur);
            // Comme en jeu : 31090 fait lancer 31091 au double sur lui-même, qui arme sa ligne « à sa mort ».
            await FightHandler.AplicarEfectosAsync(null, fight, doublure, 31091, 1, doublure, EffectEngine.AlLanzar,
                                                   doublure.CellId);

            await FightHandler.UnGolpeAsync(null, fight, deLuiMeme ? doublure : joueur, deLuiMeme ? 31091 : 1,
                new SpellEffect { EffectId = EffectSupport.Kill }, 0, doublure, 0, 0, false, fulmina: true);

            Assert.False(doublure.IsAlive);
            Assert.Equal(malus, boss.Buffs.Puestos.Any(b => b.EffectId == Buffs.DanoSufridoPorCiento));
        }

        // ─── G021, G104 : la vie perdue sans coup ────────────────────────────────

        [Fact]
        public async Task Le_1223_est_de_l_element_du_coup_qui_l_a_declenche()
        {
            var fight = new FightInstance(1, 1);
            var monstre = Combattant(-1, 1, 300);
            var joueur = Combattant(10, 0, CaseA(300, 1));
            fight.AddOpponent(monstre);
            fight.AddPlayer(joueur);

            int vu = -1;
            void Salta(FightInstance f, Fighter qui, string quand) { if (f == fight && quand == "D") vu = f.ElementoDelDisparo; }
            FightEvents.Salta += Salta;
            try
            {
                var eau = new SpellEffect { EffectId = 96, EffectUid = 1, DiceNum = 100, TargetMask = "A", Triggers = "I" };
                await FightHandler.UnGolpeAsync(null, fight, joueur, 1, eau, 3, monstre, 100, 0, false);
            }
            finally { FightEvents.Salta -= Salta; }

            Assert.Equal(3, vu);
            Assert.Equal(0, fight.ElementoDelDisparo);   // rendu après le coup
        }

        // ─── 3002 ────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_3002_soigne_au_meilleur_element()
        {
            var fight = new FightInstance(1, 1);
            var soigneur = Combattant(-1, 1, 300);
            soigneur.CurrentHP = 100;
            fight.AddOpponent(soigneur);
            var ligne = new SpellEffect { EffectId = 3002, EffectUid = 2, DiceNum = 50, TargetMask = "C", Triggers = "I" };

            var fait = Assert.Single(EffectEngine.ResolveEffects(fight, soigneur, 900002, 1, soigneur,
                EffectEngine.AlLanzar, fight.RoundNumber, new[] { ligne }, aimedCell: soigneur.CellId));

            Assert.Equal(50, fait.Cura);
        }

        // ─── G017 : la capture d'âme ─────────────────────────────────────────────

        private static (FightInstance Fight, Fighter Joueur, Fighter Boss) CombatDeCapture(int niveauDuBoss = 30)
        {
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, 300);
            var boss = Combattant(-1, 1, CaseA(300, 3), BouftouRoyal);
            boss.Level = niveauDuBoss;
            boss.CurrentHP = 0;
            fight.AddPlayer(joueur);
            fight.AddOpponent(boss);
            return (fight, joueur, boss);
        }

        private static List<int> Capture(Fighter joueur, Fighter boss, int[] portes, long carte = SalleDuBouftouRoyal)
            => CaptureDAmes.Capturer(joueur, new[] { boss }, portes,
                (condition, _) => condition == $"Pm={carte}", () => 0).Ames;

        [Fact]
        public void Les_pierres_et_les_ames_sont_celles_du_client()
        {
            Assert.Equal(new[] { 50, 100, 150, 190, 1000 },
                         CaptureDAmes.Pierres.Values.Select(p => p.NiveauMax).OrderBy(n => n));
            Assert.All(CaptureDAmes.Pierres.Values, p => Assert.Equal(100, p.Chances));
            var ame = Assert.Single(CaptureDAmes.AmesDe(BouftouRoyal));
            Assert.Equal((AmeDuBouftouRoyal, $"Pm={SalleDuBouftouRoyal}"), (ame.Objet, ame.Condition));
        }

        [Fact]
        public async Task Le_sort_413_pose_l_etat_avec_la_pierre_portee()
        {
            var (fight, joueur, _) = CombatDeCapture();
            Assert.False(SpellCriteria.Allows(joueur, CaptureDAmesSort, 1));   // sans pierre, le sort est refusé

            await FightHandler.AplicarEfectosAsync(null, fight, joueur, PassifPetitePierre, 1, joueur,
                                                   EffectEngine.AlLanzar, joueur.CellId);
            Assert.True(joueur.Buffs.TieneEstado(EtatPierre));
            Assert.True(SpellCriteria.Allows(joueur, CaptureDAmesSort, 1));

            await FightHandler.AplicarEfectosAsync(null, fight, joueur, CaptureDAmesSort, 1, joueur,
                                                   EffectEngine.AlLanzar, joueur.CellId);
            Assert.True(joueur.Buffs.TieneEstado(EtatChercheur));
            Assert.True(CaptureDAmes.Cherche(joueur));
        }

        [Fact]
        public void Le_gardien_vaincu_donne_son_ame_avec_le_sort_et_la_pierre()
        {
            var (_, joueur, boss) = CombatDeCapture();
            joueur.Buffs.PonerEstado(EtatChercheur);
            Assert.Equal(new[] { AmeDuBouftouRoyal }, Capture(joueur, boss, new[] { PetitePierre }));
        }

        [Fact]
        public void Pas_d_ame_sans_le_sort()
        {
            var (_, joueur, boss) = CombatDeCapture();
            Assert.Empty(Capture(joueur, boss, new[] { PetitePierre }));
        }

        [Fact]
        public void Pas_d_ame_sans_pierre_portee()
        {
            var (_, joueur, boss) = CombatDeCapture();
            joueur.Buffs.PonerEstado(EtatChercheur);
            Assert.Empty(Capture(joueur, boss, Array.Empty<int>()));
        }

        [Fact]
        public void Pas_d_ame_avec_une_pierre_trop_faible()
        {
            var (_, joueur, boss) = CombatDeCapture(niveauDuBoss: 51);
            joueur.Buffs.PonerEstado(EtatChercheur);
            Assert.Empty(Capture(joueur, boss, new[] { PetitePierre }));
        }

        [Fact]
        public void Pas_d_ame_hors_de_la_salle_du_gardien()
        {
            var (_, joueur, boss) = CombatDeCapture();
            joueur.Buffs.PonerEstado(EtatChercheur);
            Assert.Empty(Capture(joueur, boss, new[] { PetitePierre }, carte: 1));
        }

        [Fact]
        public void Pas_d_ame_d_un_gardien_encore_debout_ni_pour_un_mort()
        {
            var (_, joueur, boss) = CombatDeCapture();
            joueur.Buffs.PonerEstado(EtatChercheur);
            boss.CurrentHP = 1;
            Assert.Empty(Capture(joueur, boss, new[] { PetitePierre }));
            boss.CurrentHP = 0;
            joueur.CurrentHP = 0;
            Assert.Empty(Capture(joueur, boss, new[] { PetitePierre }));
        }

        [Fact]
        public void L_ame_de_la_quete_1951_attend_son_objectif_pas_fait()
        {
            // Les quatre âmes de « Plantes contre Trépamorts » : Qo!N se lit « N pas fait », comme en quête.
            var ame = Assert.Single(CaptureDAmes.AmesDe(48));
            Assert.Equal((34209, "Qa=1951&Qo>13679&Qo<13680&Qo<13680"), (ame.Objet, ame.Condition));
        }

        [Fact]
        public void La_plus_petite_pierre_qui_suffit_sert()
        {
            var (_, joueur, boss) = CombatDeCapture(niveauDuBoss: 90);
            joueur.Buffs.PonerEstado(EtatChercheur);
            var (pierre, _) = CaptureDAmes.Capturer(joueur, new[] { boss }, new[] { 9690, PetitePierre, 9687 },
                                                    (_, _) => true, () => 0);
            Assert.Equal(9687, pierre!.Value.Objet);
        }
    }
}
