using System;
using System.Text.Json;

namespace AstresangFix.Astresang
{
    // « Voir le profil » (étape D4-13) : ce que le serveur publie au mod, sans Unity (lu aussi par les tests du serveur).
    /// <summary>Ce que le serveur publie. Valeurs de repli : coupé (le jeu garde son geste).</summary>
    public sealed class ReglagesVoirProfil
    {
        public const string Sujet = "voir-profil";

        public bool Actif;
        public string Adresse = "";
        public bool DuServeur;

        public static ReglagesVoirProfil Lire(string json)
        {
            var r = new ReglagesVoirProfil();
            if (string.IsNullOrWhiteSpace(json)) return r;
            try
            {
                using (var doc = JsonDocument.Parse(json))
                {
                    var e = doc.RootElement;
                    if (e.TryGetProperty("actif", out var a) && (a.ValueKind == JsonValueKind.True || a.ValueKind == JsonValueKind.False)) r.Actif = a.GetBoolean();
                    if (e.TryGetProperty("adresse", out var d) && d.ValueKind == JsonValueKind.String) r.Adresse = d.GetString() ?? "";
                    r.DuServeur = true;
                }
            }
            catch (Exception) { return new ReglagesVoirProfil(); }
            if (!Uri.TryCreate(r.Adresse, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http")) r.Actif = false;
            return r;
        }

        /// <summary>L'adresse du profil d'un personnage, ou null si rien ne doit s'ouvrir.</summary>
        public string AdresseDe(string nom)
        {
            if (!Actif || string.IsNullOrWhiteSpace(nom)) return null;
            string debut = Adresse.EndsWith("/", StringComparison.Ordinal) ? Adresse : Adresse + "/";
            return debut + Uri.EscapeDataString(nom.Trim());
        }
    }
}
