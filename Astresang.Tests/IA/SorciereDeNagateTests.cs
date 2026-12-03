using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.IA
{
    /// <summary>
    /// Étape D1b-120 (G108, vu par le bot en D1a-82) : Nagate (6256) face à un joueur à 16 cases ne lançait
    /// jamais son Invocation de Bombombre (16847, portée 13 à 17). Ses vrais sorts de world.db.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class SorciereDeNagateTests
    {
        private const int Nagate = 6256, Invocation = 16847;

        [Fact]
        public void A_16_cases_Nagate_invoque_dans_son_tour()
        {
            const int centre = 300;
            int loin = Enumerable.Range(0, 560).First(c => MapGeometry.Distance(centre, c) == 16);
            var nagate = new Fighter
            {
                Id = -1, TeamId = 1, CellId = centre, IsMonster = true, MonsterId = Nagate, Level = 130,
                MaxHP = 4900, CurrentHP = 4900, MaxAP = 9, CurrentAP = 9, MaxMP = 0, CurrentMP = 0,
            };
            nagate.SpellIds.AddRange(new[] { 16822, 16823, 16824, 16825, Invocation });
            var joueur = new Fighter { Id = 10, TeamId = 0, CellId = loin, Level = 200, MaxHP = 5000, CurrentHP = 5000 };
            var plateau = new MonsterTactics.Board { Fighters = new[] { nagate, joueur } };
            var sorts = FightHandler.TacticsOf(nagate, 1);

            var lances = new System.Collections.Generic.List<int>();
            for (int i = 0; i < 4; i++)
            {
                var action = MonsterTactics.Next(plateau, nagate,
                    sorts.Where(s => SpellCriteria.Allows(nagate, s.Id, s.Grade)).ToList());
                if (action == null) break;
                lances.Add(action.Spell.Id);
                nagate.CurrentAP -= action.Spell.Cost;
                nagate.LanzadosEsteTurno.TryGetValue(action.Spell.Id, out int n);
                nagate.LanzadosEsteTurno[action.Spell.Id] = n + 1;
                if (action.Spell.Id == 16823) nagate.Recarga[16823] = 2;   // sa recharge des données
            }

            Assert.True(lances.Contains(Invocation), "lancés : " + string.Join(", ", lances) + " ; sorts : "
                + string.Join(" | ", sorts.Select(s => $"{s.Id} coût {s.Cost} po {s.MinRange}-{s.MaxRange} invoque {s.Summons} mécanique {s.Utility} dégâts {s.Damage} allié {s.OnlyAlly} vue {s.NeedsLineOfSight} libre {s.NeedsFreeCell} par tour {s.PerTurn}")));
        }
    }
}
