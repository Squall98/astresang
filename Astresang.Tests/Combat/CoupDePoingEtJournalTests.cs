using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-113 (4e tour de D1a-82, lot 2) : un personnage sans arme frappe au coup de poing, les
    /// lignes du sort 0 de SpellLevels (effet 100, 6 à 7 neutre ; 9 à 10 en critique), et le coup d'arme
    /// reste celui de l'arme. Lit la vraie world.db.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class CoupDePoingTests
    {
        private static Fighter Combattant(long id, int team, int cell, int hp = 1000) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = hp, CurrentHP = hp, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1,
        };

        private static int CaseA(int depuis, int distance)
            => Enumerable.Range(0, 560).First(c => MapGeometry.Distance(depuis, c) == distance);

        [Fact]
        public void Le_coup_de_poing_lit_le_sort_0_de_SpellLevels()
        {
            var cible = Combattant(-1, 1, 300);
            var coups = FightHandler.GolpeAMano(cible);
            var (efecto, elemento, sobre, lejos) = Assert.Single(coups);
            Assert.Equal(100, efecto.EffectId);     // dommages neutres
            Assert.Equal(6, efecto.DiceNum);
            Assert.Equal(7, efecto.DiceSide);
            Assert.Equal(0, elemento);
            Assert.Same(cible, sobre);
            Assert.Equal(0, lejos);

            var critique = Assert.Single(FightHandler.GolpeAMano(cible, critico: true));
            Assert.Equal(100, critique.Efecto.EffectId);
            Assert.Equal(9, critique.Efecto.DiceNum);
            Assert.Equal(10, critique.Efecto.DiceSide);
        }

        [Fact]
        public void Sans_arme_le_coup_d_arme_est_le_coup_de_poing()
        {
            // Personne n'est connecté dans le test : aucun objet en main (GetEquippedWeaponAsSpell rend null).
            var cible = Combattant(-1, 1, 300);
            var coups = FightHandler.GolpeDelArma(Combattant(10, 0, CaseA(300, 1)), cible);
            Assert.Equal(FightHandler.GolpeAMano(cible).Select(c => c.Efecto.EffectUid),
                         coups.Select(c => c.Efecto.EffectUid));
            Assert.NotEmpty(coups);
        }

        [Fact]
        public async Task Le_coup_de_poing_inflige_ses_degats_et_declenche_DCAC()
        {
            var fight = new FightInstance(1, 1);
            var boss = Combattant(-1, 1, 300);
            var joueur = Combattant(10, 0, CaseA(300, 1));
            fight.AddOpponent(boss); fight.AddPlayer(joueur);

            var saltos = new List<(long, string)>();
            void Anotar(FightInstance f, Fighter quien, string cual) { if (f == fight) saltos.Add((quien.Id, cual)); }
            FightEvents.Salta += Anotar;
            try
            {
                foreach (var (efecto, elemento, sobre, lejos) in FightHandler.GolpeDelArma(joueur, boss))
                    await FightHandler.UnGolpeAsync(null, fight, joueur, FightHandler.HechizoDelPunetazo, efecto, elemento,
                                                    sobre, efecto.DiceNum, lejos, false);
            }
            finally { FightEvents.Salta -= Anotar; }

            // 6 au dé, sans caractéristiques : le boss perd des points de vie (avant : rien du tout).
            Assert.True(boss.CurrentHP < 1000, $"le boss a encore {boss.CurrentHP} PV");
            Assert.Contains((boss.Id, EffectEngine.DanoCuerpoACuerpo), saltos);
            Assert.Contains((joueur.Id, EffectEngine.CausaDanoDeArma), saltos);
        }
    }

    /// <summary>
    /// Étape D1b-113 : un sort lancé par un déclenchement (ligne armée d'un sort de comportement, attitude,
    /// crochet de début de tour) écrit sa ligne « Déclenchement de … » au journal, pour que le bot le voie :
    /// Merkator (3534, 4009 → 4007 sous DM) et Kanigroula (3556, 4093 → 4094 sous TB). Et l'effet 150, lu à
    /// part, n'est plus dit « ne sait pas encore s'appliquer ». Lit la vraie world.db.
    /// </summary>
    [Collection("Défis")]
    public class JournalDesSortsDeclenchesTests
    {
        private const int Merkator = 3534, MarHino = 4009, SortDeMerkator = 4007;
        private const int Kanigroula = 3556, SortDeComportementKanigroula = 4093, SortDeKanigroula = 4094;

        /// <summary>Les motifs que les fiches du bot cherchent (boss-0021, base-monstres.boss-82-0004).</summary>
        internal const string MotifMerkator = @"\[Combat\] Déclenchement de DM sur -?\d+ : le sort 4009 lance le sort 4007 ";
        internal const string MotifKanigroula = @"\[Combat\] Déclenchement de TB sur -?\d+ : le sort 4093 lance le sort 4094 ";

        private static Fighter Combattant(long id, int team, int cell, int monstre = 0) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 5000, CurrentHP = 5000, Level = 200,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, MonsterId = monstre,
        };

        private static int CaseA(int depuis, int distance)
            => Enumerable.Range(0, 560).First(c => MapGeometry.Distance(depuis, c) == distance);

        /// <summary>Ce que le serveur écrit sur la console pendant <paramref name="faire"/>.</summary>
        private static async Task<string> Journal(Func<Task> faire)
        {
            var avant = Console.Out;
            var lu = new StringWriter();
            Console.SetOut(TextWriter.Synchronized(lu));
            try { await faire(); }
            finally { Console.SetOut(avant); }
            return lu.ToString();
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
        public void La_ligne_suit_le_modele_de_Declenchement()
        {
            string ligne = FightHandler.LineaDelDisparo("DM", -1, MarHino, SortDeMerkator, 1, -1);
            Assert.Equal("[Combat] Déclenchement de DM sur -1 : le sort 4009 lance le sort 4007 (grade 1) sur -1.", ligne);
            Assert.Matches(MotifMerkator, ligne);
            Assert.StartsWith("[Combat] Déclenchement de DM sur -1", ligne);   // le motif de DispararAsync
        }

        [Fact]
        public async Task Merkator_touche_au_contact_ecrit_le_lancer_de_4007()
        {
            var fight = new FightInstance(1, 1);
            var merkator = Combattant(-1, 1, 300, Merkator);
            var joueur = Combattant(10, 0, CaseA(300, 1));
            fight.AddOpponent(merkator); fight.AddPlayer(joueur);

            string journal = await Journal(async () =>
            {
                await Comportement(fight, merkator, MarHino);
                // Un sort au contact : DM sur Merkator, sa ligne armée de 4009 lance 4007.
                await FightHandler.UnGolpeAsync(null, fight, joueur, 1, Golpe(), 2, merkator, 30, 0, false);
            });

            Assert.Contains($"[Combat] Déclenchement de DM sur -1 : le sort {MarHino} lance le sort {SortDeMerkator} (grade 1) sur -1.", journal);
            Assert.Matches(MotifMerkator, journal);
        }

        [Fact]
        public async Task Kanigroula_au_debut_de_son_tour_ecrit_le_lancer_de_4094()
        {
            var fight = new FightInstance(1, 1);
            var kanigroula = Combattant(-1, 1, 300, Kanigroula);
            var sram = Combattant(10, 0, CaseA(300, 4));
            fight.AddOpponent(kanigroula); fight.AddPlayer(sram);

            string journal = await Journal(async () =>
            {
                await Comportement(fight, kanigroula, SortDeComportementKanigroula);
                // Le début de son tour, comme StartTurn : les attitudes puis les crochets.
                await FightHandler.ActitudesAsync(null, fight, kanigroula, EffectEngine.AlEmpezarElTurno);
                await FightHandler.EngancheAsync(null, fight, kanigroula, EffectEngine.AlEmpezarElTurno);
            });

            Assert.Contains($"[Combat] Déclenchement de TB sur -1 : le sort {SortDeComportementKanigroula} lance le sort {SortDeKanigroula} (grade 1) sur -1.", journal);
            Assert.Matches(MotifKanigroula, journal);
        }

        [Fact]
        public async Task Un_lancer_ordinaire_n_ecrit_pas_de_ligne_de_declenchement()
        {
            var fight = new FightInstance(1, 1);
            var merkator = Combattant(-1, 1, 300, Merkator);
            fight.AddOpponent(merkator); fight.AddPlayer(Combattant(10, 0, CaseA(300, 3)));

            string journal = await Journal(() => Comportement(fight, merkator, MarHino));
            Assert.DoesNotContain("Déclenchement de I ", journal);
        }

        [Fact]
        public void Les_effets_lus_a_part_ne_sont_pas_dits_non_geres()
        {
            Assert.False(FightHandler.NoSabeAplicarse(150));    // invisibilité
            Assert.False(FightHandler.NoSabeAplicarse(2027));   // prise de contrôle
            Assert.False(FightHandler.NoSabeAplicarse(2200));   // phase de Gargandyas (D1b-233)
            Assert.True(FightHandler.NoSabeAplicarse(406));
        }

        [Fact]
        public async Task L_invisibilite_du_Sram_ne_dit_plus_ne_sait_pas_encore_s_appliquer()
        {
            var fight = new FightInstance(1, 1);
            var sram = Combattant(10, 0, 300);
            fight.AddPlayer(sram); fight.AddOpponent(Combattant(-1, 1, CaseA(300, 5)));

            string journal = await Journal(() => FightHandler.AplicarEfectosAsync(null, fight, sram, 12913, 1, sram,
                                                                                  EffectEngine.AlLanzar, sram.CellId));

            Assert.True(sram.Buffs.Invisible, "l'invisibilité (effet 150) n'est pas posée");
            Assert.DoesNotContain("L'effet 150 du sort 12913 ne sait pas encore s'appliquer", journal);
        }
    }
}
