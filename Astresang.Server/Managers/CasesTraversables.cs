using System;
using System.Collections.Generic;
using System.IO;
using Astresang.Launcher;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Les cases que le jeu traverse hors combat sans s'y arrêter (étape D1b-132, lot J08) : <c>mov = 1</c> et
    /// <c>nonWalkableDuringRP = 1</c> dans les cartes du client 3.6.10.11. Mesuré au vrai clic le 23/11 : le jeu
    /// fait passer un chemin par une telle case (carte 153880323, case 411) ; le contrôle de marche refusait tout
    /// le chemin et rechargeait la carte. Elles restent hors de <c>map_marche_cells.json</c> : jamais une case
    /// d'arrivée, d'arrêt ni de récolte. Fichier : <c>map_rp_traversables_3.6.10.11.json</c> (même format, carte
    /// → 70 octets en hexadécimal), fabriqué depuis le seul client.
    /// </summary>
    public static class CasesTraversables
    {
        internal const string Fichier = "map_rp_traversables_3.6.10.11.json";

        private static readonly Lazy<IReadOnlyDictionary<long, HashSet<int>>> ParCarte = new(Charger);

        public static bool Contient(long carte, int cellule)
            => ParCarte.Value.TryGetValue(carte, out var cases) && cases.Contains(cellule);

        private static IReadOnlyDictionary<long, HashSet<int>> Charger()
        {
            var resultat = new Dictionary<long, HashSet<int>>();
            string chemin = Paths.Resolve(Fichier);
            if (!File.Exists(chemin))
            {
                Console.WriteLine($"[Cartes] {chemin} manque : aucune case traversable en plus des cases de marche.");
                return resultat;
            }
            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(chemin));
                foreach (var carte in document.RootElement.EnumerateObject())
                {
                    if (long.TryParse(carte.Name, out long id))
                        resultat[id] = MapManager.DecodificarCasillas(carte.Value.GetString() ?? "");
                }
                Console.WriteLine($"[Cartes] Cases traversables sans arrêt chargées pour {resultat.Count} cartes.");
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or FormatException or InvalidOperationException)
            {
                resultat.Clear();
                Console.WriteLine($"[Cartes] Erreur de chargement de {Fichier} : {ex.Message}");
            }
            return resultat;
        }
    }
}
