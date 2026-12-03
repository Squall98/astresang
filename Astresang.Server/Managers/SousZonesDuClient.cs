using System;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Astresang.Server
{
    /// <summary>
    /// Étape D1a-75 : les sous-zones que le client connaît, et celle qu'il donne à chaque carte.
    /// </summary>
    /// <remarks>
    /// <c>SubAreaTemplates</c> est la copie des SubAreas du client 3.6.10.11 (562 sous-zones, chacune
    /// avec ses <c>mapIds</c>). <c>MapPositions.SubAreaId</c> vient d'ailleurs, et 21 cartes y portent
    /// 20663, que ce client n'a pas : en entrant, le jeu cherche la sous-zone (jss f6), ne la trouve pas,
    /// et <c>MapInfoUI.SetInfoFromSubarea</c> lève une NullReferenceException (campagne D1a-73).
    /// Une sous-zone inconnue du client est donc remplacée par celle dont la liste <c>mapIds</c>
    /// contient la carte. Sans catalogue (table vide ou absente, comme dans certains tests), rien ne change.
    /// </remarks>
    public sealed class SousZonesDuClient
    {
        private readonly HashSet<int> _connues = new();
        private readonly Dictionary<long, int> _parCarte = new();

        public int Count => _connues.Count;

        public bool Connue(int sousZone) => _connues.Contains(sousZone);

        public static SousZonesDuClient Lire(SqliteConnection connexion)
        {
            var resultat = new SousZonesDuClient();
            try
            {
                using var commande = connexion.CreateCommand();
                commande.CommandText = "SELECT Id, Data FROM SubAreaTemplates;";
                using var lecteur = commande.ExecuteReader();
                while (lecteur.Read())
                {
                    int id = lecteur.GetInt32(0);
                    string? data = lecteur.IsDBNull(1) ? null : lecteur.GetString(1);
                    resultat.Ajouter(id, data);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Cartes] Sous-zones du client illisibles, on garde celles de MapPositions : {ex.Message}");
            }
            return resultat;
        }

        /// <summary>Ajoute une sous-zone du client et ses cartes (JSON de SubAreaTemplates).</summary>
        public void Ajouter(int id, string? data)
        {
            _connues.Add(id);
            if (string.IsNullOrEmpty(data)) return;
            try
            {
                using var doc = JsonDocument.Parse(data);
                if (!doc.RootElement.TryGetProperty("mapIds", out var cartes)) return;
                if (cartes.ValueKind == JsonValueKind.Object && cartes.TryGetProperty("Array", out var tableau))
                    cartes = tableau;
                if (cartes.ValueKind != JsonValueKind.Array) return;
                foreach (var carte in cartes.EnumerateArray())
                    if (carte.TryGetInt64(out long mapId)) _parCarte.TryAdd(mapId, id);
            }
            catch (JsonException) { }
        }

        /// <summary>
        /// La sous-zone à envoyer pour cette carte : celle de la base si le client la connaît, sinon
        /// celle que le client donne à la carte ; sinon celle de la base, inchangée.
        /// </summary>
        public int Corriger(long mapId, int sousZone, out bool corrigee)
        {
            corrigee = false;
            if (_connues.Count == 0 || _connues.Contains(sousZone)) return sousZone;
            if (!_parCarte.TryGetValue(mapId, out int duClient)) return sousZone;
            corrigee = true;
            return duClient;
        }
    }
}
