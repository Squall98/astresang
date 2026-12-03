using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Admin.Entree
{
    /// <summary>
    /// Les phrases de la file d'attente (étape DP-46, reprise DP-32) : lues dans <c>datos\textes_entree.json</c>, une
    /// langue par objet, une phrase par clé, relu quand il change. Ce qui manque (fichier, langue, clé) prend le français
    /// du fichier, puis la phrase de repli ci-dessous (même modèle que <c>TextesStaffEnJeu</c>).
    /// </summary>
    public static class TextesEntree
    {
        public const string Fichier = "textes_entree.json";

        /// <summary>{0} : « 1 joueur » ou « 5 joueurs » ; {1} : la place ; {2} : combien attendent ; {3} : minutes de garde.</summary>
        public const string FileAttente = "file.attente";
        public const string UnJoueur = "file.un_joueur";
        public const string DesJoueurs = "file.des_joueurs";
        /// <summary>{0} : secondes pendant lesquelles la place est réservée.</summary>
        public const string AVous = "file.a_vous";
        public const string Quittee = "file.quittee";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [FileAttente] = "Le serveur est complet ({0}). Vous êtes {1}/{2} dans la file d'attente. Réessayez dans un instant : votre place est gardée {3} min.",
            [UnJoueur] = "{0} joueur",
            [DesJoueurs] = "{0} joueurs",
            [AVous] = "C'est votre tour : lancez le jeu, votre place est gardée {0} s.",
            [Quittee] = "Vous avez quitté la file d'attente.",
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
