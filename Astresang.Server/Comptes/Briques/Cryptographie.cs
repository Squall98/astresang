using System.Security.Cryptography;
using System.Text;

namespace Astresang.Server.Comptes.Briques;

/// <summary>Centralise les contrôles de clé et les comparaisons de codes [RF.15].</summary>
internal static class Cryptographie
{
    internal static void ValiderCle(ReadOnlySpan<byte> cle)
    {
        if (cle.Length < 32) throw new ArgumentException("La clé doit contenir au moins 32 octets.", nameof(cle));
    }

    internal static string SansEspaces(string texte) => new(texte.Where(c => !char.IsWhiteSpace(c)).ToArray());

    internal static bool ComparerCodes(string attendu, string saisi) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(attendu), Encoding.UTF8.GetBytes(saisi));

    internal static bool ComparerEmpreinte(ReadOnlySpan<byte> calculee, string stockee)
    {
        Span<byte> octets = stackalloc byte[32];
        octets.Clear();
        bool format = stockee is not null && stockee.Length == 64;
        if (format)
        {
            for (int i = 0; i < 32; i++)
            {
                int haut = Hexadecimal(stockee![2 * i]);
                int bas = Hexadecimal(stockee[2 * i + 1]);
                format &= haut >= 0 & bas >= 0;
                octets[i] = (byte)((Math.Max(0, haut) << 4) | Math.Max(0, bas));
            }
        }
        bool egal = CryptographicOperations.FixedTimeEquals(calculee, octets);
        return format & egal;
    }

    private static int Hexadecimal(char caractere) => caractere switch
    {
        >= '0' and <= '9' => caractere - '0', >= 'a' and <= 'f' => caractere - 'a' + 10,
        >= 'A' and <= 'F' => caractere - 'A' + 10, _ => -1
    };
}
