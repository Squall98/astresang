using Astresang.Server.Comptes.Briques;
using Xunit;

namespace Astresang.Tests.Comptes.Briques;

/// <summary>Tests ajoutés à la relecture de sécurité (DP-04-03).</summary>
public sealed class TestsRelectureClaude
{
    [Fact]
    public void EmailMemeAdresseEnFormesUnicodeDifferentes()
    {
        var normalisation = new NormalisationEmail();
        var composee = normalisation.Analyser("josé@exemple.fr");
        var decomposee = normalisation.Analyser("josé@exemple.fr");
        Assert.True(decomposee.Valide, decomposee.Raison);
        Assert.Equal(composee.Canonique, decomposee.Canonique);
    }

    [Theory]
    [InlineData("a,b@exemple.fr")]
    [InlineData("a;b@exemple.fr")]
    [InlineData("a<b@exemple.fr")]
    [InlineData("a>b@exemple.fr")]
    [InlineData("a(b)@exemple.fr")]
    [InlineData("a:b@exemple.fr")]
    [InlineData(".jean@exemple.fr")]
    [InlineData("jean.@exemple.fr")]
    [InlineData("je..an@exemple.fr")]
    [InlineData("jean\r\nBcc: x@exemple.fr")]
    public void EmailCaracteresDangereuxRefuses(string adresse) =>
        Assert.False(new NormalisationEmail().Analyser(adresse).Valide);

    [Theory]
    [InlineData("o'brien@exemple.fr")]
    [InlineData("jean_dupont-2@exemple.fr")]
    [InlineData("a.b.c@exemple.fr")]
    public void EmailCaracteresPermisAcceptes(string adresse) =>
        Assert.True(new NormalisationEmail().Analyser(adresse).Valide);

    [Fact]
    public void MotDePasseEnormeRefuseSansCalcul()
    {
        var resultat = new ForceMotDePasse().Evaluer(new string('a', 1_000_000));
        Assert.False(resultat.Acceptable);
        Assert.Equal(NiveauForce.TresFaible, resultat.Niveau);
    }

    [Fact]
    public void PalierPlusLongQueLaFenetreRefuse() =>
        Assert.Throws<ArgumentException>(() => new SuiviEchecs(new ReglagesEchecs
        {
            Fenetre = TimeSpan.FromMinutes(10),
            Paliers = new[] { new PalierEchecs(5, TimeSpan.FromMinutes(30)) }
        }));
}
