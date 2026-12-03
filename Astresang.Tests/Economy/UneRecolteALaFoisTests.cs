using System.IO;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Economy;

/// <summary>
/// Étape D1b-87 : une seule récolte à la fois par personnage (réglage <c>recolte.une_a_la_fois</c>),
/// et le poisson attendu d'une pêche est celui que le serveur place sur l'élément (« elementos »).
/// </summary>
[Collection("Réglages du serveur")]
public sealed class UneRecolteALaFoisTests : System.IDisposable
{
    private const long Perso = 880001;
    private const long Carte = 990000101;
    private readonly ServiceReglages _reglages;

    public UneRecolteALaFoisTests()
    {
        _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
        ReglagesServeur.Remplacer(_reglages);
        RecolteEnCours.Vider();
    }

    public void Dispose()
    {
        RecolteEnCours.Vider();
        ReglagesServeur.Remplacer(null);
    }

    [Fact]
    public void Une_deuxieme_recolte_pendant_le_geste_est_refusee()
    {
        Assert.True(RecolteEnCours.Commencer(Perso, Carte, 11, out _));
        Assert.False(RecolteEnCours.Commencer(Perso, Carte, 12, out var enCours));
        Assert.Equal((Carte, 11), enCours);
        Assert.Contains("une récolte à la fois", RecolteEnCours.Motif(12, Carte, enCours));
    }

    [Fact]
    public void La_recolte_suivante_passe_une_fois_la_premiere_finie_ou_annulee()
    {
        Assert.True(RecolteEnCours.Commencer(Perso, Carte, 11, out _));
        RecolteEnCours.Finir(Perso, Carte, 11);
        Assert.False(RecolteEnCours.EnCours(Perso));
        Assert.True(RecolteEnCours.Commencer(Perso, Carte, 12, out _));
    }

    [Fact]
    public void Finir_une_autre_recolte_ne_libere_pas_celle_en_cours()
    {
        Assert.True(RecolteEnCours.Commencer(Perso, Carte, 11, out _));
        RecolteEnCours.Finir(Perso, Carte, 12);
        Assert.True(RecolteEnCours.EnCours(Perso));
    }

    [Fact]
    public void Deux_personnages_recoltent_chacun_la_leur()
    {
        Assert.True(RecolteEnCours.Commencer(Perso, Carte, 11, out _));
        Assert.True(RecolteEnCours.Commencer(Perso + 1, Carte, 12, out _));
    }

    [Fact]
    public void Une_recolte_restee_sur_une_carte_quittee_ne_bloque_pas()
    {
        Assert.True(RecolteEnCours.Commencer(Perso, Carte, 11, out _));
        Assert.True(RecolteEnCours.Commencer(Perso, Carte + 1, 5, out _));
        // La fin de l'ancienne (annulée : carte quittée) ne libère pas la nouvelle.
        RecolteEnCours.Finir(Perso, Carte, 11);
        Assert.False(RecolteEnCours.Commencer(Perso, Carte + 1, 6, out _));
    }

    [Fact]
    public void Le_reglage_eteint_laisse_tout_passer_et_est_signale_dangereux()
    {
        Assert.True(RecolteEnCours.Active);
        Assert.True(_reglages.Changer(ReglagesUneRecolte.UneALaFois, "false", "test").Ok);
        Assert.False(RecolteEnCours.Active);
        Assert.True(RecolteEnCours.Commencer(Perso, Carte, 11, out _));
        Assert.True(RecolteEnCours.Commencer(Perso, Carte, 12, out _));
        Assert.Contains(_reglages.Dangereux(), d => d.Reglage.Cle == ReglagesUneRecolte.UneALaFois);
    }

    /// <summary>
    /// Les pêches que la fiche du bot attendait mal (campagne D1b-81) : le serveur donne l'espèce de
    /// l'élément, toujours la même, pas un tirage. La fiche refaite lit la même donnée.
    /// </summary>
    [Theory]
    [InlineData(68420103L, 492340, 1844)]
    [InlineData(72619523L, 475491, 1805)]
    [InlineData(84412416L, 492771, 1750)]
    [InlineData(88086802L, 501506, 598)]
    [InlineData(88213261L, 493499, 603)]
    [InlineData(204999170L, 519271, 16465)]
    [InlineData(205521415L, 519337, 1847)]
    public void Une_peche_donne_le_poisson_que_le_serveur_place_sur_l_element(long carte, int element, int poisson)
    {
        string ruta = Paths.Resolve("recursos_3.6.10.10.json");
        if (!File.Exists(ruta)) return;
        using var doc = JsonDocument.Parse(File.ReadAllText(ruta));
        var propios = Resources.LeerElementos(doc.RootElement);
        Assert.True(propios.TryGetValue((carte, element), out var espece));
        Assert.Equal(poisson, espece.ItemId);
        Assert.Equal(36, espece.JobId);
    }
}
