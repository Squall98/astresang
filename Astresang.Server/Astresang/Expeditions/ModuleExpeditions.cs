using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.Expeditions;

internal sealed class ModuleExpeditions : IFournitModules
{
    public IEnumerable<ModuleDemarrage> Modules()
    {
        yield return new ModuleDemarrage("Expeditions", "contrats et parcours d’Homer Cenaire", Demarrer)
        {
            Essentiel = true,
            Apres = ["Database", "Dungeons", "Maps", "Npcs"],
        };
    }

    private static void Demarrer()
    {
        var catalogue = CatalogueExpeditions.Actuel;
        if (catalogue.Homer == 0) return;
        ContratsExpedition.Monde.Initialiser();
        FightEvents.RetourApresVictoire -= ApresVictoire;
        FightEvents.RetourApresVictoire += ApresVictoire;
        Console.WriteLine($"[Expéditions] {catalogue.Expeditions.Length} contrats, {catalogue.Halls.Length} halls.");
    }

    private static void ApresVictoire(SortieCombat sortie)
    {
        var lieu = DialogueHomer.Monde.Victoire(sortie.Personnage, sortie.CarteDuCombat);
        if (lieu != null)
            sortie.Destination = new RetourDefaite.Lieu(lieu.Carte, TeleportHandler.RouteLanding(lieu.Carte, lieu.Arrivee));
    }
}
