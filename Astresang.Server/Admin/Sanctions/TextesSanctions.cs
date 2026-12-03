using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Managers;

namespace Astresang.Server.Admin.SanctionsDuJeu
{
    /// <summary>
    /// Ce que lit le joueur sanctionné (étapes DP-21 et DP-42) : lu dans <c>datos\textes_sanctions.json</c>, une langue par
    /// objet, une phrase par clé, relu quand il change. Ce qui manque (fichier, langue, clé) prend le français du fichier,
    /// puis la phrase de repli ci-dessous (même modèle que <c>TextesSignalements</c>). Au vouvoiement.
    /// </summary>
    public static class TextesSanctions
    {
        public const string Fichier = "textes_sanctions.json";

        // Quand la sanction est posée ou levée, et après chaque combat.
        public const string PoseeCle = "joueur.posee";
        public const string EffetMuet = "effet.muet";
        public const string EffetMuetPublic = "effet.muet_public";
        public const string EffetMalus = "effet.malus";
        public const string EffetEmissaire = "effet.emissaire";
        public const string LeveeCle = "joueur.levee";
        public const string DecompteCle = "joueur.decompte";
        public const string MalusFini = "joueur.malus_fini";

        // Le rappel à l'entrée en jeu (DP-42) : une ligne par sanction en cours.
        public const string RappelCle = "rappel.ligne";
        public const string RappelMuet = "rappel.muet";
        public const string RappelMuetPublic = "rappel.muet_public";
        public const string RappelMalus = "rappel.malus";
        public const string RappelEmissaire = "rappel.emissaire";

        // Les morceaux.
        public const string Separateur = "liste.separateur";
        public const string DureeJours = "duree.jours";
        public const string DureeHeures = "duree.heures";
        public const string DureeMinutes = "duree.minutes";
        public const string DureeSansFin = "duree.sans_fin";

        /// <summary>La clé du nom d'un gain (<c>gain.xp</c>, <c>gain.butin</c>, <c>gain.kamas</c>, <c>gain.metiers</c>).</summary>
        public static string NomGain(GainTaux gain) => "gain." + gain switch
        {
            GainTaux.Xp => "xp",
            GainTaux.Butin => "butin",
            GainTaux.Kamas => "kamas",
            GainTaux.XpMetier => "metiers",
            _ => gain.ToString().ToLowerInvariant(),
        };

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [PoseeCle] = "Sanction : {0}. Motif : {1}. Effet : {2}.",
            [EffetMuet] = "pas de chat pendant {0}",
            [EffetMuetPublic] = "pas de canaux publics pendant {0}",
            [EffetMalus] = "gains x{0} pendant {1} combats gagnés",
            [EffetEmissaire] = "interdit du prochain Émissaire",
            [LeveeCle] = "Votre sanction « {0} » est levée.",
            [DecompteCle] = "Malus de sanction : gains x{0}, encore {1} combat(s) gagné(s).",
            [MalusFini] = "Votre malus de sanction est terminé : vos gains redeviennent normaux.",
            [RappelCle] = "Rappel, sanction en cours « {0} » (motif : {1}) : {2}.",
            [RappelMuet] = "pas de chat, encore {0}",
            [RappelMuetPublic] = "pas de canaux publics, encore {0} (messages privés, guilde et groupe restent ouverts)",
            [RappelMalus] = "gains x{0} ({1}), encore {2} combat(s) gagné(s) sur {3}",
            [RappelEmissaire] = "interdit de la prochaine venue de l'Émissaire",
            [Separateur] = ", ",
            [DureeJours] = "{0} jour(s)",
            [DureeHeures] = "{0} h",
            [DureeMinutes] = "{0} min",
            [DureeSansFin] = "sans date de fin",
            ["gain.xp"] = "XP",
            ["gain.butin"] = "butin",
            ["gain.kamas"] = "kamas",
            ["gain.metiers"] = "XP des métiers",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

        // ─── Les phrases ────────────────────────────────────────────────────────────────────

        /// <param name="muetPublicSeulement">Le muet ne ferme que les canaux publics (le type n'a pas de muet partout).</param>
        public static string Posee(Sanction s, string? langue, bool muetPublicSeulement = false)
        {
            var effets = new List<string>();
            if (s.FinMuet is { } f)
                effets.Add(Get(langue, muetPublicSeulement ? EffetMuetPublic : EffetMuet,
                               Duree((int)Math.Ceiling((f - s.Debut).TotalMinutes), langue)));
            if (s.MalusActif) effets.Add(Get(langue, EffetMalus, Facteur(s), s.CombatsRestants));
            if (s.Emissaire) effets.Add(Get(langue, EffetEmissaire));
            return Get(langue, PoseeCle, s.Nom, s.Motif, string.Join(Get(langue, Separateur), effets));
        }

