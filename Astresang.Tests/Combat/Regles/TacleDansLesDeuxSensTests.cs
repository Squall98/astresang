using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Regles
{
    /// <summary>
    /// Étape D1b-233p : le signalement « le tacle absent », repris ligne à ligne. Le tacle est là (D1a-26,
    /// D1a-68, D1b-131) ; ces tests le verrouillent là où les campagnes du bot ne l'ont pas encore prouvé :
    /// un MONSTRE qui quitte le contact d'un joueur, un tacle total dès la première case, et ce que le tacle
    /// ignore (invisible, Enraciné, Intaclable, Imbloqueant, un porté).
    /// </summary>
    [Collection("Réglages du serveur")]
    public class TacleDansLesDeuxSensTests
    {
        /// <summary>Les états du client (spell_states.json) : 6 Enraciné, 95 Imbloqueant, 96 Intaclable.</summary>
        private const int Enracine = 6, Imbloqueant = 95, Intaclable = 96;

        private static Fighter Combattant(long id, int equipe, int cellule) => new()
        {
            Id = id, TeamId = equipe, CellId = cellule, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = equipe == 1,
        };

        private static async Task AvecLeTacle(System.Func<Task> corps)
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            s.Changer("combat.tacle", "true", "test");
            ReglagesServeur.Remplacer(s);
            try { await corps(); }
            finally { ReglagesServeur.Remplacer(null); }
        }

        private sealed class Marches : System.IDisposable
        {
            private readonly FightInstance _fight;
            public List<int[]> Toutes { get; } = new();
            public Marches(FightInstance fight) { _fight = fight; FightEvents.Camina += Noter; }
            private void Noter(FightInstance fight, Fighter qui, IReadOnlyList<int> chemin)
            {
                if (fight == _fight) Toutes.Add(chemin.ToArray());
            }
            public void Dispose() => FightEvents.Camina -= Noter;
        }

        /// <summary>
        /// Celui qui part en 314 (vers 328 puis 342), son ennemi en 300 au contact, et personne au contact
        /// du reste du chemin. Le monstre est de plantille 0 : sans base, il tacle (SuPlantillaPlaca).
        /// </summary>
        private static (FightInstance Fight, Fighter Monstre, Fighter Joueur, List<int> Chemin) Contact(bool leMonstreMarche)
        {
            var fight = new FightInstance(1, 1);
            var monstre = Combattant(-1, 1, leMonstreMarche ? 314 : 300);
            var joueur = Combattant(10, 0, leMonstreMarche ? 300 : 314);
            fight.AddOpponent(monstre); fight.AddPlayer(joueur);
            Assert.Equal(1, MapGeometry.Distance(monstre.CellId, joueur.CellId));
            var chemin = new List<int> { 314, 328, 342 };
            Assert.All(chemin.Skip(1), c => Assert.True(MapGeometry.Distance(c, 300) > 1));
            return (fight, monstre, joueur, chemin);
        }

        [Fact]
        public async Task Un_monstre_qui_quitte_le_contact_d_un_joueur_est_tacle_par_la_formule()
        {
            // 10 de fuite contre 10 de tacle : (10 + 2) / (2 x (10 + 2)) = la moitié gardée.
            var (fight, monstre, joueur, chemin) = Contact(leMonstreMarche: true);
            monstre.Otras[Placaje.Huida] = 10;
            joueur.Otras[Placaje.Bloqueo] = 10;
            List<int> reste = null!;
            await AvecLeTacle(async () => reste = await FightHandler.PasarElPlacajeAsync(null, fight, monstre, chemin));

            Assert.Equal(5, monstre.CurrentAP);
            Assert.Equal(3, monstre.CurrentMP);
            Assert.Equal(chemin, reste);          // il repart avec ce qui lui reste, la marche est à l'appelant
            Assert.True(fight.TackledThisTurn);
        }

        [Fact]
        public async Task Un_tacle_total_des_la_premiere_case_le_laisse_sur_place_et_note_le_geste()
        {
            // 70 de tacle contre 10 de fuite et 6 PM : total (devblog). Il ne bouge pas ; la marche rendue
            // est vide (WalkAsync s'arrête là, après la séquence jto / jwe 104, 101, 127 / jwi du tacle),
            // et le geste est noté pour le banc de rejeu.
            var (fight, monstre, joueur, chemin) = Contact(leMonstreMarche: false);
            joueur.Otras[Placaje.Huida] = 10;
            monstre.Otras[Placaje.Bloqueo] = 70;
            using var marches = new Marches(fight);
            await AvecLeTacle(async () => Assert.Empty(await FightHandler.PasarElPlacajeAsync(null, fight, joueur, chemin)));

            Assert.Equal(314, joueur.CellId);
            Assert.Equal(0, joueur.CurrentMP);
            Assert.Equal(1, joueur.CurrentAP);   // 10 x (1 - 1/12) + 0,5 : 9 PA perdus
            Assert.Equal(chemin, Assert.Single(marches.Toutes));
        }

        [Theory]
        [InlineData(Enracine)]
        [InlineData(Intaclable)]
        public async Task Enracine_ou_intaclable_il_part_sans_rien_payer(int etat)
        {
            var (fight, monstre, joueur, chemin) = Contact(leMonstreMarche: false);
            monstre.Otras[Placaje.Bloqueo] = 200;
            joueur.Buffs.PonerEstado(etat);
            await AvecLeTacle(async () => Assert.Equal(chemin, await FightHandler.PasarElPlacajeAsync(null, fight, joueur, chemin)));

            Assert.Equal(6, joueur.CurrentMP);
            Assert.Equal(10, joueur.CurrentAP);
            Assert.False(fight.TackledThisTurn);
        }

        [Theory]
        [InlineData(Enracine)]
        [InlineData(Imbloqueant)]
        public async Task Enracine_ou_imbloqueant_l_ennemi_ne_tacle_pas(int etat)
        {
            var (fight, monstre, joueur, chemin) = Contact(leMonstreMarche: false);
            monstre.Otras[Placaje.Bloqueo] = 200;
            monstre.Buffs.PonerEstado(etat);
            await AvecLeTacle(async () => Assert.Equal(chemin, await FightHandler.PasarElPlacajeAsync(null, fight, joueur, chemin)));

            Assert.Equal(6, joueur.CurrentMP);
        }

        [Fact]
        public async Task Un_ennemi_porte_ne_tacle_pas()
        {
            var (fight, monstre, joueur, chemin) = Contact(leMonstreMarche: false);
            monstre.Otras[Placaje.Bloqueo] = 200;
            monstre.CarriedBy = -9;
            await AvecLeTacle(async () => Assert.Equal(chemin, await FightHandler.PasarElPlacajeAsync(null, fight, joueur, chemin)));

            Assert.Equal(6, joueur.CurrentMP);
        }

        [Fact]
        public async Task Un_monstre_invisible_ne_paie_pas_et_son_IA_ne_prevoit_pas_de_tacle()
        {
            var (fight, monstre, joueur, chemin) = Contact(leMonstreMarche: true);
            joueur.Otras[Placaje.Bloqueo] = 200;
            monstre.Buffs.Poner(new Buff { EffectId = EffectSupport.Visibility, CaducaEnRonda = -1, EmpiezaEnRonda = 0 },
                                fight.SiguienteEmbrujo);
            await AvecLeTacle(async () =>
            {
                // Avant D1b-233p, l'IA lui comptait 6 PM perdus à quitter 314 et n'y bougeait pas.
                Assert.False(FightHandler.TacleAlSalir(fight, monstre, 314).Alguna);
                Assert.Equal(chemin, await FightHandler.PasarElPlacajeAsync(null, fight, monstre, chemin));
            });
            Assert.Equal(6, monstre.CurrentMP);
        }

        [Fact]
        public async Task Visible_l_IA_du_monstre_prevoit_le_tacle_que_la_marche_fera_payer()
        {
            var (fight, monstre, joueur, chemin) = Contact(leMonstreMarche: true);
            monstre.Otras[Placaje.Huida] = 10;
            joueur.Otras[Placaje.Bloqueo] = 10;
            await AvecLeTacle(async () =>
            {
                var prevu = FightHandler.TacleAlSalir(fight, monstre, 314);
                await FightHandler.PasarElPlacajeAsync(null, fight, monstre, chemin);
                Assert.Equal(new Placaje.Perdida(5, 3), prevu);
            });
            Assert.Equal(3, monstre.CurrentMP);
        }
    }
}
