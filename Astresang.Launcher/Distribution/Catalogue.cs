using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Manifeste;

namespace Astresang.Launcher.Distribution
{
    /// <summary>
    /// Ce qu'une lecture du dépôt a accepté : <c>paquets.json</c> (signature, anti-rejeu) et les listes des paquets
    /// demandés (empreinte annoncée par la liste signée, chemins sûrs). Rien n'est écrit avant que tout soit vérifié.
    /// </summary>
    public sealed class Catalogue
    {
        public required ListePaquets Paquets { get; init; }
        public required IReadOnlyDictionary<string, ListeFichiers> Listes { get; init; }

        /// <summary>Les paquets demandés que la liste ne publie pas (ex. 4K pas encore publié).</summary>
        public required IReadOnlyList<string> Absents { get; init; }

        /// <summary>Les octets signés de <c>paquets.json</c> et leur signature (gardés pour les relire sans réseau).</summary>
        public byte[] Octets { get; init; } = Array.Empty<byte>();
        public byte[] Signature { get; init; } = Array.Empty<byte>();
        internal Dictionary<string, byte[]> ListesBrutes { get; } = new(StringComparer.Ordinal);

        public static async Task<Catalogue> LireAsync(
            SourceDepot source, LecteurManifeste lecteur, EtatAccepte? dernier, IEnumerable<string> voulus,
            DateTimeOffset maintenant, TimeSpan delai, int essaisSignature, CancellationToken cancel)
        {
            ListePaquets? paquets = null;
            byte[] octets = Array.Empty<byte>(), signature = Array.Empty<byte>();
            for (int essai = 1; paquets == null; essai++)
            {
                byte[] json = await source.LireAsync(Depot.Paquets, delai, cancel).ConfigureAwait(false);
                byte[] sig = await source.LireAsync(Depot.Paquets + Depot.ExtensionSignature, delai, cancel).ConfigureAwait(false);
                try
                {
                    paquets = lecteur.LirePaquets(json, sig, dernier, maintenant);
                    (octets, signature) = (json, sig);
                }
                catch (ManifesteException e) when (e.Motif == Motifs.Signature && essai < essaisSignature)
                {
                    // Lu pendant une publication (nouveau .sig, ancien paquets.json) : on relit une fois.
                }
            }

            // Les adresses signées passent devant celles de départ [S8.4] (contrôlées elles aussi).
            source.Remplacer(paquets.Adresses);

            var listes = new Dictionary<string, ListeFichiers>(StringComparer.Ordinal);
            var absents = new List<string>();
            var catalogue = new Catalogue { Paquets = paquets, Listes = listes, Absents = absents, Octets = octets, Signature = signature };
            foreach (string nom in voulus.Distinct(StringComparer.Ordinal))
            {
                EntreePaquet? entree = paquets.Paquets.FirstOrDefault(p => p.Nom == nom);
                if (entree == null) { absents.Add(nom); continue; }
                byte[] json = await source.LireAsync(entree.Liste, delai, cancel).ConfigureAwait(false);
                listes[nom] = lecteur.LireListe(entree, json);
                catalogue.ListesBrutes[nom] = json;
            }
            return catalogue;
        }
    }

