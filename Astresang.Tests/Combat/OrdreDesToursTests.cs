using System.Linq;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// D1b-236 : un monstre ajouté en plein combat (invocation ennemie, Expédition de la Mine de Kéfriho, combat 1730)
    /// refaisait l'ordre des tours sans les morts et sans recaler l'index : `CurrentFighter` sortait de la liste et
    /// l'exception coupait la connexion du joueur.
    /// </summary>
    public sealed class OrdreDesToursTests
    {
        private static Fighter Joueur(long id) => new()
        {
            Id = id, Name = "P" + id, TeamId = 0, CellId = 300, MaxHP = 2000, CurrentHP = 2000, Level = 200,
            MaxMP = 6, CurrentMP = 6, IsMonster = false, Initiative = 10,
        };

        private static Fighter Monstre(long id, int initiative) => new()
        {
            Id = id, Name = "M" + id, TeamId = 1, CellId = 301, MaxHP = 1000, CurrentHP = 1000, Level = 200,
            MaxMP = 6, CurrentMP = 6, IsMonster = true, Initiative = initiative,
        };

        [Fact]
        public void Un_monstre_ajoute_apres_des_morts_garde_celui_qui_joue_et_ne_sort_jamais_de_la_liste()
        {
            var fight = new FightInstance(1, 1);
            var moi = Joueur(1);
            fight.AddPlayer(moi);
            for (int i = 1; i <= 4; i++) fight.AddMonster(Monstre(-i, 100 - i));
            fight.StartFight();

            // Avancer jusqu'au dernier de l'ordre.
            int garde = 0;
            while (fight.CurrentTurnIndex < fight.TurnOrder.Count - 1 && garde++ < 20) fight.NextTurn();
            var joue = fight.CurrentFighter;
            Assert.NotNull(joue);

            // Deux monstres meurent sans que l'ordre soit refait, puis un monstre arrive.
            foreach (var m in fight.TurnOrder.Where(f => f.IsMonster && f != joue).Take(2).ToList()) m.CurrentHP = 0;
            fight.AddMonster(Monstre(-7, 1));

            Assert.Same(joue, fight.CurrentFighter);
            Assert.InRange(fight.CurrentTurnIndex, 0, fight.TurnOrder.Count - 1);
        }

        [Fact]
        public void CurrentFighter_ne_leve_jamais_d_exception()
        {
            var fight = new FightInstance(1, 1);
            Assert.Null(fight.CurrentFighter);
            fight.AddPlayer(Joueur(1));
            fight.AddMonster(Monstre(-1, 5));
            fight.StartFight();
            Assert.NotNull(fight.CurrentFighter);
        }
    }
}
