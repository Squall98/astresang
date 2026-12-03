using System;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AstresangFix.Astresang.MarqueStaff
{
    /// <summary>
    /// Astresang (étape DP-41) : la couleur de la marque du staff (« [MJ] ») dans une ligne de chat, sans Unity ni
    /// MelonLoader (les tests du serveur compilent ce fichier tel quel). Le serveur envoie le nom sans couleur (une balise
    /// dans le nom casse le lien que le jeu met autour, essai DP-20 du 08/11/2026) ; le mod la pose sur le texte affiché.
    /// </summary>
    /// <remarks>
    /// Seule la marque qui précède le nom de celui qui parle se colore : la première, hors balise (« &lt;…&gt; ») et hors
    /// lien du jeu (« {player,…} »), et seulement si aucun « : » suivi d'une espace ne la précède (« Bob : [MJ] … » est un
    /// joueur qui écrit « [MJ] » dans son message : il reste sans couleur, il ne peut pas imiter le staff).
    /// </remarks>
    public static class Texte
    {
        private static readonly Regex Couleur = new Regex("^#([0-9A-Fa-f]{3}|[0-9A-Fa-f]{6})$", RegexOptions.CultureInvariant);

        /// <summary>Ce que le serveur donne au canal (<c>marque-staff</c>) : la marque et sa couleur.</summary>
        public sealed class Reglage
        {
            public string Marque = "";
            public string Couleur = "";

            /// <summary>Vrai si le patch a quelque chose à faire (une marque et une couleur valide).</summary>
            public bool Actif => Marque.Length > 0 && Texte.Couleur.IsMatch(Couleur);
        }

        /// <summary>Le JSON du canal (<c>{"marque":"[MJ]","couleur":"#E8A33D"}</c>) ; illisible : rien d'actif.</summary>
        public static Reglage Lire(string json)
        {
            var r = new Reglage();
            if (string.IsNullOrWhiteSpace(json)) return r;
            try
            {
                using (var doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) return r;
                    if (doc.RootElement.TryGetProperty("marque", out var m) && m.ValueKind == JsonValueKind.String) r.Marque = (m.GetString() ?? "").Trim();
                    if (doc.RootElement.TryGetProperty("couleur", out var c) && c.ValueKind == JsonValueKind.String) r.Couleur = (c.GetString() ?? "").Trim();
                }
            }
            catch (JsonException) { }
            // Une marque qui porterait des balises ne se colore pas (le serveur les refuse déjà).
            if (r.Marque.IndexOfAny(new[] { '<', '>', '{', '}' }) >= 0) r.Marque = "";
            return r;
        }

        /// <summary>
        /// La ligne avec la marque colorée (<c>&lt;color=#E8A33D&gt;[MJ]&lt;/color&gt;</c>), ou telle quelle si rien à faire.
        /// Déjà colorée (deux patchs à la suite) : inchangée.
        /// </summary>
        public static string Colorer(string ligne, Reglage r)
        {
            if (string.IsNullOrEmpty(ligne) || r == null || !r.Actif) return ligne;
            string coloree = "<color=" + r.Couleur + ">" + r.Marque + "</color>";
            if (ligne.IndexOf(coloree, StringComparison.Ordinal) >= 0) return ligne;

            int balise = 0, lien = 0;
            char avant = '\0';
            bool separateurVu = false;
            for (int i = 0; i < ligne.Length; i++)
            {
                char c = ligne[i];
                if (balise > 0) { if (c == '>') balise--; continue; }
                if (lien > 0) { if (c == '{') lien++; else if (c == '}') lien--; continue; }
                if (c == '<') { balise++; continue; }
                if (c == '{') { lien++; continue; }

                if (c == ' ' && avant == ':') separateurVu = true;
                if (!separateurVu && string.CompareOrdinal(ligne, i, r.Marque, 0, r.Marque.Length) == 0)
                {
                    var sb = new StringBuilder(ligne.Length + coloree.Length);
                    sb.Append(ligne, 0, i).Append(coloree).Append(ligne, i + r.Marque.Length, ligne.Length - i - r.Marque.Length);
                    return sb.ToString();
                }
                avant = c;
                if (separateurVu) return ligne;
            }
            return ligne;
        }
    }
}
