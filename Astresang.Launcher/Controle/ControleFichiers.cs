using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Manifeste;
using Astresang.Launcher.Distribution;

namespace Astresang.Launcher.Controle
{
    /// <summary>
    /// Ce que doivent être les fichiers du jeu : les listes signées de DL-08 (chemin, taille, empreinte) et ce que le
    /// launcher a déjà vérifié sur ce PC (<see cref="EtatInstallation"/>, le même que les mises à jour). Remplaçable dans
    /// les tests.
    /// </summary>
    public interface IReferenceJeu
    {
        /// <summary>Les listes des paquets du jeu ; null s'il n'y en a pas (clés absentes, dépôt muet, liste refusée).</summary>
        Task<IReadOnlyList<ListeFichiers>?> ListesAsync(CancellationToken annuler);

        EtatInstallation Etat(string racine);

        void Sauver(EtatInstallation etat);

        /// <summary>Vrai si un jeu lancé depuis ce dossier tourne déjà (on ne répare pas sous ses pieds).</summary>
        bool JeuOuvert(string racine);

        /// <summary>Remet ces fichiers à leur version publiée (téléchargés de la liste signée).</summary>
        Task ReparerAsync(string racine, IReadOnlyList<EntreeFichier> fichiers, CancellationToken annuler);
    }

    /// <summary>
    /// La référence tirée des mises à jour signées (DL-08) : rien n'est vérifié tant que les clés et le dépôt ne sont pas
    /// posés (<see cref="ServiceDistribution.SiConfiguree"/> rend null, comme pour les mises à jour).
    /// </summary>
    public sealed class ReferenceSignee : IReferenceJeu
    {
        private readonly ServiceDistribution _s;
        private readonly IReadOnlyList<string> _paquets;
        private SourceDepot? _source;

        public ReferenceSignee(ServiceDistribution service, IEnumerable<string> paquets)
        {
            _s = service;
            _paquets = paquets.ToList();
        }

        /// <summary>La référence des paquets de base (et HD/4K s'ils sont choisis), ou null sans clé ni dépôt.</summary>
        public static ReferenceSignee? SiConfiguree(bool hd, bool k4, string? dossier = null)
        {
            var s = ServiceDistribution.SiConfiguree(dossier);
            if (s == null) return null;
            var p = s.Reglages.PaquetsDeBase.ToList();
            if (hd) p.Add(s.Reglages.PaquetHd);
            if (k4) p.Add(s.Reglages.Paquet4k);
            return new ReferenceSignee(s, p);
        }

        public async Task<IReadOnlyList<ListeFichiers>?> ListesAsync(CancellationToken annuler)
        {
            try
            {
                _source = _s.NouvelleSource();
                var c = await _s.LireCatalogueAsync(_source, _paquets, annuler).ConfigureAwait(false);
                return c.Listes.Values.ToList();
            }
            catch (Exception ex) when (ex is DistributionException or ManifesteException or IOException or System.Net.Http.HttpRequestException)
            {
                Console.WriteLine($"[Launcher] Contrôle : liste signée illisible, fichiers non vérifiés : {ex.Message}");
                return null;
            }
        }

        public EtatInstallation Etat(string racine)
        {
            var e = EtatInstallation.Charger(_s.DossierEtat, racine);
            e.Racine = racine;
            return e;
        }

        public void Sauver(EtatInstallation etat) => etat.Sauver(_s.DossierEtat);

        public bool JeuOuvert(string racine) => _s.JeuOuvert(racine);

        public Task ReparerAsync(string racine, IReadOnlyList<EntreeFichier> fichiers, CancellationToken annuler)
        {
            var r = _s.Reglages;
            var t = new Telechargeur(_source ?? _s.NouvelleSource())
            {
                Paralleles = r.Paralleles, Tentatives = r.Tentatives, AttenteEntreEssais = r.AttenteEntreEssais, DelaiSilence = r.DelaiSilence,
            };
            return t.TelechargerAsync(racine, fichiers, new Dictionary<string, string>(), null, annuler);
        }
    }

    /// <summary>Ce que le contrôle rapide a trouvé dans les fichiers listés.</summary>
    public sealed record ConstatFichiers(
        IReadOnlyList<(EntreeFichier Entree, string Lue)> Modifies,
        IReadOnlyList<EntreeFichier> Manquants,
        int Regardes, int Relus)
    {
        /// <summary>L'état connu a bougé (fichier touché mais identique, heure de changement apprise) : à sauver.</summary>
        public bool ANoter { get; init; }

        public static readonly ConstatFichiers Rien = new(Array.Empty<(EntreeFichier, string)>(), Array.Empty<EntreeFichier>(), 0, 0);
    }

