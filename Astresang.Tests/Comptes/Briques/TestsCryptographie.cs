using System.Security.Cryptography;
using System.Text;
using Astresang.Server.Comptes.Briques;
using Xunit;

namespace Astresang.Tests.Comptes.Briques;

public sealed class HorlogeEssai : TimeProvider
{
    private DateTimeOffset instant;
    public HorlogeEssai(long secondes = 1234567890) => instant = DateTimeOffset.FromUnixTimeSeconds(secondes);
    public override DateTimeOffset GetUtcNow() => instant;
    public void Avancer(TimeSpan duree) => instant += duree;
}

public sealed class TestsCryptographie
{
    private static readonly byte[] SecretRfc = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory]
    [InlineData("", "")]
    [InlineData("f", "MY======")]
    [InlineData("fo", "MZXQ====")]
    [InlineData("foo", "MZXW6===")]
    [InlineData("foob", "MZXW6YQ=")]
    [InlineData("fooba", "MZXW6YTB")]
    [InlineData("foobar", "MZXW6YTBOI======")]
    public void Base32VecteursRfc(string clair, string encode)
    {
        Assert.Equal(encode, Base32.Encoder(Encoding.ASCII.GetBytes(clair), true));
        Assert.Equal(encode.TrimEnd('='), Base32.Encoder(Encoding.ASCII.GetBytes(clair)));
        Assert.Equal(clair, Encoding.ASCII.GetString(Base32.Decoder(encode)));
        Assert.Equal(clair, Encoding.ASCII.GetString(Base32.Decoder(encode.TrimEnd('=').ToLowerInvariant())));
    }

    [Theory]
    [InlineData("!")][InlineData("M")][InlineData("MZX")][InlineData("MZXW6Y")]
    [InlineData("MZ======")][InlineData("MY=")][InlineData("MY======A")][InlineData("========")]
    public void Base32RefuseMalforme(string texte) => Assert.Throws<FormatException>(() => Base32.Decoder(texte));

    [Fact]
    public void Base32AccepteSeparateurs() => Assert.Equal("foo", Encoding.ASCII.GetString(Base32.Decoder("mz-xw 6===\n")));

    [Fact]
    public void Base32AllerRetourBinaire()
    {
        for (int taille = 0; taille < 100; taille++)
        {
            byte[] octets = RandomNumberGenerator.GetBytes(taille);
            Assert.Equal(octets, Base32.Decoder(Base32.Encoder(octets, true)));
        }
    }

    [Theory]
    [InlineData(0, "755224")][InlineData(1, "287082")][InlineData(2, "359152")]
    [InlineData(3, "969429")][InlineData(4, "338314")][InlineData(5, "254676")]
    [InlineData(6, "287922")][InlineData(7, "162583")][InlineData(8, "399871")][InlineData(9, "520489")]
    public void HotpVecteursRfc(long compteur, string attendu) => Assert.Equal(attendu, new Totp().Calculer(SecretRfc, compteur));

    [Theory]
    [InlineData(59L, AlgorithmeTotp.SHA1, "94287082")]
    [InlineData(1111111109L, AlgorithmeTotp.SHA1, "07081804")]
    [InlineData(1111111111L, AlgorithmeTotp.SHA1, "14050471")]
    [InlineData(1234567890L, AlgorithmeTotp.SHA1, "89005924")]
    [InlineData(2000000000L, AlgorithmeTotp.SHA1, "69279037")]
    [InlineData(20000000000L, AlgorithmeTotp.SHA1, "65353130")]
    [InlineData(59L, AlgorithmeTotp.SHA256, "46119246")]
    [InlineData(1111111109L, AlgorithmeTotp.SHA256, "68084774")]
    [InlineData(1111111111L, AlgorithmeTotp.SHA256, "67062674")]
    [InlineData(1234567890L, AlgorithmeTotp.SHA256, "91819424")]
    [InlineData(2000000000L, AlgorithmeTotp.SHA256, "90698825")]
    [InlineData(20000000000L, AlgorithmeTotp.SHA256, "77737706")]
    [InlineData(59L, AlgorithmeTotp.SHA512, "90693936")]
    [InlineData(1111111109L, AlgorithmeTotp.SHA512, "25091201")]
    [InlineData(1111111111L, AlgorithmeTotp.SHA512, "99943326")]
    [InlineData(1234567890L, AlgorithmeTotp.SHA512, "93441116")]
    [InlineData(2000000000L, AlgorithmeTotp.SHA512, "38618901")]
    [InlineData(20000000000L, AlgorithmeTotp.SHA512, "47863826")]
    public void TotpVecteursRfc(long secondes, AlgorithmeTotp algorithme, string attendu)
    {
        string secret = algorithme switch
        {
            AlgorithmeTotp.SHA1 => "12345678901234567890",
            AlgorithmeTotp.SHA256 => "12345678901234567890123456789012",
            _ => "1234567890123456789012345678901234567890123456789012345678901234"
        };
        var totp = new Totp(new() { Chiffres = 8, Algorithme = algorithme });
        Assert.Equal(attendu, totp.CalculerA(Encoding.ASCII.GetBytes(secret), DateTimeOffset.FromUnixTimeSeconds(secondes)));
    }

    [Theory]
    [InlineData(-2, false)][InlineData(-1, true)][InlineData(0, true)][InlineData(1, true)][InlineData(2, false)]
    public void TotpFenetre(int ecart, bool valide)
    {
        var horloge = new HorlogeEssai();
        var totp = new Totp(horloge: horloge);
        long pas = horloge.GetUtcNow().ToUnixTimeSeconds() / 30 + ecart;
        var resultat = totp.Verifier(SecretRfc, totp.Calculer(SecretRfc, pas));
        Assert.Equal(valide, resultat.Valide);
        if (valide) Assert.Equal(pas, resultat.Pas);
    }

    [Theory]
    [InlineData("12345")][InlineData("1234567")][InlineData("abcdef")][InlineData("１２３４５６")][InlineData("")]
    public void TotpRefuseFormat(string saisie) => Assert.False(new Totp().Verifier(SecretRfc, saisie).Valide);

    [Fact]
    public void TotpRefuseRejeu()
    {
        var horloge = new HorlogeEssai();
        var totp = new Totp(horloge: horloge);
        long pas = horloge.GetUtcNow().ToUnixTimeSeconds() / 30;
        foreach (long dernier in new[] { pas, pas + 1 })
        {
            var resultat = totp.Verifier(SecretRfc, totp.Calculer(SecretRfc, pas), dernier);
            Assert.False(resultat.Valide);
            Assert.True(resultat.Rejeu);
        }
    }

    [Fact]
    public void TotpEspacesEtPasSuivant()
    {
        var horloge = new HorlogeEssai();
        var totp = new Totp(horloge: horloge);
        long pas = horloge.GetUtcNow().ToUnixTimeSeconds() / 30;
        string code = totp.Calculer(SecretRfc, pas);
        Assert.True(totp.Verifier(SecretRfc, " " + code[..3] + " " + code[3..] + " ", pas - 1).Valide);
        Assert.True(totp.Verifier(SecretRfc, totp.Calculer(SecretRfc, pas + 1), pas).Valide);
    }

    [Fact]
    public void TotpUriEncodee()
    {
        var totp = new Totp(new() { Emetteur = "Astresang é &" });
        Assert.Equal("otpauth://totp/Astresang%20%C3%A9%20%26:Pseudo%20%2F%3F?secret=" + Base32.Encoder(SecretRfc) +
            "&issuer=Astresang%20%C3%A9%20%26&algorithm=SHA1&digits=6&period=30", totp.UriOtpauth(SecretRfc, "Pseudo /?"));
    }

    [Theory]
    [InlineData(AlgorithmeTotp.SHA1, 20)][InlineData(AlgorithmeTotp.SHA256, 32)][InlineData(AlgorithmeTotp.SHA512, 64)]
    public void TotpTailleSecrets(AlgorithmeTotp algorithme, int taille) => Assert.Equal(taille, Totp.NouveauSecret(algorithme).Length);

    [Fact]
    public void TotpReglagesInvalides()
    {
        Assert.Throws<ArgumentException>(() => new Totp(new() { Chiffres = 5 }));
        Assert.Throws<ArgumentException>(() => new Totp(new() { PeriodeSecondes = 0 }));
        Assert.Throws<ArgumentException>(() => new Totp(new() { TolerancePas = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Totp().Calculer(SecretRfc, -1));
    }

    [Fact]
    public void RecuperationMilleCodesDistinctsEtConformes()
    {
        var codes = new HashSet<string>();
        for (int i = 0; i < 1000; i++)
        {
            string code = CodeRecuperation.Generer();
            Assert.Matches("^[23456789abcdefghjkmnpqrstuvwxyz]{10}(-[23456789abcdefghjkmnpqrstuvwxyz]{10}){5}$", code);
            Assert.True(codes.Add(code));
        }
    }

    [Fact]
    public void RecuperationNormaliseeEtVerifiee()
    {
        byte[] cle = RandomNumberGenerator.GetBytes(32);
        string code = CodeRecuperation.Generer();
        string normalise = code.Replace("-", "");
        Assert.Equal(normalise, CodeRecuperation.Normaliser(" " + code.ToUpperInvariant().Replace("-", " - ") + " "));
        string empreinte = CodeRecuperation.Empreinte(code, cle);
        Assert.Matches("^[0-9a-f]{64}$", empreinte);
        Assert.True(CodeRecuperation.Verifier(normalise.ToUpperInvariant(), empreinte, cle));
        Assert.False(CodeRecuperation.Verifier(CodeRecuperation.Generer(), empreinte, cle));
        Assert.False(CodeRecuperation.Verifier(code, empreinte, RandomNumberGenerator.GetBytes(32)));
    }

    [Theory]
    [InlineData('0')][InlineData('1')][InlineData('i')][InlineData('l')][InlineData('o')][InlineData('!')]
    public void RecuperationRefuseCaractere(char interdit) => Assert.Null(CodeRecuperation.Normaliser(new string('a', 59) + interdit));

    [Theory]
    [InlineData(0)][InlineData(59)][InlineData(61)]
    public void RecuperationRefuseLongueur(int longueur) => Assert.Null(CodeRecuperation.Normaliser(new string('a', longueur)));

    [Theory]
    [InlineData("")][InlineData("zz")][InlineData("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]
    public void RecuperationEmpreinteMalformee(string empreinte) => Assert.False(CodeRecuperation.Verifier(CodeRecuperation.Generer(), empreinte, RandomNumberGenerator.GetBytes(32)));

    [Fact]
    public void ClesTropCourtesRefusees()
    {
        Assert.Throws<ArgumentException>(() => new CodeEmail(new byte[31]));
        Assert.Throws<ArgumentException>(() => CodeRecuperation.Empreinte(CodeRecuperation.Generer(), new byte[31]));
        Assert.Throws<ArgumentException>(() => CodeRecuperation.Verifier("", "", new byte[31]));
    }
}
