using System;
using System.Collections.Generic;
using System.Text.Json;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1b-221, DV.168) : la vue de l'onglet Percepteurs telle que le serveur la donne au mod
    /// (<c>GET /astresang/percepteurs/vue.json</c>, <c>Astresang\Percepteurs\VuePercepteurs.cs</c> du serveur).
    /// Tous les textes viennent du serveur, déjà dans la langue du joueur : le mod ne fait que dessiner.
    /// Sans Unity ni MelonLoader : les tests compilent ce fichier tel quel.
    /// </summary>
    public sealed class VueOngletPercepteurs
    {
        public sealed class Ligne
        {
            public long Id, Carte;
            public string Zone = "", Position = "", Detail = "", Etat = "";
            public bool Attaque, PeutDefendre;

            /// <summary>Le titre de la ligne : « Plaine des Scarafeuilles [1,-3] ».</summary>
            public string Titre => string.IsNullOrEmpty(Position) ? Zone : (Zone + " " + Position).Trim();
        }

        public bool Guilde;
        public string Titre = "", Onglet = "", Resume = "", Vide = "", Defendre = "", Fermer = "", Message = "";
        public List<Ligne> Lignes = new List<Ligne>();

        /// <summary>La vue qu'on montre quand le serveur ne répond pas (le panneau reste lisible).</summary>
        public static VueOngletPercepteurs Muette(string raison) => new VueOngletPercepteurs { Titre = "Percepteurs", Onglet = "Percepteurs", Vide = raison ?? "", Fermer = "Fermer" };

        public static VueOngletPercepteurs Lire(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var v = new VueOngletPercepteurs
            {
                Guilde = B(r, "guilde"), Titre = S(r, "titre"), Onglet = S(r, "onglet"), Resume = S(r, "resume"),
                Vide = S(r, "vide"), Defendre = S(r, "defendre"), Fermer = S(r, "fermer"), Message = S(r, "message"),
            };
            if (r.TryGetProperty("lignes", out var lignes) && lignes.ValueKind == JsonValueKind.Array)
                foreach (var l in lignes.EnumerateArray())
                    v.Lignes.Add(new Ligne
                    {
                        Id = L(l, "id"), Carte = L(l, "carte"), Zone = S(l, "zone"), Position = S(l, "position"),
                        Detail = S(l, "detail"), Etat = S(l, "etat"), Attaque = B(l, "attaque"), PeutDefendre = B(l, "peutDefendre"),
                    });
            return v;
        }

        /// <summary>La requête du bouton « Défendre » d'une ligne (rien si la ligne ne peut pas être défendue).</summary>
        public static string RequeteDefendre(Ligne l) => l != null && l.PeutDefendre && l.Id > 0 ? "defendre?id=" + l.Id : null;

        /// <summary>Une empreinte de la vue : le panneau ne se redessine que si elle change.</summary>
        public string Empreinte()
        {
            var s = new System.Text.StringBuilder();
            s.Append(Guilde).Append('|').Append(Titre).Append('|').Append(Resume).Append('|').Append(Vide).Append('|').Append(Message);
            foreach (var l in Lignes) s.Append('|').Append(l.Id).Append(l.Titre).Append(l.Detail).Append(l.Etat).Append(l.PeutDefendre);
            return s.ToString();
        }

        private static long L(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? (long)Math.Round(v.GetDouble()) : 0;
        private static bool B(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
        private static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    }
}
