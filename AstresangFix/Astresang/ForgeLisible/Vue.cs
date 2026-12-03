using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace AstresangFix.Astresang.ForgeLisible
{
    /// <summary>
    /// Astresang (étape D1b-26) : la forge lisible telle que le serveur la donne au mod
    /// (<c>GET /astresang/forge/vue.json</c>, <c>Astresang\Forge\VueForge.cs</c> du serveur), et les
    /// textes que le mod écrit dans la vraie fenêtre de forgemagie. Sans Unity ni MelonLoader : les
    /// tests compilent ce fichier tel quel.
    /// </summary>
    public sealed class VueForge
    {
        public sealed class Rune
        {
            public int Gain, Chance, RatePoints;
            public double Poids;
            public bool Sure;
            public string Bloquee = "", RateNom;
        }

        public sealed class Ligne
        {
            public int Effet, Valeur, Min, Max;
            public double PoidsPoint, PoidsOver;
            public bool Over;
            public string Nom = "";
            public List<Rune> Runes = new List<Rune>();
        }

        /// <summary>D1b-64 : le stabilisant ou un orbe du sac (il se pose dans la case de la rune).</summary>
        public sealed class Outil
        {
            public string Quoi = "", Bloque = "", Effet = "";
            public int Objet, DansLeSac;
        }

        public sealed class Exo
        {
            public int Effet, Chance;
            public bool Sure, Garantie;
            public string Nom = "", Bloquee = "";
        }

        public bool Ouverte, SansChaleur, UtiliserReliquat = true, Arret = true, Avance;
        public int Objet, Niveau, ReliquatMax, Chaleur, Bonus, Limite, EssaiExo, Garantie, RateExoPoints;
        public double Reliquat, Poids, Over;
        public string ExoPosee, RateExoNom, Conseil = "";
        public List<Ligne> Lignes = new List<Ligne>();
        public List<Exo> Exos = new List<Exo>();
        public List<Outil> Outils = new List<Outil>();

        /// <summary>Couleurs du texte riche : réussite probable, moyenne, difficile, ligne qui baisse.</summary>
        public const string Vert = "#8FD16A", Jaune = "#E8C75A", Orange = "#E8945A", Rouge = "#E8665A", Gris = "#9A9A9A";

        // Pas de CultureInfo « fr-FR » : le .NET de MelonLoader tourne sans les cultures (vu en jeu le 08/11/2026).
        private static readonly CultureInfo Fr = CultureInfo.InvariantCulture;

        public static VueForge Lire(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var v = new VueForge
            {
                Ouverte = B(r, "ouverte"), Objet = I(r, "objet"), Niveau = I(r, "niveau"), Reliquat = D(r, "reliquat"),
                ReliquatMax = I(r, "reliquatMax"), Chaleur = I(r, "chaleur"), SansChaleur = B(r, "sansChaleur"), Bonus = I(r, "bonus"),
                Poids = D(r, "poids"), Over = D(r, "over"), Limite = I(r, "limite"), ExoPosee = S(r, "exoPosee"),
                EssaiExo = I(r, "essaiExo"), Garantie = I(r, "garantie"), UtiliserReliquat = B(r, "utiliserReliquat", true),
                Arret = B(r, "arret", true), Avance = B(r, "avance"), RateExoNom = S(r, "rateExoNom"), RateExoPoints = I(r, "rateExoPoints"), Conseil = S(r, "conseil") ?? "",
            };
            if (r.TryGetProperty("lignes", out var lignes) && lignes.ValueKind == JsonValueKind.Array)
                foreach (var l in lignes.EnumerateArray())
                {
                    var ligne = new Ligne { Effet = I(l, "effet"), Nom = S(l, "nom") ?? "", Valeur = I(l, "valeur"), Min = I(l, "min"), Max = I(l, "max"), Over = B(l, "over"), PoidsPoint = D(l, "poidsPoint"), PoidsOver = D(l, "poidsOver") };
                    if (l.TryGetProperty("runes", out var runes) && runes.ValueKind == JsonValueKind.Array)
                        foreach (var x in runes.EnumerateArray())
                            ligne.Runes.Add(new Rune { Gain = I(x, "gain"), Chance = I(x, "chance"), Sure = B(x, "sure"), Bloquee = S(x, "bloquee") ?? "", RateNom = S(x, "rateNom"), RatePoints = I(x, "ratePoints"), Poids = D(x, "poids") });
                    v.Lignes.Add(ligne);
                }
            if (r.TryGetProperty("exos", out var exos) && exos.ValueKind == JsonValueKind.Array)
                foreach (var x in exos.EnumerateArray())
                    v.Exos.Add(new Exo { Effet = I(x, "effet"), Nom = S(x, "nom") ?? "", Chance = I(x, "chance"), Sure = B(x, "sure"), Garantie = B(x, "garantie"), Bloquee = S(x, "bloquee") ?? "" });
            if (r.TryGetProperty("outils", out var outils) && outils.ValueKind == JsonValueKind.Array)
                foreach (var x in outils.EnumerateArray())
                    v.Outils.Add(new Outil { Quoi = S(x, "quoi") ?? "", Objet = I(x, "objet"), DansLeSac = I(x, "dansLeSac"), Bloque = S(x, "bloque") ?? "", Effet = S(x, "effet") ?? "" });
            return v;
        }

        public Ligne LigneDe(int effet)
        {
            foreach (var l in Lignes) if (l.Effet == effet) return l;
            return null;
        }

        /// <summary>La chance d'une rune comme dans la colonne de sa rune : « 90 % », « sûre », « — » (bloquée).</summary>
        public static string Chance(Rune r, bool couleur = true)
        {
            if (r == null) return "";
            if (!string.IsNullOrEmpty(r.Bloquee)) return couleur ? $"<color={Gris}>—</color>" : "—";
            if (r.Sure) return couleur ? $"<color={Vert}>sûre</color>" : "sûre";
            string t = r.Chance.ToString(Fr) + " %";
            return couleur ? $"<color={CouleurDe(r.Chance)}>{t}</color>" : t;
        }

        public static string CouleurDe(int chance) => chance >= 70 ? Vert : chance >= 40 ? Jaune : Orange;

        /// <summary>
        /// Ce qui s'ajoute au nom de la ligne : la ligne qui baissera si une rune normale de cette ligne
        /// rate (« ▸ Force −2 »), et les chances si les colonnes des runes ne peuvent pas les montrer.
        /// </summary>
        public static string SuffixeNom(Ligne l, bool avecChances)
        {
            if (l == null || l.Runes.Count == 0) return "";
            var morceaux = new List<string>();
            if (avecChances)
            {
                var c = new List<string>();
                foreach (var r in l.Runes) c.Add(Chance(r));
                morceaux.Add(string.Join(" · ", c));
            }
            var n = l.Runes[0];
            if (!n.Sure && string.IsNullOrEmpty(n.Bloquee) && !string.IsNullOrEmpty(n.RateNom)) morceaux.Add($"<color={Rouge}>si ça rate : {n.RateNom} −{n.RatePoints}</color>");
            return morceaux.Count == 0 ? "" : "  <size=85%>" + string.Join("   ", morceaux) + "</size>";
        }

        /// <summary>Le texte du reliquat de la fenêtre : reliquat, chaleur, exo et garantie.</summary>
        public string TexteReliquat()
        {
            var s = new List<string> { $"Reliquat {Nombre(Reliquat)} / {ReliquatMax}" + (UtiliserReliquat ? "" : " (gardé)") };
            s.Add(SansChaleur ? "pas de chaleur" : $"Chaleur {Chaleur}" + (Bonus > 0 ? $" (stabilisé +{Bonus})" : ""));
            if (!string.IsNullOrEmpty(ExoPosee)) s.Add($"Exo {ExoPosee} posée");
            else if (Exos.Count > 0)
            {
                var e = new List<string>();
                foreach (var x in Exos)
                    e.Add(!string.IsNullOrEmpty(x.Bloquee) ? $"{x.Nom} —" : x.Garantie ? $"{x.Nom} garantie" : x.Sure ? $"{x.Nom} sûre" : $"{x.Nom} {x.Chance} %");
                s.Add($"Exo (essai {EssaiExo}/{Garantie}) : " + string.Join(", ", e));
            }
            return string.Join("   ·   ", s);
        }

        /// <summary>Le reliquat à la place de celui du jeu, en haut de la fenêtre : « Reliquat : 12 / 101 ».</summary>
        public string TexteReliquatCourt() => $"Reliquat : {Nombre(Reliquat)} / {ReliquatMax}" + (UtiliserReliquat ? "" : " (gardé)");

        /// <summary>La ligne sous le reliquat : ce qui baissera si une exo rate, et le conseil.</summary>
        public string TexteConseil()
        {
            var s = new List<string>();
            if (string.IsNullOrEmpty(ExoPosee) && !string.IsNullOrEmpty(RateExoNom)) s.Add($"Si une exo rate : {RateExoNom} −{RateExoPoints}");
            if (!string.IsNullOrEmpty(Conseil)) s.Add(Conseil);
            return string.Join("   ·   ", s);
        }

        /// <summary>
        /// D1b-64 : la chance d'une rune avec son poids en mode avancé (case « Poids ») : « 75 % · 3 ».
        /// </summary>
        public string ChanceAvecPoids(Rune r, bool couleur = true)
        {
            string c = Chance(r, couleur);
            if (!Avance || r == null || r.Poids <= 0) return c;
            return c + (couleur ? $"<color={Gris}> · {Nombre(r.Poids)}</color>" : " · " + Nombre(r.Poids));
        }

        /// <summary>D1b-64 : en mode avancé, le poids de l'objet, l'over et la limite (« Poids 152 · over 12 / 101 »).</summary>
        public string TextePoids() => Avance ? $"Poids {Nombre(Poids)}   ·   over {Nombre(Over)} / {Limite}" : "";

        /// <summary>D1b-64 : en mode avancé, ce qu'ajoute le nom d'une ligne : poids d'un point et over de la ligne.</summary>
        public string SuffixePoids(Ligne l)
        {
            if (!Avance || l == null || l.PoidsPoint <= 0) return "";
            return $"  <size=80%><color={Gris}>{Nombre(l.PoidsPoint)}/pt" + (l.PoidsOver > 0 ? $" · over {Nombre(l.PoidsOver)}" : "") + "</color></size>";
        }

        /// <summary>
        /// D1b-64 : le stabilisant et les orbes du sac, à poser dans la case de la rune
        /// (« Stabilisant ×2 : chaleur à 0, +5 … · Orbe ×1 : jets d'origine … »). Vide s'il n'y en a pas.
        /// </summary>
        public string TexteOutils()
        {
            var s = new List<string>();
            foreach (var o in Outils)
            {
                string nom = o.Quoi == "orbe" ? "Orbe" : "Stabilisant";
                s.Add(string.IsNullOrEmpty(o.Bloque) ? $"{nom} ×{o.DansLeSac} : {o.Effet}" : $"{nom} : {o.Bloque}");
            }
            return s.Count == 0 ? "" : string.Join("   ·   ", s) + "  (dans la case de la rune)";
        }

        /// <summary>Le texte d'une case : « Utiliser le reliquat : oui » (la police du jeu n'a pas ☑ ni ☐).</summary>
        public static string TexteCase(string libelle, bool coche) => libelle + (coche ? " : oui" : " : non");

        private static string Nombre(double x) => Math.Round(x, 2).ToString("0.##", Fr).Replace('.', ',');

        private static int I(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? (int)Math.Round(v.GetDouble()) : 0;
        private static double D(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        private static bool B(JsonElement e, string n, bool sinon = false) => e.TryGetProperty(n, out var v) ? v.ValueKind == JsonValueKind.True || (v.ValueKind != JsonValueKind.False && sinon) : sinon;
        private static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}
