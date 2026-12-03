using Astresang.Server.Network;

namespace Astresang.Server.Securite.Controles;

/// <summary>
/// Les réponses de dialogue qui rapportent sans dépendre de la phrase affichée (la montagne de
/// kamas : 50 M de kamas). Le serveur payait sur le seul numéro de réponse, sans conversation
/// ouverte : un jeu modifié qui renvoyait ce numéro en boucle gagnait 50 M à chaque fois, où qu'il
/// soit. Il faut maintenant parler au PNJ, et que ce PNJ propose cette réponse.
/// </summary>
public static class ControleDialogue
{
    public static Verdict Recompense(int pnjOuvert, IReadOnlyCollection<long> reponsesDuPnj, long reponse)
    {
        if (pnjOuvert == 0) return Verdict.Non($"réponse {reponse} sans conversation ouverte");
        if (!reponsesDuPnj.Contains(reponse))
            return Verdict.Non($"réponse {reponse}, que le PNJ {pnjOuvert} ne propose pas");
        return Verdict.Oui;
    }

    /// <summary>
    /// Une réponse de porte de donjon (étape D1a-44) : sans conversation ouverte, la porte
    /// s'ouvrait sur n'importe quel numéro envoyé depuis la carte d'entrée, clé prise ou non.
    /// </summary>
    public static Verdict PorteDeDonjon(int pnjOuvert, long reponse)
        => pnjOuvert == 0
            ? Verdict.Non($"réponse {reponse} à une porte de donjon sans conversation ouverte")
            : Verdict.Oui;

    /// <summary>
    /// Un achat par dialogue (étape D1a-44) : la réponse doit être une de celles de la phrase
    /// affichée par le PNJ avec qui l'on parle.
    /// </summary>
    public static Verdict Achat(int pnjOuvert, bool proposeeParLaPhrase, long reponse)
    {
        if (pnjOuvert == 0) return Verdict.Non($"achat {reponse} sans conversation ouverte");
        if (!proposeeParLaPhrase) return Verdict.Non($"achat {reponse}, que la phrase du PNJ {pnjOuvert} ne propose pas");
        return Verdict.Oui;
    }

    /// <summary>Le contrôle branché dans <c>NpcHandler.ReplyAsync</c>, avant de payer.</summary>
    public static bool Accepte(int pnjOuvert, long reponse)
    {
        var reponses = Managers.Npcs.TemplateOf(pnjOuvert)?.Replies ?? Array.Empty<long>();
        return Triches.Juger("Dialogue", Recompense(pnjOuvert, reponses, reponse));
    }
}
