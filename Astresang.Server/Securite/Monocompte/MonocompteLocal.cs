using System;
using System.IO;
using System.Text.Json;
using Astresang.Server.Reglages;

namespace Astresang.Server.Securite.Monocompte
{
    /// <summary>
    /// « En développement, tout se coupe » [S9.16, RF.11] : avec le profil développement (<c>profil.json</c>), le monocompte,
    /// le refus des VPN au ticket et le refus d'un deuxième compte ne bloquent jamais ; le journal dit seulement
    /// « aurait refusé ». L'interrupteur n'existe que dans la configuration du serveur local, jamais dans le panel [S2.11] :
    /// <c>monocompte-local.json</c> à la racine du serveur, à côté de <c>profil.json</c> :
    /// <code>{ "developpement": "couper" }</code> (sans fichier : couper) ou <c>"appliquer"</c> pour essayer les refus sur
    /// le PC du projet (preuve de DL-13). En production, ce fichier est ignoré : tout s'applique selon le panel.
    /// </summary>
    public static class MonocompteLocal
    {
        public const string NomDuFichier = "monocompte-local.json";

        /// <summary>Vrai si le monocompte doit refuser pour de vrai sur cette copie du serveur.</summary>
        public static bool Applique()
        {
            Profil profil;
            try { profil = ReglagesServeur.Actuel.Profil; }
            catch (Exception) { profil = Profil.Production; } // registre pas prêt : la règle sûre
            return profil == Profil.Production || Applique(profil, LireFichier());
        }

        /// <summary>La règle seule (tests) : la production applique toujours ; le développement, seulement si le fichier le dit.</summary>
        internal static bool Applique(Profil profil, string? fichier)
            => profil == Profil.Production || AppliquerEnDeveloppement(fichier);

        /// <summary>Le contenu du fichier dit « appliquer » (tout autre contenu, absent ou abîmé : couper).</summary>
        internal static bool AppliquerEnDeveloppement(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return false;
            try
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.ValueKind == JsonValueKind.Object
                       && doc.RootElement.TryGetProperty("developpement", out var v) && v.ValueKind == JsonValueKind.String
                       && string.Equals((v.GetString() ?? "").Trim(), "appliquer", StringComparison.OrdinalIgnoreCase);
            }
            catch (JsonException)
            {
                Console.WriteLine($"[Monocompte] {NomDuFichier} mal écrit : le monocompte reste coupé (développement).");
                return false;
            }
        }

        private static string? LireFichier()
        {
            try
            {
                string chemin = Path.Combine(Astresang.Launcher.Paths.Root, NomDuFichier);
                return File.Exists(chemin) ? File.ReadAllText(chemin) : null;
            }
            catch (Exception) { return null; }
        }
    }
}
