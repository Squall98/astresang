using Microsoft.VisualBasic.FileIO;
namespace Astresang.Server.Securite.ListesIp;

internal static class LectureAsn
{
    // TextFieldParser traite aussi les virgules et les retours à la ligne entre guillemets.
    internal static HashSet<long> Lire(string fichier, out int invalides)
    {
        invalides = 0;
        var resultat = new HashSet<long>();
        using var lecteur = new TextFieldParser(fichier);
        lecteur.SetDelimiters(",");
        lecteur.HasFieldsEnclosedInQuotes = true;
        while (!lecteur.EndOfData)
        {
            try
            {
                var champs = lecteur.ReadFields();
                if (champs == null || champs.Length == 0) continue;
                var texte = champs[0].Trim();
                if (texte.Equals("ASN",StringComparison.OrdinalIgnoreCase) || texte.StartsWith('#')) continue;
                if (texte.StartsWith("AS",StringComparison.OrdinalIgnoreCase)) texte = texte[2..];
                if (long.TryParse(texte,out long asn) && asn > 0 && asn <= uint.MaxValue) resultat.Add(asn);
                else invalides++;
            }
            catch (MalformedLineException) { invalides++; }
        }
        return resultat;
    }
}
