using System.Linq;
using System.Reflection;

namespace Astresang.Launcher.Installation
{
    /// <summary>
    /// L'exe donné aux joueurs (<c>Astresang.exe</c>, publié avec <c>-p:PaquetJoueur=true</c>, lot L01) : .NET dedans,
    /// clés publiques et adresse du dépôt embarquées, écran « Où installer » et nouvelle fenêtre au départ.
    /// La copie de développement (<c>Astresang Launcher.exe</c>) n'a rien de tout ça.
    /// </summary>
    public static class PaquetJoueur
    {
        private const string MarquePaquet = "PaquetJoueur";
        private const string MarqueDepot = "AdresseDepot";

        public static bool Est { get; } = Marque(MarquePaquet) == "true";

        /// <summary>L'adresse du dépôt embarquée à la publication, ou vide.</summary>
        public static string AdresseDepot { get; } = Marque(MarqueDepot);

        private static string Marque(string cle)
            => typeof(PaquetJoueur).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == cle)?.Value ?? "";
    }
}
