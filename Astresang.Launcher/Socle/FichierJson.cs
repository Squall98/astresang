using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Astresang.Launcher.Socle
{
    /// <summary>
    /// Lit un fichier JSON du launcher en deux couches : celui embarqué dans l'exe (la valeur de repli, toujours
    /// là, même dans un seul fichier) puis, s'il existe, celui du même nom à côté de l'exe ou dans le dossier
    /// donné, qui remplace clé par clé. Ainsi un texte ou un réglage se change sans recompiler, et une clé
    /// oubliée dans le fichier d'à côté garde sa valeur embarquée.
    /// </summary>
    public static class FichierJson
    {
        /// <summary>Le début du nom des ressources embarquées (voir le .csproj, <c>LogicalName</c>).</summary>
        public const string PrefixeRessource = "Astresang.Launcher.Donnees.";

        /// <summary>Le JSON embarqué <paramref name="nom"/> (ressource <c>Astresang.Launcher.Donnees.&lt;nom&gt;</c>).</summary>
        public static JsonObject Embarque(string nom)
        {
            var asm = typeof(FichierJson).Assembly;
            string ressource = PrefixeRessource + nom;
            using Stream? flux = asm.GetManifestResourceStream(ressource);
            if (flux == null) return new JsonObject();
            try { return JsonNode.Parse(flux, documentOptions: Options) as JsonObject ?? new JsonObject(); }
            catch (JsonException ex)
            {
                // DL-18 : un fichier embarqué mal écrit se taisait (distribution.json, barre oblique non doublée) : on le dit.
                Noter(ressource, ex.Message);
                return new JsonObject();
            }
        }

        /// <summary>Le JSON embarqué, recouvert par le fichier du même nom dans <paramref name="dossier"/> s'il existe.</summary>
        public static JsonObject Charger(string nom, string? dossier = null)
        {
            var racine = Embarque(nom);
            string chemin = Path.Combine(dossier ?? AppContext.BaseDirectory, nom);
            if (!File.Exists(chemin)) { Oublier(chemin); return racine; }
            try
            {
                if (JsonNode.Parse(File.ReadAllText(chemin), documentOptions: Options) is JsonObject dessus)
                    Fusionner(racine, dessus);
                Oublier(chemin);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                Noter(chemin, ex.Message);
            }
            return racine;
        }

        // ─── Recette DL-17, défaut n° 8 : un fichier illisible se dit au joueur, pas seulement au journal ──────────

        private static readonly object Verrou = new();
        private static readonly System.Collections.Generic.List<string> _illisibles = new();

        /// <summary>
        /// Les fichiers de réglages lus depuis le démarrage et restés illisibles (chemin complet, ou ressource embarquée) :
        /// la fenêtre le dit dans sa barre. Un fichier redevenu lisible en sort à sa lecture suivante.
        /// </summary>
        public static System.Collections.Generic.IReadOnlyList<string> Illisibles
        {
            get { lock (Verrou) return _illisibles.ToArray(); }
        }

        /// <summary>Prévient quand un fichier vient d'être trouvé illisible (son chemin).</summary>
        public static event Action<string>? Illisible;

        private static void Noter(string chemin, string erreur)
        {
            Console.WriteLine($"[Launcher] {Path.GetFileName(chemin)} illisible ({chemin}), valeurs embarquées gardées : {erreur}");
            bool nouveau;
            lock (Verrou)
            {
                nouveau = !_illisibles.Contains(chemin, StringComparer.OrdinalIgnoreCase);
                if (nouveau) _illisibles.Add(chemin);
            }
            if (nouveau) Illisible?.Invoke(chemin);
        }

        private static void Oublier(string chemin)
        {
            lock (Verrou) _illisibles.RemoveAll(c => string.Equals(c, chemin, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Recopie <paramref name="dessus"/> sur <paramref name="dessous"/>, objet par objet.</summary>
        public static void Fusionner(JsonObject dessous, JsonObject dessus)
        {
            foreach (var (cle, valeur) in dessus)
            {
                if (valeur is JsonObject sous && dessous[cle] is JsonObject existant) Fusionner(existant, sous);
                else dessous[cle] = valeur?.DeepClone();
            }
        }

        /// <summary>La valeur au bout d'un chemin à points (<c>accueil.titre</c>), ou null.</summary>
        public static JsonNode? Lire(JsonObject racine, string chemin)
        {
            JsonNode? ici = racine;
            foreach (string morceau in chemin.Split('.'))
            {
                if (ici is not JsonObject obj || !obj.TryGetPropertyValue(morceau, out ici)) return null;
            }
            return ici;
        }

        private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    }
}
