using System.Collections.Generic;
using System.Text.Json;
using MelonLoader;

namespace AstresangFix.Astresang.Identite
{
    /// <summary>
    /// Astresang (étape D1a-21) : la monnaie maison (objet 20440, ex-« Astresang Coin ») et les noms
    /// des 9 marchands, servis par le serveur [S6.6, MA.13].
    /// </summary>
    /// <remarks>
    /// Coupée jusqu'à la séance boutique (réglage <c>identite.monnaie_maison.active</c> du serveur) :
    /// l'objet garde alors son nom du jeu. Allumée, le nom (« Ogrine » pour
    /// l'instant, réglable) et la description passent par la table de AstresangRenames de Class1.cs,
    /// déjà branchée sur tous les chemins du texte (inventaire, chat, HDV, combat).
    /// </remarks>
    internal static class Monnaie
    {
        internal static bool Active { get; private set; }
        internal static string Nom { get; private set; }
        internal static int NombreDeMarchands => _marchands.Count;

        private static int _objet, _cleNom, _cleDescription;
        private static string _description;
        private static readonly List<(int Cle, string Nom)> _marchands = new List<(int, string)>();

        internal static void Lire(JsonElement monnaie, JsonElement marchands)
        {
            Active = monnaie.TryGetProperty("active", out var a) && a.ValueKind == JsonValueKind.True;
            _objet = monnaie.GetProperty("objet").GetInt32();
            _cleNom = monnaie.GetProperty("cle_nom").GetInt32();
            _cleDescription = monnaie.GetProperty("cle_description").GetInt32();
            Nom = Identite.Texte(monnaie, "nom");
            _description = Identite.Texte(monnaie, "description");

            _marchands.Clear();
            foreach (var m in marchands.EnumerateArray())
            {
                string nom = Identite.Texte(m, "nom");
                if (!string.IsNullOrEmpty(nom)) _marchands.Add((m.GetProperty("cle").GetInt32(), nom));
            }
        }

        internal static void Appliquer(MelonLogger.Instance log)
        {
            // Les marchands ne dépendent plus de la monnaie : ils attendent la bêta dans leur salle (D1a-49).
            foreach (var (cle, nom) in _marchands) AstresangRenames.AddName(cle, nom);

            if (!Active || string.IsNullOrEmpty(Nom)) return;

            var rename = new AstresangRenames.Rename
            {
                Name = Nom,
                NameId = _cleNom,
                DescriptionId = _cleDescription,
                // Textes en français seulement pour l'instant (1.3) : la même description quelle que
                // soit la langue du client, plutôt que l'ancienne.
                Description = string.IsNullOrEmpty(_description) ? null : new Dictionary<string, string>
                {
                    ["fr"] = _description, ["en"] = _description, ["es"] = _description,
                    ["de"] = _description, ["pt"] = _description,
                },
            };
            AstresangRenames.ById[_objet] = rename;
            AstresangRenames.AddName(_cleNom, Nom);
            if (_cleDescription != 0) AstresangRenames.ByDescriptionKey[_cleDescription] = rename;
        }
    }
}
