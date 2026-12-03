using Astresang.Server.Reglages;

namespace Astresang.Server.Securite.Controles;

/// <summary>Réglages des contrôles ajoutés par l'étape D1a-44.</summary>
internal sealed class ReglagesControles : IDeclareReglages
{
    public const string VitesseMarche = "triche.marche_ms_par_case";
    public const string SortsPortes = "triche.sorts_portes";
    public const string DistanceRecolte = "triche.distance_recolte";
    public const string MargeRecolte = "triche.distance_recolte_marge";

    public IEnumerable<Reglage> Declarer()
    {
        // Le jeu court à 150 ms la case au mieux (diagonale verticale) ; 60 ms laisse plus du
        // double de marge à un joueur honnête et arrête un jeu modifié qui se téléporte.
        yield return Reglage.Nombre(VitesseMarche, "Contrôles",
            "Temps minimal (ms) pour marcher une case hors combat ; un chemin plus rapide est refusé (0 = pas de contrôle).",
            60, 0, 1000) with
        {
            Dangereux = v => long.Parse(v) == 0,
            PourquoiDangereux = "sans ce contrôle, un jeu modifié peut traverser une carte instantanément",
        };

        // Étape D1b-54 : un sort lancé en combat doit être dans la barre que le serveur a envoyée.
        yield return Reglage.OuiNon(SortsPortes, "Contrôles",
            "Refuser en combat un sort que le combattant ne porte pas (autre classe, variante non choisie, sort de monstre).",
            true) with
        {
            Dangereux = v => v == "false",
            PourquoiDangereux = "sans ce contrôle, un jeu modifié peut lancer n'importe quel sort, même d'une autre classe ou d'un monstre",
        };

        // Étape D1b-81 : une ressource se récolte à portée (case voisine, portée de la compétence,
        // ou case marchable la plus proche plus la marge), au clic et encore à la fin du geste.
        yield return Reglage.OuiNon(DistanceRecolte, "Contrôles",
            "Refuser une récolte faite de trop loin, et l'annuler si le personnage s'éloigne pendant le geste.",
            true) with
        {
            Dangereux = v => v == "false",
            PourquoiDangereux = "sans ce contrôle, un jeu modifié peut récolter de n'importe où sur la carte, ou plusieurs ressources à la fois",
        };

        // Un pas de marge : la case où le serveur sait le personnage peut avoir une case d'écart
        // avec celle d'où le jeu envoie le clic. 0 = seulement depuis la case la plus proche.
        yield return Reglage.Nombre(MargeRecolte, "Contrôles",
            "Cases acceptées en plus de la case marchable la plus proche d'une ressource sans case marchable à côté.",
            ControleInteractifs.MargeParDefaut, 0, 5);
    }
}
