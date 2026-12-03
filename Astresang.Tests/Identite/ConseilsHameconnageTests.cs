using AstresangFix.Astresang;
using Xunit;

namespace Astresang.Tests.Identite;

public sealed class ConseilsHameconnageTests
{
    [Theory]
    [InlineData(979826u)]
    [InlineData(979827u)]
    [InlineData(979830u)]
    [InlineData(979833u)]
    [InlineData(979834u)]
    [InlineData(1003672u)]
    [InlineData(979844u)]
    [InlineData(996075u)]
    [InlineData(979847u)]
    [InlineData(990313u)]
    [InlineData(979851u)]
    [InlineData(979850u)]
    public void Les_conseils_du_client_sont_masques_par_cle(uint cle)
    {
        Assert.True(ConseilsHameconnage.Masquer(cle));
        Assert.True(ConseilsHameconnage.Masquer(cle.ToString()));
    }

    [Theory]
    [InlineData("ui.link.phishing", true)]
    [InlineData("ui.link.phishingTips", true)]
    [InlineData("ui.asia.link.phishing", true)]
    [InlineData("ui.link.secure", false)]
    [InlineData("967800", false)] // Info 670 de type 1 : alliance
    [InlineData("649765", false)] // Info 671 de type 0 : quête
    [InlineData("985354", false)] // Info 683 de type 1 : prisme
    [InlineData("phishing", false)]
    public void Seules_les_cles_exactes_sont_masquees(string cle, bool masque)
        => Assert.Equal(masque, ConseilsHameconnage.Masquer(cle));

    [Fact]
    public void Les_douze_conseils_du_tirage_client_sont_ecartes()
        => Assert.Empty(ConseilsHameconnage.FiltrerConseilsPeriodiques(Enumerable.Range(671, 12)));

    [Fact]
    public void Un_tirage_mixte_conserve_les_autres_messages_dans_leur_ordre()
        => Assert.Equal(new[] { 683, 670, 683 },
            ConseilsHameconnage.FiltrerConseilsPeriodiques(new[] { 683, 671, 670, 682, 683 }));
}
