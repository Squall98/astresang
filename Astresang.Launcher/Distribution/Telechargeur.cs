using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Manifeste;

namespace Astresang.Launcher.Distribution
{
    /// <summary>
    /// La place libre, vérifiée avant d'écrire [11.5] : ce qui reste à télécharger (moins ce qui est déjà dans les
    /// <c>.part</c>) plus la marge. Les copies locales (un fichier dont la même empreinte est déjà sur le disque) ne
    /// coûtent rien sur ReFS : Windows clone les blocs (<c>CopyFile</c>) ; ailleurs elles comptent en entier.
    /// </summary>
    public static class PlaceDisque
    {
        public const string SuffixePartiel = ".part";

        /// <summary>Octets libres pour l'utilisateur sur le volume qui porte <paramref name="dossier"/> (point de montage compris).</summary>
        public static long? Libre(string dossier)
        {
            string? d = PremierExistant(dossier);
            if (d == null) return null;
            if (OperatingSystem.IsWindows() && GetDiskFreeSpaceExW(d.EndsWith('\\') ? d : d + "\\", out ulong libre, out _, out _))
                return (long)libre;
            try { return new DriveInfo(Path.GetPathRoot(d)!).AvailableFreeSpace; }
            catch (Exception e) when (e is ArgumentException or IOException) { return null; }
        }

