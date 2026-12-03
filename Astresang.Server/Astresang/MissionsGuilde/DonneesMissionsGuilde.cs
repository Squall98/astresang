using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>
    /// Les données des missions de guilde (étape D1b-280), lues dans <c>datos/missions_guilde.json</c> :
    /// les tables <c>GuildMission*</c> du client 3.6.10.11 telles quelles (464 missions, 496 objectifs,
    /// 5 paliers, 20 jalons, 5 rangs, 11 grades, 6 supercatégories). Le fichier est fabriqué par
    /// <c>developpement/D1b-280-…/essais/scripts/faire_datos.py</c> et relu quand il change.
    /// </summary>
    public sealed class DonneesMissionsGuilde
    {
        public const string Fichier = "missions_guilde.json";

        public sealed record Mission(int Id, int NomId, string Nom, int Categorie, int Supercategorie, int Rang, int Grade,
                                     int Niveau, int Points, int Jetons, IReadOnlyList<int> Objectifs);

        public sealed record Palier(int Id, int NomId, int Niveau, int Joueurs, int Relance, IReadOnlyList<int> Jalons);

        public sealed record Jalon(int Id, int Palier, int Niveau, int Points, int Xp, int Reconnaissance);

        public sealed record Objectif(int Id, int Mission, int Ordre, int Supercategorie, string Critere, int SousZone,
                                      int Carte, int TexteId, string Texte, int Monstre, bool EnDonjon, int Quantite,
                                      int Famille, IReadOnlyList<int> MonstresFamille, int Objet, int NiveauMin = 0,
                                      int Intensite = 0, int Etage = 0, int Graine = 0, IReadOnlyList<int>? Quetes = null)
        {
            /// <summary>Les quêtes à finir (Événements, étape D1b-282) ; vide le plus souvent.</summary>
            public IReadOnlyList<int> QuetesAFinir => Quetes ?? Array.Empty<int>();
        }

        public IReadOnlyDictionary<int, Mission> Missions { get; }
        public IReadOnlyDictionary<int, Palier> Paliers { get; }
        public IReadOnlyList<Jalon> Jalons { get; }
        public IReadOnlyDictionary<int, Objectif> Objectifs { get; }
        public IReadOnlyDictionary<int, string> Rangs { get; }
        public IReadOnlyDictionary<int, string> Supercategories { get; }

        private DonneesMissionsGuilde(IEnumerable<Mission> missions, IEnumerable<Palier> paliers, IEnumerable<Jalon> jalons,
                                      IEnumerable<Objectif> objectifs, IDictionary<int, string> rangs, IDictionary<int, string> supers)
        {
            Missions = missions.ToDictionary(m => m.Id);
            Paliers = paliers.ToDictionary(p => p.Id);
            Jalons = jalons.OrderBy(j => j.Palier).ThenBy(j => j.Niveau).ToList();
            Objectifs = objectifs.ToDictionary(o => o.Id);
            Rangs = new Dictionary<int, string>(rangs);
            Supercategories = new Dictionary<int, string>(supers);
        }

        /// <summary>Le palier n (1 à 5), ou le plus proche s'il n'existe pas.</summary>
        public Palier PalierOuProche(int n)
        {
            if (Paliers.TryGetValue(n, out var p)) return p;
            if (Paliers.Count == 0) return new Palier(1, 0, 1, 10, 50, Array.Empty<int>());
            return n < Paliers.Keys.Min() ? Paliers[Paliers.Keys.Min()] : Paliers[Paliers.Keys.Max()];
        }

        /// <summary>Les jalons d'un palier, du premier au dernier.</summary>
        public IReadOnlyList<Jalon> JalonsDu(int palier) => Jalons.Where(j => j.Palier == palier).ToList();

        /// <summary>La jauge pleine d'un palier : les points du dernier jalon.</summary>
        public int JaugePleine(int palier) => JalonsDu(palier).Select(j => j.Points).DefaultIfEmpty(0).Max();

        // ─── Lecture ─────────────────────────────────────────────────────────────

        private static readonly object Verrou = new();
        private static DonneesMissionsGuilde? _lues;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les données du fichier, ou des données vides si le fichier manque ou est abîmé.</summary>
        public static DonneesMissionsGuilde Actuelles()
        {
            string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
            lock (Verrou)
            {
                try
                {
                    if (!File.Exists(chemin)) return Vides();
                    var date = File.GetLastWriteTimeUtc(chemin);
                    if (_lues != null && _chemin == chemin && _date == date) return _lues;
                    var lues = Lire(File.ReadAllText(chemin));
                    (_lues, _chemin, _date) = (lues, chemin, date);
                    Console.WriteLine($"[Missions] Données lues : {lues.Missions.Count} missions, {lues.Objectifs.Count} objectifs, " +
                                      $"{lues.Paliers.Count} paliers, {lues.Jalons.Count} jalons.");
                    return lues;
                }
                catch (Exception e)
                {
                    Console.WriteLine($"[Missions] {Fichier} illisible : {e.Message}");
                    return _lues ?? Vides();
                }
            }
        }

        internal static DonneesMissionsGuilde Vides()
            => new(Array.Empty<Mission>(), Array.Empty<Palier>(), Array.Empty<Jalon>(), Array.Empty<Objectif>(),
                   new Dictionary<int, string>(), new Dictionary<int, string>());

        /// <summary>Lit le texte du fichier.</summary>
        public static DonneesMissionsGuilde Lire(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            static int I(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
            static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            static bool B(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
            static int[] L(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).ToArray()
                : Array.Empty<int>();
            IEnumerable<JsonElement> T(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();

            var missions = T("missions").Select(m => new Mission(I(m, "id"), I(m, "nomId"), S(m, "nom"), I(m, "categorie"),
                I(m, "supercategorie"), I(m, "rang"), I(m, "grade"), I(m, "niveau"), I(m, "points"), I(m, "jetons"), L(m, "objectifs"))).ToList();
            var paliers = T("paliers").Select(p => new Palier(I(p, "id"), I(p, "nomId"), I(p, "niveau"), I(p, "joueurs"),
                I(p, "relance"), L(p, "jalons"))).ToList();
            var jalons = T("jalons").Select(j => new Jalon(I(j, "id"), I(j, "palier"), I(j, "niveau"), I(j, "points"),
                I(j, "xp"), I(j, "reconnaissance"))).ToList();
            var objectifs = T("objectifs").Select(o => new Objectif(I(o, "id"), I(o, "mission"), I(o, "ordre"), I(o, "supercategorie"),
                S(o, "critere"), I(o, "sousZone"), I(o, "carte"), I(o, "texteId"), S(o, "texte"), I(o, "monstre"), B(o, "enDonjon"),
                I(o, "quantite"), I(o, "famille"), L(o, "monstresFamille"), I(o, "objet"), I(o, "niveauMin"), I(o, "intensite"),
                I(o, "etage"), I(o, "graine"), L(o, "quetes"))).ToList();
            var rangs = T("rangs").ToDictionary(x => I(x, "id"), x => S(x, "nom"));
            var supers = T("supercategories").ToDictionary(x => I(x, "id"), x => S(x, "nom"));
            return new DonneesMissionsGuilde(missions, paliers, jalons, objectifs, rangs, supers);
        }
    }
}
