using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>
    /// La semaine des missions (étape D1b-280) : elle commence le mardi à l'heure réglée (officiel : 7 h).
    /// </summary>
    public static class SemaineMissions
    {
        /// <summary>
        /// La clé de la semaine qui contient <paramref name="maintenant"/> : la date (aaaa-mm-jj) du mardi où elle a
        /// commencé. Un mardi avant l'heure appartient encore à la semaine d'avant.
        /// </summary>
        public static string Cle(DateTime maintenant, int heure)
        {
            var decale = maintenant.AddHours(-Math.Clamp(heure, 0, 23));
            int recul = ((int)decale.DayOfWeek - (int)DayOfWeek.Tuesday + 7) % 7;
            return decale.Date.AddDays(-recul).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        /// <summary>Le début de la semaine suivante, strictement après <paramref name="maintenant"/>.</summary>
        public static DateTime ProchaineRemise(DateTime maintenant, int heure)
        {
            var debut = DateTime.ParseExact(Cle(maintenant, heure), "yyyy-MM-dd", CultureInfo.InvariantCulture)
                                .AddHours(Math.Clamp(heure, 0, 23));
            return debut.AddDays(7);
        }

        /// <summary>La semaine d'avant (clé).</summary>
        public static string Precedente(string cle)
            => DateTime.ParseExact(cle, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Le tirage de la réserve et la relance (étape D1b-280). Rien ici ne lit la base : tout se teste seul.
    /// </summary>
    /// <remarks>
    /// Officiel (guide des guildes) : 12 missions tirées au hasard parmi les rangs et catégories cochés, « le jeu essaie
    /// d'équilibrer les rangs cochés ». On tourne donc sur les rangs (dans un ordre mélangé), et pour chaque rang on prend
    /// une catégorie au hasard parmi celles qui ont encore une mission libre, puis une mission de cette catégorie : chaque
    /// catégorie cochée a sa chance, même celles qui ont peu de missions (Anomalie : 3 par rang). Une mission relancée la
    /// semaine d'avant ne revient pas (notes de la 3.6). Le hasard est fixé par la guilde et la semaine : la même guilde,
    /// la même semaine, retire la même réserve (utile après un incident de base, et pour les essais).
    /// </remarks>
    public static class TirageMissions
    {
        /// <summary>Une graine stable (pas <c>string.GetHashCode</c>, qui change à chaque lancement).</summary>
        public static int Graine(long guilde, string semaine, int tour = 0)
        {
            unchecked
            {
                ulong h = 1469598103934665603UL;
                foreach (char c in $"{guilde}|{semaine}|{tour}") { h ^= c; h *= 1099511628211UL; }
                return (int)(h ^ (h >> 32));
            }
        }

        /// <summary>Les missions qu'une guilde peut tirer avec ces rangs et catégories, sauf les exclues.</summary>
        public static IEnumerable<DonneesMissionsGuilde.Mission> Tirables(DonneesMissionsGuilde d, IEnumerable<int> rangs,
            IEnumerable<int> categories, ICollection<int> exclues)
        {
            var r = rangs.ToHashSet();
            var c = categories.ToHashSet();
            return d.Missions.Values.Where(m => r.Contains(m.Rang) && c.Contains(m.Supercategorie) && !exclues.Contains(m.Id))
                    .OrderBy(m => m.Id);
        }

        /// <summary>
        /// Tire <paramref name="taille"/> missions (moins s'il n'y en a pas assez), toutes différentes.
        /// </summary>
        public static List<int> Tirer(DonneesMissionsGuilde d, IReadOnlyList<int> rangs, IReadOnlyList<int> categories,
                                      int taille, ICollection<int> exclues, Random hasard)
        {
            var pris = new List<int>();
            var dejaPris = new HashSet<int>();
            var libres = Tirables(d, rangs, categories, exclues)
                .GroupBy(m => m.Rang).ToDictionary(g => g.Key, g => g.ToList());
            var ordre = libres.Keys.OrderBy(k => k).OrderBy(_ => hasard.Next()).ToList();
            int i = 0;
            while (pris.Count < taille && ordre.Count > 0)
            {
                int rang = ordre[i % ordre.Count];
                var dansLeRang = libres[rang].Where(m => !dejaPris.Contains(m.Id)).ToList();
                if (dansLeRang.Count == 0)
                {
                    ordre.Remove(rang);
                    if (ordre.Count > 0) i %= ordre.Count;
                    continue;
                }
                var cats = dansLeRang.Select(m => m.Supercategorie).Distinct().OrderBy(c => c).ToList();
                int cat = cats[hasard.Next(cats.Count)];
                var choix = dansLeRang.Where(m => m.Supercategorie == cat).ToList();
                var m = choix[hasard.Next(choix.Count)];
                pris.Add(m.Id);
                dejaPris.Add(m.Id);
                i++;
            }
            return pris;
        }

        /// <summary>
        /// La mission qui remplace <paramref name="ancienne"/> : même rang, même catégorie (officiel), ni déjà dans la
        /// réserve, ni déjà relancée cette semaine ou la précédente. Null s'il n'y en a plus.
        /// </summary>
        public static int? Relancer(DonneesMissionsGuilde d, int ancienne, ICollection<int> dansLaReserve,
                                    ICollection<int> exclues, Random hasard)
        {
            if (!d.Missions.TryGetValue(ancienne, out var a)) return null;
            var choix = d.Missions.Values
                .Where(m => m.Rang == a.Rang && m.Supercategorie == a.Supercategorie && m.Id != ancienne
                            && !dansLaReserve.Contains(m.Id) && !exclues.Contains(m.Id))
                .OrderBy(m => m.Id).ToList();
            return choix.Count == 0 ? null : choix[hasard.Next(choix.Count)].Id;
        }

        /// <summary>
        /// Les rangs et catégories choisis par la guilde, vérifiés : au moins <c>RangsMin</c> rangs (1 à 5) et
        /// <c>CategoriesMin</c> catégories tirables. Renvoie la clé du refus, ou null.
        /// </summary>
        public static string? Verifier(ReglesMissionsGuilde regles, IReadOnlyList<int> rangs, IReadOnlyList<int> categories,
                                       DonneesMissionsGuilde d)
        {
            if (rangs.Any(r => !d.Rangs.ContainsKey(r)) || rangs.Count < regles.RangsMin) return "rangs_invalides";
            var tirables = regles.CategoriesTirables();
            int min = Math.Min(regles.CategoriesMin, tirables.Count);
            if (categories.Any(c => !tirables.Contains(c)) || categories.Count < min) return "categories_invalides";
            return null;
        }
    }
}