        /// <summary>Vrai si le volume clone les blocs à la copie (ReFS) : une copie locale ne prend pas de place.</summary>
        public static bool ClonesPossibles(string dossier)
        {
            string? d = PremierExistant(dossier);
            if (d == null || !OperatingSystem.IsWindows()) return false;
            var nom = new char[64];
            bool ok = GetVolumeInformationW(VolumeDe(d), null, 0, out _, out _, out _, nom, nom.Length);
            return ok && new string(nom).TrimEnd('\0').Equals("ReFS", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Ce qu'il faut de place : à télécharger moins le déjà reçu, plus les copies si le volume ne clone pas.</summary>
        public static long Besoin(string racine, IEnumerable<EntreeFichier> aTelecharger, ISet<string> copiables, bool clones)
        {
            long besoin = 0;
            foreach (EntreeFichier f in aTelecharger)
            {
                if (copiables.Contains(f.Empreinte)) { if (!clones) besoin += f.Taille; continue; }
                string part = CheminSur.Resoudre(racine, f.Chemin) + SuffixePartiel;
                long deja = File.Exists(part) ? Math.Min(new FileInfo(part).Length, f.Taille) : 0;
                besoin += f.Taille - deja;
            }
            return besoin;
        }

        public static void Exiger(string racine, long besoin, long marge, Func<string, long?>? libre = null)
        {
            if (besoin <= 0) return;
            long? l = (libre ?? Libre)(racine);
            if (l is long octets && octets < besoin + marge)
                throw new DistributionException(MotifsDistribution.Place, racine) { Besoin = besoin + marge, Libre = octets };
        }

        private static string? PremierExistant(string dossier)
        {
            string? d = Path.GetFullPath(dossier);
            while (d != null && !Directory.Exists(d)) d = Path.GetDirectoryName(d);
            return d;
        }

        private static string VolumeDe(string d)
        {
            var tampon = new char[1024];
            return GetVolumePathNameW(d, tampon, tampon.Length) ? new string(tampon).TrimEnd('\0') : Path.GetPathRoot(d)!;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetDiskFreeSpaceExW(string dossier, out ulong libreAppelant, out ulong total, out ulong libreTotal);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetVolumePathNameW(string fichier, char[] volume, int taille);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetVolumeInformationW(string racine, char[]? nom, int tailleNom, out uint serie,
            out uint longueurMax, out uint options, char[] systeme, int tailleSysteme);
    }

    /// <summary>
    /// Les téléchargements [11.5] : 4 fichiers à la fois, chacun dans <c>&lt;fichier&gt;.part</c>, <b>repris</b> là où il
    /// s'était arrêté (requête <c>Range</c>), empreinte calculée pendant la réception, puis renommé d'un coup sur son vrai
    /// nom (jamais un fichier à moitié écrit à sa place). Un objet dont l'empreinte ne colle pas est jeté et redemandé.
    /// Un fichier dont la même empreinte est déjà sur le disque est copié sur place (clone ReFS) au lieu d'être téléchargé.
    /// </summary>
    public sealed class Telechargeur
    {
        private readonly SourceDepot _source;

        public Telechargeur(SourceDepot source) => _source = source;

        public int Paralleles { get; init; } = 4;
        public int Tentatives { get; init; } = 4;
        public TimeSpan AttenteEntreEssais { get; init; } = TimeSpan.FromSeconds(2);
        public TimeSpan DelaiSilence { get; init; } = TimeSpan.FromSeconds(60);

        /// <summary>
        /// DL-08b : l'attente entre deux essais d'un fichier double à chaque fois (2, 4, 8 s…), sans dépasser ceci. Avant,
        /// 4 essais à 2 s d'écart tenaient en 6 s : une panne d'une minute du dépôt suffisait à perdre une série de fichiers.
        /// </summary>
        public TimeSpan AttenteMax { get; init; } = TimeSpan.FromSeconds(30);

        /// <summary>DL-08b : après la passe, les fichiers ratés sont repris ensemble, encore ce nombre de fois.</summary>
        public int Reprises { get; init; } = 2;

        /// <summary>DL-08b : l'attente avant chaque reprise (le dépôt a le temps de revenir).</summary>
        public TimeSpan AttenteReprise { get; init; } = TimeSpan.FromSeconds(15);

        /// <summary>
        /// DL-08b : après ce nombre de fichiers ratés d'affilée (tous leurs essais), le dépôt est jugé en panne : le reste de
        /// la passe n'est pas essayé (il le sera à la reprise). Sans ça, un dépôt mort faisait attendre chaque fichier
        /// (23 000 fichiers × leurs essais : des heures) avant de dire « panne ». 0 : jamais.
        /// </summary>
        public int ArretApresEchecs { get; init; } = 12;

        /// <summary>DL-08b : chaque essai raté (fichier, cause, essai, passe), pour le journal du launcher.</summary>
        public Action<EchecFichier>? SurEchec { get; init; }

        /// <summary>Le plus grand nombre de téléchargements vus en même temps (pour les tests).</summary>
        public int MaxSimultanes => _max;

        private int _enCours;
        private int _max;

        /// <summary>
        /// Télécharge tout. Un fichier qui rate tous ses essais n'arrête plus le reste : il est repris à la fin
        /// (<see cref="Reprises"/>) ; s'il manque encore, <see cref="DistributionException"/> donne le premier et la liste
        /// complète (<see cref="DistributionException.Echecs"/>), chacun avec sa cause.
        /// </summary>
        public async Task TelechargerAsync(
            string racine, IReadOnlyList<EntreeFichier> fichiers, IReadOnlyDictionary<string, string> copiesLocales,
            Action<long>? recu, CancellationToken cancel)
        {
            IReadOnlyList<EntreeFichier> aFaire = fichiers;
            var derniers = new Dictionary<EntreeFichier, (EchecFichier Echec, Exception Erreur)>();
            for (int passe = 1; aFaire.Count > 0; passe++)
            {
                var rates = new System.Collections.Concurrent.ConcurrentDictionary<EntreeFichier, (EchecFichier, Exception)>();
                using var porte = new SemaphoreSlim(Paralleles);
                int affilee = 0;
                var verrou = new object();
                (EchecFichier Echec, Exception Erreur)? panne = null;
                int passeIci = passe;
                var taches = aFaire.Select(async f =>
                {
                    await porte.WaitAsync(cancel).ConfigureAwait(false);
                    int n = Interlocked.Increment(ref _enCours);
                    InterlockedMax(ref _max, n);
                    try
                    {
                        // Dépôt jugé en panne pour cette passe : pas d'essai, le fichier attend la reprise.
                        (EchecFichier Echec, Exception Erreur)? enPanne;
                        lock (verrou) enPanne = panne;
                        if (enPanne is { } p)
                        {
                            rates[f] = (p.Echec with { Chemin = f.Chemin, Essai = 0, Passe = passeIci, Technique = "non essayé : dépôt en panne" }, p.Erreur);
                            return;
                        }
                        var rate = await UnFichierAsync(racine, f, copiesLocales, recu, passeIci, cancel).ConfigureAwait(false);
                        if (rate is { } r)
                        {
                            rates[f] = r;
                            if (ArretApresEchecs > 0 && Interlocked.Increment(ref affilee) >= ArretApresEchecs) lock (verrou) panne ??= r;
                        }
                        else Interlocked.Exchange(ref affilee, 0);
                    }
                    finally { Interlocked.Decrement(ref _enCours); porte.Release(); }
                }).ToList();
                await Task.WhenAll(taches).ConfigureAwait(false);

                derniers.Clear();
                foreach (var kv in rates) derniers[kv.Key] = kv.Value;
                if (rates.IsEmpty) return;
                if (passe > Reprises) break;
                // Même ordre que la liste : la reprise suit l'ordre de la passe.
                aFaire = aFaire.Where(rates.ContainsKey).ToList();
                if (AttenteReprise > TimeSpan.Zero) await Task.Delay(AttenteReprise, cancel).ConfigureAwait(false);
            }

            var echecs = fichiers.Where(derniers.ContainsKey).Select(f => derniers[f].Echec).ToList();
            var premier = fichiers.First(derniers.ContainsKey);
            var (echec, erreur) = derniers[premier];
            string motif = echec.Cause == CausesTelechargement.Empreinte ? MotifsDistribution.Empreinte : MotifsDistribution.Telechargement;
            throw new DistributionException(motif, premier.Chemin, erreur) { Echecs = echecs };
        }

        /// <summary>Un fichier, avec tous ses essais. Null : il est en place ; sinon le dernier essai raté.</summary>
        private async Task<(EchecFichier, Exception)?> UnFichierAsync(string racine, EntreeFichier f, IReadOnlyDictionary<string, string> copies,
            Action<long>? recu, int passe, CancellationToken cancel)
        {
            string final = CheminSur.Resoudre(racine, f.Chemin);
            string part = final + PlaceDisque.SuffixePartiel;
            Directory.CreateDirectory(Path.GetDirectoryName(final)!);

            if (copies.TryGetValue(f.Empreinte, out string? source) && File.Exists(source)
                && !string.Equals(Path.GetFullPath(source), Path.GetFullPath(final), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(source, part, overwrite: true);
                if (new FileInfo(part).Length == f.Taille && Empreinte.DeFichier(part) == f.Empreinte)
                {
                    File.Move(part, final, overwrite: true);
                    recu?.Invoke(f.Taille);
                    return null;
                }
                Effacer(part);
            }

            (EchecFichier, Exception)? dernier = null;
            for (int essai = 1; essai <= Tentatives; essai++)
            {
                cancel.ThrowIfCancellationRequested();
                long compte = 0;
                try
                {
                    await RecevoirAsync(f, part, n => { compte += n; recu?.Invoke(n); }, cancel).ConfigureAwait(false);
                    File.Move(part, final, overwrite: true);
                    return null;
                }
                catch (DistributionException e) when (e.Motif == MotifsDistribution.Empreinte)
                {
                    dernier = Noter(f, e, essai, passe);
                    Effacer(part);
                    recu?.Invoke(-compte);
                }
                catch (Exception e) when (e is IOException or System.Net.Http.HttpRequestException
                                          || (e is DistributionException d && d.Motif == MotifsDistribution.Injoignable)
                                          || (e is OperationCanceledException && !cancel.IsCancellationRequested))
                {
                    // Coupure ou silence : le .part reste, la tentative suivante reprend où elle en était
                    // (et recompte ce qu'il contient : on retire ici ce qui a été compté).
                    dernier = Noter(f, e, essai, passe);
                    recu?.Invoke(-compte);
                }
                if (essai < Tentatives) await Task.Delay(Attente(essai), cancel).ConfigureAwait(false);
            }
            return dernier;
        }

        private (EchecFichier, Exception) Noter(EntreeFichier f, Exception e, int essai, int passe)
        {
            var echec = new EchecFichier(f.Chemin, CausesTelechargement.De(e), essai, passe, Technique(e), CausesTelechargement.CodeHttp(e));
            try { SurEchec?.Invoke(echec); } catch (Exception) { /* le journal ne doit jamais arrêter un téléchargement */ }
            return (echec, e);
        }

        /// <summary>2, 4, 8… secondes (réglage), plafonné par <see cref="AttenteMax"/>.</summary>
        internal TimeSpan Attente(int essai)
        {
            if (AttenteEntreEssais <= TimeSpan.Zero) return TimeSpan.Zero;
            double s = AttenteEntreEssais.TotalSeconds * Math.Pow(2, Math.Max(0, essai - 1));
            return TimeSpan.FromSeconds(Math.Min(s, Math.Max(AttenteMax.TotalSeconds, AttenteEntreEssais.TotalSeconds)));
        }

        /// <summary>Le message technique (types et codes, toute la chaîne) : pour le journal, jamais pour le joueur.</summary>
        internal static string Technique(Exception e)
        {
            var morceaux = new List<string>();
            for (Exception? x = e; x != null && morceaux.Count < 4; x = x.InnerException)
                morceaux.Add(x is System.Net.Sockets.SocketException so ? $"{x.GetType().Name}({so.SocketErrorCode})"
                           : x is System.Net.Http.HttpRequestException { StatusCode: { } c } ? $"{x.GetType().Name}({(int)c})"
                           : x is IOException ? $"{x.GetType().Name}(0x{x.HResult:X8}) {x.Message}"
                           : $"{x.GetType().Name} {x.Message}");
            return string.Join(" <- ", morceaux);
        }

        private async Task RecevoirAsync(EntreeFichier f, string part, Action<long> recu, CancellationToken cancel)
        {
            long debut = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (debut > f.Taille) { Effacer(part); debut = 0; }

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            if (debut == f.Taille)
            {
                Hacher(sha, part);
                Finir(f, part, sha);
                return;
            }

            using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            silence.CancelAfter(DelaiSilence);
            var (reponse, reprise) = await _source.OuvrirAsync(Depot.CheminObjet(f.Empreinte), debut, silence.Token).ConfigureAwait(false);
            using (reponse)
            {
                if (!reprise) debut = 0;
                if (debut > 0) { Hacher(sha, part); recu(debut); }

                using var sortie = new FileStream(part, debut > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                using Stream entree = await reponse.Content.ReadAsStreamAsync(silence.Token).ConfigureAwait(false);
                byte[] tampon = ArrayPool<byte>.Shared.Rent(1 << 16);
                try
                {
                    long ecrit = debut;
                    while (true)
                    {
                        silence.CancelAfter(DelaiSilence);
                        int n = await entree.ReadAsync(tampon.AsMemory(), silence.Token).ConfigureAwait(false);
                        if (n == 0) break;
                        if (ecrit + n > f.Taille) throw new DistributionException(MotifsDistribution.Empreinte, f.Chemin);
                        await sortie.WriteAsync(tampon.AsMemory(0, n), silence.Token).ConfigureAwait(false);
                        sha.AppendData(tampon, 0, n);
                        ecrit += n;
                        recu(n);
                    }
                    await sortie.FlushAsync(cancel).ConfigureAwait(false);
                    if (ecrit < f.Taille) throw new FichierIncompletException(f.Chemin);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(tampon);
                }
            }
            Finir(f, part, sha);
        }

        private static void Finir(EntreeFichier f, string part, IncrementalHash sha)
        {
            if (Convert.ToHexStringLower(sha.GetHashAndReset()) != f.Empreinte)
                throw new DistributionException(MotifsDistribution.Empreinte, f.Chemin);
        }

        private static void Hacher(IncrementalHash sha, string chemin)
        {
            using var flux = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            byte[] tampon = ArrayPool<byte>.Shared.Rent(1 << 20);
            try
            {
                int n;
                while ((n = flux.Read(tampon, 0, tampon.Length)) > 0) sha.AppendData(tampon, 0, n);
            }
            finally { ArrayPool<byte>.Shared.Return(tampon); }
        }

        private static void Effacer(string chemin)
        {
            try { File.Delete(chemin); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        private static void InterlockedMax(ref int cible, int valeur)
        {
            int vu;
            while ((vu = Volatile.Read(ref cible)) < valeur && Interlocked.CompareExchange(ref cible, valeur, vu) != vu) { }
        }
    }
}
