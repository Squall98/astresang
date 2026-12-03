using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Astresang.World.Quests
{
    /// <summary>
    /// Ce que le catalogue ne dit pas d'objectifs que le moteur ferme déjà (étape D1b-127).
    /// </summary>
    /// <remarks>
    /// À part de <see cref="QuestBindingBook"/>, qui reste réservé au texte libre : une liaison sur un
    /// objectif que le moteur ferme lui donnerait une seconde façon de finir.
    /// </remarks>
    public sealed class QuestSupplements
    {
        public const string AuthoredFile = "quests/supplements.json";

        private static readonly IReadOnlyList<(int Item, int Count)> Rien = Array.Empty<(int, int)>();

        private readonly Dictionary<int, List<(int Item, int Count)>> _auDepart = new();
        private readonly Dictionary<int, List<(int Item, int Count)>> _rendus = new();
        private readonly Dictionary<int, long> _cartes = new();
        private readonly Dictionary<int, (long Map, int Cell)> _deplacements = new();

        /// <summary>Ce qu'une quête met dans le sac en commençant.</summary>
        public IReadOnlyList<(int Item, int Count)> OnStart(int questId)
            => _auDepart.TryGetValue(questId, out var objets) ? objets : Rien;

        /// <summary>Ce que le PNJ rend quand cet objectif « Ramener » est rempli.</summary>
        public IReadOnlyList<(int Item, int Count)> OnHandover(int objectiveId)
            => _rendus.TryGetValue(objectiveId, out var objets) ? objets : Rien;

        /// <summary>
        /// La carte à découvrir : celle du catalogue, sinon celle qu'une source a dite ; zéro : aucune.
        /// </summary>
        public long DiscoverMapOf(QuestObjective objective)
        {
            if (objective.TypeId != QuestCatalogue.DiscoverMap) return 0;
            if (objective.DiscoverMapId != 0) return objective.DiscoverMapId;
            return _cartes.TryGetValue(objective.Id, out long carte) ? carte : 0;
        }

        /// <summary>
        /// Étape D1b-235 (lot 14) : où le jeu emmène le personnage quand cet objectif est fait (« moves »), ou rien.
        /// La quête 1595 met en prison (9161) puis en fait sortir par le squelette (9162) : la cellule n'a ni porte
        /// ni bord, on n'y entre qu'emmené.
        /// </summary>
        public (long Map, int Cell)? MoveAfter(int objectiveId)
            => _deplacements.TryGetValue(objectiveId, out var lieu) ? lieu : null;

        /// <summary>Fichier absent ou illisible : aucun complément.</summary>
        public static QuestSupplements Load(string path, Action<string>? complain = null)
        {
            var lu = new QuestSupplements();
            if (!File.Exists(path)) return lu;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                foreach (var ligne in Lignes(doc.RootElement, "onStart"))
                    lu._auDepart[ligne.GetProperty("quest").GetInt32()] = Objets(ligne);
                foreach (var ligne in Lignes(doc.RootElement, "onHandover"))
                    lu._rendus[ligne.GetProperty("objective").GetInt32()] = Objets(ligne);
                foreach (var ligne in Lignes(doc.RootElement, "maps"))
                    lu._cartes[ligne.GetProperty("objective").GetInt32()] = ligne.GetProperty("map").GetInt64();
                foreach (var ligne in Lignes(doc.RootElement, "moves"))
                    lu._deplacements[ligne.GetProperty("objective").GetInt32()] =
                        (ligne.GetProperty("map").GetInt64(), ligne.GetProperty("cell").GetInt32());
            }
            catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or KeyNotFoundException)
            {
                complain?.Invoke($"[Quêtes] {path} illisible, aucun complément : {ex.Message}");
                return new QuestSupplements();
            }

            return lu;
        }

        private static IEnumerable<JsonElement> Lignes(JsonElement racine, string cle)
        {
            if (!racine.TryGetProperty(cle, out var liste) || liste.ValueKind != JsonValueKind.Array) yield break;
            foreach (var ligne in liste.EnumerateArray()) yield return ligne;
        }

        private static List<(int Item, int Count)> Objets(JsonElement ligne)
        {
            var objets = new List<(int Item, int Count)>();
            foreach (var objet in Lignes(ligne, "gives"))
                objets.Add((objet.GetProperty("item").GetInt32(), Math.Max(1, objet.GetProperty("count").GetInt32())));
            return objets;
        }
    }
}
