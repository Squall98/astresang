using System;
using System.IO;
using System.Net.Http;
using Astresang.Launcher;
using Astresang.Reseau;

namespace Astresang.Server.Securite
{
    /// <summary>
    /// La garde des sorties du serveur (étape D1b-145) : liste blanche <c>datos\reseau\sorties.json</c> (Discord, choix du
    /// responsable) ; cette machine passe toujours ; rien d'autre ne part. Tout client HTTP du serveur se crée ici.
    /// </summary>
    public static class SortiesDuServeur
    {
        public const string Fichier = "sorties.json";
        public const string Dossier = "reseau";

        private static readonly Lazy<GardeSorties> _garde = new(Creer);

        public static GardeSorties Garde => _garde.Value;

        /// <summary>Un client HTTP qui passe par la garde (seule façon de sortir).</summary>
        public static HttpClient Client(TimeSpan? delai = null, SocketsHttpHandler? transport = null) => Garde.Client(delai, transport);

        private static GardeSorties Creer()
        {
            var g = new GardeSorties { Journal = hote => Console.WriteLine($"[Sorties] Refusé : {hote} (hors de {Path.Combine(Dossier, Fichier)}, rien n'est parti).") };
            string? erreur = g.Charger(Paths.Resolve(Path.Combine(Dossier, Fichier)));
            if (erreur != null) Console.WriteLine($"[Sorties] {Fichier} illisible ({erreur}) : seule cette machine est permise.");
            GardeSorties.Processus = g;
            return g;
        }
    }
}
