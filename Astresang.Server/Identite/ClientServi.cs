using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Identite
{
    /// <summary>
    /// Astresang (étape DL-21) : <c>datos/identite/client.json</c> (réglages du mod, phrases du mod, textes du jeu
    /// remplacés par clé) publié au mod par le canal, sujet « client ». Rien de privé.
    /// </summary>
    internal static class ClientServi
    {
        internal const string Sujet = "client";
        internal const string Fichier = "client.json";

        private static readonly object Verrou = new();
        private static (string Chemin, DateTime Date, string Json)? _cache;

        internal static string Chemin => Path.Combine(IdentiteServie.Dossier, Fichier);

        /// <summary>Le fichier, relu quand il change ; absent ou illisible : objet vide (le mod garde ses replis).</summary>
        internal static string Json(string chemin)
        {
            lock (Verrou)
            {
                try
                {
                    if (!File.Exists(chemin)) return "{}";
                    DateTime date = File.GetLastWriteTimeUtc(chemin);
                    if (_cache is { } c && c.Chemin == chemin && c.Date == date) return c.Json;
                    if (JsonNode.Parse(File.ReadAllText(chemin)) is not JsonObject racine) return "{}";
                    racine.Remove("_lisez_moi");
                    string json = racine.ToJsonString();
                    _cache = (chemin, date, json);
                    return json;
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
                {
                    Console.WriteLine($"[Identité] {Fichier} illisible ({ex.Message}) : le mod garde ses valeurs de repli.");
                    return "{}";
                }
            }
        }

        /// <summary>Un entier d'un bloc du fichier, ou le repli.</summary>
        internal static int Entier(string json, string bloc, string nom, int repli, int min, int max)
        {
            try
            {
                if ((JsonNode.Parse(json) as JsonObject)?[bloc] is JsonObject b && b[nom] is JsonValue v
                    && v.TryGetValue(out int n) && n >= min && n <= max)
                    return n;
            }
            catch (System.Text.Json.JsonException)
            {
                // Illisible : le repli.
            }
            return repli;
        }
    }

    internal sealed class ModuleClientServi : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("ClientServi", "Réglages et textes du mod du jeu, servis par le canal (DL-21)",
                () => CanalMod.Publier(ClientServi.Sujet,
                    () => Ajouts.Objets.KitDepart.AvecTextes(ClientServi.Json(ClientServi.Chemin))));   // D1b-242 : nom du kit
        }
    }
}
