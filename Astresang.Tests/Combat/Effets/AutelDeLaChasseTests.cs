using System.Linq;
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
    /// Étape D1b-159 : l'Autel de la Chasse (8041) du donjon 165. Chaque sort de la Déchireuse fait
    /// lancer à l'Autel un compteur (30936, états 6163 à 6243) ; au début de son tour, son passif 30933
    /// lance le grade 3, dont le seul effet est un 2194 « Sce » (le scénario) : <c>saisies.json</c> lui
    /// fait lancer la Répercussion (30935 grade 3, puis 1), qui rejoue chaque compteur, réduit, sur
    /// l'entité la plus proche de lui, puis retire les compteurs.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class AutelDeLaChasseTests
    {
        private const int Dechireuse = 8037, Autel = 8041;
        private const int Atermoiement = 30923, PassifAutel = 30933, Repercussion = 30935;
        private const int CompteurAtermoiement = 6208;   // 30936 grade 16, posé par la ligne 792 de 30923

        private static Fighter Combattant(long id, int team, int cell, int monstre = 0, int hp = 50000) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = hp, CurrentHP = hp, Level = 200, MonsterId = monstre,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1,
        };

        private static Task ParOrdre(FightInstance fight, Fighter lanceur, int sort, int grade, Fighter cible, int cellule)
        {
            var methode = typeof(FightHandler).GetMethod("LanzarPorOrdenAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            return (Task)methode.Invoke(null, new object[]
            {
                null!, fight, lanceur, sort, grade, cible, cellule, EffectEngine.AlLanzar,
                SpellEffects.De(sort, grade), false, -1, false, false,
            })!;
        }

        private static int CaseA(int depuis, int distance, int sauf = -1)
            => Enumerable.Range(0, 560).First(c => c != sauf && MapGeometry.Distance(depuis, c) == distance);

        [Fact]
        public void La_saisie_du_165_pose_l_Autel_et_son_etape_de_scenario()
        {
            var etape = Vagues.EtapeDuScenario(PassifAutel, 3);
            Assert.NotNull(etape);
            Assert.Equal(Repercussion, etape!.Lance);
            Assert.Equal(3, etape.LanceGrade);
            Assert.Null(Vagues.EtapeDuScenario(PassifAutel, 1));   // les autres grades et sorts : rien, comme avant
            Assert.Null(Vagues.EtapeDuScenario(31284, 2));

            var donjon = Vagues.ParCarte.Values.First(d => d.Id == 165);
            var present = Assert.Single(donjon.Presents);
            Assert.Equal(Autel, present.Monstre);
            Assert.True(present.NeComptePas);
            Assert.Contains(Autel, donjon.NeComptentPas);
            Assert.DoesNotContain(Dechireuse, donjon.NeComptentPas);
        }

        [Fact]
        public async Task Un_sort_de_la_Dechireuse_pose_son_compteur_sur_l_Autel()
        {
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, 300);
            var boss = Combattant(-1, 1, MapGeometry.GetNeighbors(300).First(), Dechireuse);
            var autel = Combattant(-2, 1, CaseA(300, 8), Autel, 100000);
            fight.AddPlayer(joueur); fight.AddMonster(boss); fight.AddMonster(autel);
            joueur.CellId = 300; boss.CellId = MapGeometry.GetNeighbors(300).First(); autel.CellId = CaseA(300, 8);

            await ParOrdre(fight, boss, Atermoiement, 1, joueur, joueur.CellId);

            Assert.True(autel.Buffs.TieneEstado(CompteurAtermoiement), "l'Autel n'a pas noté l'Atermoiement");
        }

        [Fact]
        public async Task Au_debut_de_son_tour_l_Autel_rejoue_le_sort_sur_l_entite_la_plus_proche()
        {
            var fight = new FightInstance(1, 1);
            int caseAutel = 300;
            var autel = Combattant(-2, 1, caseAutel, Autel, 100000);
            var proche = Combattant(10, 0, CaseA(caseAutel, 2));
            var loin = Combattant(11, 0, CaseA(caseAutel, 9));
            var boss = Combattant(-1, 1, CaseA(caseAutel, 12, loin.CellId), Dechireuse);
            fight.AddPlayer(proche); fight.AddPlayer(loin); fight.AddMonster(boss); fight.AddMonster(autel);
            autel.CellId = caseAutel; proche.CellId = CaseA(caseAutel, 2); loin.CellId = CaseA(caseAutel, 9);
            boss.CellId = CaseA(caseAutel, 12, loin.CellId);

            // Le compteur que la Déchireuse a laissé (un Atermoiement), puis le grade 3 du passif.
            await ParOrdre(fight, boss, Atermoiement, 1, loin, loin.CellId);
            Assert.True(autel.Buffs.TieneEstado(CompteurAtermoiement));
            int procheAvant = proche.CurrentHP, loinAvant = loin.CurrentHP;

            await ParOrdre(fight, autel, PassifAutel, 3, autel, autel.CellId);

            Assert.True(proche.CurrentHP < procheAvant, "la Répercussion n'a pas touché l'entité la plus proche");
            Assert.True(procheAvant - proche.CurrentHP <= 35, "rejouée sans réduction (30954 grade 1 : 31 à 35)");
            Assert.Equal(loinAvant, loin.CurrentHP);
            Assert.False(autel.Buffs.TieneEstado(CompteurAtermoiement), "le compteur reste après la Répercussion");
        }

        private static Task FinDeQuete(FightInstance fight)
        {
            var methode = typeof(FightHandler).GetMethod("ReglasDeFinDeQueteAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            return (Task)methode.Invoke(null, new object[] { fight })!;
        }

        private static (FightInstance Fight, Fighter Autel, Fighter Boss, Vagues.EnCours EnCours) SalleDu165(long id)
        {
            var donjon = Vagues.ParCarte.Values.First(d => d.Id == 165);
            var fight = new FightInstance(id, 236717056);
            var joueur = Combattant(10, 0, 77);
            var boss = Combattant(-1, 1, 393, Dechireuse);
            var autel = Combattant(-2, 1, 370, Autel, 100000);
            fight.AddPlayer(joueur); fight.AddMonster(boss); fight.AddMonster(autel);
            return (fight, autel, boss, Vagues.Commencer(id, donjon, 1));
        }

        [Fact]
        public async Task L_Autel_seul_tombe_quand_toutes_les_vagues_sont_venues()
        {
            var (fight, autel, boss, enCours) = SalleDu165(915901);
            try
            {
                boss.CurrentHP = 0;
                enCours.Prochaine = enCours.Donjon.Liste.Count + 1;   // la vague 5 est venue

                await FinDeQuete(fight);

                Assert.False(autel.IsAlive);
            }
            finally { Vagues.Oublier(915901); }
        }

        [Fact]
        public async Task L_Autel_reste_tant_qu_une_vague_doit_venir_ou_qu_un_monstre_vit()
        {
            var (fight, autel, boss, enCours) = SalleDu165(915902);
            try
            {
                boss.CurrentHP = 0;                                     // vague 2 encore à venir
                await FinDeQuete(fight);
                Assert.True(autel.IsAlive);

                boss.CurrentHP = 1000;                                  // toutes venues, la Déchireuse debout
                enCours.Prochaine = enCours.Donjon.Liste.Count + 1;
                await FinDeQuete(fight);
                Assert.True(autel.IsAlive);
            }
            finally { Vagues.Oublier(915902); }
        }

        [Fact]
        public async Task Sans_compteur_l_Autel_ne_rejoue_rien()
        {
            var fight = new FightInstance(1, 1);
            var autel = Combattant(-2, 1, 300, Autel, 100000);
            var proche = Combattant(10, 0, CaseA(300, 2));
            fight.AddPlayer(proche); fight.AddMonster(autel);
            autel.CellId = 300; proche.CellId = CaseA(300, 2);

            await ParOrdre(fight, autel, PassifAutel, 3, autel, autel.CellId);

            Assert.Equal(50000, proche.CurrentHP);
        }
    }
}
