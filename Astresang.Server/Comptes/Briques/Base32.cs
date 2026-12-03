using System.Text;

namespace Astresang.Server.Comptes.Briques;

/// <summary>Encodage RFC 4648 pour échanger les secrets TOTP sans ambiguïté [S1.8].</summary>
public static class Base32
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Encoder(ReadOnlySpan<byte> donnees, bool remplissage = false)
    {
        var texte = new StringBuilder();
        uint tampon = 0;
        int bits = 0;
        foreach (byte valeur in donnees)
        {
            tampon = (tampon << 8) | valeur;
            bits += 8;
            while (bits >= 5) { bits -= 5; texte.Append(Alphabet[(int)((tampon >> bits) & 31)]); }
        }
        if (bits > 0) texte.Append(Alphabet[(int)((tampon << (5 - bits)) & 31)]);
        if (remplissage) while (texte.Length % 8 != 0) texte.Append('=');
        return texte.ToString();
    }

    public static byte[] Decoder(string texte)
    {
        ArgumentNullException.ThrowIfNull(texte);
        string propre = new(texte.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
        int fin = propre.IndexOf('=');
        int longueur = fin < 0 ? propre.Length : fin;
        int reste = longueur % 8;
        if (reste is 1 or 3 or 6) throw new FormatException("Longueur Base32 invalide.");
        if (fin >= 0 && (propre.Length % 8 != 0 || propre[fin..].Any(c => c != '=') ||
                         propre.Length - fin != (8 - reste) % 8))
            throw new FormatException("Remplissage Base32 invalide.");
        var resultat = new List<byte>();
        uint tampon = 0;
        int bits = 0;
        for (int i = 0; i < longueur; i++)
        {
            int valeur = Alphabet.IndexOf(char.ToUpperInvariant(propre[i]));
            if (valeur < 0) throw new FormatException("Caractère Base32 invalide.");
            tampon = (tampon << 5) | (uint)valeur;
            bits += 5;
            if (bits >= 8) { bits -= 8; resultat.Add((byte)(tampon >> bits)); }
        }
        if (bits > 0 && (tampon & ((1u << bits) - 1)) != 0)
            throw new FormatException("Bits de remplissage Base32 non nuls.");
        return resultat.ToArray();
    }
}
