using Astresang.World.Quests;

namespace Astresang.Server.Securite.Controles;

/// <summary>
/// Les objectifs de quête que le jeu dit finis (idw). Le jeu a le dernier mot seulement sur ce que
/// le serveur ne voit pas (le texte libre : « cliquer sur l'interface »). Ce que le serveur compte
/// lui-même — vaincre des monstres, parler à un PNJ, apporter ou montrer des objets, découvrir une
/// carte, et les objectifs reliés à une action par <c>QuestBindings</c> — ne se valide plus sur la
/// parole du jeu : un jeu modifié terminait « tuer 10 monstres » sans combattre.
/// </summary>
public static class ControleQuetes
{
    private static readonly HashSet<int> CompteParLeServeur = new()
    {
        1, QuestCatalogue.ShowItems, QuestCatalogue.BringItems, 9, 12,          // PNJ (QuestCatalogue.NpcTypes)
        QuestCatalogue.DiscoverMap, QuestCatalogue.DiscoverArea,                  // découvertes
        QuestCatalogue.BeatInOneFight, QuestCatalogue.BeatAnywhere, QuestCatalogue.BeatOnMap,  // combats
    };

    public static Verdict ObjectifDitParLeClient(int typeObjectif, bool compteParLeServeur)
    {
        if (CompteParLeServeur.Contains(typeObjectif))
            return Verdict.Non($"objectif de type {typeObjectif}, que seul le serveur valide");
        if (compteParLeServeur)
            return Verdict.Non("objectif relié à une action que le serveur suit lui-même");
        return Verdict.Oui;
    }

    /// <summary>Le contrôle branché dans <c>QuestHandler.ObjectiveAsync</c>.</summary>
    public static bool Accepte(int quete, int objectif)
    {
        var run = Managers.Quests.Log?.Run(quete);
        var etape = run == null ? null : Managers.Quests.Book?.Step(run.StepId);
        var lui = etape?.Objectives.FirstOrDefault(o => o.Id == objectif);
        if (lui == null) return true;   // QuestLog.Tick refuse déjà ce qui n'est pas de l'étape en cours

        bool relie = Managers.Quests.Bindings.Of(objectif) != null
                     || Managers.Quests.IsWaveFightObjective(objectif);   // fermé par son combat à vagues (D1a-35)
        return Triches.Juger($"Quête {quete}, objectif {objectif}",
                             ObjectifDitParLeClient(lui.TypeId, relie));
    }
}
