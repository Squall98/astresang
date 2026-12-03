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
    /// Étape D1b-120 (G023) : le Vénérable Endormi (8047, Breuil 164) « ne lance rien » au relevé de l'IA, où il joue
    /// seul et où personne ne tue sa Monture. Fiche datos\meca-donjon\breuil-du-venerable-164.json (BRE-07, BRE-09) :
    /// il dort au départ, invulnérable, et la mort de sa Monture le réveille pour tout le combat. Vrais sorts de world.db.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class VenerableEndormiTests
    {
        private const int Venerable = 8047, Monture = 8120;
        private const int Sommeil = 31356, MortDeLaMonture = 31358;
        private const int Endormi = 6298, Debloque = 6484, Invulnerable = 56;
        private static readonly int[] SesSorts = { 31100, 31102, 31103, 31104, 31105 };
        private const int Centre = 300;

        private static Fighter Combattant(long id, int team, int cell, int monstre = 0) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 30000, CurrentHP = 30000, Level = 200, MonsterId = monstre,
            MaxAP = 16, CurrentAP = 16, MaxMP = 0, CurrentMP = 0, IsMonster = team == 1,
        };

        private static (FightInstance Fight, Fighter Joueur, Fighter Boss) Endormir()
        {
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, Centre);
            var boss = Combattant(-1, 1, Enumerable.Range(0, 560).First(c => MapGeometry.Distance(Centre, c) == 6), Venerable);
            fight.AddPlayer(joueur);
            fight.AddOpponent(boss);
            return (fight, joueur, boss);
        }

        private static Task Lancer(FightInstance fight, Fighter lanceur, int sort, int grade, Fighter cible)
            => FightHandler.AplicarEfectosAsync(null, fight, lanceur, sort, grade, cible, EffectEngine.AlLanzar, cible.CellId);

        [Fact]
        public async Task Au_depart_il_dort_invulnerable_et_ne_peut_rien_lancer()
        {
            var (fight, _, boss) = Endormir();

            await Lancer(fight, boss, Sommeil, 3, boss);          // le sommeil du début de combat (passif 31108)

            Assert.True(boss.Buffs.TieneEstado(Endormi));
            Assert.True(boss.Buffs.TieneEstado(Invulnerable));
            Assert.All(SesSorts, s => Assert.False(SpellCriteria.Allows(boss, s, 1), $"{s} permis endormi"));
        }

        [Fact]
        public async Task La_mort_de_sa_Monture_le_reveille_pour_tout_le_combat()
        {
            var (fight, joueur, boss) = Endormir();
            await Lancer(fight, boss, Sommeil, 3, boss);

            await Lancer(fight, boss, MortDeLaMonture, 2, boss);    // ce que la Monture lance en mourant (31357, X)

            Assert.False(boss.Buffs.TieneEstado(Endormi));
            Assert.False(boss.Buffs.TieneEstado(Invulnerable));
            Assert.True(boss.Buffs.TieneEstado(Debloque));
            Assert.All(SesSorts, s => Assert.True(SpellCriteria.Allows(boss, s, 1), $"{s} refusé réveillé"));

            // La fin de tour (31108, TE) relance le sommeil par son grade 1, qui n'endort pas un débloqué (*e6484).
            await Lancer(fight, boss, Sommeil, 1, boss);
            Assert.False(boss.Buffs.TieneEstado(Endormi));
        }

        [Fact]
        public async Task La_Monture_tuee_lance_son_reveil_sur_le_Venerable()
        {
            var (fight, joueur, boss) = Endormir();
            await Lancer(fight, boss, Sommeil, 3, boss);
            var monture = fight.TurnOrder.FirstOrDefault(f => f.MonsterId == Monture)
                          ?? TousLesCombattants(fight).FirstOrDefault(f => f.MonsterId == Monture);
            Assert.True(monture != null, "le sommeil du départ n'a pas invoqué la Monture");

            await FightHandler.AplicarEfectosAsync(null, fight, joueur, 990120, 1, monture, EffectEngine.AlLanzar, monture.CellId,
                tirada: new[]
                {
                    new SpellEffect
                    {
                        EffectId = EffectEngine.MataAlObjetivo, EffectUid = 990120, TargetMask = "a,A", Triggers = "I",
                        Forma = 'P', Tamano = 1,
                    },
                });

            Assert.False(monture.IsAlive);
            Assert.True(boss.Buffs.TieneEstado(Debloque), "la mort de la Monture n'a rien lancé");
            Assert.False(boss.Buffs.TieneEstado(Endormi));
        }

        private static System.Collections.Generic.IEnumerable<Fighter> TousLesCombattants(FightInstance fight)
            => fight.TurnOrder.Concat(fight.Muertos);
    }
}
