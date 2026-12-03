using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using static Astresang.Server.Ajouts.Expeditions.CatalogueExpeditions;

namespace Astresang.Server.Ajouts.Expeditions;

internal sealed class DialogueHomer(CatalogueExpeditions catalogue, ContratsExpedition contrats,
    Func<int, DungeonManager.Dungeon?> lireDonjon, Func<long, bool> carteConnue)
{
    internal static DialogueHomer Monde { get; } = new(Actuel, ContratsExpedition.Monde,
        DungeonManager.Get, carte => MapManager.GetMapInfo(carte) != null);

    internal sealed record Page(long Message, long[] Reponses, string? Parametre = null);
    internal readonly record struct Suite(Page? Page = null, LieuHomer? Destination = null, string? Avis = null);

    internal Page Accueil(long personnage, long carte)
    {
        if (catalogue.DeLaSalle(carte) != null)
            return new(catalogue.MessageAccueil, [catalogue.Quitter]);

        long[] reponses = contrats.Membre(personnage)
            ? [catalogue.DemanderOffres, catalogue.DemanderExplications]
            : [catalogue.DemanderExplications];
        return new(catalogue.MessageAccueil, reponses);
    }

    internal Suite Repondre(long personnage, int niveau, long carte, long message, long reponse)
    {
        if (catalogue.DeLaSalle(carte) is { } expeditionEnCours)
        {
            if (message != catalogue.MessageAccueil || reponse != catalogue.Quitter) return Refus("reponse");
            var actif = ContratEnSalle(personnage, expeditionEnCours, carte);
            var retour = HallDeRetour(actif);
            if (retour == null) return Refus("aucun_hall");
            if (catalogue.ConsommerEnQuittant && actif != null && !contrats.Consommer(actif)) return Refus("contrat");
            return new(Destination: retour);
        }

        if (catalogue.Hall(carte) == null) return Refus("hors_hall");
        if (message == catalogue.MessageAccueil && reponse == catalogue.DemanderExplications)
            return new(PageExplication(0));

        int explication = Array.FindIndex(catalogue.Explications, p => p.Message == message && p.Reponse == reponse);
        if (explication >= 0)
            return explication + 1 < catalogue.Explications.Length ? new(PageExplication(explication + 1)) : default;

        if (!contrats.Membre(personnage)) return Refus("sans_guilde");
        if (message == catalogue.MessageAccueil && reponse == catalogue.DemanderOffres)
            return new(Offres());

        if (message == catalogue.MessageOffres)
        {
            var choix = catalogue.Expeditions.FirstOrDefault(e => e.Selection == reponse);
            if (choix == null || !Disponible(choix)) return Refus("indisponible");
            contrats.Choisir(personnage, choix.Contrat);
            var choisi = contrats.Lire(personnage);
            if (choisi?.Contrat != choix.Contrat) return Refus("contrat");
            return new(Confirmation(choix, choisi));
        }

        var contrat = contrats.Lire(personnage);
        if (contrat == null) return Refus("sans_contrat");
        var expedition = catalogue.Expeditions.FirstOrDefault(e => e.Contrat == contrat.Contrat);
        if (expedition == null || !Disponible(expedition)) return Refus("indisponible");
        if (message == expedition.Confirmation)
        {
            if (reponse == expedition.Autre) return new(Offres());
            // Le message de retour dit « $map#1 » : le client attend une CARTE en paramètre. « PD173 » (relevé du client)
            // n'est pas lu comme un donjon et s'affichait « [0,0] » ; la salle gardée donne sa vraie carte (D1b-191).
            if (reponse == expedition.Reprendre && SalleGardee(expedition, contrat) is { } salle)
                return new(new Page(expedition.MessageRetour, [expedition.Retourner], ParametreDeRetour(salle)));
            if (reponse == expedition.Commencer)
                return Entrer(expedition, contrat, carte, niveau, expedition.Salles[0]);
        }

        if (message == expedition.MessageRetour && reponse == expedition.Retourner
            && SalleGardee(expedition, contrat) is { } gardee)
            return Entrer(expedition, contrat, carte, niveau, gardee);

        return Refus("reponse");
    }

    /// <summary>D1b-208 : un refus ferme le dialogue (pas de page) et dit sa raison au chat.</summary>
    private Suite Refus(string raison) => new(Avis: catalogue.Refus(raison));

    /// <summary>
    /// D1b-208 : ce qu'Homer dit au chat en ouvrant le dialogue. Sans guilde, la réponse « offres »
    /// n'est pas proposée : la raison est dite tout de suite, au lieu de laisser chercher.
    /// </summary>
    internal string? AvisAccueil(long personnage, long carte)
        => catalogue.DeLaSalle(carte) == null && catalogue.Hall(carte) != null && !contrats.Membre(personnage)
            ? catalogue.Refus("sans_guilde") : null;

    private Page PageExplication(int index)
    {
        var page = catalogue.Explications[index];
        return new(page.Message, [page.Reponse]);
    }

    private Page Offres() => new(catalogue.MessageOffres,
        catalogue.Expeditions.Where(Disponible).Select(e => e.Selection).ToArray());

    private bool Disponible(Expedition expedition)
        => catalogue.Offre(expedition) && lireDonjon(expedition.Donjon) is { } donjon
            && donjon.Rooms.SequenceEqual(expedition.Salles.Select(s => s.Carte))
            && expedition.Salles.All(s => carteConnue(s.Carte));

    private static Page Confirmation(Expedition expedition, ContratsExpedition.Actif actif)
        => new(expedition.Confirmation, SalleGardee(expedition, actif) == null
            ? [expedition.Commencer, expedition.Autre]
            : [expedition.Reprendre, expedition.Commencer, expedition.Autre]);

    private Suite Entrer(Expedition expedition, ContratsExpedition.Actif actif, long hall, int niveau, LieuHomer salle)
    {
        var donjon = lireDonjon(expedition.Donjon);
        if (donjon == null || !carteConnue(hall) || !carteConnue(salle.Carte)) return Refus("indisponible");
        if (niveau < donjon.MinLevel) return new(Confirmation(expedition, actif), Avis: catalogue.TexteNiveau);
        return contrats.Noter(actif, salle.Carte, hall) ? new(Destination: salle) : Refus("contrat");
    }

    internal LieuHomer? Victoire(long personnage, long carte)
    {
        var expedition = catalogue.DeLaSalle(carte);
        if (expedition == null || !Disponible(expedition)) return null;
        var actif = ContratEnSalle(personnage, expedition, carte);
        if (actif == null) return null;

        int indice = Array.FindIndex(expedition.Salles, s => s.Carte == carte);
        if (indice + 1 < expedition.Salles.Length)
        {
            var suivante = expedition.Salles[indice + 1];
            return contrats.Noter(actif, suivante.Carte, actif.Hall) ? suivante : null;
        }

        var retour = HallDeRetour(actif);
        return retour != null && contrats.Consommer(actif) ? retour : null;
    }

    /// <summary>
    /// Relecture D1b-197 (H3) : dans une salle d'expédition, seul un contrat valide (adhésion
    /// d'origine, bonne salle) permet d'engager ou de rejoindre un combat. Ailleurs, rien ne change.
    /// La sortie reste ouverte : Homer, dans chaque salle, ramène au hall même sans contrat.
    /// </summary>
    internal bool PeutCombattre(long personnage, long carte)
        => catalogue.Homer == 0 // module éteint : pas de table des contrats, comportement d'avant
           || catalogue.DeLaSalle(carte) is not { } expedition || ContratEnSalle(personnage, expedition, carte) != null;

    /// <summary>
    /// Relecture D1b-197 (M1) : le contrat s'écrit avant la position. Après une coupure entre les
    /// deux, le personnage revient sur une salle que son contrat n'attend plus (salle suivante notée,
    /// ou contrat consommé). Il est remis au hall du contrat (ou au premier hall connu) ; la salle
    /// gardée reste à reprendre par Homer. Null : rien à remettre en ordre.
    /// </summary>
    internal LieuHomer? RemiseEnOrdre(long personnage, long carte)
    {
        if (catalogue.Homer == 0 || catalogue.DeLaSalle(carte) == null || PeutCombattre(personnage, carte)) return null;
        var actif = contrats.Lire(personnage);
        return HallDeRetour(actif?.Hall != 0 ? actif : null);
    }

    internal LieuHomer? RetourSurDefaite(long personnage, long carte)
    {
        var expedition = catalogue.DeLaSalle(carte);
        return expedition == null ? null : HallDeRetour(ContratEnSalle(personnage, expedition, carte));
    }

    private ContratsExpedition.Actif? ContratEnSalle(long personnage, Expedition expedition, long carte)
    {
        var actif = contrats.Lire(personnage);
        return actif?.Contrat == expedition.Contrat && actif.Salle == carte ? actif : null;
    }

    private LieuHomer? HallDeRetour(ContratsExpedition.Actif? actif)
        => actif != null && catalogue.Hall(actif.Hall) is { } hall && carteConnue(hall.Carte)
            ? hall : catalogue.Halls.FirstOrDefault(h => carteConnue(h.Carte));

    /// <summary>Le paramètre de « $map#1 » du message de retour : l'identifiant de la carte de la salle gardée.</summary>
    internal static string ParametreDeRetour(LieuHomer salle) => salle.Carte.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static LieuHomer? SalleGardee(Expedition expedition, ContratsExpedition.Actif actif)
        => expedition.Salles.FirstOrDefault(s => s.Carte == actif.Salle);
}
