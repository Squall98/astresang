using System.Security.Cryptography;
using Astresang.Server.Comptes.Briques;
using Xunit;

namespace Astresang.Tests.Comptes.Briques;

public sealed class TestsCodesEtEchecs
{
    private static CodeEmail Service(HorlogeEssai? horloge = null) => new(RandomNumberGenerator.GetBytes(32), horloge: horloge);
    private static string Faux(string code) => (code[0] == '0' ? "1" : "0") + code[1..];

    [Fact]
    public void EmailBonPuisDejaUtilise()
    {
        using var service = Service();
        var cree = service.Creer("compte", ButCodeEmail.NouveauPc);
        var resultat = service.Verifier(cree.Etat, "compte", ButCodeEmail.NouveauPc, cree.Code);
        Assert.Equal(ResultatVerificationCodeEmail.Bon, resultat.Resultat);
        Assert.True(resultat.NouvelEtat.Utilise);
        Assert.False(cree.Etat.Utilise);
        Assert.Equal(ResultatVerificationCodeEmail.DejaUtilise, service.Verifier(resultat.NouvelEtat, "compte", ButCodeEmail.NouveauPc, cree.Code).Resultat);
    }

    [Fact]
    public void EmailFauxPuisBon()
    {
        using var service = Service();
        var cree = service.Creer("compte", ButCodeEmail.NouveauPc);
        var faux = service.Verifier(cree.Etat, "compte", ButCodeEmail.NouveauPc, Faux(cree.Code));
        Assert.Equal(ResultatVerificationCodeEmail.Faux, faux.Resultat);
        Assert.Equal(2, faux.NouvelEtat.EssaisRestants);
        Assert.Equal(ResultatVerificationCodeEmail.Bon, service.Verifier(faux.NouvelEtat, "compte", ButCodeEmail.NouveauPc, cree.Code).Resultat);
    }

    [Fact]
    public void EmailTroisFauxEpuisent()
    {
        using var service = Service();
        var cree = service.Creer("compte", ButCodeEmail.Autre);
        EtatCodeEmail etat = cree.Etat;
        for (int i = 1; i <= 3; i++)
        {
            var resultat = service.Verifier(etat, "compte", ButCodeEmail.Autre, Faux(cree.Code));
            Assert.Equal(i == 3 ? ResultatVerificationCodeEmail.EssaisEpuises : ResultatVerificationCodeEmail.Faux, resultat.Resultat);
            Assert.Equal(3 - i, resultat.NouvelEtat.EssaisRestants);
            etat = resultat.NouvelEtat;
        }
        Assert.Equal(ResultatVerificationCodeEmail.EssaisEpuises, service.Verifier(etat, "compte", ButCodeEmail.Autre, cree.Code).Resultat);
    }

    [Theory]
    [InlineData(899, ResultatVerificationCodeEmail.Bon)]
    [InlineData(900, ResultatVerificationCodeEmail.Expire)]
    [InlineData(901, ResultatVerificationCodeEmail.Expire)]
    public void EmailExpiration(int secondes, ResultatVerificationCodeEmail attendu)
    {
        var horloge = new HorlogeEssai();
        using var service = Service(horloge);
        var cree = service.Creer("compte", ButCodeEmail.Autre);
        Assert.Equal(TimeSpan.FromMinutes(15), cree.Etat.ExpireLe - cree.Etat.CreeLe);
        horloge.Avancer(TimeSpan.FromSeconds(secondes));
        Assert.Equal(attendu, service.Verifier(cree.Etat, "compte", ButCodeEmail.Autre, cree.Code).Resultat);
    }

    [Theory]
    [InlineData("autre", ButCodeEmail.NouveauPc)]
    [InlineData("compte", ButCodeEmail.NouvelleIp)]
    public void EmailLieAuCompteEtBut(string compte, ButCodeEmail but)
    {
        using var service = Service();
        var cree = service.Creer("compte", ButCodeEmail.NouveauPc);
        Assert.Equal(ResultatVerificationCodeEmail.Faux, service.Verifier(cree.Etat, compte, but, cree.Code).Resultat);
    }

