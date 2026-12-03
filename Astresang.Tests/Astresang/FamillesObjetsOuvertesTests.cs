using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Ajouts;

public sealed class FamillesObjetsOuvertesTests
{
    // Relecture D1b-192 (B2) : l'âme capturée (4057) a sa mécanique depuis D1b-181. Son plan prévoit le débit,
    // et c'est le contrôle d'avant débit (salle, modèle, groupe) qui la garde dans le sac hors arène
    // (Combat/AreneDAmesTests : refus sans débit, puis une seule pierre débitée).
    [Fact]
    public void L_ame_capturee_a_sa_mecanique_et_un_controle_avant_le_debit()
    {
        var etat = new EtatUsage(100, 0, new Dictionary<int, int>(), 100);
        var plan = UsageObjets.Planifier([new Equipment.ItemEffect(4057, 0, 4, 466)], "", etat, false);

        Assert.True(plan.Consomme);
        Assert.NotNull(Assert.Single(plan.Actions).Traitement.Preparer);
    }

    [Theory]
    [InlineData("Gemme spirituelle", 628, 31, 5, 0)]
    [InlineData("Bonus temporaire", 2833, 60, 0, 0)]
    [InlineData("Prisme", 513, 1, 0, 0)]
    [InlineData("Garde", 731, 0, 1, 0)]
    [InlineData("Pierre précieuse", 4063, 4, 0, 0)]
    [InlineData("Téléportation de zone", 1155, 170, 0, 0)]
    [InlineData("Résurrection collective", 645, 1000, 0, 0)]
    [InlineData("Altération de quête", 350, 0, 0, 0)]
    [InlineData("Montre", 1177, 0, 0, 0)]
    // « Boussole » (1162) : traitée depuis D1b-260 (EffetBoussole, UtilisablesRestantsTests).
    // « Changement de classe » (854) : traité depuis D1b-296 (EffetsRemodelage, ChangementClasse.RemodelageTests).
    // « Fée chercheuse » (4031), « Émoticônes » (2797), « Combat d'objet » (621, et 905) : traités depuis D1b-304
    // (EffetFeeArchimonstre, EffetPackSmileys, EffetCombatObjet ; Objets.EffetsNonCodesD304Tests).
    // « Cadeau » (1082), « Étiquette » (1087), « Renommage de guilde » (1107, et 725, 1108) : traités depuis D1b-306
    // (Emballage.EffetsEmballage, Guilde.PotionsGuilde ; Objets.EmballageGuildeD306Tests).
    public void Un_effet_seul_en_attente_de_mecanique_ne_consomme_pas_l_objet(
        string famille, int effet, long valeur, long de, long face)
    {
        var etat = new EtatUsage(100, 0, new Dictionary<int, int>(), 100);
        var plan = UsageObjets.Planifier([new Equipment.ItemEffect(effet, valeur, de, face)], "", etat, false);

        Assert.False(plan.Consomme, famille);
        Assert.Empty(plan.Actions);
    }
}
