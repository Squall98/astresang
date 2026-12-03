using System.Text;

namespace Astresang.Server.Comptes.Briques;

/// <summary>
/// Les lettres cyrilliques et grecques qui se dessinent comme des lettres latines (table des « confusables » d'Unicode,
/// réduite à celles qui se confondent à l'œil), D1b-130, INV-270. Sert à signaler et à comparer, jamais à afficher ni
/// à décider qu'une adresse email est la même.
/// </summary>
public static class LettresRessemblantes
{
    // Chaque caractère de la première chaîne se lit comme celui de même rang dans la seconde.
    private const string Autres =
        "аеорсухіјѕԁһԛԝӏ" +
        "АВЕКМНОРСТХУІЈЅ" +
        "οανρι" +
        "ΑΒΕΖΗΙΚΜΝΟΡΤΥΧ";
    private const string Latines =
        "aeopcyxijsdhqwl" +
        "ABEKMHOPCTXYIJS" +
        "oavpi" +
        "ABEZHIKMNOPTYX";

    public static string EnLatin(string texte)
    {
        StringBuilder? sortie = null;
        for (int i = 0; i < texte.Length; i++)
        {
            if (texte[i] < 128) continue;
            int rang = Autres.IndexOf(texte[i]);
            if (rang < 0) continue;
            sortie ??= new StringBuilder(texte);
            sortie[i] = Latines[rang];
        }
        return sortie?.ToString() ?? texte;
    }
}
