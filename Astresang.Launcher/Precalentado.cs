using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Lancement;
using Microsoft.Win32.SafeHandles;

namespace Astresang.Launcher
{
    /// <summary>Ce qu'un préchauffage a fait (journal et mesures).</summary>
    public sealed record ResultatPrechauffage(int Faits, int Total, long Millisecondes, long PlusLentMs);

    /// <summary>
    /// Laisse le code du jeu « vu » par l'antivirus avant que le jeu le charge (correction L0, cahier 11.2).
    /// </summary>
    /// <remarks>
    /// Repris de la branche <c>launcher-rapide</c> (étape DL-16). Mesuré le 16/10/2026 (mission 7) : à froid, le jeu
    /// restait 10 à 35 s sur un écran blanc à charger les DLL du mod une par une ; le fil principal attendait dans
    /// <c>NtCreateSection</c> (sous <c>LoadLibraryExW</c>) : Windows Defender analyse chaque DLL quand sa section
    /// d'image est créée, pas quand on la lit (lire 387 Mo à l'avance ne servait à rien).
    ///
    /// On fait donc comme le chargeur de Windows : ouvrir chaque DLL et créer sa section d'image exécutable, sans la
    /// projeter ni rien exécuter, puis la fermer. En parallèle : 239 fichiers en 1,2 s avec 32 fils, contre ~10 s en
    /// série dans le jeu ; le jeu charge ensuite ce passage en 1,8 s, comme à chaud. Aucun réglage de Windows : vaut
    /// sur le PC de n'importe quel joueur. Si tout est déjà connu de l'antivirus, quelques dixièmes.
    ///
    /// Réglages : <c>prechauffage.*</c> de <c>Lancement\lancement-rapide.json</c> (dossiers, fils, quand).
    /// </remarks>
    internal static class Precalentado
    {
        private static int _enMarcha;

        /// <summary>Le dernier préchauffage terminé (null tant qu'aucun ne l'est).</summary>
        public static ResultatPrechauffage? Dernier { get; private set; }

        /// <summary>Le lance en arrière-plan, s'il n'est pas déjà en cours. Ne bloque jamais l'appelant.</summary>
        /// <param name="pourquoi">« demarrage » ou « jouer » (journal).</param>
        /// <param name="dossierDuJeu">Le dossier de <c>Dofus.exe</c> ; null : celui que le launcher trouve.</param>
        public static void Lanzar(string pourquoi, string? dossierDuJeu = null)
        {
            var r = ReglagesRapides.Actuels;
            if (!OperatingSystem.IsWindows() || !r.Prechauffage) return;
            if (Interlocked.Exchange(ref _enMarcha, 1) != 0) return;

            var fil = new Thread(() =>
            {
                try
                {
                    string dossier = dossierDuJeu ?? DossierDuJeu();
                    if (dossier.Length == 0) return;
                    var res = Hacer(dossier, r);
                    Dernier = res;
                    if (res.Faits == 0) return; // pas un vrai dossier de jeu (rien de chargeable) : rien à dire
                    Registro.Escribir($"Préchauffage ({pourquoi}) : {res.Faits}/{res.Total} fichiers en {res.Millisecondes} ms " +
                                      $"(le plus lent {res.PlusLentMs} ms).");
                }
                catch (Exception ex) { Registro.Escribir($"Préchauffage ({pourquoi}) : échec, {ex.Message}"); }
                finally { Volatile.Write(ref _enMarcha, 0); }
            })
            {
                IsBackground = true,
                Name = "Precalentado",
                Priority = ThreadPriority.BelowNormal,
            };
            fil.Start();
        }

        /// <summary>
        /// Le dossier du jeu que la fenêtre ouverte lancera (nouvelle : <see cref="Installation.ChercheurClient"/> ;
        /// ancienne : <see cref="LauncherService.ResolveClient"/>), sinon celui de l'autre ; vide s'il n'y en a pas.
        /// </summary>
        private static string DossierDuJeu()
        {
            static string Nouveau()
            {
                try { var r = new Installation.ChercheurClient().Chercher(); return r.Trouve ? r.Chemin : ""; }
                catch { return ""; }
            }
            static string Ancien()
            {
                try { return LauncherService.ResolveClient(); }
                catch { return ""; }
            }

            string exe = Program.NouvelleFenetre ? Nouveau() : Ancien();
            if (exe.Length == 0) exe = Program.NouvelleFenetre ? Ancien() : Nouveau();
            return exe.Length == 0 ? "" : Path.GetDirectoryName(exe) ?? "";
        }

