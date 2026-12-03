using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.OuvertureDuServeur
{
    /// <summary>Une fonction du jeu qu'on peut couper à chaud.</summary>
    /// <param name="Id">Identifiant stable (« hdv ») ; donne l'interrupteur « fonction.&lt;id&gt;.active ».</param>
    /// <param name="Nom">Le nom montré dans le panel.</param>
    /// <param name="Aide">Ce que ça coupe, en une phrase.</param>
    /// <param name="Roles">Les débuts de « Role » des routes de l'aiguillage qu'elle couvre (« HDV : »).</param>
    /// <param name="Message">Ce que lit le joueur quand la fonction est coupée.</param>
    public sealed record FonctionCoupable(string Id, string Nom, string Aide, IReadOnlyList<string> Roles, string Message)
    {
        public string Cle => Fonctions.CleDe(Id);
    }

    /// <summary>
    /// Couper une fonction à chaud (étape DP-39) [2.11] : un interrupteur par fonction (« fonction.hdv.active »),
    /// relu à chaque message du jeu, donc sans redémarrage ni annonce. Le catalogue (nom, routes couvertes,
    /// message au joueur) est écrit dans <c>content/admin/fonctions.json</c> ; le code ne garde qu'une liste
    /// vide de repli. Contrat pour les appelants : voir <see cref="Coupee"/> et <see cref="MessageSiCoupee"/>.
    /// </summary>
    public static class Fonctions
    {
        public const string Fichier = "admin/fonctions.json";
        public const string Module = "Fonctions";
        public const string MessageDeRepli = "Cette fonction est coupée pour l'instant.";

        /// <summary>Pour les tests : le catalogue à la place du fichier (null = le fichier).</summary>
        internal static IReadOnlyList<FonctionCoupable>? CatalogueEssai;

        private static IReadOnlyList<FonctionCoupable>? _lu;

        public static string CleDe(string id) => $"fonction.{id.Trim().ToLowerInvariant()}.active";

        public static IReadOnlyList<FonctionCoupable> Catalogue()
            => CatalogueEssai ?? (_lu ??= Lire(CheminParDefaut()));

        private static string CheminParDefaut()
        {
            try { return Astresang.Launcher.Paths.ContentFile(Fichier); } catch (Exception) { return Fichier; }
        }

        /// <summary>Lit un catalogue ; un fichier absent ou abîmé donne une liste vide (rien ne se coupe).</summary>
        public static IReadOnlyList<FonctionCoupable> Lire(string chemin)
        {
            var liste = new List<FonctionCoupable>();
            try
            {
                if (!File.Exists(chemin)) return liste;
                using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                if (!doc.RootElement.TryGetProperty("fonctions", out var fonctions)) return liste;
                foreach (var f in fonctions.EnumerateArray())
                {
                    string id = Texte(f, "id").Trim().ToLowerInvariant();
                    if (id.Length == 0 || liste.Any(x => x.Id == id)) continue;
                    var roles = f.TryGetProperty("roles", out var r) && r.ValueKind == JsonValueKind.Array
                        ? r.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                        : new List<string>();
                    string nom = Texte(f, "nom");
                    liste.Add(new FonctionCoupable(id, nom.Length > 0 ? nom : id, Texte(f, "aide"), roles, Texte(f, "message")));
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
            {
                Console.WriteLine($"[Fonctions] Catalogue illisible ({ex.Message}) : aucune fonction ne peut être coupée.");
                liste.Clear();
            }
            return liste;
        }

        private static string Texte(JsonElement e, string nom)
            => e.TryGetProperty(nom, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        /// <summary>Vrai si la fonction est allumée (par défaut, et si le réglage est illisible).</summary>
        public static bool Active(string id)
        {
            try { return ReglagesServeur.Booleen(CleDe(id)); } catch (Exception) { return true; }
        }

        /// <summary>
        /// La fonction coupée qui couvre ce rôle de route de l'aiguillage, ou null (rien de coupé).
        /// Relue à chaque appel : un changement du panel vaut au message suivant.
        /// </summary>
        public static FonctionCoupable? Coupee(string roleDeRoute)
        {
            if (string.IsNullOrEmpty(roleDeRoute)) return null;
            foreach (var f in Catalogue())
            {
                if (f.Roles.Any(p => roleDeRoute.StartsWith(p, StringComparison.OrdinalIgnoreCase)) && !Active(f.Id))
                    return f;
            }
            return null;
        }

        /// <summary>Le message à dire au joueur si ce rôle de route est coupé, sinon null.</summary>
        public static string? MessageSiCoupee(string roleDeRoute)
        {
            var f = Coupee(roleDeRoute);
            if (f == null) return null;
            return string.IsNullOrWhiteSpace(f.Message) ? MessageDeRepli : f.Message.Trim();
        }

        /// <summary>Pour les tests : relire le fichier.</summary>
        internal static void Oublier() => _lu = null;
    }

    /// <summary>Un interrupteur par fonction du catalogue, allumé au départ, pris en compte tout de suite.</summary>
    internal sealed class ReglagesFonctions : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
            => Fonctions.Catalogue().Select(f => Reglage.OuiNon(f.Cle, Fonctions.Module,
                $"Fonction « {f.Nom} » allumée. Non : coupée tout de suite, sans redémarrage. {f.Aide}".Trim(), true));
    }
}
