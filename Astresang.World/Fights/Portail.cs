namespace Astresang.World.Fights;

/// <summary>Une marque de portail, conservée dans la photo du combat.</summary>
public sealed class Portail
{
    public int Id { get; init; }
    public long Proprietaire { get; init; }
    public int Equipe { get; init; }
    public int Case { get; init; }
    public int Sort { get; init; }
    public int Grade { get; init; }
    public int SortDePassage { get; init; }
    public int BonusBase { get; init; }
    public int BonusParCase { get; init; }
    public int ExpireRonde { get; init; }
    public int RouvreAuTour { get; set; }
    public int ToursDuProprietaireAvantReouverture { get; set; }
    public bool Ouvert => RouvreAuTour == 0 && ToursDuProprietaireAvantReouverture == 0;
}
