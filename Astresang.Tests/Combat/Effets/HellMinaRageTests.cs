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
    /// Étape D1b-171 : la Rage de Hell Mina (donjon 139, fiche TER-05). Hell Mina est invulnérable ; chaque personnage
    /// reçoit un élément (21552 à 21555, état 2726 à 2729) et le consomme en utilisant une attaque de cet élément,
    /// « même dans le vide sans infliger de dégâts », ce qui fait monter la Rage du boss (21567 : 2730, puis 2731…).
    /// Depuis la relecture de D1b-120, aucun CD* ne partait sur un invulnérable : la Rage ne montait plus et le
    /// donjon 139, gagné en D1b-126, ne se gagnait plus au banc.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class HellMinaRageTests
    {
        private const int HellMina = 107, RageFeu = 21552, EtatRageFeu = 2726, RageIDuBoss = 2730, Invulnerable = 56;
        private const int Feu = 2, Eau = 3;

        private static Fighter Combattant(long id, int team, int cell, int monstre = 0) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 5000, CurrentHP = 5000, Level = 100, MonsterId = monstre,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1,
        };

        private static Task ParOrdre(FightInstance fight, Fighter lanceur, int sort, int grade, Fighter cible)
        {
            var methode = typeof(FightHandler).GetMethod("LanzarPorOrdenAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            return (Task)methode.Invoke(null, new object[]
            {
                null!, fight, lanceur, sort, grade, cible, cible.CellId, EffectEngine.AlLanzar,
                SpellEffects.De(sort, grade), false, -1, false, false,
            })!;
        }

        private static async Task<(FightInstance, Fighter, Fighter)> RageDeFeuDonnee()
        {
            var fight = new FightInstance(1, 1);
            var mina = Combattant(-1, 1, 300, HellMina);
            var joueur = Combattant(10, 0, 330);
            fight.AddOpponent(mina);
            fight.AddPlayer(joueur);
            mina.Buffs.PonerEstado(Invulnerable);
            // 21353 la fait lancer par chaque personnage sur lui-même (792 sur C) : sa ligne CDF est armée sur lui.
            await ParOrdre(fight, joueur, RageFeu, 1, joueur);
            Assert.True(joueur.Buffs.TieneEstado(EtatRageFeu), "la Rage Feu n'a pas été posée");
            return (fight, mina, joueur);
        }

        private static Task Frapper(FightInstance fight, Fighter joueur, Fighter mina, int effet, int element)
        {
            var coup = new SpellEffect { EffectId = effet, EffectUid = 1, DiceNum = 100, TargetMask = "A", Triggers = "I" };
            return FightHandler.UnGolpeAsync(null, fight, joueur, 0, coup, element, mina, 100, 0, false);
        }

        [Fact]
        public async Task Un_coup_de_feu_sur_Hell_Mina_invulnerable_consomme_la_Rage_et_monte_celle_du_boss()
        {
            var (fight, mina, joueur) = await RageDeFeuDonnee();

            await Frapper(fight, joueur, mina, 99, Feu);

            Assert.Equal(5000, mina.CurrentHP);                       // toujours invulnérable : rien d'infligé
            Assert.False(joueur.Buffs.TieneEstado(EtatRageFeu));      // Rage du joueur consommée
            Assert.True(mina.Buffs.TieneEstado(RageIDuBoss));         // Rage I du boss
        }

        [Fact]
        public async Task Un_coup_d_un_autre_element_ne_compte_pas()
        {
            var (fight, mina, joueur) = await RageDeFeuDonnee();

            await Frapper(fight, joueur, mina, 96, Eau);

            Assert.True(joueur.Buffs.TieneEstado(EtatRageFeu));
            Assert.False(mina.Buffs.TieneEstado(RageIDuBoss));
        }
    }
}
