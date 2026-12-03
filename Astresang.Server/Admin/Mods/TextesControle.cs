using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Admin.ModsDuJeu
{
    /// <summary>
    /// Les phrases du contrôle du jeu (étape DP-30) : lues dans <c>datos\textes_controle.json</c>, une langue par objet,
    /// une phrase par clé, relu quand il change. Ce qui manque (fichier, langue, clé) prend le français du fichier,
    /// puis la phrase de repli ci-dessous (même modèle que <c>TextesConnexion</c>).
    /// </summary>
    public static class TextesControle
    {
        public const string Fichier = "textes_controle.json";

        public const string JoueurModInconnu = "joueur.mod_inconnu";
        public const string NoteAuteur = "note.auteur";
        public const string Alerte = "alerte";

        /// <summary>La clé de la note d'une sorte de signal.</summary>
        public static string Note(string type) => "note." + type;

        /// <summary>La clé du nom d'une sorte de signal.</summary>
        public static string NomType(string type) => "type." + type;

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [JoueurModInconnu] = "Le jeu ne peut pas se lancer : {0} n'est pas un mod autorisé sur ce serveur. Retirez-le du dossier Mods du jeu, puis relancez.",
            [NoteAuteur] = "Contrôle du jeu",
            ["note." + TypeSignal.ModInconnu] = "Lancement refusé par le contrôle du jeu : mod hors de la liste autorisée ({0}).",
            ["note." + TypeSignal.OutilDetecte] = "Contrôle du jeu : programme greffé sur le jeu ({0}).",
            ["note." + TypeSignal.FichierInterdit] = "Contrôle du jeu : fichier interdit dans le dossier du jeu ({0}).",
            ["note." + TypeSignal.FichierModifie] = "Contrôle du jeu : fichier du jeu modifié ({0}).",
            [Alerte] = "Contrôle du jeu, compte {0} : {1} ({2}).",
            ["type." + TypeSignal.ModInconnu] = "Mod inconnu",
            ["type." + TypeSignal.OutilDetecte] = "Outil détecté",
            ["type." + TypeSignal.FichierInterdit] = "Fichier interdit",
            ["type." + TypeSignal.FichierModifie] = "Fichier modifié",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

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