    /// <summary>
    /// Ce que le launcher sait d'une installation (un dossier du jeu, ou le dossier du launcher) : les versions des
    /// paquets posés et, par fichier, taille, date et empreinte vérifiées. Au lancement, un fichier dont taille et date
    /// n'ont pas bougé n'est pas relu ; « Réparer » relit tout [S8.15, B4]. Gardé hors du dossier du jeu.
    /// </summary>
    public sealed class EtatInstallation
    {
        public string Racine { get; set; } = "";
        public long Serie { get; set; }
        public Dictionary<string, string> Paquets { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, FichierConnu> Fichiers { get; set; } = new(StringComparer.Ordinal);

        public sealed class FichierConnu
        {
            public long Taille { get; set; }
            public long Date { get; set; }
            /// <summary>L'heure de changement du système de fichiers (<see cref="HorodatageFichier"/>) ; 0 : inconnue.</summary>
            public long Changement { get; set; }
            public string Empreinte { get; set; } = "";

            internal static FichierConnu Observer(FileInfo info, string empreinte)
                => new()
                {
                    Taille = info.Length, Date = info.LastWriteTimeUtc.Ticks, Empreinte = empreinte,
                    Changement = HorodatageFichier.Changement(info.FullName),
                };
        }

        public static string CheminPour(string dossierEtat, string racine)
        {
            string cle = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(racine).TrimEnd('\\', '/').ToUpperInvariant())))[..16];
            return Path.Combine(dossierEtat, "installations", cle + ".json");
        }

        public static EtatInstallation Charger(string dossierEtat, string racine)
        {
            string chemin = CheminPour(dossierEtat, racine);
            try
            {
                if (File.Exists(chemin))
                    return System.Text.Json.JsonSerializer.Deserialize<EtatInstallation>(File.ReadAllBytes(chemin), Json.Options) ?? new EtatInstallation { Racine = racine };
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
            return new EtatInstallation { Racine = racine };
        }

        public void Sauver(string dossierEtat)
        {
            string chemin = CheminPour(dossierEtat, Racine);
            Directory.CreateDirectory(Path.GetDirectoryName(chemin)!);
            File.WriteAllBytes(chemin + ".tmp", Json.Ecrire(this));
            File.Move(chemin + ".tmp", chemin, overwrite: true);
        }

        /// <summary>Note un fichier vérifié tel qu'il est sur le disque maintenant.</summary>
        public void Noter(string cle, string chemin, string empreinte)
            => Fichiers[cle] = FichierConnu.Observer(new FileInfo(chemin), empreinte);

        internal static bool Inchange(FichierConnu connu, FichierConnu observe)
            => connu.Taille == observe.Taille && connu.Date == observe.Date
               && connu.Changement != 0 && connu.Changement == observe.Changement;

        /// <summary>Vrai si le fichier n'a pas bougé depuis la dernière vérification de cette empreinte.</summary>
        public bool Inchange(string cle, FileInfo info, string empreinte)
            => Fichiers.TryGetValue(cle, out var f) && f.Empreinte == empreinte && Inchange(f, FichierConnu.Observer(info, empreinte));
    }

    /// <summary>
    /// Le plan d'une installation à partir des listes acceptées [11.5] : absent ou de taille différente → téléchargé ;
    /// inchangé depuis la dernière vérification → gardé sans relire ; sinon empreinte recalculée. Seuls les fichiers
    /// listés comme retirés (et qu'aucun paquet ne pose) sont à effacer, jamais un autre.
    /// </summary>
    public static class Planificateur
    {
        public static PlanInstallation Planifier(
            string racine, IEnumerable<ListeFichiers> listes, EtatInstallation etat, bool reparer, Action<long>? octetsLus = null)
        {
            var toutes = listes.ToList();
            var telecharger = new List<EntreeFichier>();
            var gardes = new List<EntreeFichier>();
            var poses = new HashSet<string>(StringComparer.Ordinal);
            var tous = new List<(EntreeFichier Entree, string Cle)>();
            foreach (ListeFichiers liste in toutes)
            {
                LecteurManifeste.Valider(liste);
                foreach (EntreeFichier f in liste.Fichiers)
                {
                    string cle = CheminSur.Cle(f.Chemin);
                    if (!poses.Add(cle)) throw new ManifesteException(Motifs.Doublon, f.Chemin);
                    tous.Add((f, cle));
                }
            }

            // Chemins sûrs, tailles et dates en parallèle (lot L01 : 23 000 fichiers, 6 à 9 s l'un après l'autre à chaque
            // « Jouer », mesuré) ; les empreintes et les notes restent dans l'ordre.
            var vus = new (string Chemin, EtatInstallation.FichierConnu? Observe, bool Inchange)[tous.Count];
            try
            {
                Parallel.For(0, tous.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, i =>
                {
                    var (f, cle) = tous[i];
                    string chemin = CheminSur.Resoudre(racine, f.Chemin);
                    if (Directory.Exists(chemin)) throw new ManifesteException(Motifs.Chemin, "dossier : " + f.Chemin);
                    var info = new FileInfo(chemin);
                    var observe = info.Exists && info.Length == f.Taille
                        ? EtatInstallation.FichierConnu.Observer(info, f.Empreinte) : null;
                    bool inchange = observe != null && !reparer && etat.Fichiers.TryGetValue(cle, out var connu)
                        && connu.Empreinte == f.Empreinte && EtatInstallation.Inchange(connu, observe);
                    vus[i] = (chemin, observe, inchange);
                });
            }
            catch (AggregateException e)
            {
                // Le même refus qu'en série (un lien, un chemin piégé), pas un AggregateException.
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw();
            }

            for (int i = 0; i < vus.Length; i++)
            {
                var (f, cle) = tous[i];
                var (chemin, observe, inchange) = vus[i];
                if (observe == null) { telecharger.Add(f); continue; }
                if (inchange) { gardes.Add(f); continue; }
                string lue = Empreinte.DeFichier(chemin);
                octetsLus?.Invoke(observe.Taille);
                if (lue == f.Empreinte) { gardes.Add(f); etat.Fichiers[cle] = observe; }
                else telecharger.Add(f);
            }

            var supprimer = new List<string>();
            foreach (string s in toutes.SelectMany(l => l.Supprimes).Distinct(StringComparer.Ordinal))
            {
                if (poses.Contains(CheminSur.Cle(s))) continue;
                string chemin = CheminSur.Resoudre(racine, s);
                if (File.Exists(chemin)) supprimer.Add(chemin);
            }
            return new PlanInstallation(telecharger, gardes, supprimer);
        }
    }
}
