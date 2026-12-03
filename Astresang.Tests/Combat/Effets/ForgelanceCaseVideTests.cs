using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-248 : les sorts du Forgelance lancés sur une case vide. Leurs vrais coups sont
    /// dans un sort enchaîné par un 2960 « a,A,*E3360 » (Armé) ou « a,A,*E3589 », zone P1 : sans
    /// personne sur la case visée, le 2960 d'un sort de joueur ne partait pas, et Moulin à Vent
    /// (anneau qui exclut son centre) ne touchait jamais rien.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class ForgelanceCaseVideTests
    {
        private const int MoulinAVent = 23742, Effondrement = 23736, Arme = 3360;

        private static Fighter Combattant(long id, int team, int cell, bool monstre) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 100000, CurrentHP = 100000, Level = 200,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, IsMonster = monstre, MonsterId = monstre ? 31 : 0,
        };

        private static int CaseA(int depuis, int distance)
            => Enumerable.Range(0, 560).First(c => MapGeometry.Distance(depuis, c) == distance);

        private static async Task<(Fighter Lanceur, Fighter Ennemi)> Lancer(int sort, bool arme, int distanceDeLEnnemi)
        {
            var fight = new FightInstance(1, 1);
            const int lanceurCase = 300;
            int visee = MapGeometry.GetNeighbors(lanceurCase).First();
            var lanceur = Combattant(10, 0, lanceurCase, false);
            var ennemi = Combattant(-1, 1, MapGeometry.GetNeighbors(visee)
                .First(c => c != lanceurCase && MapGeometry.Distance(c, visee) == distanceDeLEnnemi), true);
            if (arme) lanceur.Buffs.PonerEstado(Arme);
            fight.AddPlayer(lanceur);
            fight.AddOpponent(ennemi);
            await FightHandler.AplicarEfectosAsync(null, fight, lanceur, sort, 1, null, EffectEngine.AlLanzar, visee);
            return (lanceur, ennemi);
        }

        [Fact]
        public async Task Moulin_a_Vent_arme_sur_une_case_vide_touche_l_anneau()
        {
            var (_, ennemi) = await Lancer(MoulinAVent, arme: true, distanceDeLEnnemi: 1);
            Assert.True(ennemi.CurrentHP < 100000, "le 2960 du Forgelance armé n'est pas parti sur la case vide");
        }

        [Fact]
        public async Task Desarme_et_sans_lance_le_sort_ne_fait_rien()
        {
            var (_, ennemi) = await Lancer(MoulinAVent, arme: false, distanceDeLEnnemi: 1);
            Assert.Equal(100000, ennemi.CurrentHP);
        }

        [Fact]
        public async Task Effondrement_arme_sur_une_case_vide_touche_la_zone()
        {
            var (_, ennemi) = await Lancer(Effondrement, arme: true, distanceDeLEnnemi: 1);
            Assert.True(ennemi.CurrentHP < 100000);
        }
    }
}
