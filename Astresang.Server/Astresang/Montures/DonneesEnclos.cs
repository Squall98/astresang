using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>Un enclos du client (PaddocksDataRoot) : son nom et le niveau du métier d'éleveur (79) qui l'ouvre.</summary>
    internal sealed record ModeleEnclos(int Id, int Nom, int Competence, int Metier, int NiveauMetier);

    /// <summary>Un palier d'une jauge d'enclos : jusqu'à cette valeur, la jauge perd (et donne) tant de points par tick.</summary>
    internal sealed record PalierJauge(int Jusqua, int ParTick);

    /// <summary>Une jauge d'enclos (PaddockGaugesDataRoot) : baffeur, caresseur, foudroyeur, abreuvoir, dragofesse, mangeoire.</summary>
    internal sealed record JaugeEnclos(int Id, string Code, IReadOnlyList<PalierJauge> Paliers);

    /// <summary>Un objet d'élevage (type 326 : extraits, philtres, potions, élixirs) : la jauge qu'il remplit, de combien, jusqu'où.</summary>
    internal sealed record Extrait(int Gid, int Jauge, int Points, int Plafond, int Niveau);

    /// <summary>
    /// Les données des enclos (étape D1b-293), lues dans <c>datos\enclos.json</c>, fabriqué depuis le client 3.6.10.11 par
    /// <c>developpement\D1b-293-…\essais\faire_enclos.py</c> : 6 enclos (compétences 423 à 428, métier 79 aux niveaux 1, 40,
    /// 80, 120, 160, 200), 6 jauges à 4 paliers (40 000 / 70 000 / 90 000 / 100 000 → 10 / 20 / 30 / 40 points par tick) et les
    /// 120 objets de type 326 (effets 3810 à 3820 : « +#3 points, sans dépasser #2 × 100 »).
    /// </summary>
    internal sealed class DonneesEnclos
    {
        public const string Fichier = "enclos.json";

        /// <summary>Les numéros des jauges (ceux du client).</summary>
        public const int Baffeur = 1, Caresseur = 2, Foudroyeur = 3, Abreuvoir = 4, Dragofesse = 5, Mangeoire = 6;
        public static readonly int[] Toutes = { Baffeur, Caresseur, Foudroyeur, Abreuvoir, Dragofesse, Mangeoire };

        public int JaugeMax { get; init; } = 100000;
        public List<ModeleEnclos> Enclos { get; } = new();
        public Dictionary<int, JaugeEnclos> Jauges { get; } = new();
        public Dictionary<int, Extrait> Extraits { get; } = new();

        private static readonly object Verrou = new();
        private static DonneesEnclos? _actuelles;

        internal static DonneesEnclos? Forcees { get; set; }

        /// <summary>Les données du serveur ; à défaut du fichier, les valeurs du client recopiées ici (sans extraits).</summary>
        internal static DonneesEnclos Actuelles
        {
            get
            {
                if (Forcees != null) return Forcees;
                lock (Verrou)
                {
                    if (_actuelles != null) return _actuelles;
                    string chemin = Paths.Resolve(Fichier);
                    try
                    {
                        _actuelles = File.Exists(chemin) ? Lire(File.ReadAllText(chemin)) : ParDefaut();
                        Console.WriteLine($"[Montures] Enclos : {_actuelles.Enclos.Count} enclos, {_actuelles.Jauges.Count} jauges, {_actuelles.Extraits.Count} objets d'élevage.");
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine($"[Montures] {Fichier} illisible : {e.Message}");
                        _actuelles = ParDefaut();
                    }
                    return _actuelles;
                }
            }
        }

        internal static DonneesEnclos Lire(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var d = new DonneesEnclos { JaugeMax = r.TryGetProperty("jaugeMax", out var m) ? m.GetInt32() : 100000 };
            foreach (var e in r.GetProperty("enclos").EnumerateArray())
                d.Enclos.Add(new ModeleEnclos(e.GetProperty("id").GetInt32(), e.GetProperty("nom").GetInt32(), e.GetProperty("competence").GetInt32(),
                                              e.GetProperty("metier").GetInt32(), e.GetProperty("niveauMetier").GetInt32()));
            foreach (var j in r.GetProperty("jauges").EnumerateArray())
            {
                var paliers = j.GetProperty("paliers").EnumerateArray()
                               .Select(p => new PalierJauge(p.GetProperty("jusqua").GetInt32(), p.GetProperty("parTick").GetInt32()))
                               .OrderBy(p => p.Jusqua).ToList();
                int id = j.GetProperty("id").GetInt32();
                d.Jauges[id] = new JaugeEnclos(id, j.GetProperty("code").GetString() ?? "", paliers);
            }
            foreach (var p in r.GetProperty("extraits").EnumerateObject())
            {
                var v = p.Value;
                int gid = int.Parse(p.Name);
                d.Extraits[gid] = new Extrait(gid, v.GetProperty("jauge").GetInt32(), v.GetProperty("points").GetInt32(),
                                              v.GetProperty("plafond").GetInt32(), v.TryGetProperty("niveau", out var n) ? n.GetInt32() : 1);
            }
            d.Enclos.Sort((a, b) => a.Id.CompareTo(b.Id));
            return d;
        }

        /// <summary>Les valeurs du client 3.6.10.11 si le fichier manque.</summary>
        internal static DonneesEnclos ParDefaut()
        {
            var d = new DonneesEnclos();
            int[] niveaux = { 1, 40, 80, 120, 160, 200 };
            int[] noms = { 1176452, 1176451, 1176450, 1176454, 1176449, 1176453 };
            for (int i = 0; i < 6; i++) d.Enclos.Add(new ModeleEnclos(i + 1, noms[i], 423 + i, 79, niveaux[i]));
            string[] codes = { "SLAPPER", "PATTER", "BLASTER", "DRINKING_TROUGH", "DRAGO_BUTT", "FEEDER" };
            var paliers = new[] { new PalierJauge(40000, 10), new PalierJauge(70000, 20), new PalierJauge(90000, 30), new PalierJauge(100000, 40) };
            for (int i = 0; i < 6; i++) d.Jauges[i + 1] = new JaugeEnclos(i + 1, codes[i], paliers);
            return d;
        }

        internal ModeleEnclos? EnclosDe(int id) => Enclos.FirstOrDefault(e => e.Id == id);
    }
}
