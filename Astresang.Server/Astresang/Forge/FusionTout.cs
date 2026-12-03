using Astresang.Server.Managers;
using ItemEffect = Astresang.Server.Managers.Equipment.ItemEffect;

namespace Astresang.Server.Ajouts.Forge;

/// <summary>
/// « Fusionner tout » du jeu branché sur la forge lisible (étape D1b-64) : le nombre de runes demandé
/// par le jeu (<c>kdx</c> sur une table de forgemagie) est posé une à une par <c>WorkshopHandler</c>,
/// avec les règles de <see cref="MoteurForge.FusionnerTout"/> pour savoir quand s'arrêter :
/// <list type="bullet">
/// <item>la rune est refusée (niveau, limite des 101, seconde exo…) : rien n'est dépensé ;</item>
/// <item>une ligne a baissé et la case « S'arrêter si une ligne baisse » est cochée ;</item>
/// <item>l'exo est posée ;</item>
/// <item>la ligne a atteint son maximum, si elle partait en dessous (réglage <c>forge.fusion_tout_arret_max</c>) ;
/// une ligne déjà au maximum continue en over jusqu'à un refus ou une baisse.</item>
/// </list>
/// </summary>
public static class FusionTout
{
    /// <summary>Le nombre de runes à poser : la demande du jeu, bornée par le sac et par le réglage <c>forge.fusion_tout_max</c>.</summary>
    public static int Nombre(int demande, int dansLeSac) => Math.Max(1, Math.Min(Math.Min(demande, dansLeSac), ReglagesForge.FusionToutMax()));

    /// <summary>Si la ligne de cette rune est sous son maximum (faux pour une exo ou une ligne absente).</summary>
    public static bool SousLeMax(Forgemagic.Template t, IReadOnlyList<ItemEffect> effets, int effetRune)
    {
        var o = ForgeServeur.Objet(t);
        int i = ForgeServeur.IndexDe(o, effetRune);
        if (i < 0) return false;
        long valeur = effets.Where(e => e.Effect == effetRune && e.Text == null && e.DiceNum == 0 && e.DiceSide == 0).Sum(e => e.Value);
        return valeur < o.Lignes[i].Max;
    }

    /// <summary>Pourquoi « Fusionner tout » s'arrête après cette rune ; null pour continuer.</summary>
    /// <param name="effetsApres">Les effets de l'objet après la rune.</param>
    /// <param name="partiSousLeMax">Si la ligne était sous son maximum avant la première rune.</param>
    public static string? Arret(Forgemagic.Template t, IReadOnlyList<ItemEffect> effetsApres, int effetRune,
                                Forgemagic.Result r, bool arretSiBaisse, bool partiSousLeMax)
    {
        if (r.Refusal != null) return "rune bloquée (" + r.Refusal + ")";
        if (arretSiBaisse && r.Lost.Count > 0)
            return "arrêt : " + string.Join(", ", r.Lost.Keys.Select(ForgeServeur.NomDe)) + " a baissé";
        bool exo = ForgeServeur.IndexDe(ForgeServeur.Objet(t), effetRune) < 0 && ForgeServeur.ExoDe(effetRune) != null;
        if (exo && r.Succeeded) return "exo posée";
        if (partiSousLeMax && ReglagesForge.FusionToutArretMax() && !exo && !SousLeMax(t, effetsApres, effetRune))
            return "maximum atteint";
        return null;
    }

    /// <summary>Si la ligne de chat de fin est écrite (réglage <c>forge.messages</c>).</summary>
    public static bool AvecMessages() => ReglagesForge.AvecMessages();

    /// <summary>La ligne de chat à la fin de « Fusionner tout ».</summary>
    public static string Bilan(int posees, int reussies, string? fin)
        => $"Forge : « Fusionner tout » : {posees} rune{(posees > 1 ? "s" : "")} posée{(posees > 1 ? "s" : "")}, " +
           $"{reussies} réussie{(reussies > 1 ? "s" : "")}" + (string.IsNullOrEmpty(fin) ? "." : $" ; {fin}.");
}
