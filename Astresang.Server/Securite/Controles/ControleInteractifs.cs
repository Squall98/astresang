using Astresang.Server.Network;
using Astresang.World.Maps;

namespace Astresang.Server.Securite.Controles;

/// <summary>
/// Cliquer un élément de la carte (ressource, porte, zaap, atelier…). Le jeu fait marcher le
/// personnage jusqu'à l'élément avant d'envoyer le clic ; le serveur, lui, donnait la ressource ou
/// ouvrait la porte de n'importe où. L'élément doit maintenant être sur une case voisine (les huit
/// autour, comme la marche hors combat) : <see cref="PorteeMax"/> case au plus.
///
/// Exception mesurée par le bot testeur (D1a-42) : certaines ressources n'ont aucune case marchable à
/// côté, même avec la liste complète des cases (D1a-34 : 4 sur 41 au Pré d'Incarnam, posées au milieu
/// d'un décor). Le jeu y va au plus près ; on accepte donc aussi depuis la case marchable la plus
/// proche de l'élément (un pas de marge), jamais de plus loin.
///
/// Étape D1b-65 : une ressource se récolte aussi jusqu'à la portée de sa compétence, donnée du jeu
/// (<c>Skills.Range</c> : 10 pour la pêche, 1 pour le reste). Mesuré sur les 27 178 ressources
/// posées : 2 573 poissons sont à 3 cases ou plus de toute case marchable ; on pêche de la rive.
/// </summary>
public static class ControleInteractifs
{
    public const int PorteeMax = 1;

    /// <summary>Le pas de marge au-delà de la case marchable la plus proche (valeur de repli).</summary>
    public const int MargeParDefaut = 1;

    public static Verdict APortee(int casePerso, int caseElement, Func<int, bool>? marchable = null,
                                  int porteeCompetence = PorteeMax, int marge = MargeParDefaut)
    {
        int distance = Ecart(casePerso, caseElement);
        int seuil = Math.Max(PorteeMax, porteeCompetence);
        if (distance <= seuil) return Verdict.Oui;
        if (distance > PorteeMax && marchable != null)
        {
            int auPlusPres = int.MaxValue;
            for (int c = 0; c < MapGeometry.MaxCells; c++)
            {
                if (c != caseElement && marchable(c))
                    auPlusPres = Math.Min(auPlusPres, Ecart(c, caseElement));
            }
            if (auPlusPres != int.MaxValue) seuil = Math.Max(seuil, auPlusPres + Math.Max(0, marge));
        }
        return distance <= seuil
            ? Verdict.Oui
            : Verdict.Non($"élément sur la case {caseElement}, personnage sur la case {casePerso} ({distance} cases)");
    }

    /// <summary>Écart en cases, les huit directions comptant pour un pas.</summary>
    public static int Ecart(int a, int b)
    {
        var (ax, ay) = MapGeometry.CellToPoint(a);
        var (bx, by) = MapGeometry.CellToPoint(b);
        return Math.Max(Math.Abs(ax - bx), Math.Abs(ay - by));
    }

    /// <summary>Le contrôle branché dans <c>InteractiveActionHandler.UseAsync</c>.</summary>
    public static bool Accepte(long carte, int element)
    {
        int ici = SessionContext.State.CellId;
        if (ici <= 0 || element == 0) return true;   // sans position connue, on ne juge pas

        int caseElement = -1;
        foreach (var e in Managers.Interactives.ElementsOf(carte))
        {
            if (e.Id == element) { caseElement = e.Cell; break; }
        }
        if (caseElement < 0) return true;            // élément inconnu : la suite le refuse déjà

        // Une ressource se juge par le contrôle de récolte (étape D1b-81) : même règle, avec son
        // réglage, sa marge et la ligne « [Triche] Récolte ».
        if (Managers.Resources.TryGet(carte, element, out var ressource))
            return ControleRecolte.Accepte(carte, ici, ressource);

        return Triches.Juger($"Élément {element}",
                             APortee(ici, caseElement, c => ControleMarche.Marchable(carte, c), PorteeDe(carte, element)));
    }

    /// <summary>La portée de la compétence d'une ressource (donnée du jeu), sinon <see cref="PorteeMax"/>.</summary>
    public static int PorteeDe(long carte, int element)
    {
        if (Managers.Resources.TryGet(carte, element, out var ressource)
            && Managers.SkillManager.TryGet(ressource.SkillId, out var competence) && competence.Range > PorteeMax)
            return competence.Range;
        return PorteeMax;
    }
}
