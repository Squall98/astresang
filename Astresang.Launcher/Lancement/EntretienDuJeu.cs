using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Installation;

namespace Astresang.Launcher.Lancement
{
    /// <summary>
    /// « Réparer les fichiers » et « Installer les décors choisis » des Options (lot L01, INV-051, INV-600) : le même
    /// passage signé que les mises à jour, sur le dossier du jeu trouvé (ou celui de l'installation s'il est vide),
    /// puis les repères des packs et le chargeur de mods.
    /// </summary>
    public sealed class EntretienDuJeu
    {
        private readonly Func<ServiceDistribution?> _service;
        private readonly Func<string> _cheminDuJeu;
        private readonly Func<(bool Hd, bool K4)> _packs;
        private readonly string _dossierLanceur;

        public EntretienDuJeu(Func<ServiceDistribution?> service, Func<string> cheminDuJeu, Func<(bool Hd, bool K4)> packs, string dossierLanceur)
        {
            _service = service;
            _cheminDuJeu = cheminDuJeu;
            _packs = packs;
            _dossierLanceur = dossierLanceur;
        }

        /// <summary>Relit chaque octet et remet ce qui a changé (packs choisis compris).</summary>
        public Task<ResultatDistribution> ReparerAsync(IProgress<ProgresDistribution>? progres, CancellationToken annuler)
            => Faire(reparer: true, seulementPacks: false, progres, annuler);

        /// <summary>Pose les packs HD ou 4K choisis.</summary>
        public Task<ResultatDistribution> InstallerDecorsAsync(IProgress<ProgresDistribution>? progres, CancellationToken annuler)
            => Faire(reparer: false, seulementPacks: true, progres, annuler);

        private async Task<ResultatDistribution> Faire(bool reparer, bool seulementPacks, IProgress<ProgresDistribution>? progres, CancellationToken annuler)
        {
            ServiceDistribution service = _service() ?? throw new DistributionException(MotifsDistribution.NonConfiguree);
            string chemin = _cheminDuJeu();
            string racine = chemin.Length > 0 ? BranchementsLanceur.RacineDe(chemin) : RepereInstallation.JeuACote(_dossierLanceur);
            if (racine.Length == 0) throw new DistributionException(MotifsDistribution.JeuIntrouvable);

            var r = service.Reglages;
            var (hd, k4) = _packs();
            var paquets = new List<string>();
            if (!seulementPacks) paquets.AddRange(r.PaquetsDeBase);
            if (hd) paquets.Add(r.PaquetHd);
            if (k4) paquets.Add(r.Paquet4k);
            if (paquets.Count == 0) throw new DistributionException(MotifsDistribution.AucunPack);

            ResultatDistribution res = await service.AppliquerAsync(racine, paquets, reparer, progres, annuler).ConfigureAwait(false);
            if (res.Absents.Count == paquets.Count) throw new DistributionException(MotifsDistribution.PaquetAbsent, string.Join(",", res.Absents));
            Packs.PaquetsTextures.PoserReperes(racine, r, res.Listes);
            if (!seulementPacks && Directory.Exists(racine)) ChargeurMods.Preparer(racine, ReglagesInstallation.Charger(_dossierLanceur));
            return res;
        }
    }
}
