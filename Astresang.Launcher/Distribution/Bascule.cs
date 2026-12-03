using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Astresang.Manifeste;

namespace Astresang.Launcher.Distribution
{
    /// <summary>Un fichier basculé : ce qui existait est à côté en « .precedent » ; sinon c'est un ajout.</summary>
    public sealed class FichierBascule
    {
        public string Chemin { get; set; } = "";
        public bool AvaitUnPrecedent { get; set; }
        public string Empreinte { get; set; } = "";
        public string? EmpreintePrecedente { get; set; }
    }

    /// <summary>Le témoin d'une mise à jour du launcher, tant qu'elle n'a pas prouvé qu'elle démarre.</summary>
    public sealed class TemoinBascule
    {
        public string Id { get; set; } = "";
        public string VersionDe { get; set; } = "";
        public string VersionVers { get; set; } = "";
        /// <summary>L'empreinte du contenu publié (chemins et empreintes) : c'est elle qui est refusée au retour.</summary>
        public string Contenu { get; set; } = "";
        public string ExeAvant { get; set; } = "";
        public string ExeApres { get; set; } = "";
        public string Preparation { get; set; } = "";
        public string Gardien { get; set; } = "";
        public string EmpreinteAvant { get; set; } = "";
        public PreuveBascule? Preuve { get; set; }
        public bool EnCours { get; set; }
        public bool RemplacementCommence { get; set; }
        public bool RetourEnCours { get; set; }
        public int DemarragesSeuls { get; set; }
        public List<FichierBascule> Fichiers { get; set; } = new();
        internal string? EmpreintePlan { get; set; }
    }

    public sealed record PreuveBascule(byte[] Catalogue, byte[] Signature, byte[] Liste);

    /// <summary>Un retour arrière du launcher, à dire au joueur et à l'équipe au démarrage suivant.</summary>
    public sealed record RetourLanceur(string VersionDe, string VersionVers);

    /// <summary>Comment s'est finie la garde d'une mise à jour du launcher.</summary>
    public enum IssueBascule { Rien, Confirmee, Revenue, RetourImpossible }

    /// <summary>
    /// Le launcher cassé revient en arrière (S8.17, lot L01, INV-054). Un launcher qui ne démarre pas ne peut pas se
    /// juger lui-même : c'est une copie de l'<b>ancien</b> launcher (le gardien) qui démarre le nouveau, attend qu'il se
    /// confirme (fenêtre ouverte et restée debout), et sinon, après <c>bascule.essais</c> essais, remet l'ancienne
    /// version, refuse la nouvelle sur ce PC et relance l'ancienne. Si le gardien n'a pas pu finir (PC éteint), le
    /// nouveau launcher compte lui-même ses démarrages non confirmés (<see cref="CompterDemarrage"/>).
    /// Tout vit dans <c>&lt;launcher&gt;\mise-a-jour\.bascule\</c>.
    /// </summary>
    public sealed class Bascule
    {
        private const string FichierTemoin = "temoin.json";
        private const string FichierConfirme = "confirme";
        private const string FichierRefus = "refusees.json";
        private const string FichierRetour = "retour.json";
        private const string PrefixeGardien = "gardien-";
        internal const string ExeDemarrage = "Astresang-Demarrage.exe";
        internal const string FichierPlan = ".bascule-plan.json";
        internal const string FichierActif = ".bascule-active.json";

        private sealed record FinBascule(string Exe, string Empreinte, PreuveBascule? Preuve);
        private sealed record EtatBascule(string Termine, FinBascule Actif, string? EmpreintePlan, string DossierCatalogue);
        private sealed record AncienneFin(string Id, string Exe, string Empreinte);

        private readonly ReglagesDistribution _r;
        private readonly Trousseau? _trousseau;
        private readonly string _dossierEtat;
        private readonly string _dossierCatalogue;

        public Bascule(string dossierLanceur, ReglagesDistribution? reglages = null, Trousseau? trousseau = null,
            string? dossierEtat = null, string? dossierCatalogue = null)
        {
            DossierLanceur = Path.GetFullPath(dossierLanceur);
            _r = reglages ?? ReglagesDistribution.Charger(DossierLanceur);
            _trousseau = trousseau ?? ReglagesDistribution.ChargerTrousseau(DossierLanceur);
            Dossier = Path.Combine(DossierLanceur, _r.DossierPreparation, _r.DossierBascule);
            string cle = Empreinte.DeOctets(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(DossierLanceur).ToUpperInvariant()));
            _dossierEtat = Path.Combine(dossierEtat ?? ReglagesDistribution.Embarques().DossierEtat, "bascule", cle);
            _dossierCatalogue = dossierCatalogue ?? dossierEtat ?? _r.DossierEtat;
        }

        public string DossierLanceur { get; }
        public string Dossier { get; }

        /// <summary>Démarre un processus (remplaçable pour les tests).</summary>
        public Func<ProcessStartInfo, Process?> Demarrer { get; init; } = Process.Start;