    /// <summary>
    /// Le contrôle rapide des fichiers du jeu au lancement [B4, S8.13] : un fichier que le launcher avait vérifié bon pour
    /// <b>la même</b> version de la liste et qui a changé depuis (taille ou date, puis empreinte) est un fichier modifié. Un
    /// fichier jamais vérifié ou dont la liste a changé de version relève des mises à jour (DL-08), pas d'un signal : pas
    /// de fausse alerte après une mise à jour. « Réparer » relit tout.
    /// <para>Lot L01 (INV-154) : la taille et la date ne suffisent pas, elles se remettent à la main. Un fichier est relu si
    /// son heure de changement (tenue par le système de fichiers) a bougé, et les fichiers qui portent du code ou les
    /// données du jeu (<see cref="ReglagesControle.RelireToujours"/>) le sont à chaque lancement.</para>
    /// </summary>
    public static class ControleFichiers
    {
        public static ConstatFichiers Constater(string racine, IEnumerable<ListeFichiers> listes, EtatInstallation etat,
                                                Func<string, bool>? relireToujours = null, int fils = 1)
        {
            var aRegarder = new List<(EntreeFichier Entree, string Cle, EtatInstallation.FichierConnu Connu)>();
            foreach (var liste in listes)
                foreach (var f in liste.Fichiers)
                {
                    string cle = CheminSur.Cle(f.Chemin);
                    if (etat.Fichiers.TryGetValue(cle, out var connu) && string.Equals(connu.Empreinte, f.Empreinte, StringComparison.Ordinal))
                        aRegarder.Add((f, cle, connu));
                }

            // Lecture en parallèle (l'état n'y est pas touché), notes ensuite, dans l'ordre des listes.
            var vus = new Vu[aRegarder.Count];
            Parallel.For(0, aRegarder.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, fils) },
                i => vus[i] = Regarder(racine, aRegarder[i].Entree, aRegarder[i].Connu, relireToujours));

            var modifies = new List<(EntreeFichier, string)>();
            var manquants = new List<EntreeFichier>();
            int relus = 0;
            bool aNoter = false;
            for (int i = 0; i < vus.Length; i++)
            {
                var (f, cle, _) = aRegarder[i];
                Vu v = vus[i];
                if (v.Manquant) manquants.Add(f);
                if (v.Lue != null)
                {
                    relus++;
                    if (v.Lue != f.Empreinte) { modifies.Add((f, v.Lue)); continue; }
                    if (v.NouvelleNote != null)
                    {
                        etat.Fichiers[cle] = v.NouvelleNote;
                        aNoter = true;
                    }
                }
            }
            return new ConstatFichiers(modifies, manquants, aRegarder.Count, relus) { ANoter = aNoter };
        }

        private readonly record struct Vu(bool Manquant, string? Lue, EtatInstallation.FichierConnu? NouvelleNote);

        private static Vu Regarder(string racine, EntreeFichier f, EtatInstallation.FichierConnu connu, Func<string, bool>? relireToujours)
        {
            string chemin;
            try { chemin = CheminSur.Resoudre(racine, f.Chemin); }
            catch (ManifesteException) { return default; }
            var info = new FileInfo(chemin);
            if (!info.Exists) return new Vu(true, null, null);

            var observe = EtatInstallation.FichierConnu.Observer(info, f.Empreinte);
            bool bouge = !EtatInstallation.Inchange(connu, observe);
            if (!bouge && relireToujours?.Invoke(f.Chemin) != true) return default;

            bool noter = connu.Changement != observe.Changement || connu.Taille != observe.Taille || connu.Date != observe.Date;
            try { return new Vu(false, Empreinte.DeFichier(chemin), noter ? observe : null); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
        }

        /// <summary>Après une réparation : note les fichiers remis à leur empreinte publiée.</summary>
        public static int NoterRepares(string racine, IEnumerable<EntreeFichier> fichiers, EtatInstallation etat)
        {
            int bons = 0;
            foreach (var f in fichiers)
            {
                string chemin = CheminSur.Resoudre(racine, f.Chemin);
                if (!File.Exists(chemin)) continue;
                string lue = Empreinte.DeFichier(chemin);
                if (lue != f.Empreinte) continue;
                etat.Noter(CheminSur.Cle(f.Chemin), chemin, lue);
                bons++;
            }
            return bons;
        }
    }
}
