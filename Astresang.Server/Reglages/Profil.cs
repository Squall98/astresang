using System;
using System.IO;
using System.Text.Json;

namespace Astresang.Server.Reglages
{
    /// <summary>Les deux profils du serveur [S9.16].</summary>
    public enum Profil
    {
        /// <summary>Tout se coupe librement ; bandeau « DÉVELOPPEMENT » dans la fenêtre.</summary>
        Developpement,

        /// <summary>
        /// Rien de dangereux : le serveur refuse de démarrer avec un réglage dangereux en disant
        /// lequel, et refuse qu'on en mette un pendant qu'il tourne.
        /// </summary>
        Production,
    }

    /// <summary>
    /// Le profil de cette copie du serveur, lu dans <c>profil.json</c> à sa racine
    /// (<c>{ "profil": "production" }</c> ou <c>"developpement"</c>).
    ///
    /// Jamais dans la base ni dans le panel : un profil qu'on change depuis le panel en ligne serait
    /// une sécurité qui se coupe d'un clic [S2.11]. Il faut la main sur la machine.
    ///
    /// Sans fichier : production dès que le serveur écoute tout le réseau (une machine ouverte aux
    /// joueurs), développement s'il n'écoute que cette machine. Oublier le fichier sur le VPS ne
    /// laisse donc jamais un serveur ouvert en développement.
    /// </summary>
    public static class ProfilServeur
    {
        public const string NomDuFichier = "profil.json";

        /// <summary>Lit le profil ; un fichier mal écrit arrête le démarrage, avec le motif.</summary>
        public static Profil Lire(string racine, bool ecouteToutLeReseau, out string origine)
        {
            string chemin = Path.Combine(racine, NomDuFichier);
            if (!File.Exists(chemin))
            {
                origine = ecouteToutLeReseau
                    ? $"pas de {NomDuFichier}, et le serveur écoute tout le réseau"
                    : $"pas de {NomDuFichier}, et le serveur n'écoute que cette machine";
                return ecouteToutLeReseau ? Profil.Production : Profil.Developpement;
            }

            origine = chemin;
            return Analyser(File.ReadAllText(chemin), chemin);
        }

        internal static Profil Analyser(string json, string chemin)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("profil", out var p)
                    && p.ValueKind == JsonValueKind.String)
                {
                    switch (Simplifier(p.GetString()))
                    {
                        case "production": case "prod": return Profil.Production;
                        case "developpement": case "dev": case "development": return Profil.Developpement;
                    }
                }
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException($"{chemin} est mal écrit : {ex.Message}");
            }
            throw new InvalidOperationException(
                $"{chemin} doit contenir {{ \"profil\": \"production\" }} ou {{ \"profil\": \"developpement\" }}.");
        }

        private static string Simplifier(string? texte)
            => (texte ?? "").Trim().ToLowerInvariant().Replace('é', 'e').Replace('è', 'e');

        /// <summary>Le nom montré à l'écran.</summary>
        public static string Nom(Profil profil)
            => profil == Profil.Production ? "PRODUCTION" : "DÉVELOPPEMENT";
    }
}
