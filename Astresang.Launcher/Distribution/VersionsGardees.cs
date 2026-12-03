using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Astresang.Manifeste;

namespace Astresang.Launcher.Distribution
{
    /// <summary>Ce que le launcher a gardé d'une version avant de la remplacer (un paquet d'une installation).</summary>
    public sealed class GardePaquet
    {
        public string Paquet { get; set; } = "";
        /// <summary>La version gardée (celle d'avant la mise à jour) : celle où l'on revient.</summary>
        public string Version { get; set; } = "";
        /// <summary>La version qui l'a remplacée (celle qu'on soupçonne si le jeu ne se lance plus).</summary>
        public string VersionNouvelle { get; set; } = "";
        public DateTimeOffset Le { get; set; }
        /// <summary>Les fichiers gardés (chemins relatifs de la liste) : remis tels quels au retour arrière.</summary>
        public List<string> Fichiers { get; set; } = new();
        /// <summary>Les fichiers que la nouvelle version ajoute : retirés au retour arrière (jamais un autre).</summary>
        public List<string> Ajoutes { get; set; } = new();
        /// <summary>Vrai une fois le retour arrière fait (la garde ne sert qu'une fois).</summary>
        public bool Restauree { get; set; }
    }

    /// <summary>Le compte rendu d'un retour arrière.</summary>
    public sealed record RetourFait(string Paquet, string VersionDe, string VersionVers, int Remis, int Retires);

    /// <summary>
    /// La version précédente de chaque paquet gardé (S8.17, étape DL-15) : avant qu'une mise à jour remplace le mod
    /// (réglage <c>retour_arriere.paquets_gardes</c>), ses fichiers actuels sont copiés à part, hors du dossier du jeu
    /// (<c>&lt;état&gt;\precedent\&lt;installation&gt;\&lt;paquet&gt;\</c>, copie quasi gratuite sur ReFS). Le retour arrière les remet,
    /// retire seulement ce que la nouvelle version avait ajouté, et note la version cassée comme <b>refusée</b> sur ce PC :
    /// elle ne se réinstalle plus d'elle-même (une version plus récente, oui). Si le serveur l'exige [B5], le lancement
    /// finit en « mise à jour en panne, l'équipe est prévenue ».
    /// </summary>
    public sealed class VersionsGardees
    {
        public const string FichierGarde = "garde.json";
        public const string FichierRefusees = "refusees.json";

        private readonly string _dossierEtat;
        private readonly ReglagesDistribution _r;

        public VersionsGardees(string dossierEtat, ReglagesDistribution r)
        {
            _dossierEtat = dossierEtat;
            _r = r;
        }

        public Func<DateTimeOffset> Horloge { get; init; } = () => DateTimeOffset.UtcNow;

