using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Manifeste;

namespace Astresang.Launcher.Distribution
{
    /// <summary>
    /// L'adresse du serveur et les empreintes de sa clé portées par la liste signée (lot L01, INV-153) : un joueur qui
    /// installe n'a rien à taper, et une clé changée arrive sans refaire le launcher. Lue au démarrage d'un launcher
    /// installé, avant le relais, en <c>relais.delai_secondes</c> au plus ; dépôt muet : la dernière liste acceptée,
    /// revérifiée par sa signature (jamais une valeur rangée en clair). Ce que le joueur écrit dans Options passe devant.
    /// </summary>
    public static class RelaisSigne
    {
        /// <summary>Le relais en cours pour ce lancement du launcher ; null : celui du profil, sinon ce PC.</summary>
        public static RelaisPublie? Actuel { get; set; }

        /// <summary>L'adresse qui compte : celle du joueur, sinon celle de la liste signée, sinon vide (ce PC).</summary>
        public static string Adresse(string duProfil, RelaisPublie? signe)
        {
            string profil = duProfil.Trim();
            return profil.Length > 0 ? profil : signe?.Adresse ?? "";
        }

        /// <summary>
        /// Les empreintes qui comptent pour <paramref name="adresse"/> : celles de la liste si c'est son serveur (la clé
        /// peut avoir tourné), sinon celles que le joueur a écrites.
        /// </summary>
        public static string Empreintes(string adresse, string duProfil, RelaisPublie? signe)
            => signe != null && string.Equals(adresse, signe.Adresse, StringComparison.OrdinalIgnoreCase)
                ? string.Join(",", signe.Empreintes)
                : duProfil;

        /// <summary>Le relais publié (frais si le dépôt répond à temps), ou null.</summary>
        public static async Task<RelaisPublie?> LireAsync(ServiceDistribution service, TimeSpan delai, Action<string>? journal = null)
        {
            try
            {
                using var limite = new CancellationTokenSource(delai);
                var c = await service.LireCatalogueAsync(service.NouvelleSource(), Enumerable.Empty<string>(), limite.Token).ConfigureAwait(false);
                return c.Paquets.Relais;
            }
            catch (Exception e) when (e is DistributionException or ManifesteException or IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                (journal ?? Console.WriteLine)($"[Launcher] Adresse du serveur non relue ({e.GetType().Name}) : dernière liste signée acceptée.");
                return service.DerniereListe()?.Relais;
            }
        }
    }
}
