using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// « Utiliser plusieurs » (étape D1b-134, G170 / INV-124) : 20 pains donnaient 20 lignes « Vous avez
    /// récupéré 10 points de vie ». Les messages d'un même usage multiple sont regroupés : ceux qui disent
    /// un montant (vie, XP, points, caractéristique, XP de métier, objet obtenu, kamas) n'en font plus
    /// qu'un, montant additionné, à la place du premier ; les autres restent tels quels.
    /// </summary>
    public static class MessagesRegroupes
    {
        /// <summary>
        /// Les messages d'information (type 0) dont le premier paramètre est un montant qui s'additionne ;
        /// les autres paramètres (métier, objet) doivent être les mêmes pour regrouper.
        /// 1 vie · 8 XP · 9 à 14 caractéristiques · 15 points · 17 XP de métier · 21 objet obtenu · 45 kamas.
        /// </summary>
        public static readonly IReadOnlySet<int> Cumulables = new HashSet<int> { 1, 8, 9, 10, 11, 12, 13, 14, 15, 17, 21, 45 };

        public static List<MessageJeu> Regrouper(IEnumerable<MessageJeu> messages)
        {
            var resultat = new List<MessageJeu>();
            var places = new Dictionary<string, int>();
            foreach (var m in messages)
            {
                if (!EstCumulable(m, out long montant))
                {
                    resultat.Add(m);
                    continue;
                }
                string cle = m.Type + ":" + m.Id + ":" + string.Join("|", m.Parametres.Skip(1));
                if (places.TryGetValue(cle, out int i)
                    && long.TryParse(resultat[i].Parametres[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long avant))
                {
                    var p = (string[])resultat[i].Parametres.Clone();
                    p[0] = (avant + montant).ToString(CultureInfo.InvariantCulture);
                    resultat[i] = resultat[i] with { Parametres = p };
                }
                else
                {
                    places[cle] = resultat.Count;
                    resultat.Add(m);
                }
            }
            return resultat;
        }

        /// <summary>Les avis de même clé n'en font qu'un : montants additionnés, début du premier, fin du dernier.</summary>
        public static List<AvisUsage> Regrouper(IEnumerable<AvisUsage> avis)
        {
            var resultat = new List<AvisUsage>();
            var places = new Dictionary<string, int>();
            foreach (var a in avis)
            {
                if (places.TryGetValue(a.Cle, out int i))
                    resultat[i] = resultat[i] with { Montant = resultat[i].Montant + a.Montant, Fin = a.Fin, Texte = a.Texte };
                else
                {
                    places[a.Cle] = resultat.Count;
                    resultat.Add(a);
                }
            }
            return resultat;
        }

        private static bool EstCumulable(MessageJeu m, out long montant)
        {
            montant = 0;
            return m.Type == 0 && Cumulables.Contains(m.Id) && m.Parametres is { Length: > 0 }
                   && long.TryParse(m.Parametres[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out montant);
        }
    }
}
