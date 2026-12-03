using System.Security.Cryptography;
using System.Text;

namespace Astresang.Server.Comptes.Briques;

/// <summary>Un code de 60 caractères fournit environ 297 bits de hasard : HMAC-SHA256 suffit,
/// sans Argon2 réservé aux mots de passe humains. Consommer atomiquement après vérification [S1.9, RF.15].</summary>
public static class CodeRecuperation
{
    private const string Alphabet = "23456789abcdefghjkmnpqrstuvwxyz";
    public static string Generer()
    {
        var blocs = new string[6];
        for (int b = 0; b < blocs.Length; b++)
        {
            var caracteres = new char[10];
            for (int i = 0; i < caracteres.Length; i++) caracteres[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            blocs[b] = new string(caracteres);
        }
        return string.Join('-', blocs);
    }

    public static string? Normaliser(string saisie)
    {
        if (saisie is null) return null;
        var propre = new StringBuilder(60);
        foreach (char caractere in saisie)
        {
            if (char.IsWhiteSpace(caractere) || caractere == '-') continue;
            char minuscule = char.ToLowerInvariant(caractere);
            if (!Alphabet.Contains(minuscule) || propre.Length >= 60) return null;
            propre.Append(minuscule);
        }
        return propre.Length == 60 ? propre.ToString() : null;
    }

    public static string Empreinte(string code, ReadOnlySpan<byte> cle)
    {
        Cryptographie.ValiderCle(cle);
        string normalise = Normaliser(code) ?? throw new ArgumentException("Code de récupération invalide.", nameof(code));
        return Convert.ToHexStringLower(HMACSHA256.HashData(cle, Encoding.UTF8.GetBytes(normalise)));
    }

    public static bool Verifier(string saisie, string empreinteStockee, ReadOnlySpan<byte> cle)
    {
        Cryptographie.ValiderCle(cle);
        string? normalise = Normaliser(saisie);
        byte[] calculee = HMACSHA256.HashData(cle, Encoding.UTF8.GetBytes(normalise ?? ""));
        bool egal = Cryptographie.ComparerEmpreinte(calculee, empreinteStockee);
        return normalise is not null & egal;
    }
}
