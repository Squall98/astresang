using System;
using System.Globalization;

namespace AstresangJournal.Noyau
{
    /// <summary>
    /// Le format d'une ligne (cahier 11.3) :
    /// <c>16:46:12.215 | ERREUR | reseau | chat : Unable to write… (x37 depuis 16:45:50) | carte=154010883</c>.
    /// Une ligne de pile commence par quatre espaces et « à » ; une ligne d'en-tête par « # ».
    /// </summary>
    public static class Format
    {
        public const string Separateur = " | ";
        public const string DebutPile = "    à ";

        public static string Ligne(Entree e) => Ligne(e.Heure, e.Niveau, e.Categorie, e.Texte, e.Carte);

        public static string Ligne(DateTime heure, string niveau, string categorie, string texte, long carte)
        {
            string t = UneLigne(texte);
            string s = heure.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + Separateur + niveau
                       + Separateur + categorie + Separateur + t;
            return carte > 0 ? s + Separateur + "carte=" + carte.ToString(CultureInfo.InvariantCulture) : s;
        }

        public static string LignePile(string fonction) => DebutPile + UneLigne(fonction);

        /// <summary>Un événement = une ligne : les retours à la ligne du texte deviennent « ⏎ ».</summary>
        public static string UneLigne(string texte)
        {
            if (string.IsNullOrEmpty(texte)) return "";
            return texte.Replace("\r\n", "\n").Replace("\r", "\n").Trim().Replace("\n", " ⏎ ");
        }
    }
}
