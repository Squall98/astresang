using System;
using System.Collections.Generic;
using System.Net.Http;
using Astresang.Launcher.Socle;
using Astresang.Reseau;

namespace Astresang.Launcher.Reseau
{
    /// <summary>
    /// La garde des sorties du launcher (étape D1b-145) : tout client HTTP du launcher se crée ici. Passent : cette
    /// machine (le serveur local et le relais chiffré vers le serveur distant), nos propres adresses (site de connexion
    /// et serveur choisis dans les préférences, site et actualités de <c>reglages-lanceur.json</c>, dépôts de mise à
    /// jour de <c>distribution.json</c> et de la liste signée) et les hôtes de <c>sorties.json</c> (vide par défaut).
    /// Tout le reste (Ankama compris) est refusé avant toute connexion.
    /// </summary>
    public static class SortiesDuLanceur
    {
        public const string Fichier = "sorties.json";

        private static readonly Lazy<GardeSorties> _garde = new(Creer);

        public static GardeSorties Garde => _garde.Value;

        public static HttpClient Client(TimeSpan? delai = null, SocketsHttpHandler? transport = null) => Garde.Client(delai, transport);

        /// <summary>Les hôtes que le launcher tient de sa propre configuration (lus à chaque requête : une préférence changée vaut tout de suite).</summary>
        public static IEnumerable<string?> NosAdresses()
        {
            yield return Hote(UI.LauncherPreferences.WebSite);
            yield return UI.LauncherPreferences.ServerHost;
            var r = ReglagesLanceur.Actuels;
            yield return Hote(r.Lien("site"));
            yield return Hote(UI.Accueil.SourceAccueil.AdresseDesActualites(r));
        }

        private static string? Hote(string? adresse) => Uri.TryCreate(adresse, UriKind.Absolute, out var u) ? u.Host : null;

        private static GardeSorties Creer()
        {
            var g = new GardeSorties
            {
                HotesDuProgramme = NosAdresses,
                Journal = hote => Console.WriteLine($"[Sorties] Refusé : {hote} (hors de {Fichier}, rien n'est parti)."),
            };
            string? erreur = g.ChargerTexte(FichierJson.Charger(Fichier).ToJsonString());
            if (erreur != null) Console.WriteLine($"[Sorties] {Fichier} illisible ({erreur}) : seules nos adresses sont permises.");
            GardeSorties.Processus = g;
            return g;
        }
    }
}