        private static string CleInstallation(string racine)
            => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(racine).TrimEnd('\\', '/').ToUpperInvariant())))[..16];

        private string DossierInstallation(string racine) => Path.Combine(_dossierEtat, _r.DossierPrecedent, CleInstallation(racine));

        public string DossierPaquet(string racine, string paquet) => Path.Combine(DossierInstallation(racine), NomSur(paquet));

        private static string NomSur(string paquet)
        {
            var sb = new StringBuilder();
            foreach (char c in paquet) sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
            return sb.Length == 0 ? "_" : sb.ToString();
        }

        /// <summary>Vrai si ce paquet garde sa version précédente avant une mise à jour.</summary>
        public bool EstGarde(string paquet) => _r.PaquetsGardes.Contains(paquet, StringComparer.Ordinal);

        /// <summary>
        /// Garde la version actuelle de <paramref name="paquet"/> avant de poser <paramref name="nouvelle"/> : chaque fichier
        /// de la nouvelle liste déjà présent (et chaque fichier que la nouvelle liste retire), plus la liste de ce
        /// qu'elle ajoute. Une garde précédente de ce paquet est remplacée (une seule version en arrière).
        /// </summary>
        public GardePaquet Garder(string racine, string paquet, string versionActuelle, ListeFichiers nouvelle)
        {
            string dossier = DossierPaquet(racine, paquet);
            string fichiers = Path.Combine(dossier, "fichiers");
            if (Directory.Exists(dossier)) Directory.Delete(dossier, recursive: true);
            Directory.CreateDirectory(fichiers);

            var g = new GardePaquet { Paquet = paquet, Version = versionActuelle, VersionNouvelle = nouvelle.Version, Le = Horloge() };
            foreach (string chemin in nouvelle.Fichiers.Select(f => f.Chemin).Concat(nouvelle.Supprimes).Distinct(StringComparer.Ordinal))
            {
                string ici = CheminSur.Resoudre(racine, chemin);
                if (File.Exists(ici))
                {
                    string copie = CheminSur.Resoudre(fichiers, chemin);
                    Directory.CreateDirectory(Path.GetDirectoryName(copie)!);
                    File.Copy(ici, copie, overwrite: true);
                    g.Fichiers.Add(chemin);
                }
                else if (nouvelle.Fichiers.Any(f => f.Chemin == chemin))
                {
                    g.Ajoutes.Add(chemin);
                }
            }
            Ecrire(Path.Combine(dossier, FichierGarde), g);
            return g;
        }

        public GardePaquet? Lire(string racine, string paquet)
        {
            string chemin = Path.Combine(DossierPaquet(racine, paquet), FichierGarde);
            try { return File.Exists(chemin) ? JsonSerializer.Deserialize<GardePaquet>(File.ReadAllBytes(chemin), Options) : null; }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
        }

        /// <summary>
        /// La garde qu'un retour arrière peut utiliser maintenant : pas encore servie, et dont la nouvelle version est bien
        /// celle installée (sinon on a déjà changé de version depuis). La plus récente d'abord.
        /// </summary>
        public GardePaquet? Utilisable(string racine, EtatInstallation etat)
        {
            return _r.PaquetsGardes
                .Select(p => Lire(racine, p))
                .Where(g => g != null && !g.Restauree && etat.Paquets.TryGetValue(g.Paquet, out string? v) && v == g.VersionNouvelle)
                .OrderByDescending(g => g!.Le)
                .FirstOrDefault();
        }

        /// <summary>
        /// Remet la version gardée de <paramref name="g"/> : fichiers gardés recopiés, fichiers ajoutés retirés, état de
        /// l'installation remis à l'ancienne version (ces fichiers seront revérifiés), version cassée refusée sur ce PC.
        /// </summary>
        public RetourFait Revenir(string racine, GardePaquet g, EtatInstallation etat)
        {
            string fichiers = Path.Combine(DossierPaquet(racine, g.Paquet), "fichiers");
            int remis = 0, retires = 0;
            foreach (string chemin in g.Fichiers)
            {
                string copie = CheminSur.Resoudre(fichiers, chemin);
                if (!File.Exists(copie)) continue;
                string ici = CheminSur.Resoudre(racine, chemin);
                Directory.CreateDirectory(Path.GetDirectoryName(ici)!);
                File.Copy(copie, ici, overwrite: true);
                etat.Fichiers.Remove(CheminSur.Cle(chemin));
                remis++;
            }
            foreach (string chemin in g.Ajoutes)
            {
                string ici = CheminSur.Resoudre(racine, chemin);
                if (File.Exists(ici)) { File.Delete(ici); retires++; }
                etat.Fichiers.Remove(CheminSur.Cle(chemin));
            }
            etat.Racine = racine;
            etat.Paquets[g.Paquet] = g.Version;
            etat.Sauver(_dossierEtat);

            Refuser(racine, g.Paquet, g.VersionNouvelle);
            g.Restauree = true;
            Ecrire(Path.Combine(DossierPaquet(racine, g.Paquet), FichierGarde), g);
            return new RetourFait(g.Paquet, g.VersionNouvelle, g.Version, remis, retires);
        }

        // ─── Versions refusées sur ce PC ──────────────────────────────────────────────────

        private string CheminRefusees(string racine) => Path.Combine(DossierInstallation(racine), FichierRefusees);

        public IReadOnlyDictionary<string, string> Refusees(string racine)
        {
            string chemin = CheminRefusees(racine);
            try
            {
                return File.Exists(chemin)
                    ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(chemin), Options) ?? new()
                    : new Dictionary<string, string>();
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new Dictionary<string, string>(); }
        }

        /// <summary>Vrai si cette version de ce paquet a été retirée de ce PC par un retour arrière.</summary>
        public bool EstRefusee(string racine, string paquet, string version)
            => Refusees(racine).TryGetValue(paquet, out string? v) && v == version;

        public void Refuser(string racine, string paquet, string version)
        {
            var r = new Dictionary<string, string>(Refusees(racine), StringComparer.Ordinal) { [paquet] = version };
            Directory.CreateDirectory(DossierInstallation(racine));
            Ecrire(CheminRefusees(racine), r);
        }

        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        private static void Ecrire<T>(string chemin, T valeur)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(chemin)!);
            File.WriteAllBytes(chemin + ".tmp", JsonSerializer.SerializeToUtf8Bytes(valeur, Options));
            File.Move(chemin + ".tmp", chemin, overwrite: true);
        }
    }
}
