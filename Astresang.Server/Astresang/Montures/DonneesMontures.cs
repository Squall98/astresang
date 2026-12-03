using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Astresang.Launcher;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>Un modèle de monture du client (RidesDataRoot) : espèce, génération, objet lié, nom, couleur, parents.</summary>
    internal sealed record ModeleMonture(int Id, int Espece, int Generation, int Objet, int Type, int Nom, int Couleur,
                                         IReadOnlyList<(int Parent1, int Parent2)> Parents)
    {
        /// <summary>Poids de tirage à la naissance (champ du client recopié dans <c>montures.json</c>, étape D1b-294) : plus il est
        /// bas, plus la monture est rare.</summary>
        public int Poids { get; init; } = 100;
    }

    /// <summary>Une jauge de monture (RideGaugesDataRoot) : son maximum et l'humeur où elle se remplit.</summary>
    internal sealed record JaugeMonture(int Id, int Max, int HumeurMin, int HumeurMax);

    /// <summary>
    /// Les données des montures (étape D1b-291), lues dans <c>datos\montures.json</c>, fabriqué depuis le client
    /// 3.6.10.11 par <c>developpement\D1b-291-…\essais\faire_montures.py</c> (UnityPy) : les 308 montures de
    /// l'élevage (RidesDataRoot), leurs 3 espèces, les 3 jauges, la table d'XP du type évolutif 2 (niveau 1 à
    /// 200) et les 266 certificats de l'ancien élevage (types 97, 196, 207) avec la monture qu'ils deviennent
    /// (même nom, sans « sauvage »).
    /// </summary>
    internal sealed class DonneesMontures
    {
        public const string Fichier = "montures.json";

        /// <summary>XP totale du début de chaque niveau : index 0 = niveau 1, dernier = niveau <see cref="NiveauMax"/>.</summary>
        public long[] XpParNiveau { get; init; } = Array.Empty<long>();
        public int NiveauMax => XpParNiveau.Length;
        public Dictionary<int, ModeleMonture> Modeles { get; } = new();
        /// <summary>Modèle d'objet (331 à 333) → monture.</summary>
        public Dictionary<int, int> ParObjet { get; } = new();
        /// <summary>Certificat de l'ancien élevage → monture.</summary>
        public Dictionary<int, int> Certificats { get; } = new();
        public List<JaugeMonture> Jauges { get; } = new();
        /// <summary>Espèce → nom (texte du client).</summary>
        public Dictionary<int, int> NomsEspeces { get; } = new();

        private static readonly object Verrou = new();
        private static DonneesMontures? _actuelles;

        /// <summary>Pour les tests : d'autres données (null : le fichier de <c>datos</c>).</summary>
        internal static DonneesMontures? Forcees { get; set; }

        /// <summary>Les données du serveur ; null si le fichier manque ou se lit mal (le journal le dit une fois).</summary>
        internal static DonneesMontures? Actuelles
        {
            get
            {
                if (Forcees != null) return Forcees;
                lock (Verrou)
                {
                    if (_actuelles != null) return _actuelles;
                    string chemin = Paths.Resolve(Fichier);
                    if (!File.Exists(chemin))
                    {
                        Console.WriteLine($"[Montures] {Fichier} manque : pas d'étable ni d'XP de monture.");
                        return null;
                    }
                    try
                    {
                        _actuelles = Lire(File.ReadAllText(chemin));
                        Console.WriteLine($"[Montures] {_actuelles.Modeles.Count} montures, {_actuelles.Certificats.Count} certificats, " +
                                          $"niveaux 1 à {_actuelles.NiveauMax}.");
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine($"[Montures] {Fichier} illisible : {e.Message}");
                    }
                    return _actuelles;
                }
            }
        }

        internal static DonneesMontures Lire(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var xp = new List<long>();
            foreach (var v in r.GetProperty("xpParNiveau").EnumerateArray()) xp.Add(v.GetInt64());
            var d = new DonneesMontures { XpParNiveau = xp.ToArray() };

            foreach (var p in r.GetProperty("rides").EnumerateObject())
            {
                var v = p.Value;
                var parents = new List<(int, int)>();
                foreach (var paire in v.GetProperty("parents").EnumerateArray())
                    parents.Add((paire[0].GetInt32(), paire[1].GetInt32()));
                var m = new ModeleMonture(int.Parse(p.Name), v.GetProperty("espece").GetInt32(), v.GetProperty("generation").GetInt32(),
                                          v.GetProperty("objet").GetInt32(),
                                          v.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : 0,
                                          v.GetProperty("nom").GetInt32(), v.GetProperty("couleur").GetInt32(), parents)
                {
                    Poids = v.TryGetProperty("poids", out var po) && po.ValueKind == JsonValueKind.Number ? po.GetInt32() : 100,
                };
                d.Modeles[m.Id] = m;
                d.ParObjet[m.Objet] = m.Id;
            }
            foreach (var p in r.GetProperty("certificats").EnumerateObject())
                d.Certificats[int.Parse(p.Name)] = p.Value.GetInt32();
            foreach (var j in r.GetProperty("jauges").EnumerateArray())
                d.Jauges.Add(new JaugeMonture(j.GetProperty("id").GetInt32(), j.GetProperty("max").GetInt32(),
                                              j.GetProperty("humeurMin").GetInt32(), j.GetProperty("humeurMax").GetInt32()));
            foreach (var p in r.GetProperty("especes").EnumerateObject())
                d.NomsEspeces[int.Parse(p.Name)] = p.Value.GetProperty("nom").GetInt32();
            return d;
        }

        /// <summary>Les modèles nés du croisement de ces deux modèles (dans un sens ou l'autre), étape D1b-294.</summary>
        internal List<ModeleMonture> Croisements(int a, int b)
        {
            var l = new List<ModeleMonture>();
            foreach (var m in Modeles.Values)
                foreach (var (p1, p2) in m.Parents)
                    if ((p1 == a && p2 == b) || (p1 == b && p2 == a)) { l.Add(m); break; }
            l.Sort((x, y) => x.Id.CompareTo(y.Id));
            return l;
        }

        /// <summary>La monture que donne un objet : une monture (331 à 333) ou un certificat de l'ancien élevage.</summary>
        internal ModeleMonture? ModeleDeLObjet(int gid)
        {
            if (ParObjet.TryGetValue(gid, out int id) || Certificats.TryGetValue(gid, out id))
                return Modeles.TryGetValue(id, out var m) ? m : null;
            return null;
        }
    }
}
