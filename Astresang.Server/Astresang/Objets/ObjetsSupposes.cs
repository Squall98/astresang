using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Étape D1b-305 : les objets utilisables dont les données d'usage manquent au client 3.6.10.11 (porte-signes de
    /// compagnon sans effet, potions de transformation et surprises sans effet, gemmes spirituelles et vieilles pierres
    /// d'âme au format 623/628, skis de Frigost au 999 illisible, Potion de Grobid au 1155, bourse de Fidélitons au
    /// critère Sc) reçoivent au moment de l'usage des effets SUPPOSÉS, que les traitements déjà codés savent faire :
    /// 193 (donne un objet), 209 (donne N objets), 221 (pose un aspect), 826 (téléporte), 4057/4058 (arène des âmes).
    /// </summary>
    /// <remarks>
    /// Données : <c>datos/objets_supposes.json</c>. Réglable : « actif » global et par famille (false : l'objet redevient
    /// comme dans le client). Chaque objet a sa source (« supposée (web) », « supposé (famille) », « client … »).
    /// « remplace » : les effets supposés prennent la place de ceux du client (sinon ils s'ajoutent). « tirage » : une
    /// option tirée au sort (selon son poids) à chaque usage, par exemple une surprise qui donne un objet OU un aspect.
    /// Les « references » ajoutent des points de téléportation (826) absents de la table MapReferences du client ; elles
    /// ne remplacent jamais une référence du client.
    /// </remarks>
    internal static class ObjetsSupposes
    {
        internal const string Fichier = "objets_supposes.json";

        internal sealed record Option(int Poids, IReadOnlyList<Equipment.ItemEffect> Effets);

        internal sealed record Entree(int Objet, string Famille, string Source, bool Remplace, IReadOnlyList<Option> Options);

        internal sealed class Donnees
        {
            public Dictionary<int, Entree> Objets { get; } = new();
            public Dictionary<int, (long Carte, int Case)> References { get; } = new();
        }

        private static Donnees? _lues;

        /// <summary>Les données lues (une fois) ; les tests en posent d'autres.</summary>
        internal static Donnees Lues
        {
            get => _lues ??= Charger(Path.Combine(Astresang.Launcher.Paths.Root, "datos", Fichier));
            set => _lues = value;
        }

        /// <summary>Le tirage d'un nombre dans [0, n) ; remplacé dans les tests.</summary>
        internal static Func<int, int> Hasard { get; set; } = n => Random.Shared.Next(n);

        internal static Donnees Charger(string chemin)
        {
            try
            {
                if (!File.Exists(chemin)) return new Donnees();
                var d = Lire(File.ReadAllText(chemin));
                Console.WriteLine($"[Objets] {Fichier} : {d.Objets.Count} objets supposés, {d.References.Count} références de carte.");
                return d;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                Console.WriteLine($"[Objets] {Fichier} illisible : {ex.Message}");
                return new Donnees();
            }
        }

        internal static Donnees Lire(string json)
        {
            var d = new Donnees();
            using var doc = JsonDocument.Parse(json);
            var racine = doc.RootElement;
            if (racine.TryGetProperty("actif", out var a) && a.ValueKind == JsonValueKind.False) return d;

            var coupees = new HashSet<string>();
            if (racine.TryGetProperty("familles", out var fams))
                foreach (var f in fams.EnumerateObject())
                    if (f.Value.TryGetProperty("actif", out var fa) && fa.ValueKind == JsonValueKind.False)
                        coupees.Add(f.Name);

            if (racine.TryGetProperty("references", out var refs))
                foreach (var r in refs.EnumerateObject())
                    if (int.TryParse(r.Name, out int id) && r.Value.ValueKind == JsonValueKind.Array && r.Value.GetArrayLength() >= 2)
                        d.References[id] = (r.Value[0].GetInt64(), r.Value[1].GetInt32());

            if (!racine.TryGetProperty("objets", out var objets)) return d;
            foreach (var o in objets.EnumerateObject())
            {
                if (!int.TryParse(o.Name, out int objet) || objet <= 0) continue;
                var v = o.Value;
                string famille = v.TryGetProperty("famille", out var fe) ? fe.GetString() ?? "" : "";
                if (coupees.Contains(famille)) continue;
                if (v.TryGetProperty("actif", out var oa) && oa.ValueKind == JsonValueKind.False) continue;
                string source = v.TryGetProperty("source", out var se) ? se.GetString() ?? "supposé" : "supposé";
                bool remplace = v.TryGetProperty("remplace", out var re) && re.ValueKind == JsonValueKind.True;

                var options = new List<Option>();
                if (v.TryGetProperty("effets", out var eff))
                    options.Add(new Option(1, Effets(eff)));
                if (v.TryGetProperty("tirage", out var tir))
                    foreach (var t in tir.EnumerateArray())
                    {
                        int poids = t.TryGetProperty("poids", out var p) ? p.GetInt32() : 1;
                        if (poids > 0 && t.TryGetProperty("effets", out var te)) options.Add(new Option(poids, Effets(te)));
                    }
                options.RemoveAll(x => x.Effets.Count == 0);
                if (options.Count > 0) d.Objets[objet] = new Entree(objet, famille, source, remplace, options);
            }
            return d;
        }

        /// <summary>[effet, value, diceNum, diceSide] (l'ordre des champs de la table ItemEffects : Value d'abord ici).</summary>
        private static List<Equipment.ItemEffect> Effets(JsonElement tableau)
        {
            var l = new List<Equipment.ItemEffect>();
            foreach (var e in tableau.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() < 1) continue;
                int effet = e[0].GetInt32();
                long value = e.GetArrayLength() > 1 ? e[1].GetInt64() : 0;
                long num = e.GetArrayLength() > 2 ? e[2].GetInt64() : 0;
                long side = e.GetArrayLength() > 3 ? e[3].GetInt64() : 0;
                if (effet > 0) l.Add(new Equipment.ItemEffect(effet, value, num, side));
            }
            return l;
        }

        internal static Entree? De(int modele) => Lues.Objets.TryGetValue(modele, out var e) ? e : null;

        /// <summary>Une référence de carte supposée (826), quand la table du client n'a pas cet identifiant.</summary>
        internal static (long Carte, int Case)? Reference(int id)
            => Lues.References.TryGetValue(id, out var r) ? r : null;

        /// <summary>Vrai si une option supposée de ce modèle libère un groupe en arène (4057).</summary>
        internal static bool Libere(int modele, int effetLiberation)
            => De(modele) is { } e && e.Options.Any(o => o.Effets.Any(x => x.Effect == effetLiberation));

        /// <summary>Tire une option selon les poids.</summary>
        internal static Option Tirer(IReadOnlyList<Option> options)
        {
            if (options.Count == 1) return options[0];
            int total = options.Sum(o => o.Poids);
            int t = Math.Clamp(Hasard(total), 0, total - 1);
            foreach (var o in options)
            {
                if (t < o.Poids) return o;
                t -= o.Poids;
            }
            return options[^1];
        }

        /// <summary>
        /// Les effets de l'objet au moment de l'usage : ceux du client, complétés ou remplacés par l'option supposée
        /// tirée. Sans entrée (ou famille coupée) : ceux du client, sans rien changer.
        /// </summary>
        internal static IReadOnlyList<Equipment.ItemEffect> Completer(int modele, IReadOnlyList<Equipment.ItemEffect> effets)
        {
            if (De(modele) is not { } entree) return effets;
            var option = Tirer(entree.Options);
            Console.WriteLine($"[Objets] Supposé : objet {modele} ({entree.Famille}, {entree.Source}) : effets "
                              + string.Join(", ", option.Effets.Select(e => $"{e.Effect}/{e.Value}/{e.DiceNum}/{e.DiceSide}"))
                              + (entree.Remplace ? " (remplacent ceux du client)." : " (ajoutés)."));
            return entree.Remplace
                ? option.Effets.ToList()
                : effets.Concat(option.Effets).ToList();
        }
    }
}
