using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Horaires
{
    /// <summary>
    /// Quand une chose peut être attaquée (étape D1b-19, décisions S4.20 et S4.22) : les percepteurs
    /// aujourd'hui, les prismes de l'AvA plus tard. Toujours à l'heure française.
    /// <list type="bullet">
    /// <item><b>toujours</b> : à toute heure (officiel pour les percepteurs, S4.22).</item>
    /// <item><b>fixe</b> : des tranches par jour, plusieurs par jour (« ven 18-22 ; sam 9-10, 14-15, 20-24 »).</item>
    /// <item><b>automatique</b> : comme les « fenêtres de vulnérabilité » d'Altérya : chaque jour, une
    /// tranche qui commence à l'heure où la chose a été posée (sa référence).</item>
    /// <item><b>aleatoire</b> : des tranches tirées au hasard dans la semaine, les mêmes pour tout le
    /// serveur pendant une semaine (graine = la semaine + l'id de la chose), entre deux heures du jour.</item>
    /// </list>
    /// Code pur : l'heure est toujours donnée (les tests la choisissent).
    /// </summary>
    public static class Horaires
    {
        /// <summary>L'heure française (Paris), avec l'heure d'été.</summary>
        public static TimeZoneInfo Paris { get; } = TrouverParis();

        private static TimeZoneInfo TrouverParis()
        {
            foreach (string id in new[] { "Europe/Paris", "Romance Standard Time" })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
                catch { /* l'autre nom */ }
            }
            return TimeZoneInfo.Utc;
        }

        public static DateTime EnFrance(DateTime utc)
            => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Paris);

        /// <summary>Si c'est ouvert à cet instant (UTC).</summary>
        /// <param name="graine">L'id de la chose (mode aléatoire : chaque chose a ses tranches).</param>
        /// <param name="referenceUtc">Mode automatique : quand la chose a été posée.</param>
        public static bool EstOuvert(PlanHoraire plan, DateTime utc, long graine = 0, DateTime? referenceUtc = null)
            => TrancheEnCours(plan, utc, graine, referenceUtc) != null || plan.Mode == ModeHoraire.Toujours;

        /// <summary>La tranche ouverte à cet instant, en heure française, ou null.</summary>
        public static Creneau? TrancheEnCours(PlanHoraire plan, DateTime utc, long graine = 0, DateTime? referenceUtc = null)
        {
            if (plan.Mode == ModeHoraire.Toujours) return null;
            var ici = EnFrance(utc);
            // Une tranche d'hier peut finir aujourd'hui (« 22-02 ») : on regarde aussi la veille.
            foreach (var c in Creneaux(plan, ici.Date.AddDays(-1), 2, graine, referenceUtc))
                if (ici >= c.Debut && ici < c.Fin) return c;
            return null;
        }

        /// <summary>La prochaine ouverture après cet instant (heure française), sur 8 jours au plus.</summary>
        public static Creneau? Prochaine(PlanHoraire plan, DateTime utc, long graine = 0, DateTime? referenceUtc = null)
        {
            if (plan.Mode == ModeHoraire.Toujours) return null;
            var ici = EnFrance(utc);
            return Creneaux(plan, ici.Date.AddDays(-1), 9, graine, referenceUtc)
                .Where(c => c.Fin > ici).OrderBy(c => c.Debut).FirstOrDefault();
        }

        /// <summary>Les tranches de <paramref name="jours"/> jours à partir de ce jour (heure française).</summary>
        public static IEnumerable<Creneau> Creneaux(PlanHoraire plan, DateTime premierJour, int jours, long graine = 0,
                                                     DateTime? referenceUtc = null)
        {
            for (int d = 0; d < jours; d++)
            {
                var jour = premierJour.Date.AddDays(d);
                switch (plan.Mode)
                {
                    case ModeHoraire.Fixe:
                        foreach (var t in plan.Tranches.Where(t => t.Jour == jour.DayOfWeek))
                            yield return new Creneau(jour.AddMinutes(t.DebutMin), jour.AddMinutes(t.FinMin));
                        break;
                    case ModeHoraire.Automatique:
                    {
                        var reference = referenceUtc.HasValue ? EnFrance(referenceUtc.Value) : jour;
                        var debut = jour.Add(reference.TimeOfDay);
                        yield return new Creneau(debut, debut.AddMinutes(Math.Max(1, plan.DureeMin)));
                        break;
                    }
                    case ModeHoraire.Aleatoire:
                        foreach (var c in DeLaSemaine(plan, jour, graine).Where(c => c.Debut.Date == jour))
                            yield return c;
                        break;
                }
            }
        }

        /// <summary>
        /// Les tranches tirées pour la semaine de ce jour (lundi → dimanche) : <c>NombreAleatoire</c>
        /// tranches de <c>DureeMin</c>, entre <c>DeHeure</c> et <c>AHeure</c>, sans chevauchement.
        /// </summary>
        public static IReadOnlyList<Creneau> DeLaSemaine(PlanHoraire plan, DateTime jour, long graine)
        {
            int decalage = ((int)jour.DayOfWeek + 6) % 7;   // lundi = 0
            var lundi = jour.Date.AddDays(-decalage);
            int semaine = ISOWeek.GetWeekOfYear(lundi) + 100 * ISOWeek.GetYear(lundi);
            var hasard = new Random(unchecked((int)(semaine * 7919L + graine * 104729L)));
            int duree = Math.Max(1, plan.DureeMin);
            int de = Math.Clamp(plan.DeHeure, 0, 23) * 60, a = Math.Clamp(plan.AHeure, 1, 24) * 60;
            if (a - de < duree) a = Math.Min(24 * 60, de + duree);
            var tirees = new List<Creneau>();
            for (int essai = 0; tirees.Count < Math.Clamp(plan.NombreAleatoire, 0, 50) && essai < 500; essai++)
            {
                int j = hasard.Next(7);
                int debut = de + hasard.Next(Math.Max(1, (a - de - duree) / 15 + 1)) * 15;
                var c = new Creneau(lundi.AddDays(j).AddMinutes(debut), lundi.AddDays(j).AddMinutes(debut + duree));
                if (tirees.Any(t => c.Debut < t.Fin && t.Debut < c.Fin)) continue;
                tirees.Add(c);
            }
            return tirees.OrderBy(c => c.Debut).ToList();
        }

        // ─── Le texte du panel ──────────────────────────────────────────────────────────────

        private static readonly string[] NomsJours = { "dim", "lun", "mar", "mer", "jeu", "ven", "sam" };

        /// <summary>
        /// Lit des tranches fixes : « ven 18-22 ; sam 9-10, 14-15, 20-24 », « tous 20h-23h »,
        /// « lun-ven 18:30-22 ». Un jour : lun mar mer jeu ven sam dim (ou leur nom entier), « tous »,
        /// ou un intervalle « lun-ven ». Une tranche qui finit avant de commencer passe minuit.
        /// Ce qui ne se lit pas est rendu dans <paramref name="erreurs"/>.
        /// </summary>
        public static List<Tranche> LireTranches(string? texte, List<string>? erreurs = null)
        {
            var tranches = new List<Tranche>();
            if (string.IsNullOrWhiteSpace(texte)) return tranches;
            foreach (string bloc in texte.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int espace = bloc.IndexOf(' ');
                if (espace < 0) { erreurs?.Add(bloc); continue; }
                var jours = LireJours(bloc[..espace].Trim().ToLowerInvariant());
                if (jours.Count == 0) { erreurs?.Add(bloc); continue; }
                foreach (string morceau in bloc[(espace + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var bornes = morceau.Split('-', StringSplitOptions.TrimEntries);
                    if (bornes.Length != 2 || LireHeure(bornes[0]) is not int d || LireHeure(bornes[1]) is not int f || d == f)
                    {
                        erreurs?.Add(morceau);
                        continue;
                    }
                    if (f < d) f += 24 * 60;
                    foreach (var jour in jours) tranches.Add(new Tranche(jour, d, f));
                }
            }
            return tranches;
        }

        private static List<DayOfWeek> LireJours(string mot)
        {
            if (mot is "tous" or "chaque" or "tlj" or "*") return Enum.GetValues<DayOfWeek>().ToList();
            var bornes = mot.Split('-');
            if (bornes.Length == 2 && Jour(bornes[0]) is DayOfWeek a && Jour(bornes[1]) is DayOfWeek b)
            {
                var liste = new List<DayOfWeek>();
                for (int i = 0, j = (int)a; i < 7; i++, j = (j + 1) % 7)
                {
                    liste.Add((DayOfWeek)j);
                    if (j == (int)b) break;
                }
                return liste;
            }
            return Jour(mot) is DayOfWeek seul ? new List<DayOfWeek> { seul } : new List<DayOfWeek>();
        }

        private static DayOfWeek? Jour(string mot)
        {
            mot = mot.Trim().TrimEnd('.');
            if (mot.Length < 3) return null;
            string debut = mot[..3];
            if (debut == "mon") return DayOfWeek.Monday;
            if (debut == "tue") return DayOfWeek.Tuesday;
            if (debut == "wed") return DayOfWeek.Wednesday;
            if (debut == "thu") return DayOfWeek.Thursday;
            if (debut == "fri") return DayOfWeek.Friday;
            if (debut == "sat") return DayOfWeek.Saturday;
            if (debut == "sun") return DayOfWeek.Sunday;
            int i = Array.IndexOf(NomsJours, debut);
            return i >= 0 ? (DayOfWeek)i : null;
        }

        /// <summary>« 18 », « 18h », « 18h30 », « 18:30 » → minutes depuis minuit ; « 24 » = minuit le soir.</summary>
        private static int? LireHeure(string texte)
        {
            texte = texte.Trim().ToLowerInvariant().Replace('h', ':');
            if (texte.EndsWith(':')) texte = texte[..^1];
            var parts = texte.Split(':');
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) || h < 0 || h > 24) return null;
            int m = 0;
            if (parts.Length > 1 && parts[1].Length > 0 &&
                (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out m) || m < 0 || m > 59)) return null;
            if (h == 24 && m > 0) return null;
            return h * 60 + m;
        }

        /// <summary>Une tranche en mots, pour le joueur : « vendredi de 18 h à 22 h ».</summary>
        public static string Texte(Creneau c, string? langue)
        {
            var culture = CultureInfo.GetCultureInfo(langue == "en" ? "en-GB" : langue == "es" ? "es-ES" : "fr-FR");
            string jour = culture.DateTimeFormat.GetDayName(c.Debut.DayOfWeek);
            string H(DateTime t) => t.Minute == 0 ? $"{t.Hour} h" : $"{t.Hour} h {t.Minute:00}";
            string fin = c.Fin.Date > c.Debut.Date && c.Fin.TimeOfDay == TimeSpan.Zero ? "24 h" : H(c.Fin);
            return langue switch
            {
                "en" => $"{jour} {c.Debut:HH:mm}-{(fin == "24 h" ? "24:00" : c.Fin.ToString("HH:mm"))} (French time)",
                "es" => $"{jour} de {H(c.Debut)} a {fin} (hora francesa)",
                _ => $"{jour} de {H(c.Debut)} à {fin} (heure française)",
            };
        }

        // ─── Depuis les réglages ────────────────────────────────────────────────────────────

        /// <summary>
        /// Le plan d'un réglage à 7 clés (<c>{prefixe}.mode</c>, <c>.tranches</c>, <c>.duree_min</c>,
        /// <c>.aleatoire_nombre</c>, <c>.aleatoire_de_h</c>, <c>.aleatoire_a_h</c>) : voir
        /// <see cref="Declarer"/>. Sans service de réglages (tests) : <paramref name="defaut"/>.
        /// </summary>
        public static PlanHoraire Lire(string prefixe, PlanHoraire defaut)
        {
            try
            {
                var mode = LireMode(ReglagesServeur.Valeur(prefixe + ".mode"), defaut.Mode);
                return new PlanHoraire
                {
                    Mode = mode,
                    Tranches = LireTranches(ReglagesServeur.Valeur(prefixe + ".tranches")),
                    DureeMin = (int)ReglagesServeur.Entier(prefixe + ".duree_min"),
                    NombreAleatoire = (int)ReglagesServeur.Entier(prefixe + ".aleatoire_nombre"),
                    DeHeure = (int)ReglagesServeur.Entier(prefixe + ".aleatoire_de_h"),
                    AHeure = (int)ReglagesServeur.Entier(prefixe + ".aleatoire_a_h"),
                };
            }
            catch
            {
                return defaut;
            }
        }

        public static ModeHoraire LireMode(string? texte, ModeHoraire defaut)
            => (texte ?? "").Trim().ToLowerInvariant() switch
            {
                "toujours" or "tout le temps" or "always" => ModeHoraire.Toujours,
                "fixe" or "fixes" or "fixed" => ModeHoraire.Fixe,
                "automatique" or "auto" => ModeHoraire.Automatique,
                "aleatoire" or "aléatoire" or "random" => ModeHoraire.Aleatoire,
                _ => defaut,
            };

        /// <summary>Les 6 réglages d'un plan, pour le panel d'un module (percepteurs, AvA…).</summary>
        public static IEnumerable<Reglage> Declarer(string prefixe, string module, string quoi, PlanHoraire defaut)
        {
            yield return Reglage.Texte(prefixe + ".mode", module,
                $"Quand {quoi} : toujours, fixe (tranches ci-dessous), automatique (chaque jour une tranche qui commence à l'heure de la pose, comme Altérya) ou aleatoire (tranches tirées chaque semaine). Heure française.",
                defaut.Mode.ToString().ToLowerInvariant());
            yield return Reglage.Texte(prefixe + ".tranches", module,
                "Mode fixe : les tranches, « jour heures, heures ; jour heures » (ex. « ven 18-22 ; sam 9-10, 14-15, 20-24 », « tous 20h-23h », « lun-ven 18h30-22 »).",
                string.Join(" ; ", defaut.Tranches.GroupBy(t => t.Jour).Select(g => $"{NomsJours[(int)g.Key]} {string.Join(", ", g.Select(t => $"{t.DebutMin / 60}-{t.FinMin / 60}"))}")));
            yield return Reglage.Nombre(prefixe + ".duree_min", module,
                "Modes automatique et aléatoire : durée d'une tranche, en minutes.", defaut.DureeMin, 1, 24 * 60);
            yield return Reglage.Nombre(prefixe + ".aleatoire_nombre", module,
                "Mode aléatoire : nombre de tranches tirées par semaine.", defaut.NombreAleatoire, 0, 50);
            yield return Reglage.Nombre(prefixe + ".aleatoire_de_h", module,
                "Mode aléatoire : les tranches commencent au plus tôt à cette heure.", defaut.DeHeure, 0, 23);
            yield return Reglage.Nombre(prefixe + ".aleatoire_a_h", module,
                "Mode aléatoire : les tranches finissent au plus tard à cette heure (24 = minuit).", defaut.AHeure, 1, 24);
        }
    }

    public enum ModeHoraire { Toujours, Fixe, Automatique, Aleatoire }

    /// <summary>Une tranche fixe : un jour, de <c>DebutMin</c> à <c>FinMin</c> minutes (plus de 1 440 : le lendemain).</summary>
    public readonly record struct Tranche(DayOfWeek Jour, int DebutMin, int FinMin);

    /// <summary>Une tranche datée, en heure française.</summary>
    public sealed record Creneau(DateTime Debut, DateTime Fin);

    /// <summary>Un plan d'horaires (voir <see cref="Horaires"/>).</summary>
    public sealed record PlanHoraire
    {
        public ModeHoraire Mode { get; init; } = ModeHoraire.Toujours;
        public IReadOnlyList<Tranche> Tranches { get; init; } = Array.Empty<Tranche>();
        public int DureeMin { get; init; } = 120;
        public int NombreAleatoire { get; init; } = 7;
        public int DeHeure { get; init; } = 10;
        public int AHeure { get; init; } = 24;

        public static PlanHoraire Toujours { get; } = new();
    }
}
