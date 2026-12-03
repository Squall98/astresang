using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Manifeste;

namespace Astresang.Launcher.Distribution
{
    /// <summary>Ce que fait une mise à jour en ce moment (l'écran met sa phrase sur la phase).</summary>
    public enum PhaseDistribution { Liste, Verification, Telechargement, Nettoyage, Fini }

    public readonly record struct ProgresDistribution(PhaseDistribution Phase, long Fait, long Total)
    {
        public double Fraction => Total <= 0 ? 0 : Math.Clamp(Fait / (double)Total, 0, 1);
    }

    /// <summary>Le compte rendu d'une mise à jour appliquée.</summary>
    public sealed record ResultatDistribution(
        long Serie, IReadOnlyDictionary<string, string> Versions, int Telecharges, int Copies, int Gardes, int Supprimes,
        long Octets, IReadOnlyList<string> Absents)
    {
        /// <summary>Les listes appliquées (repères des packs HD et 4K).</summary>
        public IReadOnlyDictionary<string, ListeFichiers> Listes { get; init; } = new Dictionary<string, ListeFichiers>();

        public bool RienAFaire => Telecharges == 0 && Copies == 0 && Supprimes == 0;
    }

    /// <summary>
    /// Les mises à jour signées du launcher (étape DL-08, cahier 11.5) : lire et vérifier la liste signée, faire le plan,
    /// vérifier la place et que le jeu est fermé, télécharger (4 à la fois, avec reprise), effacer seulement ce qui est
    /// listé comme retiré, puis noter l'état. « Réparer » est la même chose en relisant chaque octet [S8.15, B4].
    /// Rien ne s'installe sans clé de confiance ni adresse (<see cref="SiConfiguree"/> rend alors null).
    /// </summary>
    public sealed class ServiceDistribution
    {
        private static readonly Lazy<HttpClient> HttpPartage = new(() => Astresang.Launcher.Reseau.SortiesDuLanceur.Client(Timeout.InfiniteTimeSpan, new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            AllowAutoRedirect = false,
        }));

        private readonly ReglagesDistribution _r;
        private readonly Trousseau _trousseau;
        internal Trousseau Trousseau => _trousseau;
        private readonly HttpClient _http;
        private readonly IReadOnlyList<string> _adresses;

        public ServiceDistribution(ReglagesDistribution r, Trousseau trousseau, IReadOnlyList<string> adresses, HttpClient? http = null, string? dossierEtat = null)
        {
            _r = r;
            _trousseau = trousseau;
            _adresses = adresses;
            _http = http ?? HttpPartage.Value;
            if (http == null && !_http.DefaultRequestHeaders.UserAgent.Any()) _http.DefaultRequestHeaders.UserAgent.ParseAdd(r.AgentHttp);
            DossierEtat = Path.GetFullPath(dossierEtat ?? r.DossierEtat);
            DossierEtatExplicite = dossierEtat;
        }

        /// <summary>Le service si les clés et une adresse sont là ; sinon null (la mise à jour ne se fait pas, le jeu se lance quand même).</summary>
        public static ServiceDistribution? SiConfiguree(string? dossier = null, HttpClient? http = null)
        {
            var r = ReglagesDistribution.Charger(dossier);
            Trousseau? t = ReglagesDistribution.ChargerTrousseau(dossier);
            if (t == null || r.Adresses.Count == 0) return null;
            return new ServiceDistribution(r, t, r.Adresses, http) { JeuOuvert = racine => ExeOuvertDepuis(racine, r.ExeDuJeu) };
        }

        public ReglagesDistribution Reglages => _r;
        public string DossierEtat { get; }
        internal string? DossierEtatExplicite { get; }

        public Func<DateTimeOffset> Horloge { get; init; } = () => DateTimeOffset.UtcNow;
        public Func<string, long?> Libre { get; init; } = PlaceDisque.Libre;

        /// <summary>Vrai si un jeu lancé depuis ce dossier tourne (remplaçable pour les tests).</summary>
        public Func<string, bool> JeuOuvert { get; init; } = racine => false;

        /// <summary>DL-08b : chaque essai de téléchargement raté (fichier, cause), pour le journal du launcher.</summary>
        public Action<EchecFichier>? SurEchec { get; set; }

