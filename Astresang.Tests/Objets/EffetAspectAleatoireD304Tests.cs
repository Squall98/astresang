using System.Linq;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Ajouts.Transformations;
using Xunit;

namespace Astresang.Tests.Objets
{
    /// <summary>
    /// Étape D1b-304 : la Potion d'aspect aléatoire 20133 (effet 221 ×4) tire un des aspects 20200-20203 (149 + 811) ;
    /// 4053/4063 (ressources de raid) sont descriptifs. Données réelles de world.db et des apparences.
    /// </summary>
    /// <remarks>Même collection que ServiceTransformationsTests : elle change la base lue par le cache des modèles.</remarks>
    [Collection("transformations-en-base")]
    public sealed class EffetAspectAleatoireD304Tests
    {
        public EffetAspectAleatoireD304Tests() => ServiceTransformations.Vider();

        [Fact]
        public void La_potion_d_aspect_aleatoire_part_et_prevoit_ses_quatre_aspects()
        {
            var p = ObjetsNonCodesMesureTests.Plan(20133)!;
            Assert.Null(p.Refus);
            Assert.True(p.Consomme);
            Assert.Empty(p.Inconnus);
            Assert.All(p.Actions, a => Assert.Equal(EffetAspectAleatoire.QuYATIlDedans, a.Effet.Effect));
            Assert.Equal(new long[] { 20200, 20201, 20202, 20203 }, p.Actions.Select(a => a.Montant).OrderBy(x => x));
        }

        [Fact]
        public void Les_aspects_possibles_sont_les_quatre_modeles()
            => Assert.Equal(new[] { 20200, 20201, 20202, 20203 }, EffetAspectAleatoire.Aspects(20133).OrderBy(x => x));

        [Theory]
        [InlineData(20200, 1365)] [InlineData(20201, 1366)] [InlineData(20202, 1367)] [InlineData(20203, 1368)]
        public void L_aspect_tire_pose_son_apparence_pour_un_combat(int aspect, int apparence)
        {
            var e = EffetAspectAleatoire.EtatPour(3040, aspect, 1_000, 5);
            Assert.Equal(apparence, e.Apparence);
            Assert.Equal(0, e.Monstre);
            Assert.Equal(1, e.Combats);
            Assert.Equal(aspect, e.Objet);
            Assert.False(e.Vide);
        }

        [Theory]
        [InlineData(32467)] [InlineData(32469)] [InlineData(34334)] [InlineData(34341)]
        public void Les_ressources_de_raid_ne_sont_pas_des_effets_inconnus(int modele)
        {
            var p = ObjetsNonCodesMesureTests.Plan(modele)!;
            Assert.True(p.SansEffetConnu);
            Assert.Empty(p.Inconnus);
            Assert.Contains(4053, UsageObjets.Descriptifs);
            Assert.Contains(4063, UsageObjets.Descriptifs);
        }
    }
}