        /// <summary>Si ce fichier est un exécutable Windows 64 bits, lu dans son en-tête, sans le lancer (remplaçable pour les tests).</summary>
        public Func<string, bool> EstUnProgramme { get; init; } = EstUnExe64;

        public Action<string> Journal { get; init; } = Console.WriteLine;
        internal Action? ApresRemplacement { get; init; }

        // ─── Pendant la mise à jour (l'ancien launcher) ─────────────────────────────────────

        /// <summary>L'empreinte d'un contenu publié.</summary>
        public static string ContenuDe(ListeFichiers liste)
            => Empreinte.DeOctets(Encoding.UTF8.GetBytes(string.Join("\n",
                liste.Fichiers.Select(f => CheminSur.Cle(f.Chemin) + "=" + f.Empreinte).OrderBy(x => x, StringComparer.Ordinal))));

        public bool EstRefusee(ListeFichiers liste) => Refusees().Contains(ContenuDe(liste));

        /// <summary>Recopie l'exe qui tourne : c'est lui qui gardera la mise à jour. Vide si la copie est impossible.</summary>
        public string PreparerGardien(string exeActuel)
        {
            try
            {
                if (!File.Exists(exeActuel)) return "";
                Directory.CreateDirectory(Dossier);
                foreach (string vieux in Directory.EnumerateFiles(Dossier, PrefixeGardien + "*.exe").ToList())
                    try { File.Delete(vieux); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* il tourne encore */ }
                string gardien = Path.Combine(Dossier, PrefixeGardien + Guid.NewGuid().ToString("N")[..8] + ".exe");
                CopierDurablement(exeActuel, gardien);
                return gardien;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Journal($"[Launcher] Gardien de la mise à jour non posé : {e.Message}");
                return "";
            }
        }

        /// <summary>Note le plan complet avant la bascule.</summary>
        public void Noter(TemoinBascule temoin)
        {
            Directory.CreateDirectory(Dossier);
            temoin.Id = Guid.NewGuid().ToString("N");
            Ecrire(FichierTemoin, temoin);
        }

        internal void Preparer(TemoinBascule plan, PreuveBascule preuve, bool avecGardien)
        {
            using var verrou = Verrou();
            if (!Prendre(verrou)) throw new IOException("Un gardien travaille déjà dans ce dossier.");
            try
            {
                MigrerConfirmation(plan.ExeAvant);
                if (EnAttente() != null) throw new IOException("Une bascule du launcher est déjà en attente.");
                var etat = LireEtat();
                var avant = etat?.Actif ?? ReferenceInitiale(plan.ExeAvant, depuisInstallation: true);
                if (CheminSur.Cle(plan.ExeAvant) != CheminSur.Cle(avant.Exe))
                    throw new IOException("Le lanceur courant ne correspond pas à son installation.");
                var entree = EntreeDe(avant);
                VerifierEmpreinte(Resoudre(entree.Exe), entree.Empreinte);
                var anciensFichiers = entree.Preuve is { } precedente
                    ? LireListeSignee(precedente, null).Fichiers.ToDictionary(f => CheminSur.Cle(f.Chemin)) : null;
                plan.Preuve = preuve;
                plan.EmpreinteAvant = entree.Empreinte;
                VerifierPublication(plan, dossierCatalogue: _dossierCatalogue);
                if (avecGardien)
                {
                    string gardien = PreparerGardien(Resoudre(plan.ExeAvant));
                    if (gardien.Length == 0) throw new IOException("Gardien de la mise à jour indisponible.");
                    plan.Gardien = Path.GetRelativePath(DossierLanceur, gardien).Replace('\\', '/');
                }
                foreach (var f in plan.Fichiers)
                {
                    if (!f.AvaitUnPrecedent) continue;
                    string cible = Resoudre(f.Chemin);
                    f.EmpreintePrecedente = anciensFichiers?.GetValueOrDefault(CheminSur.Cle(f.Chemin))?.Empreinte
                        ?? Empreinte.DeFichier(cible);
                    CopierDurablement(cible, cible + _r.SuffixePrecedent, f.EmpreintePrecedente);
                }
                plan.Id = Guid.NewGuid().ToString("N");
                byte[] octets = Json.Ecrire(plan);
                plan.EmpreintePlan = Empreinte.DeOctets(octets);
                Poser(FichierPlan, octets, DossierLanceur);
                EcrireEtat(new EtatBascule(etat?.Termine ?? "", avant, plan.EmpreintePlan, _dossierCatalogue));
                EcrireProgression(plan);
            }
            finally { verrou.ReleaseMutex(); }
        }

        internal void Installer(TemoinBascule plan)
        {
            var liste = VerifierPublication(plan);
            plan.RemplacementCommence = true;
            EcrireProgression(plan);
            string preparation = Resoudre(plan.Preparation);
            string exe = CheminSur.Cle(plan.ExeApres);
            var aPoser = plan.Fichiers.Select(f => CheminSur.Cle(f.Chemin)).ToHashSet();
            foreach (var f in liste.Fichiers.Where(f => aPoser.Contains(CheminSur.Cle(f.Chemin)))
                                           .OrderBy(f => CheminSur.Cle(f.Chemin) == exe))
            {
                string source = CheminSur.Resoudre(preparation, f.Chemin);
                string cible = Resoudre(f.Chemin);
                CopierDurablement(source, cible, f.Empreinte);
                ApresRemplacement?.Invoke();
            }
            plan.EnCours = false;
            EcrireProgression(plan);
        }

