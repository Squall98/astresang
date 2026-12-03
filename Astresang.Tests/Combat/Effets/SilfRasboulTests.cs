using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-116 (point vu par le bot, D1a-82 tour 5) : Silf le Rasboul Majeur (1071) ramène les
    /// coups à 1. Ses données (world.db) lui donnent 200 % de résistance dans les cinq éléments ; la
    /// mécanique est dans ses sorts : Afeitado (1038) lui donne 2 PA à chaque retrait de PA (APA),
    /// Hololol (1039, 14 PA) fait baisser de 50 la résistance de l'élément qui le frappe et monter les
    /// autres. Ces tests jouent les vrais sorts de la base, de bout en bout.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class SilfRasboulTests
    {
        private const int Silf = 1071, Afeitado = 1038, Hololol = 1039;
        private const int CaracteristiquePA = 1;

        private static (FightInstance Fight, Fighter Silf, Fighter Joueur) Combat()
        {
            var fight = new FightInstance(1, 1);
            var silf = new Fighter
            {
                Id = -1, TeamId = 1, CellId = 300, IsMonster = true, MonsterId = Silf, Level = 110,
                MaxHP = 7000, CurrentHP = 7000, MaxAP = 8, CurrentAP = 8, MaxMP = 5, CurrentMP = 5,
                NeutralResPct = 200, EarthResPct = 200, FireResPct = 200, WaterResPct = 200, AirResPct = 200,
            };
            var joueur = new Fighter
            {
                Id = 10, TeamId = 0, CellId = 301, Level = 200, MaxHP = 5000, CurrentHP = 5000,
                MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6,
            };
            fight.AddOpponent(silf); fight.AddPlayer(joueur);
            return (fight, silf, joueur);
        }

        private static SpellEffect RetraitPA() => new()
        {
            EffectId = 168, EffectUid = 91, DiceNum = 1, Duration = 1, TargetMask = "A", Triggers = "I",
        };

        private static SpellEffect Terre(int des) => new() { EffectId = 97, EffectUid = 92, DiceNum = des, TargetMask = "A", Triggers = "I" };

        [Fact]
        public void Les_donnees_de_Silf_sont_celles_de_la_mecanique()
        {
            Assert.Equal(14, SpellEffects.GradoDe(Hololol, 110).Coste);
            Assert.Contains(SpellEffects.De(Afeitado, 1), e => e.EffectId == 111 && e.Triggers == EffectEngine.AlPerderPA);
            foreach (var (degats, baisse) in new[] { ("DE", 215), ("DW", 216), ("DA", 217), ("DF", 218) })
                Assert.Contains(SpellEffects.De(Hololol, 1), e => e.EffectId == baisse && e.Triggers == degats);
        }

        [Fact]
        public async Task Chaque_retrait_de_PA_donne_2_PA_a_Silf_sous_Afeitado()
        {
            var (fight, silf, joueur) = Combat();
            await FightHandler.AplicarEfectosAsync(null, fight, silf, Afeitado, 1, silf, EffectEngine.AlLanzar);
            int avant = silf.Buffs.De(CaracteristiquePA, fight.RoundNumber);

            await FightHandler.AplicarEfectosAsync(null, fight, joueur, 1, 1, silf, EffectEngine.AlLanzar,
                                                   tirada: new[] { RetraitPA() });

            Assert.Equal(avant + 2, silf.Buffs.Puestos
                .Where(b => b.EffectId == 111 && b.Caracteristica == CaracteristiquePA).Sum(b => b.Cuanto));
        }

        [Fact]
        public async Task Sous_Hololol_un_coup_de_terre_baisse_la_resistance_terre_de_Silf()
        {
            var (fight, silf, joueur) = Combat();
            await FightHandler.AplicarEfectosAsync(null, fight, silf, Hololol, 1, silf, EffectEngine.AlLanzar);
            int terreAvant = FightHandler.ResistanceDeLaCible(silf, ElementType.Earth, fight.RoundNumber);
            int feuAvant = FightHandler.ResistanceDeLaCible(silf, ElementType.Fire, fight.RoundNumber);

            await FightHandler.UnGolpeAsync(null, fight, joueur, 1, Terre(100), (int)ElementType.Earth, silf, 100, 0, false);

            Assert.Equal(terreAvant - 50, FightHandler.ResistanceDeLaCible(silf, ElementType.Earth, fight.RoundNumber));
            Assert.True(FightHandler.ResistanceDeLaCible(silf, ElementType.Fire, fight.RoundNumber) > feuAvant,
                        "les autres résistances montent");
        }
    }
}