        /// <summary>Préchauffe <paramref name="dossierDuJeu"/> tout de suite (sur ce fil) et dit ce qui a été fait.</summary>
        public static ResultatPrechauffage Hacer(string dossierDuJeu, ReglagesRapides r)
        {
            List<string> fichiers = Ficheros(dossierDuJeu, r.DossiersPrechauffes);
            var chrono = Stopwatch.StartNew();
            int faits = 0;
            long plusLent = 0;
            Parallel.ForEach(fichiers, new ParallelOptions { MaxDegreeOfParallelism = r.FilsPrechauffage }, fichier =>
            {
                var un = Stopwatch.StartNew();
                if (CrearSeccion(fichier)) Interlocked.Increment(ref faits);
                long ms = un.ElapsedMilliseconds;
                long avant;
                do { avant = Interlocked.Read(ref plusLent); }
                while (ms > avant && Interlocked.CompareExchange(ref plusLent, ms, avant) != avant);
            });
            return new ResultatPrechauffage(faits, fichiers.Count, chrono.ElapsedMilliseconds, plusLent);
        }

        /// <summary>Les fichiers à préchauffer : ceux des dossiers réglés, sans doublon ; un dossier absent est sauté.</summary>
        internal static List<string> Ficheros(string dossierDuJeu, IReadOnlyList<DossierPrechauffe> dossiers)
        {
            var liste = new List<string>();
            foreach (var d in dossiers)
            {
                string chemin = Path.Combine(dossierDuJeu, d.Chemin.Replace('/', Path.DirectorySeparatorChar));
                if (!Directory.Exists(chemin)) continue;
                try
                {
                    liste.AddRange(Directory.EnumerateFiles(chemin, d.Motif,
                        d.SousDossiers ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return liste.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static bool CrearSeccion(string fichero)
        {
            if (!OperatingSystem.IsWindows()) return false;
            using SafeFileHandle h = CreateFileW(fichero, GenericRead | GenericExecute, FileShareRead | FileShareDelete,
                                                 IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (h.IsInvalid) return false;
            IntPtr section = CreateFileMappingW(h, IntPtr.Zero, PageExecuteRead | SecImage, 0, 0, null);
            if (section == IntPtr.Zero) return false;
            CloseHandle(section);
            return true;
        }

        private const uint GenericRead = 0x80000000, GenericExecute = 0x20000000;
        private const uint FileShareRead = 1, FileShareDelete = 4, OpenExisting = 3;
        private const uint PageExecuteRead = 0x20, SecImage = 0x1000000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string nom, uint acces, uint partage, IntPtr securite,
                                                         uint disposition, uint drapeaux, IntPtr modele);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileMappingW(SafeFileHandle fichier, IntPtr securite, uint protection,
                                                        uint haut, uint bas, string? nom);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);

        /// <summary>
        /// Le journal horodaté du launcher (<c>%APPDATA%\Astresang\lanzador.log</c>, un par copie), pour mesurer son ouverture.
        /// </summary>
        /// <remarks>Seulement des temps et des faits du launcher : jamais un compte, un jeton ni un chemin personnel.</remarks>
        internal static class Registro
        {
            private static readonly object Verrou = new();

            /// <summary>Le dossier du journal ; null : <c>%APPDATA%\Astresang</c> (les tests en donnent un autre).</summary>
            public static string? Dossier { get; set; }

            public static string Chemin
            {
                get
                {
                    string dossier = Dossier ?? UI.LauncherPreferences.Carpeta;
                    return Path.Combine(dossier, Instancia.Actual.FicheroDelPerfil(ReglagesRapides.Actuels.FichierJournal));
                }
            }

            public static void Escribir(string message)
            {
                string ligne = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}";
                Console.WriteLine(ligne);
                try
                {
                    lock (Verrou)
                    {
                        string chemin = Chemin;
                        Directory.CreateDirectory(Path.GetDirectoryName(chemin)!);
                        var info = new FileInfo(chemin);
                        if (info.Exists && info.Length > ReglagesRapides.Actuels.TailleMaxJournal)
                            File.Move(chemin, chemin + ".1", overwrite: true);
                        File.AppendAllText(chemin, ligne + Environment.NewLine);
                    }
                }
                catch { }
            }
        }
    }
}