        public static string Levee(Sanction s, string? langue) => Get(langue, LeveeCle, s.Nom);

        public static string Decompte(Sanction s, string? langue)
            => s.CombatsRestants <= 0 ? Get(langue, MalusFini) : Get(langue, DecompteCle, Facteur(s), s.CombatsRestants);

        /// <summary>
        /// La ligne du rappel pour une sanction en cours, avec tout ce qui pèse encore et ce qui en reste ; null si plus rien
        /// ne pèse (muet fini, malus usé, Émissaire passé).
        /// </summary>
        /// <param name="muets">Les muets encore actifs posés par cette sanction (genre, fin ; fin vide : sans fin).</param>
        public static string? Rappel(Sanction s, IEnumerable<(GenreRestriction Genre, DateTime? Fin)> muets, DateTime maintenant, string? langue)
        {
            var effets = new List<string>();
            foreach (var (genre, fin) in muets.OrderBy(m => m.Genre == GenreRestriction.Muet ? 0 : 1))
            {
                string reste = fin is { } f ? Duree(Math.Max(1, (int)Math.Ceiling((f - maintenant).TotalMinutes)), langue) : Get(langue, DureeSansFin);
                effets.Add(Get(langue, genre == GenreRestriction.MuetPublic ? RappelMuetPublic : RappelMuet, reste));
            }
            if (s.MalusActif)
            {
                string gains = string.Join(Get(langue, Separateur),
                    TypeSanction.Gains(s.Gains).OrderBy(g => g).Select(g => Get(langue, NomGain(g))));
                effets.Add(Get(langue, RappelMalus, Facteur(s), gains, s.CombatsRestants, s.CombatsTotal));
            }
            if (s.Emissaire) effets.Add(Get(langue, RappelEmissaire));
            if (effets.Count == 0) return null;
            return Get(langue, RappelCle, s.Nom, s.Motif, string.Join(Get(langue, Separateur), effets));
        }

        /// <summary>
        /// Une durée en deux unités au plus : « 2 jour(s) 3 h », « 1 h 30 min », « 12 min ». Les durées rondes gardent une
        /// seule unité (« 1 jour(s) », « 1 h »), comme avant DP-42.
        /// </summary>
        public static string Duree(int minutes, string? langue)
        {
            minutes = Math.Max(0, minutes);
            int jours = minutes / 1440, heures = minutes % 1440 / 60, min = minutes % 60;
            var morceaux = new List<string>();
            if (jours > 0)
            {
                morceaux.Add(Get(langue, DureeJours, jours));
                if (heures > 0) morceaux.Add(Get(langue, DureeHeures, heures));
            }
            else if (heures > 0)
            {
                morceaux.Add(Get(langue, DureeHeures, heures));
                if (min > 0) morceaux.Add(Get(langue, DureeMinutes, min));
            }
            else morceaux.Add(Get(langue, DureeMinutes, min));
            return string.Join(" ", morceaux);
        }

        private static string Facteur(Sanction s) => s.Facteur.ToString("0.##", Nombres);

        private static readonly CultureInfo Nombres = CultureInfo.GetCultureInfo("fr-FR");

        // ─── Le fichier ─────────────────────────────────────────────────────────────────────

        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            string? modele = DuFichier(l, cle) ?? DuFichier("fr", cle);
            if (modele == null && !Repli.TryGetValue(cle, out modele)) return cle;
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        private static string? DuFichier(string langue, string cle)
        {
            var lus = Lire();
            return lus != null && lus.TryGetValue(langue, out var phrases) && phrases.TryGetValue(cle, out var phrase)
                   && !string.IsNullOrEmpty(phrase) ? phrase : null;
        }

        private static Dictionary<string, Dictionary<string, string>>? Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                if (!System.IO.File.Exists(chemin)) return null;
                var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lus != null && _chemin == chemin && _date == date) return _lus;
                    var lus = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    foreach (var langue in doc.RootElement.EnumerateObject())
                    {
                        if (langue.Value.ValueKind != JsonValueKind.Object) continue;
                        var phrases = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var p in langue.Value.EnumerateObject())
                            if (p.Value.ValueKind == JsonValueKind.String) phrases[p.Name] = p.Value.GetString()!;
                        lus[langue.Name] = phrases;
                    }
                    (_lus, _chemin, _date) = (lus, chemin, date);
                    return lus;
                }
            }
            catch (Exception)
            {
                return null;   // un fichier abîmé ne coupe rien : les phrases de repli prennent le relais
            }
        }
    }
}