        public string CheminAntiRejeu => Path.Combine(DossierEtat, "etat-accepte.json");

        private sealed record PublicationAcceptee(long Serie, DateTimeOffset FabriqueLe, byte[]? Octets, byte[]? Signature)
        {
            public EtatAccepte Etat() => new(Serie, FabriqueLe);
        }

        private static PublicationAcceptee? LirePublication(string chemin)
        {
            try
            {
                using var flux = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                return JsonSerializer.Deserialize<PublicationAcceptee>(flux, Json.Options)
                    ?? throw new ManifesteException(Motifs.Format, chemin);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
            catch (JsonException e) { throw new ManifesteException(Motifs.Format, e.Message); }
        }

        private PublicationAcceptee? LirePublication() => LirePublication(CheminAntiRejeu);

        internal static void VerifierCatalogueAccepte(string dossierEtat, ListePaquets catalogue, ReadOnlySpan<byte> octets,
            DateTimeOffset maintenant, TimeSpan toleranceFutur)
        {
            var accepte = LirePublication(Path.Combine(dossierEtat, "etat-accepte.json"));
            if (accepte == null) throw new ManifesteException(Motifs.Rejeu, "Catalogue accepté absent.");
            string? refus = AntiRejeu.Controler(catalogue, accepte.Etat(), maintenant, toleranceFutur);
            if (refus != null || catalogue.Serie != accepte.Serie || accepte.Octets == null
                || !octets.SequenceEqual(accepte.Octets))
                throw new ManifesteException(refus ?? Motifs.Rejeu, "Catalogue du lanceur différent du catalogue accepté.");
        }

        /// <summary>Le dernier catalogue accepté dans ce dossier d'état (série, date).</summary>
        public EtatAccepte? DernierAccepte => LirePublication()?.Etat();

        private string CheminDerniereListe => Path.Combine(DossierEtat, "paquets-accepte.json");

        /// <summary>La dernière liste acceptée, vérifiée à nouveau, y compris hors ligne.</summary>
        public ListePaquets? DerniereListe()
        {
            try
            {
                var publication = LirePublication();
                var lecteur = new LecteurManifeste(_trousseau, new OptionsManifeste { ToleranceFutur = _r.ToleranceFutur });
                if (publication is { Octets: { } octets, Signature: { } signature })
                    return lecteur.LirePaquets(octets, signature, publication.Etat(), Horloge());

                // Avant la publication atomique du cache, l'état et les deux fichiers étaient distincts.
                if (!File.Exists(CheminDerniereListe)) return null;
                return lecteur.LirePaquets(File.ReadAllBytes(CheminDerniereListe),
                    File.ReadAllBytes(CheminDerniereListe + Depot.ExtensionSignature), publication?.Etat(), Horloge());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManifesteException) { return null; }
        }

        private void GarderLaListe(Catalogue c, LecteurManifeste lecteur, CancellationToken cancel)
        {
            var cle = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                Path.TrimEndingDirectorySeparator(DossierEtat).ToUpperInvariant())));
            using var verrou = new Mutex(false, @"Global\Astresang.Catalogue." + cle);
            try { verrou.WaitOne(); }
            catch (AbandonedMutexException) { /* Le processus précédent est mort avant de relâcher le verrou. */ }
            try
            {
                cancel.ThrowIfCancellationRequested();
                var valide = lecteur.LirePaquets(c.Octets, c.Signature, DernierAccepte, Horloge());
                Directory.CreateDirectory(DossierEtat);
                var publication = new PublicationAcceptee(valide.Serie, valide.FabriqueLe, c.Octets, c.Signature);
                string temporaire = CheminAntiRejeu + ".tmp";
                using (var flux = new FileStream(temporaire, FileMode.Create, FileAccess.Write))
                {
                    JsonSerializer.Serialize(flux, publication, Json.Options);
                    flux.Flush(flushToDisk: true);
                }
                File.Move(temporaire, CheminAntiRejeu, overwrite: true);
            }
            finally { verrou.ReleaseMutex(); }
        }

        public SourceDepot NouvelleSource() => new(_adresses, _http, _r.AdressesInterdites);

        public async Task<Catalogue> LireCatalogueAsync(SourceDepot source, IEnumerable<string> paquets, CancellationToken cancel)
        {
            var lecteur = new LecteurManifeste(_trousseau, new OptionsManifeste { ToleranceFutur = _r.ToleranceFutur });
            var c = await Catalogue.LireAsync(source, lecteur, DernierAccepte, paquets, Horloge(), _r.DelaiListe, _r.EssaisSignature, cancel)
                .ConfigureAwait(false);
            try { GarderLaListe(c, lecteur, cancel); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new DistributionException(MotifsDistribution.Disque, e.Message, e);
            }
            return c;
        }

        /// <summary>Lit la liste et fait le plan, sans rien écrire dans <paramref name="racine"/>.</summary>
        public async Task<(Catalogue Catalogue, PlanInstallation Plan)> VerifierAsync(
            string racine, IEnumerable<string> paquets, bool reparer, IProgress<ProgresDistribution>? progres, CancellationToken cancel)
        {
            var source = NouvelleSource();
            progres?.Report(new ProgresDistribution(PhaseDistribution.Liste, 0, 0));
            var c = await LireCatalogueAsync(source, paquets, cancel).ConfigureAwait(false);
            var etat = EtatInstallation.Charger(DossierEtat, racine);
            var plan = await Task.Run(() => Faire(racine, c, etat, reparer, progres), cancel).ConfigureAwait(false);
            return (c, plan);
        }

        /// <summary>Met <paramref name="racine"/> à la version publiée des <paramref name="paquets"/>.</summary>
        public async Task<ResultatDistribution> AppliquerAsync(
            string racine, IEnumerable<string> paquets, bool reparer, IProgress<ProgresDistribution>? progres, CancellationToken cancel)
        {
            var source = NouvelleSource();
            progres?.Report(new ProgresDistribution(PhaseDistribution.Liste, 0, 0));
            var c = await LireCatalogueAsync(source, paquets, cancel).ConfigureAwait(false);
            return await AppliquerCatalogueAsync(source, racine, c, reparer, progres, cancel).ConfigureAwait(false);
        }

        public Task<ResultatDistribution> ReparerAsync(string racine, IEnumerable<string> paquets, IProgress<ProgresDistribution>? progres, CancellationToken cancel)
            => AppliquerAsync(racine, paquets, reparer: true, progres, cancel);

        internal async Task<ResultatDistribution> AppliquerCatalogueAsync(
            SourceDepot source, string racine, Catalogue c, bool reparer, IProgress<ProgresDistribution>? progres, CancellationToken cancel)
        {
            Directory.CreateDirectory(racine);
            var etat = EtatInstallation.Charger(DossierEtat, racine);
            etat.Racine = racine;

            // Retour arrière (S8.17, DL-15) : une version retirée de ce PC par un retour arrière ne se réinstalle pas
            // d'elle-même (le paquet garde la version posée) ; une version plus récente, oui.
            var gardes = new VersionsGardees(DossierEtat, _r) { Horloge = Horloge };
            var tenus = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (nom, liste) in c.Listes)
                if (etat.Paquets.TryGetValue(nom, out string? pose) && gardes.EstRefusee(racine, nom, liste.Version)) tenus[nom] = pose;
            if (tenus.Count > 0)
                c = new Catalogue { Paquets = c.Paquets, Listes = c.Listes.Where(l => !tenus.ContainsKey(l.Key)).ToDictionary(l => l.Key, l => l.Value), Absents = c.Absents };

            PlanInstallation plan = await Task.Run(() => Faire(racine, c, etat, reparer, progres), cancel).ConfigureAwait(false);

            int copies = 0;
            if (plan.ATelecharger.Count > 0 || plan.ASupprimer.Count > 0)
            {
                if (JeuOuvert(racine)) throw new DistributionException(MotifsDistribution.JeuOuvert, racine);

                // La version actuelle des paquets gardés (le mod) part à côté avant d'être remplacée (S8.17, DL-15).
                foreach (var (nom, liste) in c.Listes)
                    if (gardes.EstGarde(nom) && etat.Paquets.TryGetValue(nom, out string? avant) && avant != liste.Version)
                        gardes.Garder(racine, nom, avant, liste);

                // Un fichier dont la même empreinte est déjà gardée ici se copie sur place (clone ReFS).
                var locales = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (EntreeFichier g in plan.Gardes) locales.TryAdd(g.Empreinte, CheminSur.Resoudre(racine, g.Chemin));
                copies = plan.ATelecharger.Count(f => locales.ContainsKey(f.Empreinte));

                long besoin = PlaceDisque.Besoin(racine, plan.ATelecharger, locales.Keys.ToHashSet(), PlaceDisque.ClonesPossibles(racine));
                PlaceDisque.Exiger(racine, besoin, _r.MargeOctets, Libre);

                long total = plan.OctetsATelecharger, fait = 0;
                var t = new Telechargeur(source)
                {
                    Paralleles = _r.Paralleles,
                    Tentatives = _r.Tentatives,
                    AttenteEntreEssais = _r.AttenteEntreEssais,
                    DelaiSilence = _r.DelaiSilence,
                    AttenteMax = _r.AttenteMax,
                    Reprises = _r.Reprises,
                    AttenteReprise = _r.AttenteReprise,
                    ArretApresEchecs = _r.ArretApresEchecs,
                    SurEchec = SurEchec,
                };
                progres?.Report(new ProgresDistribution(PhaseDistribution.Telechargement, 0, total));
                try
                {
                    await t.TelechargerAsync(racine, plan.ATelecharger, locales,
                        n => progres?.Report(new ProgresDistribution(PhaseDistribution.Telechargement, Interlocked.Add(ref fait, n), total)),
                        cancel).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException e) { throw new DistributionException(MotifsDistribution.Disque, e.Message, e); }

                progres?.Report(new ProgresDistribution(PhaseDistribution.Nettoyage, 0, plan.ASupprimer.Count));
                foreach (string s in plan.ASupprimer)
                {
                    try { File.Delete(s); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        throw new DistributionException(MotifsDistribution.Disque, s, e);
                    }
                }
            }

            // Le plan a déjà vérifié et noté les fichiers gardés : seuls ceux qui viennent d'être posés restent à noter. Un
            // fichier changé entre-temps garde sa vieille note : le contrôle suivant le verra.
            foreach (EntreeFichier f in plan.ATelecharger)
                etat.Noter(CheminSur.Cle(f.Chemin), CheminSur.Resoudre(racine, f.Chemin), f.Empreinte);

            foreach (var (nom, liste) in c.Listes)
            {
                foreach (string s in liste.Supprimes) etat.Fichiers.Remove(CheminSur.Cle(s));
                etat.Paquets[nom] = liste.Version;
            }
            etat.Serie = c.Paquets.Serie;
            etat.Sauver(DossierEtat);
            progres?.Report(new ProgresDistribution(PhaseDistribution.Fini, 1, 1));

            var versions = c.Listes.ToDictionary(k => k.Key, v => v.Value.Version);
            foreach (var (nom, pose) in tenus) versions[nom] = pose;
            return new ResultatDistribution(c.Paquets.Serie, versions,
                plan.ATelecharger.Count - copies, copies, plan.Gardes.Count, plan.ASupprimer.Count, plan.OctetsATelecharger, c.Absents) { Listes = c.Listes };
        }

        private static PlanInstallation Faire(string racine, Catalogue c, EtatInstallation etat, bool reparer, IProgress<ProgresDistribution>? progres)
        {
            long total = c.Listes.Values.SelectMany(l => l.Fichiers).Sum(f => f.Taille), lu = 0;
            progres?.Report(new ProgresDistribution(PhaseDistribution.Verification, 0, total));
            return Planificateur.Planifier(racine, c.Listes.Values, etat, reparer,
                n => progres?.Report(new ProgresDistribution(PhaseDistribution.Verification, lu += n, total)));
        }

        /// <summary>Vrai si un <c>exe</c> lancé depuis <paramref name="racine"/> tourne (le jeu ouvert empêche d'écrire).</summary>
        public static bool ExeOuvertDepuis(string racine, string exe)
        {
            string voulu = Path.GetFullPath(Path.Combine(racine, exe));
            foreach (Process p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                using (p)
                {
                    try
                    {
                        if (p.MainModule?.FileName is string f && string.Equals(Path.GetFullPath(f), voulu, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
            return false;
        }
    }
}
