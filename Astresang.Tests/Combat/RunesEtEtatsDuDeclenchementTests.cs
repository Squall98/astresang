using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Une rune déclenchée par un sort (2023) voit les états qu'avaient les combattants au moment du
    /// déclenchement. Runification (13670) pose 296 et 6969 au lanceur, active ses runes, puis retire ces
    /// états (951) ; la rune partait après la résolution et ses lignes « *E296,*E6969 » ne trouvaient plus
    /// rien (étape D1b-233). Les états prêtés sont rendus ensuite.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class RunesEtEtatsDuDeclenchementTests
    {
        private const int Runification = 13670;
        private const int RuneDeTerre = 13690;

        private static Fighter Vivo(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, Level = 200,
            MaxHP = 5000, CurrentHP = 5000, MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6,
        };

        [Fact]
        public async Task Runification_declenche_la_rune_sous_l_ennemi_avec_les_etats_du_moment()
        {
            var fight = new FightInstance(1, 1);
            var lanceur = Vivo(10, 0, 300);
            var cible = Vivo(-1, 1, 302);
            cible.IsMonster = true;
            cible.MonsterId = 31;
            fight.AddPlayer(lanceur);
            fight.AddOpponent(cible);
            var rune = fight.Poner(new Glifo(lanceur.Id, new List<int> { cible.CellId }, RuneDeTerre, 1, 0, -1, "a,A",
                                             Disparo.AlPisarYAlEmpezar));
            rune.Tipo = 2022;
            rune.Centro = cible.CellId;

            await FightHandler.AplicarEfectosAsync(null, fight, lanceur, Runification, 1, cible, EffectEngine.AlLanzar,
                                                   cible.CellId);

            Assert.True(cible.CurrentHP < 5000, "la rune déclenchée n'a pas vu les états 296 et 6969 du lanceur");
            Assert.False(lanceur.Buffs.TieneEstado(296));
            Assert.False(lanceur.Buffs.TieneEstado(6969));
        }

        [Fact]
        public void Les_etats_pretes_sont_rendus_sauf_ceux_qu_un_envoutement_tient()
        {
            var fight = new FightInstance(1, 1);
            var lanceur = Vivo(10, 0, 300);
            fight.AddPlayer(lanceur);
            lanceur.Buffs.PonerEstado(7);   // déjà là : ni prêté ni rendu
            var instantane = new Dictionary<Fighter, int[]> { [lanceur] = new[] { 7, 296, 601 } };

            var pretes = FightHandler.PrestarLosEstados(instantane);
            Assert.Equal(2, pretes.Count);
            Assert.True(lanceur.Buffs.TieneEstado(296));
            lanceur.Buffs.Poner(new Buff { EffectId = 950, Estado = 601, Quien = lanceur.Id, CaducaEnRonda = -1 },
                                fight.SiguienteEmbrujo);

            FightHandler.DevolverLosEstados(pretes);

            Assert.False(lanceur.Buffs.TieneEstado(296));
            Assert.True(lanceur.Buffs.TieneEstado(601));
            Assert.True(lanceur.Buffs.TieneEstado(7));
        }
    }
}