    [Theory]
    [InlineData("")][InlineData("12345")][InlineData("abcdef")][InlineData("１２３４５６")]
    public void EmailFormatInvalideConsommeEssai(string saisie)
    {
        using var service = Service();
        var cree = service.Creer("compte", ButCodeEmail.Autre);
        var resultat = service.Verifier(cree.Etat, "compte", ButCodeEmail.Autre, saisie);
        Assert.Equal(ResultatVerificationCodeEmail.Faux, resultat.Resultat);
        Assert.Equal(2, resultat.NouvelEtat.EssaisRestants);
    }

    [Fact]
    public void EmailEspacesAcceptes()
    {
        using var service = Service();
        var cree = service.Creer("compte", ButCodeEmail.Autre);
        Assert.Equal(ResultatVerificationCodeEmail.Bon, service.Verifier(cree.Etat, "compte", ButCodeEmail.Autre,
            " " + cree.Code[..3] + " " + cree.Code[3..] + " ").Resultat);
    }

    [Fact]
    public void EmailSixChiffresEtZerosEnTete()
    {
        using var service = Service();
        bool zeroVu = false;
        for (int i = 0; i < 1000; i++)
        {
            string code = service.Creer("compte", ButCodeEmail.Autre).Code;
            Assert.Matches("^[0-9]{6}$", code);
            zeroVu |= code[0] == '0';
        }
        Assert.True(zeroVu);
    }

    [Fact]
    public void EmailCopieCleEtAutreCle()
    {
        byte[] cle = RandomNumberGenerator.GetBytes(32);
        using var service = new CodeEmail(cle);
        var cree = service.Creer("compte", ButCodeEmail.Autre);
        RandomNumberGenerator.Fill(cle);
        Assert.Equal(ResultatVerificationCodeEmail.Bon, service.Verifier(cree.Etat, "compte", ButCodeEmail.Autre, cree.Code).Resultat);
        using var autre = new CodeEmail(cle);
        Assert.Equal(ResultatVerificationCodeEmail.Faux, autre.Verifier(cree.Etat, "compte", ButCodeEmail.Autre, cree.Code).Resultat);
    }

    [Fact]
    public void EmailReglagesEtDestruction()
    {
        using var service = new CodeEmail(RandomNumberGenerator.GetBytes(32), new() { Chiffres = 8, NombreEssais = 1, DureeValidite = TimeSpan.FromMinutes(2) });
        var cree = service.Creer("compte", ButCodeEmail.Autre);
        Assert.Equal(8, cree.Code.Length);
        Assert.Equal(ResultatVerificationCodeEmail.EssaisEpuises, service.Verifier(cree.Etat, "compte", ButCodeEmail.Autre, "x").Resultat);
        service.Dispose();
        Assert.Throws<ObjectDisposedException>(() => service.Creer("compte", ButCodeEmail.Autre));
    }

    [Fact]
    public void CaptchaCompteAuTroisieme()
    {
        var suivi = new SuiviEchecs();
        for (int i = 1; i <= 3; i++)
        {
            suivi.NoterEchec("COMPTE", null);
            Assert.Equal(i >= 3, suivi.Consulter("compte", null).CaptchaRequis);
            Assert.Equal(i, suivi.Consulter("compte", null).Echecs);
        }
    }

    [Fact]
    public void CaptchaIpEntreComptes()
    {
        var suivi = new SuiviEchecs();
        for (int i = 0; i < 3; i++) suivi.NoterEchec("compte" + i, "203.0.113.4");
        Assert.True(suivi.Consulter("nouveau", "203.0.113.4").CaptchaRequis);
        Assert.False(suivi.Consulter("compte0", "203.0.113.5").CaptchaRequis);
    }

    [Theory]
    [InlineData(4, 0)][InlineData(5, 1)][InlineData(9, 1)][InlineData(10, 5)][InlineData(15, 30)]
    public void EchecsPaliers(int nombre, int minutes)
    {
        var horloge = new HorlogeEssai();
        var suivi = new SuiviEchecs(horloge: horloge);
        for (int i = 0; i < nombre; i++) suivi.NoterEchec("compte", null);
        Assert.Equal(TimeSpan.FromMinutes(minutes), suivi.Consulter("compte", null).AttenteRestante);
        horloge.Avancer(TimeSpan.FromSeconds(30));
        Assert.Equal(TimeSpan.FromSeconds(Math.Max(0, minutes * 60 - 30)), suivi.Consulter("compte", null).AttenteRestante);
    }

