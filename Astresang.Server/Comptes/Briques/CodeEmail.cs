using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Astresang.Server.Comptes.Briques;

public enum ButCodeEmail { NouveauPc, NouvelleIp, CompteInactif, ChangementEmail, Autre }
public enum ResultatVerificationCodeEmail { Bon, Faux, Expire, EssaisEpuises, DejaUtilise }
public sealed record ReglagesCodeEmail
{
    public int Chiffres { get; init; } = 6;
    public TimeSpan DureeValidite { get; init; } = TimeSpan.FromMinutes(15);
    public int NombreEssais { get; init; } = 3;
}
public sealed record EtatCodeEmail(string Empreinte, DateTimeOffset CreeLe, DateTimeOffset ExpireLe, int EssaisRestants, bool Utilise);
public sealed record CodeEmailCree(string Code, EtatCodeEmail Etat);
public sealed record VerificationCodeEmail(ResultatVerificationCodeEmail Resultat, EtatCodeEmail NouvelEtat);

/// <summary>L'appelant ne conserve qu'un état par compte et but : une création remplace l'ancien.
/// Il sérialise atomiquement vérification et stockage pour empêcher rejeu et essais concurrents [S1.13, RF.15, RF.16, A12].</summary>
public sealed class CodeEmail : IDisposable
{
    private readonly byte[] cle;
    private readonly TimeProvider horloge;
    private readonly ReglagesCodeEmail reglages;
    private bool detruit;
    public CodeEmail(ReadOnlySpan<byte> cle, ReglagesCodeEmail? reglages = null, TimeProvider? horloge = null)
    {
        Cryptographie.ValiderCle(cle);
        this.reglages = reglages ?? new();
        if (this.reglages.Chiffres is < 1 or > 9 || this.reglages.NombreEssais < 1 || this.reglages.DureeValidite <= TimeSpan.Zero)
            throw new ArgumentException("Réglages de code email invalides.");
        this.cle = cle.ToArray();
        this.horloge = horloge ?? TimeProvider.System;
    }

    private byte[] Empreinte(string compte, ButCodeEmail but, string code)
    {
        ObjectDisposedException.ThrowIf(detruit, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(compte);
        if (!Enum.IsDefined(but) || compte.Contains('|')) throw new ArgumentException("Compte ou but invalide.");
        // Le séparateur est interdit dans le compte pour rendre le cadrage non ambigu.
        return HMACSHA256.HashData(cle, Encoding.UTF8.GetBytes(compte + "|" + but + "|" + code));
    }

    public CodeEmailCree Creer(string compte, ButCodeEmail but)
    {
        int borne = 1;
        for (int i = 0; i < reglages.Chiffres; i++) borne *= 10;
        string code = RandomNumberGenerator.GetInt32(borne).ToString("D" + reglages.Chiffres, CultureInfo.InvariantCulture);
        DateTimeOffset maintenant = horloge.GetUtcNow();
        return new(code, new(Convert.ToHexStringLower(Empreinte(compte, but, code)), maintenant,
            maintenant + reglages.DureeValidite, reglages.NombreEssais, false));
    }

    public VerificationCodeEmail Verifier(EtatCodeEmail etat, string compte, ButCodeEmail but, string saisie)
    {
        ObjectDisposedException.ThrowIf(detruit, this);
        ArgumentNullException.ThrowIfNull(etat);
        if (etat.Utilise) return new(ResultatVerificationCodeEmail.DejaUtilise, etat);
        if (horloge.GetUtcNow() >= etat.ExpireLe) return new(ResultatVerificationCodeEmail.Expire, etat);
        if (etat.EssaisRestants <= 0) return new(ResultatVerificationCodeEmail.EssaisEpuises, etat);
        string propre = Cryptographie.SansEspaces(saisie ?? "");
        bool format = propre.Length == reglages.Chiffres && propre.All(c => c is >= '0' and <= '9');
        bool egal = Cryptographie.ComparerEmpreinte(Empreinte(compte, but, propre), etat.Empreinte);
        if (format & egal) return new(ResultatVerificationCodeEmail.Bon, etat with { Utilise = true });
        EtatCodeEmail suivant = etat with { EssaisRestants = etat.EssaisRestants - 1 };
        return new(suivant.EssaisRestants == 0 ? ResultatVerificationCodeEmail.EssaisEpuises : ResultatVerificationCodeEmail.Faux, suivant);
    }

    public void Dispose()
    {
        if (detruit) return;
        CryptographicOperations.ZeroMemory(cle);
        detruit = true;
    }
}
