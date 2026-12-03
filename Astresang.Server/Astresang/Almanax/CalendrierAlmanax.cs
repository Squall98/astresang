using System;
using System.Collections.Generic;
using System.Linq;

namespace Astresang.Server.Ajouts.Almanax
{
    /// <summary>Une condition d'un bonus : son type (1 zone, 2 sous-zone, 3 monstre, 4 race, 5 métier…) et sa valeur.</summary>
    internal sealed record CritereBonus(int Type, int Valeur);

    /// <summary>Un bonus du calendrier : son type (1 XP, 16 butin, 2 XP des métiers…), son montant en %, ses conditions.</summary>
    internal sealed record BonusAlmanax(int Id, int Type, int Montant, CritereBonus[] Criteres);

    /// <summary>
    /// Un jour du calendrier de l'Almanax, tel que le client le déclare (<c>AlmanaxCalendarsDataRoot</c>) :
    /// ses dates (« 01/09/* », « */07/* », « 08/10/2012 »), sa Méryde (PNJ), sa catégorie, la quête
    /// d'offrande (lue par l'objectif, objectif → étape → quête), ses textes (clés du client) et ses bonus.
    /// </summary>
    internal sealed record JourAlmanax(int Id, string[] Dates, int Pnj, int Categorie, int Quete, int Objectif,
                                       int NomId, int DescriptionId, BonusAlmanax[] Bonus);

    /// <summary>
    /// Le jour de l'Almanax d'une date (étape D1b-36). Code pur : la date est toujours donnée.
    /// </summary>
    /// <remarks>
    /// Le client déclare 376 entrées : 366 jours précis (« jj/mm/* », un par jour de l'année, 29 février
    /// compris), 4 saisons (une suite de jours et de mois entiers, même quête 1065) et quelques fêtes
    /// datées d'une année (2012, 2013). Une date tombe donc souvent sur deux entrées (le 01/09 : le jour 1
    /// et la saison d'été) ; on prend la plus précise : date avec l'année, puis jour et mois, puis mois
    /// entier ; à égalité, celle qui a le moins de dates, puis le plus petit id.
    /// </remarks>
    internal static class CalendrierAlmanax
    {
        private static readonly Dictionary<int, JourAlmanax> ParId = DonneesAlmanax.Jours.ToDictionary(j => j.Id);

        /// <summary>Les quêtes d'offrande (une par jour, la quête des saisons partagée).</summary>
        internal static readonly HashSet<int> Quetes = DonneesAlmanax.Jours.Select(j => j.Quete).Where(q => q > 0).ToHashSet();

        internal static JourAlmanax? ParIdentifiant(int id) => ParId.TryGetValue(id, out var j) ? j : null;

        /// <summary>Le jour de cette date (le jour du calendrier, l'heure ne compte pas), ou null.</summary>
        internal static JourAlmanax? Jour(DateTime date, IEnumerable<JourAlmanax>? jours = null)
        {
            JourAlmanax? meilleur = null;
            int meilleurScore = 0;
            foreach (var j in jours ?? DonneesAlmanax.Jours)
            {
                int score = 0;
                foreach (string motif in j.Dates) score = Math.Max(score, Precision(motif, date));
                if (score == 0) continue;
                if (meilleur == null || score > meilleurScore
                    || (score == meilleurScore && (j.Dates.Length < meilleur.Dates.Length
                        || (j.Dates.Length == meilleur.Dates.Length && j.Id < meilleur.Id))))
                {
                    meilleur = j;
                    meilleurScore = score;
                }
            }
            return meilleur;
        }

        /// <summary>
        /// 0 si le motif ne vaut pas pour cette date ; sinon sa précision : 1 mois entier ou jour
        /// quelconque, 2 jour et mois, 3 jour, mois et année.
        /// </summary>
        internal static int Precision(string motif, DateTime date)
        {
            var parties = (motif ?? "").Split('/');
            if (parties.Length != 3) return 0;
            if (!Vaut(parties[0], date.Day, out bool jour) || !Vaut(parties[1], date.Month, out bool mois)
                || !Vaut(parties[2], date.Year, out bool annee))
                return 0;
            if (jour && mois && annee) return 3;
            if (jour && mois) return 2;
            return 1;
        }

        /// <summary>« * » vaut pour tout (précis = non) ; un nombre, pour lui seul.</summary>
        private static bool Vaut(string partie, int valeur, out bool precis)
        {
            partie = partie.Trim();
            precis = partie != "*";
            if (!precis) return true;
            return int.TryParse(partie, out int n) && n == valeur;
        }
    }
}