    [Fact]
    public void EchecsOubliesApresFenetre()
    {
        var horloge = new HorlogeEssai();
        var suivi = new SuiviEchecs(horloge: horloge);
        for (int i = 0; i < 5; i++) suivi.NoterEchec("compte", "203.0.113.4");
        horloge.Avancer(TimeSpan.FromHours(1));
        Assert.Equal(new EtatEchecs(false, TimeSpan.Zero, 0), suivi.Consulter("compte", "203.0.113.4"));
        Assert.Equal(0, suivi.NombreEntrees);
    }

    [Fact]
    public void ReussiteRemetCompteEtDiminueIp()
    {
        var suivi = new SuiviEchecs();
        for (int i = 0; i < 3; i++) suivi.NoterEchec("compte", "203.0.113.4");
        suivi.NoterReussite("compte", "203.0.113.4");
        Assert.Equal(0, suivi.Consulter("compte", null).Echecs);
        Assert.Equal(2, suivi.Consulter(null, "203.0.113.4").Echecs);
        Assert.False(suivi.Consulter(null, "203.0.113.4").CaptchaRequis);
    }

    [Fact]
    public void IPv6RegroupePar64()
    {
        var suivi = new SuiviEchecs();
        suivi.NoterEchec(null, "2001:db8:1234:5678::1");
        suivi.NoterEchec(null, "2001:db8:1234:5678:ffff:ffff::2");
        suivi.NoterEchec(null, "2001:db8:1234:5678::3");
        Assert.True(suivi.Consulter(null, "2001:db8:1234:5678::abcd").CaptchaRequis);
        Assert.Equal(0, suivi.Consulter(null, "2001:db8:1234:5679::1").Echecs);
    }

    [Fact]
    public void IpV4MappeeRegroupee()
    {
        var suivi = new SuiviEchecs();
        suivi.NoterEchec(null, "::ffff:203.0.113.4");
        Assert.Equal(1, suivi.Consulter(null, "203.0.113.4").Echecs);
    }

    [Fact]
    public void MemoireBorneeEtPlusAnciensEvincer()
    {
        var suivi = new SuiviEchecs(new() { MaxEntrees = 4 });
        for (int i = 0; i < 1000; i++)
        {
            suivi.NoterEchec("compte" + i, "203.0.113.4");
            Assert.True(suivi.NombreEntrees <= 4);
        }
        Assert.Equal(0, suivi.Consulter("compte0", null).Echecs);
        Assert.Equal(1000, suivi.Consulter(null, "203.0.113.4").Echecs);
    }

    [Fact]
    public async Task HuitFilsSansPerte()
    {
        var suivi = new SuiviEchecs();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 1000; i++) suivi.NoterEchec("compte", "203.0.113.4");
        })));
        Assert.Equal(8000, suivi.Consulter("compte", null).Echecs);
        Assert.Equal(8000, suivi.Consulter(null, "203.0.113.4").Echecs);
    }

    [Fact]
    public void IpInvalideEtCompteAbsentSansEntree()
    {
        var suivi = new SuiviEchecs();
        suivi.NoterEchec(null, "pas-une-ip");
        suivi.NoterReussite(null, null);
        Assert.Equal(0, suivi.NombreEntrees);
    }

    [Theory]
    [InlineData("203.0.113.45", "203.0.x.x")]
    [InlineData("2001:db8:85a3::8a2e:370:7334", "2001:db8:85a3:x:x:x:x:x")]
    [InlineData("::ffff:1.2.3.4", "1.2.x.x")]
    [InlineData("127.0.0.1", "IP inconnue")][InlineData("::1", "IP inconnue")]
    [InlineData("::ffff:127.0.0.2", "IP inconnue")][InlineData("invalide", "IP inconnue")]
    public void MasquageIp(string ip, string attendu) => Assert.Equal(attendu, IpMasquee.Masquer(ip));
}
