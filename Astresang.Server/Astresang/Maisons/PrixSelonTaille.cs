using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Maisons
{
    /// <summary>
    /// Le prix des maisons dont le modèle n'est pas connu, selon leur taille (étape D1b-102, décision du
    /// responsable du 21/11 : au plus près de l'officiel).
    ///
    /// <c>datos\prix_maisons.json</c> range les sous-zones en groupes (une ville, un village) et donne à chaque
    /// groupe ses paliers de taille, du plus petit au plus grand : nombre de pièces, prix officiel et modèle
    /// montré au joueur (nom de la maison), tous lus dans les modèles du client (HousesDataRoot). La taille de
    /// chaque porte (champ <c>taille</c> de <c>casas_mundo</c>) est estimée par le script de l'étape d'après
    /// les cartes du client ; les 37 portes dont le modèle est mesuré gardent leur prix officiel.
    ///
    /// Le fichier se corrige à la main (un prix) et se relit au démarrage. Absent ou illisible : les portes
    /// gardent le modèle et le prix par défaut du réglage, comme avant.
    /// </summary>
    public static class PrixSelonTaille
    {
        public const string Fichier = "prix_maisons.json";

        /// <summary>Un palier : la taille (1 = la plus petite du groupe), ses pièces, son prix et son modèle.</summary>
        public readonly record struct Palier(int Taille, int Pieces, long Prix, int Modele);

        private static Dictionary<int, string>? _groupeDeSousZone;
        private static Dictionary<string, Dictionary<int, Palier>> _paliers = new();

        /// <summary>Nombre de groupes lus (0 : fichier absent ou vide).</summary>
        public static int Groupes { get { Assurer(); return _paliers.Count; } }

        private static void Assurer()
        {
            if (_groupeDeSousZone != null) return;
            try
            {
                string chemin = Astresang.Launcher.Paths.Resolve(Fichier);
                if (File.Exists(chemin))
                {
                    Charger(File.ReadAllText(chemin));
                    Console.WriteLine($"[Maisons] Prix selon la taille : {_paliers.Count} groupes de zones ({Fichier}).");
                    return;
                }
                Console.WriteLine($"[Maisons] {Fichier} absent : les portes sans modèle gardent le prix par défaut.");
            }
            catch (Exception ex) { Console.WriteLine($"[Maisons] {Fichier} illisible ({ex.Message}) : prix par défaut."); }
            _groupeDeSousZone = new();
            _paliers = new();
        }

        /// <summary>Lit la table depuis son texte JSON (aussi pour les tests). Une ligne invalide est sautée.</summary>
        public static void Charger(string json)
        {
            var groupes = new Dictionary<int, string>();
            var paliers = new Dictionary<string, Dictionary<int, Palier>>();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("groupes", out var gs) && gs.ValueKind == JsonValueKind.Object)
            {
                foreach (var g in gs.EnumerateObject())
                {
                    var liste = new Dictionary<int, Palier>();
                    if (g.Value.TryGetProperty("paliers", out var ps) && ps.ValueKind == JsonValueKind.Array)
                        foreach (var p in ps.EnumerateArray())
                        {
                            int taille = Entier(p, "taille"), modele = Entier(p, "modele");
                            long prix = p.TryGetProperty("prix", out var x) && x.TryGetInt64(out long v) ? v : 0;
                            if (taille > 0 && prix > 0) liste[taille] = new Palier(taille, Entier(p, "pieces"), prix, modele);
                        }
                    if (liste.Count == 0) continue;
                    paliers[g.Name] = liste;
                    if (g.Value.TryGetProperty("sous_zones", out var sz) && sz.ValueKind == JsonValueKind.Array)
                        foreach (var s in sz.EnumerateArray())
                            if (s.TryGetInt32(out int id)) groupes.TryAdd(id, g.Name);
                }
            }
            _groupeDeSousZone = groupes;
            _paliers = paliers;
        }

        /// <summary>Pour les tests : oublier la table (elle sera relue du fichier à la prochaine demande).</summary>
        internal static void Oublier() { _groupeDeSousZone = null; _paliers = new(); }

        private static int Entier(JsonElement e, string nom)
            => e.TryGetProperty(nom, out var v) && v.TryGetInt32(out int i) ? i : 0;

        /// <summary>Le palier d'une porte de cette sous-zone et de cette taille, s'il y en a un.</summary>
        public static bool Trouver(int sousZone, int taille, out Palier palier)
        {
            palier = default;
            if (taille <= 0) return false;
            Assurer();
            if (_groupeDeSousZone == null || !_groupeDeSousZone.TryGetValue(sousZone, out var g)) return false;
            if (!_paliers.TryGetValue(g, out var liste)) return false;
            if (liste.TryGetValue(taille, out palier)) return true;
            // Taille plus grande que le groupe (table corrigée à la main) : le plus grand palier du groupe.
            int max = 0;
            foreach (int t in liste.Keys) if (t > max) max = t;
            return taille > max && liste.TryGetValue(max, out palier);
        }
    }
}
