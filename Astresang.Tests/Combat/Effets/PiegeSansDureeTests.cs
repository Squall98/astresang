using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-233 : un piège (effet 400) de durée 0 reste au sol jusqu'à ce qu'on marche dessus, ou
    /// jusqu'à la fin du combat. Vu en jeu : le 12918 du Sram posait un piège qui « prend fin à la
    /// ronde 2 ». Les sorts d'essai sont des lignes écrites ici, mises dans le cache des sorts.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class PiegeSansDureeTests : IDisposable
    {
        private const int SortDuPiege = 990201, SortQuiPose = 990202;
        private const int Trampa = 400;

        private readonly List<(int, int)> _poses = new();

        private static FieldInfo Champ(string nom)
            => typeof(SpellEffects).GetField(nom, BindingFlags.NonPublic | BindingFlags.Static)!;

        private void PoserLeSort(int sort, params SpellEffect[] lignes)
        {
            lock (Champ("_candado").GetValue(null)!)
            {
                ((IDictionary)Champ("_cache").GetValue(null)!)[(sort, 1)] = lignes.ToList();
                ((IDictionary)Champ("_criticos").GetValue(null)!)[(sort, 1)] = new List<SpellEffect>();
            }
            _poses.Add((sort, 1));
        }

        public void Dispose()
        {
            lock (Champ("_candado").GetValue(null)!)
            {
                foreach (var cle in _poses)
                {
                    ((IDictionary)Champ("_cache").GetValue(null)!).Remove(cle);
                    ((IDictionary)Champ("_criticos").GetValue(null)!).Remove(cle);
                }
            }
        }

        private static int _uid = 990200;

        private static SpellEffect Ligne(int effet, int de = 0, int cote = 0, string masque = "a,A", int duree = 0) => new()
        {
            EffectId = effet, EffectUid = ++_uid, DiceNum = de, DiceSide = cote, TargetMask = masque,
            Triggers = "I", Forma = 'P', Tamano = 1, Duration = duree, Dispellable = 1,
        };

        private static Fighter Combattant(long id, int team, int cell, int initiative) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 5000, CurrentHP = 5000, Level = 100,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, Initiative = initiative,
        };

        private static int CaseA(int depuis, int distance)
            => Enumerable.Range(0, 560).First(c => MapGeometry.Distance(depuis, c) == distance);

        private static Task Prive(string nom, params object[] arguments)
            => (Task)typeof(FightHandler).GetMethod(nom, BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, arguments)!;

        /// <summary>The next turn, with the sweep of the glyphs whose time is up at its start.</summary>
        private static async Task TourSuivant(FightInstance fight)
        {
            var quien = fight.NextTurn();
            await Prive("QuitarLosGlifosCaducadosAsync", fight, quien);
        }

        private async Task<(FightInstance Fight, Fighter Sram, Fighter Ennemi, int Case)> PoserLePiege(int duree)
        {
            PoserLeSort(SortDuPiege, Ligne(EffectSupport.FixedNeutralDamage, 100, masque: "A"));
            var fight = new FightInstance(1, 1);
            var sram = Combattant(10, 0, 300, 1000);
            int laCase = CaseA(300, 3);
            var ennemi = Combattant(-1, 1, CaseA(300, 8), 1);
            fight.AddPlayer(sram);
            fight.AddOpponent(ennemi);
            fight.StartFight();
            Assert.Same(sram, fight.CurrentFighter);

            await FightHandler.AplicarEfectosAsync(null, fight, sram, SortQuiPose, 1, sram, EffectEngine.AlLanzar, laCase,
                                                   tirada: new[] { Ligne(Trampa, SortDuPiege, 1, duree: duree) });
            Assert.Single(fight.Glifos, g => g.Tipo == Trampa);
            return (fight, sram, ennemi, laCase);
        }

        [Fact]
        public async Task Un_piege_de_duree_0_reste_jusqu_a_ce_qu_on_marche_dessus()
        {
            var (fight, _, ennemi, laCase) = await PoserLePiege(duree: 0);
            var piege = fight.Glifos.Single(g => g.Tipo == Trampa);
            Assert.Equal(-1, piege.CaducaEnRonda);

            int ronde = fight.RoundNumber;
            while (fight.RoundNumber < ronde + 4) await TourSuivant(fight);
            Assert.Contains(piege, fight.Glifos);

            ennemi.CellId = laCase;
            await Prive("DispararLosGlifosAsync", (NetworkStream)null, fight, ennemi, true, false, false);
            Assert.Equal(4900, ennemi.CurrentHP);
            Assert.True(piege.Gastado || !fight.Glifos.Contains(piege));
        }

        [Fact]
        public async Task Un_piege_qui_dit_sa_duree_la_garde()
        {
            var (fight, _, _, _) = await PoserLePiege(duree: 2);
            var piege = fight.Glifos.Single(g => g.Tipo == Trampa);
            Assert.Equal(fight.RoundNumber + 2, piege.CaducaEnRonda);

            int ronde = fight.RoundNumber;
            while (fight.RoundNumber < ronde + 2) await TourSuivant(fight);
            Assert.DoesNotContain(piege, fight.Glifos);
        }
    }
}
