using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;

namespace Astresang.Server.Admin.SanctionsDuJeu
{
    /// <summary>
    /// Les réseaux des opérateurs mobiles (étape DP-43) : une IP qui y tombe n'est jamais bannie, car des milliers
    /// d'abonnés la partagent (on bannit alors le PC). La liste vient d'un fichier de données
    /// (<c>datos/comptes/ip-mobiles.json</c> par défaut, réglage <c>bannissements.ip_mobiles_fichier</c>), relevé dans
    /// la base RIPE (source et licence écrites dans le fichier) ; le réglage <c>bannissements.ip_mobiles</c> du panel
    /// s'y ajoute. Fichier absent ou illisible : liste vide (le réglage et le seuil de PC restent), et le journal le dit.
    /// </summary>
    public static class ReseauxMobiles
    {
        /// <summary>Le fichier lu quand le réglage est vide (relatif aux dossiers de données du serveur).</summary>
        public const string FichierParDefaut = "comptes/ip-mobiles.json";

        private static IReadOnlyList<IPNetwork> _reseaux = Array.Empty<IPNetwork>();

        /// <summary>Le nombre de blocs chargés.</summary>
        public static int Nombre => _reseaux.Count;

        /// <summary>La source écrite dans le fichier chargé (vide si rien n'est chargé).</summary>
        public static string Source { get; private set; } = "";

        /// <summary>Charge le fichier ; rend le nombre de blocs lus (0 si absent ou illisible, la liste précédente est vidée).</summary>
        public static int Charger(string? chemin)
        {
            _reseaux = Array.Empty<IPNetwork>();
            Source = "";
            if (string.IsNullOrWhiteSpace(chemin) || !File.Exists(chemin)) return 0;
            try
            {
                var (reseaux, source) = Lire(File.ReadAllText(chemin));
                _reseaux = reseaux;
                Source = source;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[Bannissements] Liste des réseaux mobiles illisible ({chemin}) : {ex.Message}");
            }
            return _reseaux.Count;
        }

        /// <summary>
        /// Lit le contenu du fichier : <c>{"source": "...", "operateurs": [{"nom": "...", "blocs": ["37.160.0.0/12", ...]}]}</c>.
        /// Un bloc mal écrit est ignoré (les autres restent) ; une adresse seule vaut un bloc d'une adresse.
        /// </summary>
        public static (IReadOnlyList<IPNetwork> Reseaux, string Source) Lire(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var racine = doc.RootElement;
            string source = racine.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
            var reseaux = new List<IPNetwork>();
            if (racine.TryGetProperty("operateurs", out var ops) && ops.ValueKind == JsonValueKind.Array)
                foreach (var op in ops.EnumerateArray())
                    if (op.TryGetProperty("blocs", out var blocs) && blocs.ValueKind == JsonValueKind.Array)
                        foreach (var b in blocs.EnumerateArray())
                            if (b.ValueKind == JsonValueKind.String && Bloc(b.GetString()) is { } r) reseaux.Add(r);
            return (reseaux, source);
        }

        /// <summary>Un bloc CIDR, ou une adresse seule ; null si ce n'est ni l'un ni l'autre.</summary>
        public static IPNetwork? Bloc(string? texte)
        {
            string t = (texte ?? "").Trim();
            if (t.Contains('/')) return IPNetwork.TryParse(t, out var r) ? r : null;
            if (!IPAddress.TryParse(t, out var a)) return null;
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            return new IPNetwork(a, a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128);
        }

        /// <summary>L'adresse tombe dans un des réseaux du fichier.</summary>
        public static bool Contient(IPAddress a)
        {
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            var liste = _reseaux;
            for (int i = 0; i < liste.Count; i++)
                if (liste[i].Contains(a)) return true;
            return false;
        }

        /// <summary>Pour les tests : une liste donnée (null : vide).</summary>
        internal static void PourLesTests(IEnumerable<string>? blocs)
        {
            _reseaux = (blocs ?? Array.Empty<string>()).Select(Bloc).Where(r => r != null).Select(r => r!.Value).ToList();
            Source = blocs == null ? "" : "tests";
        }
    }
}
