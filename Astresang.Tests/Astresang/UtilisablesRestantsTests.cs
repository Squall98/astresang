using System.Collections.Generic;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-260 : le critère SC (type de serveur) se lit pour tout objet qui le nomme, pas seulement pour les
    /// potions d'expérience. Les objets des serveurs Temporis (SC=5) restent dans le sac d'un serveur classique.
    /// </summary>
    public sealed class UtilisablesRestantsTests
    {
        private static Equipment.ItemEffect E(int effet, long num, long side = 0, long valeur = 0)
            => new(effet, valeur, num, side);

        private static EtatUsage Etat(int? type) => new(200, 0, new Dictionary<int, int>(), 100) { TypeServeur = type };

        [Theory]
        [InlineData("SC=5&ST=7", true)]          // Corne de ralliement 27228
        [InlineData("SC=5", true)]               // Potion de changement de couleurs illimitée 27277
        [InlineData("PB!1035&(SC=3|Sc=3500)", true)]
        [InlineData("Sc=702", false)]            // Sc (minuscule) : un autre critère
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Le_type_de_serveur_se_lit_des_que_les_criteres_le_nomment(string? criteres, bool lu)
            => Assert.Equal(lu, UsageObjets.LitLeTypeDeServeur(new[] { E(2895, 50, 1, 300) }, criteres));

        [Fact]
        public void La_potion_d_experience_lit_toujours_le_type_de_serveur()
            => Assert.True(UsageObjets.LitLeTypeDeServeur(new[] { E(EffetPotionSurvoltee.PointsExperience, 0, 0, 50) }, ""));

        [Fact]
        public void La_boussole_est_inscrite_et_son_message_porte_le_type_simple_et_les_coordonnees()
        {
            Assert.NotNull(UsageObjets.Traitement(EffetBoussole.PositionneBoussole));
            var champs = Astresang.Server.Network.ProtoMessage.Parse(EffetBoussole.Boussole(3, 7)).Fields;
            Assert.DoesNotContain(champs, f => f.FieldNumber == 3);            // pas de membre de groupe
            var coords = Assert.Single(champs, f => f.FieldNumber == 4);
            var xy = Astresang.Server.Network.ProtoMessage.Parse(coords.BytesValue).Fields;
            Assert.Equal(3L, Assert.Single(xy, f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal(7L, Assert.Single(xy, f => f.FieldNumber == 2).VarIntValue);
        }

        [Fact]
        public void Une_boussole_connue_se_positionne_et_reste_dans_le_sac()
        {
            // Boussole de Mériana 14978 : 1162, DiceSide 186 (référence de carte du client). Sans toucher aux données
            // partagées de DonneesUsage (d'autres classes de tests les chargent en même temps).
            (long, int)? Refs(int id) => id == 186 ? (99356682L, 312) : null;
            var p = EffetBoussole.Prevoir(E(EffetBoussole.PositionneBoussole, 0, 186), Refs);
            Assert.Equal(1, p.Montant);
            Assert.True(p.Garde);
            var inconnue = EffetBoussole.Prevoir(E(EffetBoussole.PositionneBoussole, 0, 999), Refs);
            Assert.Equal(0, inconnue.Montant);
            Assert.Equal(MessageJeu.PasLesConditions, inconnue.SiRien);
        }
        [Fact]
        public void Un_objet_Temporis_reste_dans_le_sac_d_un_serveur_classique()
        {
            // Potion de changement de couleurs illimitée 27277 : 851 (non traité), 983, 209 x1 de 27277.
            var effets = new[] { E(851, 0), E(983, 0), E(EffetsSuite.DonneQuantite, 0, 1, 27277) };
            var classique = UsageObjets.Planifier(effets, "SC=5", Etat(0), false, (a, b) => b);
            Assert.NotNull(classique.Refus);
            Assert.Empty(classique.Actions);
            var temporis = UsageObjets.Planifier(effets, "SC=5", Etat(5), false, (a, b) => b);
            Assert.Null(temporis.Refus);
        }
    }
}




