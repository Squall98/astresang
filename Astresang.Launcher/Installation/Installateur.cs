using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher.Distribution;

namespace Astresang.Launcher.Installation
{
    /// <summary>Le repère posé à côté du launcher installé (<c>astresang-installation.json</c>).</summary>
    public sealed class RepereInstallation
    {
        public int Format { get; set; } = 1;
        public string Version { get; set; } = "";
        /// <summary>Le dossier du jeu, relatif au dossier du launcher (« jeu »), ou absolu s'il est ailleurs.</summary>
        public string Jeu { get; set; } = "jeu";
        public DateTimeOffset InstalleLe { get; set; }
        public string Exe { get; set; } = "Astresang.exe";

        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        public static RepereInstallation? Lire(string dossierLauncher, ReglagesInstallation r)
        {
            string chemin = Path.Combine(dossierLauncher, r.Repere);
            try { return File.Exists(chemin) ? JsonSerializer.Deserialize<RepereInstallation>(File.ReadAllBytes(chemin), Options) : null; }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
        }

        public void Ecrire(string dossierLauncher, ReglagesInstallation r)
        {
            string chemin = Path.Combine(dossierLauncher, r.Repere);
            File.WriteAllBytes(chemin + ".tmp", JsonSerializer.SerializeToUtf8Bytes(this, Options));
            File.Move(chemin + ".tmp", chemin, overwrite: true);
        }

        /// <summary>Le dossier du jeu, en chemin complet.</summary>
        public string DossierJeu(string dossierLauncher) => Path.GetFullPath(Path.Combine(dossierLauncher, Jeu));

        /// <summary>Le dossier du jeu de l'installation qui contient ce launcher, ou "" si ce launcher n'est pas installé.</summary>
        public static string JeuACote(string? dossierLauncher = null, ReglagesInstallation? r = null)
        {
            dossierLauncher ??= AppContext.BaseDirectory;
            r ??= ReglagesInstallation.Charger(dossierLauncher);
            return Lire(dossierLauncher, r)?.DossierJeu(dossierLauncher) ?? "";
        }
    }

    public static class MotifsInstallation
    {
        public const string Fait = "fait";
        public const string DossierRefuse = "dossier-refuse";
        public const string DossierPasEcrivable = "dossier-pas-ecrivable";
        public const string DossierPasVide = "dossier-pas-vide";
        public const string Disque = "disque";
    }

    /// <summary>Ce que l'installation a fait (ou pourquoi elle a refusé).</summary>
    public sealed record ResultatInstallation(string Motif, string DossierLauncher, string Exe, string DossierJeu)
    {
        public bool Reussie => Motif == MotifsInstallation.Fait;
    }

    /// <summary>
    /// Astresang (étape DL-11) : la première installation, depuis le seul exe téléchargé [S8.5]. Sans droits
    /// administrateur : un dossier du profil (proposé : <c>%LOCALAPPDATA%\Programs\Astresang</c>) ou n'importe quel dossier
    /// où le joueur peut écrire ; les dossiers système sont refusés. L'exe se recopie dans le dossier choisi, pose son
    /// repère (dossier du jeu à côté, <c>jeu\</c>), s'inscrit dans « Applications installées » (HKCU) et pose ses
    /// raccourcis ; ensuite, le launcher installé se met à jour puis télécharge le client (<see cref="MiseAJourAuLancement"/>).
    /// </summary>
    public sealed class Installateur
    {
        private readonly ReglagesInstallation _r;
        private readonly IInscriptionWindows _windows;

        public Installateur(ReglagesInstallation? reglages = null, IInscriptionWindows? windows = null)
        {
            _r = reglages ?? ReglagesInstallation.Charger();
            _windows = windows ?? InscriptionWindows.Pour(_r);
        }

        public ReglagesInstallation Reglages => _r;

