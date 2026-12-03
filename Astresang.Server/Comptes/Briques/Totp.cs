using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;

namespace Astresang.Server.Comptes.Briques;

public enum AlgorithmeTotp { SHA1, SHA256, SHA512 }
public sealed record ReglagesTotp
{
    public AlgorithmeTotp Algorithme { get; init; } = AlgorithmeTotp.SHA1;
    public int Chiffres { get; init; } = 6;
    public int PeriodeSecondes { get; init; } = 30;
    public int TolerancePas { get; init; } = 1;
    public string Emetteur { get; init; } = "Astresang";
}
public sealed record ResultatTotp(bool Valide, long? Pas = null, bool Rejeu = false);

/// <summary>TOTP RFC 6238 : l'appelant persiste atomiquement le pas accepté pour éviter le rejeu [S1.8].</summary>
public sealed class Totp
{
    private readonly ReglagesTotp reglages;
    private readonly TimeProvider horloge;
    public Totp(ReglagesTotp? reglages = null, TimeProvider? horloge = null)
    {
        this.reglages = reglages ?? new();
        this.horloge = horloge ?? TimeProvider.System;
        if (!Enum.IsDefined(this.reglages.Algorithme) || this.reglages.Chiffres is < 6 or > 8 ||
            this.reglages.PeriodeSecondes <= 0 || this.reglages.TolerancePas is < 0 or > 100 ||
            string.IsNullOrWhiteSpace(this.reglages.Emetteur)) throw new ArgumentException("Réglages TOTP invalides.");
    }

    public static byte[] NouveauSecret() => NouveauSecret(AlgorithmeTotp.SHA1);
    public static byte[] NouveauSecret(AlgorithmeTotp algorithme) => RandomNumberGenerator.GetBytes(algorithme switch
    {
        AlgorithmeTotp.SHA1 => 20, AlgorithmeTotp.SHA256 => 32, AlgorithmeTotp.SHA512 => 64,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithme))
    });

    public string Calculer(ReadOnlySpan<byte> secret, long pas)
    {
        if (secret.IsEmpty) throw new ArgumentException("Secret vide.", nameof(secret));
        ArgumentOutOfRangeException.ThrowIfNegative(pas);
        Span<byte> compteur = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(compteur, pas);
        byte[] empreinte = reglages.Algorithme switch
        {
            AlgorithmeTotp.SHA1 => HMACSHA1.HashData(secret, compteur),
            AlgorithmeTotp.SHA256 => HMACSHA256.HashData(secret, compteur),
            _ => HMACSHA512.HashData(secret, compteur)
        };
        int decalage = empreinte[^1] & 15;
        uint nombre = BinaryPrimitives.ReadUInt32BigEndian(empreinte.AsSpan(decalage, 4)) & 0x7fffffff;
        uint modulo = reglages.Chiffres switch { 6 => 1_000_000, 7 => 10_000_000, _ => 100_000_000 };
        return (nombre % modulo).ToString("D" + reglages.Chiffres, CultureInfo.InvariantCulture);
    }

    public string CalculerA(ReadOnlySpan<byte> secret, DateTimeOffset instant) => Calculer(secret, PasA(instant));
    private long PasA(DateTimeOffset instant)
    {
        long secondes = instant.ToUnixTimeSeconds();
        if (secondes < 0) throw new ArgumentOutOfRangeException(nameof(instant));
        return secondes / reglages.PeriodeSecondes;
    }

    public ResultatTotp Verifier(ReadOnlySpan<byte> secret, string saisie, long? dernierPasUtilise = null)
    {
        string propre = Cryptographie.SansEspaces(saisie ?? "");
        if (propre.Length != reglages.Chiffres || propre.Any(c => c is < '0' or > '9')) return new(false);
        long courant = PasA(horloge.GetUtcNow());
        long? trouve = null;
        long? rejoue = null;
        for (int ecart = -reglages.TolerancePas; ecart <= reglages.TolerancePas; ecart++)
        {
            long pas = courant + ecart;
            // Même au début de l'époque, effectuer chaque comparaison de la fenêtre.
            bool egal = Cryptographie.ComparerCodes(Calculer(secret, Math.Max(0, pas)), propre);
            if (egal && pas >= 0)
            {
                if (dernierPasUtilise.HasValue && pas <= dernierPasUtilise.Value) rejoue = pas;
                else trouve = pas;
            }
        }
        return trouve.HasValue ? new(true, trouve) : new(false, rejoue, rejoue.HasValue);
    }

    public string UriOtpauth(ReadOnlySpan<byte> secret, string nomCompte)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nomCompte);
        string emetteur = Uri.EscapeDataString(reglages.Emetteur);
        return $"otpauth://totp/{emetteur}:{Uri.EscapeDataString(nomCompte)}?secret={Base32.Encoder(secret)}&issuer={emetteur}&algorithm={reglages.Algorithme}&digits={reglages.Chiffres.ToString(CultureInfo.InvariantCulture)}&period={reglages.PeriodeSecondes.ToString(CultureInfo.InvariantCulture)}";
    }
}