        internal Process? DemarrerGardien()
        {
            if (EnAttente() is not { Gardien.Length: > 0 } t) return null;
            VerifierPublication(t);
            return DemarrerVerifie(t.Gardien, t.EmpreinteAvant, new[]
            {
                _r.ArgumentGardien, DossierLanceur, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
        }

        internal bool ReprendreAuDemarrage()
        {
            if (EnAttente() is not { Preparation.Length: > 0 } t) return false;
            if (t.Preuve == null) return false; // La version d'avant peut attendre une confirmation, seule.
            if (t.Gardien.Length == 0)
            {
                if (t.EnCours || t.RetourEnCours)
                {
                    if (!Revenir(t)) throw new IOException("Récupération des fichiers du launcher impossible.");
                }
                else Confirmer();
                return false;
            }
            if (!t.RetourEnCours && !t.EnCours)
            {
                if (t.DemarragesSeuls < _r.EssaisBascule) return false;
                t.RetourEnCours = true;
                EcrireProgression(t);
            }
            using var processus = DemarrerGardien() ?? throw new IOException("Gardien de la mise à jour indisponible.");
            return true;
        }

        // ─── Dans le nouveau launcher ───────────────────────────────────────────────────────

        public TemoinBascule? EnAttente()
        {
            var progression = Lire<TemoinBascule>(FichierTemoin);
            var octets = LirePlan();
            if (octets == null)
            {
                if (progression == null || string.IsNullOrEmpty(progression.Id) || LireTexte(FichierConfirme) == progression.Id)
                    return null;
                return new TemoinBascule
                {
                    Id = progression.Id, ExeApres = progression.ExeApres,
                    EnCours = progression.EnCours, RetourEnCours = progression.RetourEnCours,
                };
            }
            var plan = Json.Lire<TemoinBascule>(octets);
            plan.EmpreintePlan = Empreinte.DeOctets(octets);
            if (LireEtat()?.Termine == plan.Id) return null;
            if (progression?.Id == plan.Id)
            {
                plan.EnCours = progression.EnCours;
                plan.RemplacementCommence = progression.RemplacementCommence;
                plan.RetourEnCours = progression.RetourEnCours;
                plan.DemarragesSeuls = progression.DemarragesSeuls;
            }
            return plan;
        }

        private void EcrireProgression(TemoinBascule t) => Ecrire(FichierTemoin, new
        {
            t.Id, t.EnCours, t.RemplacementCommence, t.RetourEnCours, t.DemarragesSeuls,
        });

        /// <summary>Ce launcher démarre bien : la mise à jour en attente est acquise.</summary>
        public void Confirmer(string? exeCourant = null)
        {
            try
            {
                if (EnAttente() is not { EnCours: false, RetourEnCours: false } t) return;
                if (exeCourant != null && !string.Equals(Path.GetFullPath(exeCourant), Resoudre(t.ExeApres), StringComparison.OrdinalIgnoreCase))
                    return;
                if (t.Preuve == null)
                {
                    // Une ancienne version qui nous a lancés sous son gardien attend encore ce marqueur.
                    // Aucun fichier de cet ancien journal ne sert à installer, restaurer ou lancer quoi que ce soit.
                    if (exeCourant != null) EcrireTexte(FichierConfirme, t.Id);
                    return;
                }
                // Une installation antérieure peut nous avoir démarrés avant d'avoir écrit la confirmation.
                if (LireEtat() == null && exeCourant != null && EstSousAncienGardien(t, exeCourant))
                {
                    ConfirmerAncienPlan(t);
                    return;
                }
                var liste = VerifierPublication(t);
                VerifierInstallation(liste);
                var etat = ExigerPlan(t);
                var actif = EntreePubliee(liste, t.ExeApres) is { } f
                    ? new FinBascule(f.Chemin, f.Empreinte, t.Preuve) : etat.Actif;
                Terminer(t, etat, actif);
                Journal($"[Launcher] Mise à jour du launcher confirmée : {t.VersionDe} → {t.VersionVers}.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManifesteException)
            {
                Journal($"[Launcher] Mise à jour du launcher non confirmée : {e.Message}");
            }
        }

        /// <summary>
        /// Un démarrage sans gardien d'une version jamais confirmée. Au-delà de <c>bascule.essais</c> : retour arrière ;
        /// rend alors l'exe à relancer (l'ancien), sinon null.
        /// </summary>
        public string? CompterDemarrage()
        {
            try
            {
                if (EnAttente() is not { Preuve: not null } t) return null;
                if (++t.DemarragesSeuls <= _r.EssaisBascule)
                {
                    EcrireProgression(t);
                    return null;
                }
                return Revenir(t) ? Resoudre(t.ExeAvant) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManifesteException)
            {
                Journal($"[Launcher] Suivi de la mise à jour du launcher illisible : {e.Message}");
                return null;
            }
        }

        // ─── Le gardien ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Attend la fin de l'ancien launcher (<paramref name="pidAncien"/>), démarre le nouveau et le juge. Seul le
        /// processus démarré ici peut être arrêté (nouveau launcher figé).
        /// </summary>
        public IssueBascule Garder(int pidAncien)
        {
            using var verrou = Verrou();
            if (!Prendre(verrou)) return IssueBascule.Rien;
            try { return GarderSousVerrou(pidAncien); }
            finally { verrou.ReleaseMutex(); }
        }

        internal bool DemarrerDepuisRaccourci(string exeInitial, string[] arguments)
        {
            using var verrou = Verrou();
            if (!Prendre(verrou)) return true;
            try
            {
                MigrerConfirmation(exeInitial);
                if (EnAttente() != null)
                    return GarderSousVerrou(0, arguments) is IssueBascule.Confirmee or IssueBascule.Revenue;
                var etat = LireEtat();
                if (etat?.EmpreintePlan != null) throw new IOException("Plan de bascule indisponible.");
                var actif = EntreeDe(etat?.Actif ?? ReferenceInitiale(exeInitial));
                using var p = DemarrerVerifie(actif.Exe, actif.Empreinte, arguments);
                return p != null;
            }
            finally { verrou.ReleaseMutex(); }
        }

        private IssueBascule GarderSousVerrou(int pidAncien, string[]? arguments = null)
        {
            if (EnAttente() is not { } t) return IssueBascule.Rien;
            if (!AttendreFin(pidAncien, _r.AttenteAncien)) return IssueBascule.Rien;
            ListeFichiers liste;
            try
            {
                liste = VerifierPublication(t);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManifesteException)
            {
                return ReprendrePlanObsolete(t, arguments, e);
            }
            try { VerifierSauvegardes(t); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return ReprendreInstallationIntacte(t, arguments);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManifesteException)
            {
                Journal($"[Launcher] Sauvegardes de la bascule refusées : {e.Message}");
                return IssueBascule.RetourImpossible;
            }

            if (t.RetourEnCours || (t.EnCours && t.Gardien.Length == 0)) return RemettreEtLancer(t);
            try
            {
                if (t.EnCours)
                {
                    var futur = t.Fichiers.Any(f => CheminSur.Cle(f.Chemin) == CheminSur.Cle(t.ExeApres))
                        ? CheminSur.Resoudre(Resoudre(t.Preparation), t.ExeApres) : Resoudre(t.ExeApres);
                    if (!EstUnProgramme(futur)) return RemettreEtLancer(t);
                    Installer(t);
                }
                VerifierInstallation(liste);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManifesteException)
            {
                Journal($"[Launcher] Bascule interrompue : {e.Message}");
                return RemettreEtLancer(t);
            }
            for (int essai = 1; essai <= _r.EssaisBascule; essai++)
            {
                if (Confirmee(t)) return IssueBascule.Confirmee;
                Process? p = Lancer(t.ExeApres, EmpreinteApres(t, liste), _r.ArgumentSousGardien);
                try
                {
                    if (p != null && AttendreConfirmation(t, p)) return IssueBascule.Confirmee;
                    Journal($"[Launcher] La version {t.VersionVers} du launcher n'a pas confirmé son démarrage (essai {essai} sur {_r.EssaisBascule}).");
                    if (p is { HasExited: false })
                    {
                        p.Kill();
                        p.WaitForExit(Milli(_r.AttenteAncien));
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception)
                {
                    Journal($"[Launcher] Surveillance de la mise à jour : {e.Message}");
                }
                finally { p?.Dispose(); }
                if (Confirmee(t)) return IssueBascule.Confirmee;
            }

            return RemettreEtLancer(t);
        }

        /// <summary>
        /// Relecture D1b-197 (M2) : la preuve du plan ne passe plus le contrôle du catalogue accepté (une autre
        /// installation a accepté une série plus récente, ou le cache a disparu). Le plan n'est jamais posé ; s'il
        /// reste authentique (signature et cohérence, sans la fraîcheur), l'installation d'avant est vérifiée et
        /// relancée telle quelle, ou ses fichiers vérifiés sont remis. Sinon, refus comme avant.
        /// </summary>
        private IssueBascule ReprendrePlanObsolete(TemoinBascule t, string[]? arguments, Exception refus)
        {
            try { VerifierPublication(t, verifierFraicheur: false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManifesteException)
            {
                Journal($"[Launcher] Bascule sans preuve valide : {refus.Message} ({e.Message})");
                return IssueBascule.RetourImpossible;
            }
            Journal($"[Launcher] Plan {t.VersionVers} devenu obsolète ({refus.Message}) : retour à l'installation précédente.");
            try { VerifierSauvegardes(t); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return ReprendreInstallationIntacte(t, arguments);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManifesteException)
            {
                Journal($"[Launcher] Sauvegardes de la bascule refusées : {e.Message}");
                return IssueBascule.RetourImpossible;
            }
            return RemettreEtLancer(t);
        }

        private IssueBascule ReprendreInstallationIntacte(TemoinBascule t, string[]? arguments)
        {
            try
            {
                var etat = ExigerPlan(t);
                var actif = EntreeDe(etat.Actif);
                if (actif.Preuve is { } preuve) VerifierInstallation(LireListeSignee(preuve, null));
                foreach (var f in t.Fichiers)
                {
                    string chemin = Resoudre(f.Chemin);
                    if (f.AvaitUnPrecedent) VerifierEmpreinte(chemin, f.EmpreintePrecedente);
                    else if (Path.Exists(chemin)) throw new IOException($"Fichier déjà posé : {f.Chemin}.");
                }
                if (!EstUnProgramme(Resoudre(actif.Exe))) return IssueBascule.RetourImpossible;
                Terminer(t, etat, etat.Actif);
                using var processus = DemarrerVerifie(actif.Exe, actif.Empreinte, arguments ?? Array.Empty<string>());
                if (processus == null) return IssueBascule.RetourImpossible;
                Journal($"[Launcher] Plan abandonné après la perte d'une sauvegarde (pose commencée : {t.RemplacementCommence}).");
                return IssueBascule.Revenue;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManifesteException or Win32Exception)
            {
                Journal($"[Launcher] Réparation du lanceur nécessaire : {e.Message}");
                return IssueBascule.RetourImpossible;
            }
        }

        private IssueBascule RemettreEtLancer(TemoinBascule t)
        {
            if (!Revenir(t)) return IssueBascule.RetourImpossible;
            using Process? ancien = Lancer(t.ExeAvant, t.EmpreinteAvant, null);
            return IssueBascule.Revenue;
        }

        private bool AttendreConfirmation(TemoinBascule t, Process p)
        {
            var montre = Stopwatch.StartNew();
            while (montre.Elapsed < _r.AttenteConfirmation)
            {
                if (Confirmee(t)) return true;
                if (p.HasExited) return Confirmee(t);
                Thread.Sleep(_r.SondeBascule);
            }
            return Confirmee(t);
        }

        /// <summary>En-têtes « MZ » et « PE » d'un exécutable x64 ou ARM64. Ne lance rien.</summary>
        public static bool EstUnExe64(string chemin)
        {
            try
            {
                using var flux = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var pe = new System.Reflection.PortableExecutable.PEReader(flux);
                return pe.PEHeaders.IsExe
                       && pe.PEHeaders.CoffHeader.Machine is System.Reflection.PortableExecutable.Machine.Amd64 or System.Reflection.PortableExecutable.Machine.Arm64;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException) { return false; }
        }

        private bool Confirmee(TemoinBascule t) => LireEtat()?.Termine == t.Id;

        private Process? Lancer(string relatif, string empreinte, string? argument)
        {
            try
            {
                string exe = Resoudre(relatif);
                // Un fichier qui n'est pas un programme Windows ne se lance jamais : Windows peut ouvrir une boîte d'erreur
                // système (« application 16 bits »…) devant le joueur. C'est un launcher cassé, on revient en arrière.
                if (!EstUnProgramme(exe))
                {
                    Journal($"[Launcher] {Path.GetFileName(exe)} n'est pas un programme Windows : pas lancé.");
                    return null;
                }
                return DemarrerVerifie(relatif, empreinte, argument == null ? Array.Empty<string>() : new[] { argument });
            }
            catch (Exception e) when (e is IOException or Win32Exception or InvalidOperationException or ManifesteException)
            {
                // Un exe illisible (pas un programme) est un launcher cassé comme un autre.
                Journal($"[Launcher] {Path.GetFileName(relatif)} ne démarre pas : {e.Message}");
                return null;
            }
        }

        private Process? DemarrerVerifie(string relatif, string empreinte, IEnumerable<string> arguments)
        {
            string exe = Resoudre(relatif);
            // Le descripteur empêche l'écriture et le remplacement du fichier pendant la création du processus Windows.
            using var flux = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Convert.ToHexStringLower(SHA256.HashData(flux)) != empreinte)
                throw new IOException($"Empreinte invalide pour {relatif}.");
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = DossierLanceur };
            foreach (string argument in arguments) info.ArgumentList.Add(argument);
            return Demarrer(info);
        }

        /// <summary>Remet exactement ce qui a basculé, refuse ce contenu et note le retour à annoncer.</summary>
        private bool Revenir(TemoinBascule t)
        {
            string precedent = _r.SuffixePrecedent, annule = _r.SuffixeAnnule;
            for (int essai = 1; ; essai++)
            {
                try
                {
                    var etat = ExigerPlan(t);
                    VerifierPublication(t, verifierFraicheur: false);
                    VerifierSauvegardes(t);
                    t.RetourEnCours = true;
                    EcrireProgression(t);
                    foreach (FichierBascule f in t.Fichiers)
                    {
                        string cible = Resoudre(f.Chemin);
                        if (f.AvaitUnPrecedent)
                        {
                            if (File.Exists(cible) && (f.Empreinte.Length == 0 || Empreinte.DeFichier(cible) == f.Empreinte))
                                CopierDurablement(cible, cible + annule);
                            CopierDurablement(cible + precedent, cible, f.EmpreintePrecedente);
                        }
                        else if (File.Exists(cible) && Empreinte.DeFichier(cible) == f.Empreinte)
                            Remplacer(cible, cible + annule);
                    }
                    var refusees = Refusees();
                    if (etat.Actif.Preuve is { } ancienne) VerifierInstallation(LireListeSignee(ancienne, null));
                    if (!refusees.Contains(t.Contenu)) refusees.Add(t.Contenu);
                    Ecrire(FichierRefus, refusees);
                    Ecrire(FichierRetour, new RetourLanceur(t.VersionVers, t.VersionDe));
                    Terminer(t, etat, etat.Actif);
                    Journal($"[Launcher] Retour arrière du launcher : {t.VersionVers} → {t.VersionDe}.");
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManifesteException)
                {
                    if (essai >= _r.EssaisRetour)
                    {
                        Journal($"[Launcher] Retour arrière du launcher impossible : {e.Message}");
                        return false;
                    }
                    Thread.Sleep(_r.SondeBascule);   // l'exe qui vient de s'arrêter peut être encore tenu un instant
                }
            }
        }

        private ListeFichiers VerifierPublication(TemoinBascule t, string? dossierCatalogue = null, bool verifierFraicheur = true)
        {
            if (t.Preuve is not { } preuve)
                throw new IOException("Preuve de publication manquante.");
            dossierCatalogue ??= ExigerPlan(t).DossierCatalogue;
            var liste = LireListeSignee(preuve, verifierFraicheur ? dossierCatalogue : null);
            var signes = liste.Fichiers.ToDictionary(f => CheminSur.Cle(f.Chemin));
            var reserves = new[] { ExeDemarrage, FichierPlan, FichierActif }.Select(CheminSur.Cle).ToHashSet();
            string preparation = CheminSur.Cle(_r.DossierPreparation);
            if (signes.Keys.Any(c => reserves.Contains(c) || c == preparation || c.StartsWith(preparation + "/", StringComparison.Ordinal)
                || c.EndsWith(_r.SuffixePrecedent, StringComparison.OrdinalIgnoreCase) || c.EndsWith(_r.SuffixeAnnule, StringComparison.OrdinalIgnoreCase))
                || CheminSur.Cle(t.Preparation) != preparation || ContenuDe(liste) != t.Contenu || liste.Version != t.VersionVers
                || CheminSur.Cle(t.ExeApres) != CheminSur.Cle(AutoMiseAJour.ChoisirExe(liste, t.ExeAvant))
                || !Empreinte.EstValide(t.EmpreinteAvant) || t.Fichiers.Any(f =>
                    !signes.TryGetValue(CheminSur.Cle(f.Chemin), out var signe) || f.Empreinte != signe.Empreinte))
                throw new IOException("Le plan ne correspond pas à la publication signée.");
            return liste;
        }

        private ListeFichiers LireListeSignee(PreuveBascule preuve, string? dossierCatalogue)
        {
            if (_trousseau == null) throw new IOException("Trousseau de publication manquant.");
            var lecteur = new LecteurManifeste(_trousseau, new OptionsManifeste { ToleranceFutur = _r.ToleranceFutur });
            var maintenant = DateTimeOffset.UtcNow;
            var catalogue = lecteur.LirePaquets(preuve.Catalogue, preuve.Signature, null, maintenant);
            if (dossierCatalogue != null)
                ServiceDistribution.VerifierCatalogueAccepte(dossierCatalogue, catalogue, preuve.Catalogue, maintenant, _r.ToleranceFutur);
            var paquet = catalogue.Paquets.SingleOrDefault(p => p.Nom == _r.PaquetLauncher)
                ?? throw new IOException("Paquet du lanceur absent.");
            return lecteur.LireListe(paquet, preuve.Liste);
        }

        private FinBascule ReferenceInitiale(string exe, bool depuisInstallation = false)
        {
            string demarrage = Resoudre(ExeDemarrage);
            if (CheminSur.Cle(exe) == CheminSur.Cle(ExeDemarrage))
                throw new IOException("Le raccourci ne peut pas se relancer lui-même.");
            string source = depuisInstallation && !File.Exists(demarrage) ? Resoudre(exe) : demarrage;
            return new FinBascule(exe, Empreinte.DeFichier(source), null);
        }

        private FinBascule EntreeDe(FinBascule reference)
        {
            if (reference.Preuve is not { } preuve) return reference;
            var entree = EntreePubliee(LireListeSignee(preuve, null), reference.Exe)
                ?? throw new IOException("Le lanceur actif est absent de sa publication signée.");
            return new FinBascule(entree.Chemin, entree.Empreinte, preuve);
        }

        private static EntreeFichier? EntreePubliee(ListeFichiers liste, string exe)
            => liste.Fichiers.FirstOrDefault(f => CheminSur.Cle(f.Chemin) == CheminSur.Cle(exe));

        private EtatBascule ExigerPlan(TemoinBascule plan)
        {
            var etat = LireEtat();
            if (etat?.EmpreintePlan == null || etat.EmpreintePlan != plan.EmpreintePlan)
                throw new IOException("Plan de bascule différent du plan préparé.");
            return etat;
        }

        private void MigrerConfirmation(string exeInitial)
        {
            if (LireEtat() != null || EnAttente() is not { Preuve: not null } t) return;
            string chemin = Resoudre(FichierActif);
            if (!File.Exists(chemin) || Json.Lire<AncienneFin>(File.ReadAllBytes(chemin)).Id != t.Id) return;
            try { ConfirmerAncienPlan(t); }
            catch (Exception e) when (e is IOException or ManifesteException)
            {
                // Le premier lanceur peut toujours être vérifié par la copie du raccourci.
                var initial = ReferenceInitiale(exeInitial);
                VerifierEmpreinte(Resoudre(initial.Exe), initial.Empreinte);
                EcrireEtat(new EtatBascule(t.Id, initial, null, _dossierCatalogue));
            }
        }

        private bool EstSousAncienGardien(TemoinBascule t, string exeCourant)
            => Path.GetFullPath(exeCourant).Equals(Resoudre(t.ExeApres), StringComparison.OrdinalIgnoreCase)
                && Environment.GetCommandLineArgs().Contains(_r.ArgumentSousGardien, StringComparer.Ordinal);

        private void ConfirmerAncienPlan(TemoinBascule t)
        {
            var liste = VerifierPublication(t, dossierCatalogue: _dossierCatalogue);
            VerifierInstallation(liste);
            var fichier = EntreePubliee(liste, t.ExeApres)
                ?? throw new IOException("Le lanceur est absent de la publication signée.");
            var actif = new FinBascule(fichier.Chemin, fichier.Empreinte, t.Preuve);
            EcrireEtat(new EtatBascule(t.Id, actif, null, _dossierCatalogue));
            EcrireFinAncienne(t, actif);
        }

        internal void ActualiserRaccourci(string? exeCourant)
        {
            if (exeCourant == null) return;
            using var verrou = Verrou();
            if (!Prendre(verrou)) return;
            try
            {
                if (LireEtat() is not { EmpreintePlan: null, Actif.Preuve: not null } etat) return;
                var actif = EntreeDe(etat.Actif);
                string source = Resoudre(actif.Exe);
                if (!Path.GetFullPath(exeCourant).Equals(source, StringComparison.OrdinalIgnoreCase)) return;
                string demarrage = Resoudre(ExeDemarrage);
                if (!File.Exists(demarrage) || Empreinte.DeFichier(demarrage) != actif.Empreinte)
                    CopierDurablement(source, demarrage, actif.Empreinte);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ManifesteException)
            {
                // Un ancien bootstrap encore ouvert sera remplacé lors d'un prochain démarrage confirmé.
                Journal($"[Launcher] Raccourci non actualisé : {e.Message}");
            }
            finally { verrou.ReleaseMutex(); }
        }

        private void VerifierInstallation(ListeFichiers liste)
        {
            foreach (var f in liste.Fichiers)
                VerifierEmpreinte(Resoudre(f.Chemin), f.Empreinte);
        }

        private void VerifierSauvegardes(TemoinBascule t)
        {
            foreach (var f in t.Fichiers.Where(f => f.AvaitUnPrecedent))
                VerifierEmpreinte(Resoudre(f.Chemin + _r.SuffixePrecedent), f.EmpreintePrecedente);
            var exe = t.Fichiers.FirstOrDefault(f => CheminSur.Cle(f.Chemin) == CheminSur.Cle(t.ExeAvant));
            VerifierEmpreinte(Resoudre(t.ExeAvant + (exe == null ? "" : _r.SuffixePrecedent)), t.EmpreinteAvant);
        }

        private static void VerifierEmpreinte(string chemin, string? empreinte)
        {
            if (!Empreinte.EstValide(empreinte) || Empreinte.DeFichier(chemin) != empreinte)
                throw new IOException($"Empreinte invalide pour {Path.GetFileName(chemin)}.");
        }

        private static string EmpreinteApres(TemoinBascule t, ListeFichiers liste)
            => liste.Fichiers.FirstOrDefault(f => CheminSur.Cle(f.Chemin) == CheminSur.Cle(t.ExeApres))?.Empreinte ?? t.EmpreinteAvant;

        private void Terminer(TemoinBascule t, EtatBascule etat, FinBascule actif)
        {
            EcrireEtat(etat with { Termine = t.Id, Actif = actif, EmpreintePlan = null });
            EcrireFinAncienne(t, actif);
        }

        // Les raccourcis déjà installés peuvent encore tourner sous un ancien bootstrap.
        private void EcrireFinAncienne(TemoinBascule t, FinBascule actif)
        {
            try { Poser(FichierActif, Json.Ecrire(new AncienneFin(t.Id, actif.Exe, actif.Empreinte)), DossierLanceur); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Journal($"[Launcher] Ancien marqueur de confirmation non écrit : {e.Message}");
            }
        }

        private EtatBascule? LireEtat()
        {
            try { return Json.Lire<EtatBascule>(File.ReadAllBytes(Path.Combine(_dossierEtat, FichierActif))); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        }

        private void EcrireEtat(EtatBascule etat) => Poser(FichierActif, Json.Ecrire(etat), _dossierEtat);

        // ─── Après ──────────────────────────────────────────────────────────────────────────

        /// <summary>Le retour à annoncer, une seule fois.</summary>
        public RetourLanceur? PrendreRetour()
        {
            var r = Lire<RetourLanceur>(FichierRetour);
            if (r == null) return null;
            try { File.Delete(Path.Combine(Dossier, FichierRetour)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Journal($"[Launcher] Annonce du retour arrière non rangée : {e.Message}"); }
            return r;
        }

        /// <summary>Une installation refaite à la main repart de zéro : plus de refus, plus de mise à jour en attente.</summary>
        public void Reinitialiser()
        {
            string etat = Path.Combine(_dossierEtat, FichierActif);
            if (File.Exists(etat)) File.Delete(etat);
            foreach (string nom in new[] { FichierPlan, FichierActif })
                File.Delete(Path.Combine(DossierLanceur, nom));
            foreach (string nom in new[] { FichierTemoin, FichierConfirme, FichierRefus, FichierRetour })
            {
                try { File.Delete(Path.Combine(Dossier, nom)); }
                catch (DirectoryNotFoundException) { return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Journal($"[Launcher] {nom} non remis à zéro : {e.Message}"); }
            }
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────

        private string Resoudre(string relatif) => CheminSur.Resoudre(DossierLanceur, relatif);

        private byte[]? LirePlan()
        {
            try { return File.ReadAllBytes(Resoudre(FichierPlan)); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private List<string> Refusees() => Lire<List<string>>(FichierRefus) ?? new List<string>();

        private T? Lire<T>(string nom) where T : class
        {
            try
            {
                string chemin = Path.Combine(Dossier, nom);
                return File.Exists(chemin) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(chemin), Json.Options) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }

        private string LireTexte(string nom)
        {
            try
            {
                string chemin = Path.Combine(Dossier, nom);
                return File.Exists(chemin) ? File.ReadAllText(chemin).Trim() : "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
        }

        private void Ecrire<T>(string nom, T valeur) => Poser(nom, Json.Ecrire(valeur));

        private void EcrireTexte(string nom, string texte) => Poser(nom, Encoding.UTF8.GetBytes(texte));

        private void Poser(string nom, byte[] octets, string? dossier = null)
        {
            dossier ??= Dossier;
            Directory.CreateDirectory(dossier);
            string chemin = CheminSur.Resoudre(dossier, nom);
            using (var flux = new FileStream(chemin + ".tmp", FileMode.Create, FileAccess.Write))
            {
                flux.Write(octets);
                flux.Flush(flushToDisk: true);
            }
            Remplacer(chemin + ".tmp", chemin);
        }

        internal static void CopierDurablement(string source, string cible, string? empreinte = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cible)!);
            string temp = cible + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var entree = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var sortie = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                {
                    entree.CopyTo(sortie);
                    sortie.Flush(flushToDisk: true);
                }
                if (empreinte != null && Empreinte.DeFichier(temp) != empreinte)
                    throw new IOException($"Empreinte invalide pour {Path.GetFileName(cible)}.");
                // Le fichier source du renommage est voisin de la cible : la cible n'est jamais absente.
                Remplacer(temp, cible);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        private static void Remplacer(string source, string cible)
        {
            if (!OperatingSystem.IsWindows())
            {
                File.Move(source, cible, overwrite: true);
                return;
            }
            const uint RemplacerExistant = 0x1, EcritureImmediate = 0x8;
            if (!MoveFileEx(source, cible, RemplacerExistant | EcritureImmediate))
                throw new IOException($"Impossible de remplacer {Path.GetFileName(cible)}.",
                    new Win32Exception(Marshal.GetLastWin32Error()));
        }

        [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileEx(string source, string cible, uint options);

        private Mutex Verrou()
        {
            string cle = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Dossier).ToUpperInvariant())));
            return new Mutex(false, "Astresang.Bascule." + cle);
        }

        private static bool Prendre(Mutex verrou)
        {
            try { return verrou.WaitOne(0); }
            catch (AbandonedMutexException) { return true; }
        }

        private static int Milli(TimeSpan t) => (int)t.TotalMilliseconds;

        private static bool AttendreFin(int pid, TimeSpan attente)
        {
            if (pid <= 0 || pid == Environment.ProcessId) return true;
            try { using var p = Process.GetProcessById(pid); return p.WaitForExit(Milli(attente)); }
            catch (ArgumentException) { return true; }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception) { return false; }
        }
    }
}
