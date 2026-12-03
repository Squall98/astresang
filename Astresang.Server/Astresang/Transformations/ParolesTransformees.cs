using System.Text;

namespace Astresang.Server.Ajouts.Transformations
{
    /// <summary>
    /// Effet 146 « Change les paroles » (étape D1b-288) : le chat d'un personnage transformé est réécrit.
    /// </summary>
    /// <remarks>
    /// Le client ne dit pas comment chaque parler réécrit une phrase ; la règle est déduite du nom des objets
    /// qui les portent (valeur SUPPOSÉE, à revoir si une source le précise) :
    ///   101 « Trinsfirmicín ink irdillik » : toutes les voyelles deviennent des i ;
    ///   102 « Twansfowmation en wabbit »   : les r deviennent des w ;
    ///   204 « HmmMmmMmmm »                 : chaque mot devient « Hmm…» / « Mmm…» de même longueur.
    /// Un autre parler laisse la phrase telle quelle (noté au journal par le service).
    /// </remarks>
    public static class ParolesTransformees
    {
        public const int Ecureuil = 101;
        public const int Wabbit = 102;
        public const int Hmm = 204;

        public static bool Connu(int parler) => parler is Ecureuil or Wabbit or Hmm;

        public static string Reecrire(int parler, string texte)
        {
            if (string.IsNullOrEmpty(texte)) return texte;
            return parler switch
            {
                Ecureuil => EnI(texte),
                Wabbit => texte.Replace('r', 'w').Replace('R', 'W'),
                Hmm => EnHmm(texte),
                _ => texte,
            };
        }

        private static string EnI(string texte)
        {
            var sb = new StringBuilder(texte.Length);
            foreach (char c in texte)
            {
                sb.Append(c switch
                {
                    'a' or 'e' or 'o' or 'u' or 'y' => 'i',
                    'A' or 'E' or 'O' or 'U' or 'Y' => 'I',
                    'á' or 'à' or 'â' or 'ä' or 'é' or 'è' or 'ê' or 'ë' or 'ó' or 'ò' or 'ô' or 'ö'
                        or 'ú' or 'ù' or 'û' or 'ü' or 'ì' or 'î' or 'ï' => 'í',
                    'Á' or 'À' or 'Â' or 'Ä' or 'É' or 'È' or 'Ê' or 'Ë' or 'Ó' or 'Ò' or 'Ô' or 'Ö'
                        or 'Ú' or 'Ù' or 'Û' or 'Ü' or 'Ì' or 'Î' or 'Ï' => 'Í',
                    _ => c,
                });
            }
            return sb.ToString();
        }

        private static string EnHmm(string texte)
        {
            var sb = new StringBuilder(texte.Length);
            bool premierMot = true;
            int i = 0;
            while (i < texte.Length)
            {
                if (!char.IsLetter(texte[i])) { sb.Append(texte[i]); i++; continue; }
                int debut = i;
                while (i < texte.Length && char.IsLetter(texte[i])) i++;
                int n = i - debut;
                sb.Append(premierMot ? 'H' : 'M');
                sb.Append('m', System.Math.Max(2, n - 1));
                premierMot = false;
            }
            return sb.ToString();
        }
    }
}
