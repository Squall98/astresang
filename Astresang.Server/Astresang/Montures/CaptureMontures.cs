using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>Une monture sauvage du client : la monture (objet 331 à 333) qu'elle donne, et son espèce.</summary>
    internal readonly record struct Sauvage(int Monstre, int Objet, string Espece);

    /// <summary>Un filet de capture (type 99) : les espèces qu'il attrape, et s'il les prend toutes (« multiplicateur »).</summary>
    internal readonly record struct Filet(int Objet, IReadOnlyList<string> Especes, bool Multiplie);

    /// <summary>Ce que rend une capture : le filet qui part et les montures (objets 331 à 333) prises, une par monstre.</summary>
    internal sealed record Prise(int Filet, IReadOnlyList<Sauvage> Montures);

    /// <summary>
    /// La capture des montures sauvages (étape D1b-313, succès 95, 1488 et 9015). Données du client 3.6.10.11 : sort 32260
    /// « Domestication de monture » (« consomme un filet de capture pour attraper la monture visée à la fin du combat ;
    /// une seule fois par combat »), ses états « … capturée » posés sur 12 monstres sauvages, les filets 32521-32530.
    /// Le client 3.6 ne donne ce sort par aucun objet : la capture se fait donc à la victoire, avec un filet dans le sac
    /// (supposée, réglable dans <c>datos\montures_sauvages.json</c>). Calcul seul ici ; la remise est dans FightRewards.
    /// </summary>
    internal sealed class CaptureMontures
    {
        public const string Fichier = "montures_sauvages.json";

        public bool Active { get; init; } = true;
        public int ChancePourcent { get; init; } = 100;
        public Dictionary<int, Sauvage> Sauvages { get; } = new();
        public Dictionary<int, Filet> Filets { get; } = new();

        private static readonly object Verrou = new();
        private static CaptureMontures? _actuelles;
        private static bool _lu;

        /// <summary>Pour les tests : d'autres données (null : le fichier de <c>datos</c>).</summary>
        internal static CaptureMontures? Forcees { get; set; }

        /// <summary>Les règles du serveur ; null si le fichier manque ou se lit mal (le journal le dit une fois).</summary>
        internal static CaptureMontures? Actuelles
        {
            get
            {
                if (Forcees != null) return Forcees;
                lock (Verrou)
                {
                    if (_lu) return _actuelles;
                    _lu = true;
                    string chemin = Paths.Resolve(Fichier);
                    try
                    {
                        if (!File.Exists(chemin))
                        {
                            Console.WriteLine($"[Montures] {Fichier} manque : pas de capture de monture sauvage.");
                            return null;
                        }
                        _actuelles = Lire(File.ReadAllText(chemin));
                        Console.WriteLine($"[Montures] Capture : {_actuelles.Sauvages.Count} montures sauvages, {_actuelles.Filets.Count} filets.");
                    }
                    catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
                    {
                        Console.WriteLine($"[Montures] {Fichier} illisible : {e.Message}");
                    }
                    return _actuelles;
                }
            }
        }

        internal static CaptureMontures Lire(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var c = new CaptureMontures
            {
                Active = !r.TryGetProperty("active", out var a) || a.ValueKind != JsonValueKind.False,
                ChancePourcent = r.TryGetProperty("chance_pourcent", out var ch) && ch.ValueKind == JsonValueKind.Number
                    ? Math.Clamp(ch.GetInt32(), 0, 100) : 100,
            };
            foreach (var p in r.GetProperty("montures").EnumerateObject())
            {
                int monstre = int.Parse(p.Name, System.Globalization.CultureInfo.InvariantCulture);
                c.Sauvages[monstre] = new Sauvage(monstre, p.Value.GetProperty("objet").GetInt32(), p.Value.GetProperty("espece").GetString() ?? "");
            }
            foreach (var p in r.GetProperty("filets").EnumerateObject())
            {
                int objet = int.Parse(p.Name, System.Globalization.CultureInfo.InvariantCulture);
                var especes = p.Value.GetProperty("especes").EnumerateArray().Select(e => e.GetString() ?? "").ToList();
                bool multiplie = p.Value.TryGetProperty("multiplie", out var m) && m.ValueKind == JsonValueKind.True;
                c.Filets[objet] = new Filet(objet, especes, multiplie);
            }
            return c;
        }

        /// <summary>
        /// Ce que capture le joueur à la victoire : un filet de son sac (celui qui prend le plus de montures ; à égalité,
        /// le plus petit n°) et les montures sauvages vaincues qu'il attrape. Un filet simple en prend une (la première
        /// vaincue de son espèce), un multiplicateur toutes celles de son espèce. Rien sans filet, sans monture sauvage
        /// vaincue (les invocations ne comptent pas) ou si le tirage échoue.
        /// </summary>
        /// <param name="vaincus">Les monstres adverses morts, dans l'ordre du combat.</param>
        /// <param name="sac">Les modèles d'objets du sac (non portés).</param>
        /// <param name="tirage">Un nombre de 0 à 100.</param>
        internal Prise? Capturer(IEnumerable<int> vaincus, IEnumerable<int> sac, Func<double> tirage)
        {
            if (!Active) return null;
            var sauvages = vaincus.Where(Sauvages.ContainsKey).Select(m => Sauvages[m]).ToList();
            if (sauvages.Count == 0) return null;

            Prise? meilleure = null;
            foreach (int objet in sac.Distinct().Where(Filets.ContainsKey).OrderBy(o => o))
            {
                var filet = Filets[objet];
                var prises = sauvages.Where(s => filet.Especes.Contains(s.Espece)).ToList();
                if (prises.Count == 0) continue;
                if (!filet.Multiplie) prises = prises.Take(1).ToList();
                if (meilleure == null || prises.Count > meilleure.Montures.Count) meilleure = new Prise(objet, prises);
            }
            if (meilleure == null) return null;
            if (ChancePourcent < 100 && tirage() >= ChancePourcent) return null;
            return meilleure;
        }
    }
}