        /// <summary>Si ce dossier peut recevoir l'installation, et sinon pourquoi (sans rien écrire).</summary>
        public string Juger(string dossier)
        {
            string complet;
            try
            {
                string donne = Environment.ExpandEnvironmentVariables(dossier);
                if (!Path.IsPathFullyQualified(donne)) return MotifsInstallation.DossierRefuse;   // « Jeux » : relatif à quoi ?
                complet = Path.GetFullPath(donne);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return MotifsInstallation.DossierRefuse; }
            foreach (string refuse in _r.DossiersRefuses)
            {
                string r = Path.GetFullPath(refuse).TrimEnd('\\', '/');
                if (complet.Equals(r, StringComparison.OrdinalIgnoreCase) || complet.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return MotifsInstallation.DossierRefuse;
            }
            if (Path.GetPathRoot(complet)?.TrimEnd('\\', '/').Equals(complet.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase) == true)
                return MotifsInstallation.DossierRefuse;   // jamais à la racine d'un disque
            // Déjà une installation d'Astresang : on la reprend (réinstaller). Un dossier plein d'autre chose : refusé.
            try
            {
                if (File.Exists(complet)) return MotifsInstallation.DossierRefuse;
                if (Directory.Exists(complet) && Directory.EnumerateFileSystemEntries(complet).Any()
                    && RepereInstallation.Lire(complet, _r) == null)
                    return MotifsInstallation.DossierPasVide;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return MotifsInstallation.DossierPasEcrivable; }
            return MotifsInstallation.Fait;
        }

        /// <summary>Le dossier de l'installation déjà inscrite dans Windows pour ce joueur, s'il tient encore ; sinon null.</summary>
        public string? DossierInstalle()
        {
            try
            {
                string[]? morceaux = _windows.LireCommande(_r.CleDesinstallation)?.Split('"', StringSplitOptions.RemoveEmptyEntries);
                if (morceaux is not { Length: > 0 }) return null;
                string? dossier = Path.GetDirectoryName(morceaux[0]);
                return !string.IsNullOrEmpty(dossier) && RepereInstallation.Lire(dossier, _r) != null ? dossier : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { return null; }
        }

        /// <summary>Installe le launcher <paramref name="exeSource"/> (l'exe qui tourne, par défaut) dans <paramref name="dossier"/>.</summary>
        public ResultatInstallation Installer(string dossier, string? exeSource = null, string? version = null, DateTimeOffset? maintenant = null)
        {
            exeSource ??= Environment.ProcessPath ?? throw new InvalidOperationException("exe introuvable");
            // Jugé tel que donné : un chemin relatif ou impossible est refusé, pas complété.
            string jugement = Juger(dossier);
            if (jugement != MotifsInstallation.Fait) return new ResultatInstallation(jugement, dossier, "", "");
            string complet = Path.GetFullPath(Environment.ExpandEnvironmentVariables(dossier));
            string exe = Path.Combine(complet, _r.Exe);
            string jeu = Path.Combine(complet, _r.SousDossierJeu);

            try
            {
                Directory.CreateDirectory(complet);
                // Écrire pour de vrai : c'est la seule preuve qu'on n'a pas besoin des droits administrateur ici.
                string essai = Path.Combine(complet, ".essai-ecriture");
                File.WriteAllText(essai, "");
                File.Delete(essai);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new ResultatInstallation(MotifsInstallation.DossierPasEcrivable, complet, exe, jeu);
            }

            try
            {
                if (!string.Equals(Path.GetFullPath(exeSource), exe, StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(exeSource, exe + ".tmp", overwrite: true);
                    File.Move(exe + ".tmp", exe, overwrite: true);
                }
                // Les réglages posés à côté de l'exe téléchargé (bêta : dépôt et clés d'essai, tant que les vraies clés ne
                // sont pas embarquées) suivent l'exe installé.
                string dossierSource = Path.GetDirectoryName(Path.GetFullPath(exeSource)) ?? "";
                foreach (string nom in _r.RecopierACote)
                {
                    string de = Path.Combine(dossierSource, nom), vers = Path.Combine(complet, nom);
                    if (File.Exists(de) && !string.Equals(Path.GetFullPath(de), Path.GetFullPath(vers), StringComparison.OrdinalIgnoreCase))
                        File.Copy(de, vers, overwrite: true);
                }
                // Réinstaller repart de zéro : plus de version du launcher refusée ni de bascule en attente (lot L01).
                new Bascule(complet).Reinitialiser();
                string demarrage = Path.Combine(complet, Bascule.ExeDemarrage);
                Bascule.CopierDurablement(exe, demarrage);
                Directory.CreateDirectory(jeu);
                new RepereInstallation
                {
                    Version = version ?? VersionMinimale.DuLauncher(),
                    Jeu = _r.SousDossierJeu,
                    InstalleLe = maintenant ?? DateTimeOffset.UtcNow,
                    Exe = _r.Exe,
                }.Ecrire(complet, _r);

                // L01 : le registre ou un raccourci refusé (dossier protégé, bureau redirigé) ne fait pas rater l'installation.
                SansArreter("registre", () => _windows.Inscrire(new InscriptionDesinstallation(
                    _r.CleDesinstallation, _r.NomAffiche, _r.Editeur, version ?? VersionMinimale.DuLauncher(), complet, exe,
                    $"\"{exe}\" {_r.ArgumentDesinstaller}")));
                foreach (var raccourci in Raccourcis())
                    SansArreter(raccourci.ToString(), () => _windows.PoserRaccourci(raccourci, _r.NomRaccourci, demarrage, complet));
                return new ResultatInstallation(MotifsInstallation.Fait, complet, exe, jeu);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new ResultatInstallation(MotifsInstallation.Disque, complet, exe, jeu);
            }
        }

        internal void MigrerRaccourcis(string dossier, string exe)
        {
            string demarrage = Path.Combine(dossier, Bascule.ExeDemarrage);
            // Les raccourcis d'une ancienne installation doivent être réorientés avant de remplacer l'exécutable.
            if (!File.Exists(demarrage)) Bascule.CopierDurablement(exe, demarrage);
            foreach (var raccourci in Raccourcis())
                _windows.PoserRaccourci(raccourci, _r.NomRaccourci, demarrage, dossier);
        }

        private IEnumerable<DossierRaccourci> Raccourcis()
        {
            if (_r.RaccourciMenu) yield return DossierRaccourci.MenuDemarrer;
            if (_r.RaccourciBureau) yield return DossierRaccourci.Bureau;
        }

        private static void SansArreter(string quoi, Action geste)
        {
            try { geste(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                      or System.Runtime.InteropServices.COMException)
            {
                Console.WriteLine($"[Launcher] Installation : {quoi} non écrit ({e.GetType().Name} : {e.Message}).");
            }
        }
    }
}
