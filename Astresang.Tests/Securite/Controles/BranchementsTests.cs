using Xunit;

namespace Astresang.Tests.Securite.Controles;

/// <summary>
/// Un contrôle qui n'est appelé nulle part ne protège rien : chaque endroit où le jeu annonce
/// quelque chose doit passer par son contrôle. Si un de ces tests saute après un rangement du
/// code, rebrancher l'appel plutôt que de retirer la ligne d'ici.
/// </summary>
public sealed class BranchementsTests
{
    private static string Raiz()
    {
        var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
        while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "Astresang.sln")))
            carpeta = carpeta.Parent;
        Assert.True(carpeta != null, "No se encuentra la raíz de la solución desde " + AppContext.BaseDirectory);
        return carpeta!.FullName;
    }

    [Theory]
    [InlineData("Handlers/FightHandler.cs", "ControleSorts.Accepte(")]
    [InlineData("Handlers/FightHandler.cs", "ControleSortsPortes.Accepte(")]
    [InlineData("Handlers/FightHandler.cs", "ControleMarche.DepartEnCombat(")]
    [InlineData("Handlers/WorldMoveHandler.cs", "ControleMarche.Accepte(")]
    [InlineData("Handlers/ZaapTravelHandler.cs", "ControleZaap.Accepte(")]
    [InlineData("Handlers/QuestHandler.cs", "ControleQuetes.Accepte(")]
    [InlineData("Handlers/CharacterSelectionHandler.cs", "ControleConnexion.LibererLaPlace(")]
    [InlineData("Handlers/EquipmentHandler.cs", "ControleEquipement.Accepte(")]
    [InlineData("Handlers/InteractiveActionHandler.cs", "ControleInteractifs.Accepte(")]
    [InlineData("Handlers/NpcHandler.cs", "ControleDialogue.Accepte(")]
    [InlineData("Handlers/GatheringHandler.cs", "ControleRecolte.ToujoursAPortee(")]
    [InlineData("Securite/Controles/ControleInteractifs.cs", "ControleRecolte.Accepte(")]
    public void Le_message_du_jeu_passe_par_son_controle(string fichier, string appel)
    {
        string ruta = Path.Combine(Raiz(), "Astresang.Server", fichier);
        Assert.True(File.Exists(ruta), "No está " + ruta);
        Assert.Contains(appel, File.ReadAllText(ruta));
    }
}
