using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;

namespace Astresang.Server.Securite.Controles;

/// <summary>
/// Étape D1b-54 : le sort lancé en combat doit être un sort que le combattant PORTE. Trouvé par
/// D1a-65 : le serveur acceptait n'importe quel identifiant de sort (une autre classe, un monstre,
/// la variante d'une paire que le personnage n'a pas choisie), au grade de son niveau.
/// </summary>
/// <remarks>
/// Ce qu'il porte, c'est ce que le serveur lui a envoyé dans la barre de combat (jyy), et rien
/// d'autre — le jeu officiel ne montre pas un sort non porté, le client honnête ne peut donc pas
/// le lancer :
/// <list type="bullet">
/// <item>un personnage : <see cref="FightSpellLayout.Current(int,int,long)"/>, la même liste que
/// sa barre (une moitié par paire selon ses choix, les sorts appris auprès d'un PNJ, le sort
/// d'administration si son compte y a droit) ;</item>
/// <item>une invocation qu'il joue : ses <see cref="Fighter.HechizosDeInvocado"/> (et ses
/// <see cref="Fighter.SpellIds"/> s'il en a) ;</item>
/// <item>un combattant fabriqué avec ses sorts (joueurs d'essai du banc) : ses
/// <see cref="Fighter.SpellIds"/>.</item>
/// </list>
/// Le coup d'arme (sort 0) passe toujours. Sans liste connue (invocation sans sort, session sans
/// classe comme celles du banc de rejeu), rien n'est comparé : un manque de données ne doit pas
/// empêcher de jouer.
/// </remarks>
public static class ControleSortsPortes
{
    /// <summary>Le coup d'arme, toujours dans la barre d'un joueur (FightProtocol.HechizoCuerpoACuerpo).</summary>
    public const int CoupDArme = Network.FightProtocol.HechizoCuerpoACuerpo;

    /// <summary>Le jugement seul : <paramref name="portes"/> null = pas de liste connue, accepté.</summary>
    public static Verdict Porte(int sort, IReadOnlyCollection<int>? portes)
    {
        if (sort == CoupDArme || portes == null) return Verdict.Oui;
        return portes.Contains(sort)
            ? Verdict.Oui
            : Verdict.Non($"sort {sort} absent des {portes.Count} sorts que porte le combattant");
    }

    /// <summary>
    /// Les sorts que porte ce combattant, ou null si on ne sait pas. <paramref name="race"/> est la
    /// classe du personnage de la session (0 = pas de personnage, banc de rejeu) et
    /// <paramref name="sortsDuPersonnage"/> sa barre, lue seulement si elle sert.
    /// </summary>
    public static IReadOnlyCollection<int>? SortsPortes(Fighter lanceur, int race, Func<IEnumerable<int>> sortsDuPersonnage)
    {
        if (lanceur.EsInvocado)
        {
            var siens = new HashSet<int>(lanceur.SpellIds);
            foreach (var (sort, _) in lanceur.HechizosDeInvocado) siens.Add(sort);
            return siens.Count == 0 ? null : siens;
        }
        if (lanceur.SpellIds.Count > 0) return new HashSet<int>(lanceur.SpellIds);
        if (race <= 0) return null;
        return new HashSet<int>(sortsDuPersonnage());
    }

    /// <summary>
    /// Le contrôle branché dans <c>FightHandler.CastAsync</c> : le lanceur est le personnage de la
    /// session ou une invocation qu'il joue. Un refus est noté par <see cref="Triches"/>.
    /// </summary>
    public static bool Accepte(Fighter lanceur, int sort)
    {
        if (sort == CoupDArme || !Allume()) return true;

        var portes = SortsPortes(lanceur, GameState.Breed, () =>
            FightSpellLayout.Current(GameState.Breed, GameState.CharacterLevel, SessionContext.Current.AccountId)
                .Spells.Select(s => s.Spell));
        return Triches.Juger($"Sort {sort}", Porte(sort, portes));
    }

    private static bool Allume()
    {
        try { return Reglages.ReglagesServeur.Booleen(ReglagesControles.SortsPortes); }
        catch (Exception) { return true; }   // réglages pas encore lus : le contrôle reste allumé
    }
}
