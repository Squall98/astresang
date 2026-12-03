using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Étape D1b-235 (lot T) : les quêtes qu'aucun PNJ ne donne et qui commencent seules, lues dans
    /// <c>datos/quetes_departs.json</c> (chaque ligne porte sa preuve, guide ou client).
    /// </summary>
    /// <remarks>
    /// <para><b>À l'arrivée</b> (<c>a_l_arrivee</c>) : en arrivant sur une des cartes de la ligne, ou sur n'importe
    /// laquelle si elle n'en donne pas (donc dès l'entrée en jeu). <c>type_serveur</c> réserve la ligne à un type de
    /// serveur (réglage <c>succes.type_serveur</c>), parce que le moteur des quêtes laisse passer SC sans le juger :
    /// sans lui, la quête d'Osatopia (2490, SC=5) partirait sur tous les serveurs.</para>
    /// <para><b>Au début d'une autre</b> (<c>au_debut_de</c>) : quand une des quêtes de la ligne commence
    /// (1268 et 1269 de la Bourgade). Les suites, à la fin d'une quête, restent dans <c>quetes_suites.json</c>.</para>
    /// Rien n'est forcé : la quête passe par <see cref="Quests.StartAsync"/> (condition, journal, marques), et une
    /// quête déjà en cours ou qui ne peut pas commencer est sautée sans bruit (cela arrive à chaque carte).
    /// </remarks>
    internal static class QuetesDeparts
    {
        internal const string Fichier = "quetes_departs.json";

        /// <summary>Une quête donnée à l'arrivée : ses cartes (vide : partout) et son type de serveur (null : tous).</summary>
        internal sealed record Arrivee(int Quete, IReadOnlySet<long> Cartes, int? TypeServeur);

        internal sealed record Donnees(IReadOnlyList<Arrivee> ALArrivee, IReadOnlyDictionary<int, IReadOnlyList<int>> AuDebutDe)
        {
            public static readonly Donnees Vide = new(Array.Empty<Arrivee>(), new Dictionary<int, IReadOnlyList<int>>());
        }

        private static Donnees? _lues;

        internal static Donnees Lues
        {
            get => _lues ??= Charger(Astresang.Launcher.Paths.Resolve(Fichier));
            set => _lues = value;   // les tests
        }

        internal static Donnees Charger(string chemin)
        {
            try
            {
                if (!System.IO.File.Exists(chemin)) return Donnees.Vide;
                return Lire(System.IO.File.ReadAllText(chemin));
            }
            catch (Exception ex) when (ex is JsonException or System.IO.IOException or InvalidOperationException
                                           or KeyNotFoundException or FormatException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[Quêtes] {Fichier} illisible : {ex.Message}");
                return Donnees.Vide;
            }
        }

        internal static Donnees Lire(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var racine = doc.RootElement;

            var arrivees = new List<Arrivee>();
            if (racine.TryGetProperty("a_l_arrivee", out var a) && a.ValueKind == JsonValueKind.Array)
                foreach (var l in a.EnumerateArray())
                {
                    var cartes = new HashSet<long>();
                    if (l.TryGetProperty("cartes", out var c) && c.ValueKind == JsonValueKind.Array)
                        foreach (var carte in c.EnumerateArray()) cartes.Add(carte.GetInt64());
                    int? type = l.TryGetProperty("type_serveur", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : null;
                    arrivees.Add(new Arrivee(l.GetProperty("quete").GetInt32(), cartes, type));
                }

            var debuts = new Dictionary<int, List<int>>();
            if (racine.TryGetProperty("au_debut_de", out var d) && d.ValueKind == JsonValueKind.Array)
                foreach (var l in d.EnumerateArray())
                {
                    int quete = l.GetProperty("quete").GetInt32();
                    foreach (var avant in l.GetProperty("quetes").EnumerateArray())
                    {
                        if (!debuts.TryGetValue(avant.GetInt32(), out var liste)) debuts[avant.GetInt32()] = liste = new List<int>();
                        if (!liste.Contains(quete)) liste.Add(quete);
                    }
                }

            return new Donnees(arrivees, debuts.ToDictionary(p => p.Key, p => (IReadOnlyList<int>)p.Value));
        }

        /// <summary>Les quêtes à donner en arrivant sur cette carte, pour ce type de serveur.</summary>
        internal static IReadOnlyList<int> ALArriveeSur(Donnees donnees, long carte, Func<int> typeServeur)
        {
            var quetes = new List<int>();
            foreach (var a in donnees.ALArrivee)
            {
                if (a.Cartes.Count > 0 && !a.Cartes.Contains(carte)) continue;
                if (a.TypeServeur is int voulu && typeServeur() != voulu) continue;
                quetes.Add(a.Quete);
            }
            return quetes;
        }

        /// <summary>Les quêtes qui commencent seules quand celle-ci commence.</summary>
        internal static IReadOnlyList<int> AuDebutDe(Donnees donnees, int quete)
            => donnees.AuDebutDe.TryGetValue(quete, out var l) ? l : Array.Empty<int>();

        private static int TypeDeServeur()
        {
            try { return Ajouts.Succes.ServiceSucces.TypeDeServeur(); }
            catch (Exception) { return Ajouts.Succes.ServiceSucces.ServeurClassique; }
        }

        /// <summary>Appelé à chaque carte affichée (<see cref="Quests.OnMapEnteredAsync"/>).</summary>
        internal static Task ALArriveeAsync(NetworkStream stream, long carte)
            => DonnerAsync(stream, ALArriveeSur(Lues, carte, TypeDeServeur), $"à l'arrivée sur la carte {carte}");

        /// <summary>Appelé quand une quête vient de commencer (<see cref="Quests.StartAsync"/>).</summary>
        internal static Task AuDebutDeAsync(NetworkStream stream, int quete)
            => DonnerAsync(stream, AuDebutDe(Lues, quete), $"au début de la quête {quete}");

        private static async Task DonnerAsync(NetworkStream stream, IReadOnlyList<int> quetes, string quand)
        {
            if (quetes.Count == 0 || Quests.Log is not { } log) return;
            foreach (int q in quetes)
            {
                // Le tri sans bruit : StartAsync dirait « refusée » à chaque carte.
                if (!log.CanStart(q, out _)) continue;
                if (await Quests.StartAsync(stream, q))
                    Console.WriteLine($"[Quêtes] La quête {q} commence seule {quand} ({Fichier}).");
            }
        }
    }
}
