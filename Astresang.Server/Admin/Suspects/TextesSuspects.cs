using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Admin.Suspects
{
    /// <summary>
    /// Les phrases des comptes suspects (étape DP-26) : <c>datos/textes_suspects.json</c> (langue « fr »), avec une phrase
    /// de repli ici pour chaque clé ; un fichier absent ou abîmé ne coupe rien.
    /// </summary>
    public static class TextesSuspects
    {
        public const string Fichier = "textes_suspects.json";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            ["lien.pc"] = "même PC",
            ["lien.foyer"] = "même foyer déclaré",
            ["lien.staff"] = "compte joueur et compte staff",
            ["lien.ip"] = "même IP (hors 4G)",
            ["lien.echanges"] = "échanges",
            ["lien.combats"] = "combats en commun",
            ["couleur.vert"] = "vert",
            ["couleur.orange"] = "orange",
            ["couleur.rouge"] = "rouge",
            ["critere.empreinte"] = "Même PC que : {0}.",
            ["critere.ip"] = "Même IP (hors 4G et hors IP locales) que : {0}.",
            ["critere.alternees"] = "Connexions qui se relaient sur la même IP avec : {0} ({1} relais de moins de {2} min).",
            ["critere.vpn"] = "{0} connexion(s) depuis un VPN ou un hébergeur (dernière : {1}).",
            ["critere.deuxieme_compte"] = "{0} tentative(s) d'un deuxième compte sur le même PC (dernière : {1}).",
            ["critere.commun"] = "Groupe ou combat en commun avec : {0}.",
            ["critere.echanges"] = "Échanges avec : {0}.",
            ["compte"] = "{1} (n° {0})",
            ["fois"] = "{0} × {1}",
            ["alerte.rouge"] = "🔴 Compte suspect au rouge : {0}, {1} points (seuil {2}). {3} À vérifier dans le panel, page « Comptes suspects ». Rien n'est fait tout seul.",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, string>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        internal static string? CheminForce { get; set; }

        public static string Get(string cle, params object[] valeurs)
        {
            string? modele = null;
            var lus = Lire();
            if (lus != null && lus.TryGetValue(cle, out var p) && !string.IsNullOrWhiteSpace(p)) modele = p;
            if (modele == null && !Repli.TryGetValue(cle, out modele)) return cle;
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        private static Dictionary<string, string>? Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                if (!System.IO.File.Exists(chemin)) return null;
                var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lus != null && _chemin == chemin && _date == date) return _lus;
                    var lus = new Dictionary<string, string>(StringComparer.Ordinal);
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    if (doc.RootElement.TryGetProperty("fr", out var fr) && fr.ValueKind == JsonValueKind.Object)
                        foreach (var x in fr.EnumerateObject())
                            if (x.Value.ValueKind == JsonValueKind.String) lus[x.Name] = x.Value.GetString()!;
                    (_lus, _chemin, _date) = (lus, chemin, date);
                    return lus;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
