using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Manifeste;
using Astresang.Launcher.Distribution;

namespace Astresang.Launcher.Packs
{
    /// <summary>
    /// Les packs HD et 4K par la liste signée d'Astresang (étape DL-08, cahier 11.5) : paquets « hd » et « 4k »
    /// (<c>Textures\2x</c>, <c>Textures\4x</c>), installés, vérifiés et repris comme le reste ; plus rien ne vient du CDN
    /// d'Ankama [S8.1]. Le repère du pack (<see cref="TexturePackService.MarkerName"/>) est écrit comme avant : la fenêtre
    /// et les arguments de lancement (<c>--hdReady</c>, <c>--4kReady</c>) ne changent pas.
    /// </summary>
    internal static class PaquetsTextures
    {
        public static string NomDuPaquet(ReglagesDistribution r, TexturePack pack) => pack == TexturePack.Hd ? r.PaquetHd : r.Paquet4k;

        /// <summary>
        /// Après un passage signé qui portait un pack (mise à jour, « Réparer », « Installer les décors », lot L01) :
        /// écrit son repère, sans lequel le jeu ne recevait jamais <c>--hdReady</c> ni <c>--4kReady</c>. Seulement si la
        /// liste reste dans le dossier du pack et si le jeu dit sa version.
        /// </summary>
        public static void PoserReperes(string racine, ReglagesDistribution r, IReadOnlyDictionary<string, ListeFichiers> listes)
        {
            foreach (TexturePack pack in new[] { TexturePack.Hd, TexturePack.FourK })
            {
                if (!listes.TryGetValue(NomDuPaquet(r, pack), out ListeFichiers? liste) || liste.Fichiers.Count == 0) continue;
                string dossier = pack.RelativeFolder.Replace('\\', '/') + "/";
                if (!liste.Fichiers.All(f => f.Chemin.StartsWith(dossier, StringComparison.OrdinalIgnoreCase))) continue;
                // Un repère publié dans la liste ne se réécrit pas : le contrôle y verrait un fichier modifié.
                if (liste.Fichiers.Any(f => string.Equals(Path.GetFileName(f.Chemin), TexturePackService.MarkerName, StringComparison.OrdinalIgnoreCase))) continue;
                string? version = ClientVersion.Read(racine);
                if (version == null) continue;
                try
                {
                    TexturePackService.WriteMarker(Path.Combine(racine, pack.RelativeFolder), Repere(pack, version, liste));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Console.WriteLine($"[Launcher] Repère du pack {pack.Fragment} non écrit : {e.Message}");
                }
            }
        }

        private static TexturePackService.PackMarker Repere(TexturePack pack, string version, ListeFichiers liste) => new()
        {
            Version = version,
            Fragment = pack.Fragment, // même repère que les packs d'avant : fenêtre et arguments inchangés
            Files = liste.Fichiers.Select(f => new TexturePackService.PackMarker.Entry
            {
                Name = f.Chemin, Size = f.Taille, Sha1 = f.Empreinte, // champ historique : ici l'empreinte SHA-256
            }).ToList(),
        };

        public static async Task<int> InstallerAsync(TexturePackService packs, ServiceDistribution service, TexturePack pack,
            IProgress<PackProgress>? progress, CancellationToken cancel)
        {
            string version = packs.RequireVersion();
            packs.RequireClientClosed();
            string paquet = NomDuPaquet(service.Reglages, pack);
            string dossier = pack.RelativeFolder.Replace('\\', '/') + "/";

            var suivi = new Progress<ProgresDistribution>(p => progress?.Report(new PackProgress(
                p.Phase switch
                {
                    PhaseDistribution.Liste => PackPhase.Manifest,
                    PhaseDistribution.Verification => PackPhase.Checking,
                    PhaseDistribution.Telechargement => PackPhase.Downloading,
                    _ => PackPhase.Verifying,
                }, p.Fait, p.Total, 0)));

            try
            {
                var source = service.NouvelleSource();
                var c = await service.LireCatalogueAsync(source, new[] { paquet }, cancel).ConfigureAwait(false);
                if (!c.Listes.TryGetValue(paquet, out ListeFichiers? liste))
                    throw new PackException(PackError.FragmentMissing, paquet);

                // Les chemins viennent du réseau : aucun fichier du pack hors de son dossier.
                foreach (EntreeFichier f in liste.Fichiers.Concat(liste.Supprimes.Select(s => new EntreeFichier { Chemin = s })))
                    if (!f.Chemin.StartsWith(dossier, StringComparison.OrdinalIgnoreCase))
                        throw new PackException(PackError.BadManifest, f.Chemin + " is outside " + pack.RelativeFolder);

                // Le repère ne vaut plus pendant le travail (il dit « vérifié »).
                string repere = Path.Combine(packs.PackFolder(pack), TexturePackService.MarkerName);
                if (File.Exists(repere)) File.Delete(repere);

                var unique = new Catalogue { Paquets = c.Paquets, Listes = new Dictionary<string, ListeFichiers> { [paquet] = liste }, Absents = Array.Empty<string>() };
                ResultatDistribution r = await service.AppliquerCatalogueAsync(source, packs.ClientRoot, unique, reparer: true, suivi, cancel).ConfigureAwait(false);

                TexturePackService.WriteMarker(packs.PackFolder(pack), Repere(pack, version, liste));
                return r.Telecharges + r.Copies;
            }
            catch (DistributionException e)
            {
                throw e.Motif switch
                {
                    MotifsDistribution.Place => new PackException(PackError.NotEnoughSpace, e.Detail, e) { Needed = e.Besoin, Free = e.Libre },
                    MotifsDistribution.JeuOuvert => new PackException(PackError.ClientRunning, e.Detail, e),
                    MotifsDistribution.Empreinte => new PackException(PackError.VerifyFailed, e.Detail, e),
                    MotifsDistribution.Disque => new PackException(PackError.DiskError, e.Detail, e),
                    MotifsDistribution.AdresseInterdite => new PackException(PackError.SourceCut, e.Detail, e),
                    _ => new PackException(PackError.DownloadFailed, e.Motif + " " + e.Detail, e),
                };
            }
            catch (ManifesteException e)
            {
                throw new PackException(PackError.BadManifest, e.Motif + " " + e.Detail, e);
            }
        }
    }
}
