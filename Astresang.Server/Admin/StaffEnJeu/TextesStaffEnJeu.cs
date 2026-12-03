using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Admin.StaffDuJeu
{
    /// <summary>
    /// Les phrases du staff en jeu (étape DP-41, reprise de DP-20) : lues dans <c>datos\textes_staff_en_jeu.json</c>, une
    /// langue par objet, une phrase par clé, relu quand il change. Ce qui manque (fichier, langue, clé) prend le français du
    /// fichier, puis la phrase de repli ci-dessous (même modèle que <c>TextesSignalements</c>).
    /// </summary>
    public static class TextesStaffEnJeu
    {
        public const string Fichier = "textes_staff_en_jeu.json";

        // Ce que lit le membre du staff (commandes .invisible et .bloquermp, rappel à l'arrivée).
        public const string RappelLesDeux = "staff.rappel_les_deux";
        public const string RappelInvisible = "staff.rappel_invisible";
        public const string RappelMp = "staff.rappel_mp";
        public const string SyntaxeInvisible = "staff.syntaxe_invisible";
        public const string SyntaxeBloquerMp = "staff.syntaxe_bloquermp";
        public const string DevenuInvisible = "staff.devenu_invisible";
        public const string DevenuVisible = "staff.devenu_visible";
        public const string MpFermes = "staff.mp_fermes";
        public const string MpOuverts = "staff.mp_ouverts";

        // Ce que lit le joueur.
        public const string MpRefuse = "joueur.mp_refuse";

        // Pourquoi un nom est refusé (journal du serveur et panel ; le jeu dit seulement « nom déjà pris »).
        public const string NomVide = "nom.vide";
        public const string NomInterdit = "nom.interdit";
        public const string NomRessemble = "nom.ressemble";
        public const string NomInsulte = "nom.insulte";
        public const string NomForme = "nom.forme";
        public const string NomAccepte = "nom.accepte";
        public const string NomQuel = "nom.quel";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [RappelLesDeux] = "Staff : tu es invisible et tes messages privés sont bloqués (.invisible, .bloquermp pour changer).",
            [RappelInvisible] = "Staff : tu es invisible (.invisible non pour te montrer).",
            [RappelMp] = "Staff : tes messages privés sont bloqués (.bloquermp non pour les ouvrir).",
            [SyntaxeInvisible] = "Syntaxe : .invisible [oui | non]",
            [SyntaxeBloquerMp] = "Syntaxe : .bloquermp [oui | non]",
            [DevenuInvisible] = "Tu es invisible : les joueurs ne te voient plus (le staff si). Ta marque reste quand tu parles.",
            [DevenuVisible] = "Tu es de nouveau visible.",
            [MpFermes] = "Tes messages privés sont bloqués (sauf de qui tu viens d'écrire, pendant 30 min).",
            [MpOuverts] = "Tes messages privés sont ouverts.",
            [MpRefuse] = "Ce membre du staff ne reçoit pas de messages privés pour l'instant.",
            [NomVide] = "Ce nom est vide.",
            [NomInterdit] = "Ce nom est interdit : il fait passer pour le staff ou pour l'équipe du jeu.",
            [NomRessemble] = "Ce nom ressemble trop à celui d'un membre du staff.",
            [NomInsulte] = "Ce nom contient un mot interdit.",
            [NomForme] = "Ce nom n'a pas la forme d'un nom du jeu (une majuscule, des lettres, deux tirets au plus).",
            [NomAccepte] = "Ce nom serait accepté (s'il n'est pas déjà pris ni réservé).",
            [NomQuel] = "Quel nom ?",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

        public static string Get(string cle, params object[] valeurs) => GetEn("fr", cle, valeurs);

        public static string GetEn(string? langue, string cle, params object[] valeurs)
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
                   && !string.IsNullOrWhiteSpace(phrase) ? phrase : null;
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
