using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Comptes.Appareils
{
    /// <summary>
    /// Les phrases de l'empreinte du PC (DL-09) : <c>datos\textes_appareils.json</c>, une langue par objet, relu quand il
    /// change. Ce qui manque prend le français du fichier, puis la phrase de repli ci-dessous (modèle de <c>TextesControle</c>).
    /// </summary>
    public static class TextesAppareils
    {
        public const string Fichier = "textes_appareils.json";

        public const string NoteAuteur = "note.auteur";
        public const string NoteNouveauPc = "note.nouveau_pc";
        public const string NotePiece = "note.piece";
        public const string NoteVm = "note.vm";
        public const string AlerteVm = "alerte.vm";
        public const string AlerteChangements = "alerte.changements";
        public const string AlerteSuccession = "alerte.succession";
        public const string JoueurVm = "joueur.vm";

        public static string Element(string nom) => "element." + nom;

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [NoteAuteur] = "Empreinte du PC",
            [NoteNouveauPc] = "Joue aussi sur un autre PC : « {0} », code d'appareil {1}. Rien de bloquant.",
            [NotePiece] = "PC « {0} » reconnu malgré un changement ({1}), code d'appareil {2}. Rien de bloquant.",
            [NoteVm] = "Connexion depuis une machine virtuelle ({0}), code d'appareil {1}.",
            [AlerteVm] = "Machine virtuelle repérée au launcher ({0}), depuis {1}.",
            [AlerteChangements] = "Le compte {0} a utilisé {1} PC différents en {2} min : à vérifier (rien n'est bloqué).",
            [AlerteSuccession] = "{0} comptes se succèdent sur le même PC en {1} h ({2}) : à vérifier (rien n'est bloqué).",
            [JoueurVm] = "Le jeu ne se lance pas depuis une machine virtuelle : lancez-le depuis votre PC.",
            ["element.carteMere"] = "carte mère",
            ["element.processeur"] = "processeur",
            ["element.disque"] = "disque",
            ["element.installation"] = "installation du système",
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
