using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;

namespace Astresang.Launcher
{
    /// <summary>
    /// El lanzador: una ventana y nada más.
    ///
    /// Es el ejecutable que se reparte a los jugadores, así que lo que NO lleva dentro importa
    /// tanto como lo que lleva: ni base de datos, ni mapas, ni manejadores de protocolo, ni
    /// catálogo de efectos. Sólo la interfaz, el arranque del cliente de Dofus y el cliente del
    /// canal de mando.
    ///
    /// Y sobre todo: cerrarlo no apaga nada. El servidor es otro proceso, con su propia vida y con
    /// los jugadores que tenga dentro.
    /// </summary>
    /// <remarks>
    /// Ya no abre la ventana en un hilo aparte. Con Windows Forms hacía falta un hilo STA propio
    /// para que el bucle de mensajes no se enredara con el arranque asíncrono; Avalonia tiene su
    /// propio bucle y lo correcto es dárselo al hilo principal. Lo que había antes de abrirla
    /// —comprobar que no hay otro lanzador, levantar el relé si el servidor es remoto y arrancar
    /// el servidor de al lado si hace falta— sigue igual y sigue yendo primero.
    /// </remarks>
    internal static class Program
    {
        /// <summary>Cómo se llama el ejecutable del servidor, que vive al lado.</summary>
        public const string EjecutableDelServidor = "Astresang Server.exe";

        [STAThread]
        private static int Main(string[] args)
        {
            // Lot L01 : le gardien d'une mise à jour (copie de l'ancien launcher) passe avant tout ; il lit les réglages
            // du launcher qu'il garde, pas ceux de son propre dossier, et n'ouvre ni fenêtre ni verrou.
            if (GarderLaMiseAJour(args) is int codeGardien) return codeGardien;
            if (string.Equals(Path.GetFileName(Environment.ProcessPath), Distribution.Bascule.ExeDemarrage, StringComparison.OrdinalIgnoreCase))
            {
                string dossier = AppContext.BaseDirectory;
                var repere = Installation.RepereInstallation.Lire(dossier, Installation.ReglagesInstallation.Charger(dossier));
                try
                {
                    if (repere != null && new Distribution.Bascule(dossier).DemarrerDepuisRaccourci(repere.Exe, args)) return 0;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or Astresang.Manifeste.ManifesteException
                                          or System.ComponentModel.Win32Exception)
                {
                    Console.WriteLine($"[Launcher] Démarrage depuis le raccourci impossible : {e.Message}");
                }
                Avertir(Socle.TextesLanceur.Actuels.T("demarrage.reparerLanceur"));
                return 1;
            }

            // Recette DL-17 : le petit journal du launcher (DL-15) recopie la console ; une nouvelle version démarrée par
            // l'auto-mise à jour (DL-08) attend la fin de l'ancienne ; --installer / --desinstaller (DL-11) passent avant tout.
            Rapports.JournalLanceur.Actuel.RecopierLaConsole();
            var distribution = Distribution.ReglagesDistribution.Charger();
            Distribution.AutoMiseAJour.AttendreAncien(args, distribution.ArgumentApresMaj, distribution.AttenteAncien);
            if (Installation.PointEntree.Traiter(args, plan => ConfirmerDesinstallation(plan.ARetirer.Count)) is int codeInstallation)
                return codeInstallation;

            string dossierExe = AppContext.BaseDirectory;
            bool installe = Installation.PointEntree.EstInstalle(dossierExe);
            if (installe)
            {
                _bascule = new Distribution.Bascule(dossierExe, distribution);
                // Le gardien n'a pas pu finir (PC éteint) : une version jamais confirmée compte ses démarrages.
                if (Array.IndexOf(args, distribution.ArgumentSousGardien) < 0)
                {
                    try
                    {
                        if (_bascule.ReprendreAuDemarrage()) return 0;
                        if (_bascule.CompterDemarrage() is { } ancien)
                            return _bascule.DemarrerDepuisRaccourci(Path.GetFileName(ancien), args) ? 0 : 1;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                              or System.ComponentModel.Win32Exception or Astresang.Manifeste.ManifesteException)
                    {
                        Console.WriteLine($"[Launcher] Reprise de la bascule impossible : {e.Message}");
                        return 1;
                    }
                }
                PrendreLeRetour(dossierExe);
            }
            else if (Installation.AssistantInstallation.AProposer(dossierExe, Installation.PaquetJoueur.Est,
                                                                  Installation.ReglagesInstallation.Charger(dossierExe)))
            {
                return Installer(args, distribution);
            }

            // Lo primero: el nombre del candado, los puertos y el fichero de preferencias salen
            // del instancia.json de esta copia. Mal escrito, se dice y no se arranca: seguir con
            // los valores de siempre sería hablarle al servidor de otra copia.
            try
            {
                _ = Instancia.Actual;
            }
            catch (Exception ex)
            {
                _bascule?.Confirmer(Environment.ProcessPath); // un réglage de ce PC, pas une version cassée du launcher
                Console.WriteLine(Socle.TextesLanceur.Actuels.Journal("erreur", ex.Message));
                try { MessageBoxW(IntPtr.Zero, ex.Message, "Astresang", 0x10); } catch { }
                return 1;
            }

            // Étape D1b-207 : « --jouer <compte> » (raccourcis du bureau), et le canal propre à cette copie.
            string? compteDemande = Lancement.JouerParRaccourci.Lire(args, distribution.ArgumentJouer, distribution.LongueurMaxCompte);
            string canalJouer = Instancia.Actual.Candado(distribution.CanalJouer);

            if (!Contract.CogerElSitio("AstresangLanzador"))
            {
                _bascule?.Confirmer(Environment.ProcessPath); // il démarre bien : c'est la place qui est prise
                // Étape D1b-207 : le launcher déjà ouvert entre avec ce compte et lance le jeu à notre place.
                if (compteDemande != null)
                {
                    bool relaye = Lancement.JouerParRaccourci.Relayer(canalJouer, compteDemande, distribution.DelaiRelaisJouer);
                    Console.WriteLine(Socle.TextesLanceur.Actuels.Journal(relaye ? "raccourciRelaye" : "raccourciNonRelaye", compteDemande));
                }
                // Y se le pone delante, que es lo que espera quien acaba de hacer doble clic.
                // Escribir en una consola que no existe -- esto es un WinExe -- era lo mismo que
                // cerrarse sin decir nada.
                bool traido = ElQueYaEstaba.PonerloDelante();
                Console.WriteLine(traido
                    ? Socle.TextesLanceur.Actuels.Journal("premierPlan")
                    : Socle.TextesLanceur.Actuels.Journal("dejaOuvert"));
                return 0;
            }

            // DL-16 (L0, cahier 11.2) : avant tout, et en arrière-plan, que l'antivirus voie le code du jeu pendant que
            // le joueur choisit son compte, et non après, une DLL après l'autre, jeu sur écran blanc (Precalentado.cs).
            var reglages = Socle.ReglagesLanceur.Actuels;
            NouvelleFenetre = ChoixDeFenetre(args, Installation.PaquetJoueur.Est ? reglages.FenetrePaquetJoueur : reglages.FenetreParDefaut);
            Precalentado.Registro.Escribir(Socle.TextesLanceur.Actuels.Journal("ouvert"));
            if (Lancement.ReglagesRapides.Actuels.PrechauffageAuDemarrage) Precalentado.Lanzar("demarrage");

            // Étape D1b-207 : la demande de ce démarrage, puis l'écoute de celles des démarrages suivants.
            if (compteDemande != null && !NouvelleFenetre)
                Console.WriteLine(Socle.TextesLanceur.Actuels.Journal("raccourciAncienneFenetre", compteDemande));
            else if (compteDemande != null) DeposerDemandeJouer(compteDemande);
            using var ecouteJouer = NouvelleFenetre
                ? Lancement.JouerParRaccourci.Ecouter(canalJouer, distribution.LongueurMaxCompte, DeposerDemandeJouer,
                    erreur => Console.WriteLine(Socle.TextesLanceur.Actuels.Journal("raccourciEcouteErreur", erreur)))
                : null;

            try
            {
                // Lot L01 (INV-153) : avant le relais, l'adresse et les empreintes du serveur portées par la liste signée.
                if (installe && Distribution.ServiceDistribution.SiConfiguree(dossierExe) is { } service)
                    Distribution.RelaisSigne.Actuel = Task.Run(() => Distribution.RelaisSigne.LireAsync(service, distribution.DelaiRelais)).GetAwaiter().GetResult();

                if (!UI.LauncherPreferences.ServerIsLocal)
                {
                    try
                    {
                        Network.RemoteRelay.Start(UI.LauncherPreferences.ServerHost, UI.LauncherPreferences.EmpreintesTls);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine(Socle.TextesLanceur.Actuels.Journal("relaisErreur", UI.LauncherPreferences.ServerHost, ex.Message));
                        _bascule?.Confirmer(Environment.ProcessPath); // des ports pris sur ce PC, pas une version cassée
                        Avertir(Socle.TextesLanceur.Actuels.T("demarrage.relais"));
                        return 1;
                    }
                    Console.WriteLine(Socle.TextesLanceur.Actuels.Journal("relaisActif", UI.LauncherPreferences.ServerHost));
                }

                // Sólo cuando el servidor es el de esta máquina. En remoto el relé ya está
                // escuchando en los puertos de esta copia (5555, 6337, 8888 y 15881 si no tiene
                // instancia.json), así que arrancar aquí un servidor local
                // deja a los dos peleándose por los mismos cuatro puertos: el que ate el segundo
                // falla, y cuál de los dos sea depende del reloj.
                //
                // DL-16 (L3) : et on ne l'attend plus avant d'ouvrir la fenêtre. Attendre fenêtre fermée, c'étaient
                // 7,7 s sans rien à l'écran (mesuré le 16/10/2026). La fenêtre s'ouvre tout de suite, point rouge et
                // « Jouer » éteint jusqu'à ce que le serveur réponde ; ce qui a besoin de lui (comptes mémorisés,
                // « Jouer ») attend Lancement.DemarrageServeur.Actuel.Pret. Réglage fenetre.immediate_* .
                if (UI.LauncherPreferences.ServerIsLocal)
                {
                    PreparerServeur(Lancement.ReglagesRapides.Actuels.FenetreImmediate(NouvelleFenetre),
                                    AsegurarQueHayServidor, Lancement.DemarrageServeur.Actuel = new Lancement.DemarrageServeur())
                        .GetAwaiter().GetResult();
                }

                Precalentado.Registro.Escribir(Socle.TextesLanceur.Actuels.Journal("fenetreOuverture"));
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
                if (_fenetreOuverte) _bascule?.Confirmer(Environment.ProcessPath); // fermée normalement : il marche
                Console.WriteLine(Socle.TextesLanceur.Actuels.Journal("fenetreFermee"));
                return 0;
            }
            finally
            {
                Network.RemoteRelay.Stop();
                Contract.SoltarElSitio();
            }
        }

        // ─── Lot L01 : installer, garder une mise à jour, revenir en arrière ───────────────

        /// <summary>L'assistant de « Où installer Astresang ? », quand c'est lui qui s'ouvre.</summary>
        internal static Installation.AssistantInstallation? Assistant { get; private set; }

        /// <summary>Ce que la fenêtre dit à l'ouverture (retour arrière du launcher), ou vide.</summary>
        internal static string AnnonceAuDemarrage { get; private set; } = "";

        private static Distribution.Bascule? _bascule;
        private static bool _fenetreOuverte;
        private static Timer? _confirmation;

        /// <summary>La fenêtre s'est ouverte : si elle tient quelques secondes, la mise à jour du launcher est acquise.</summary>
        internal static void FenetreOuverte()
        {
            _fenetreOuverte = true;
            if (_bascule is not { } bascule) return;
            _confirmation = new Timer(_ =>
            {
                bascule.Confirmer(Environment.ProcessPath);
                bascule.ActualiserRaccourci(Environment.ProcessPath);
            }, null,
                Distribution.ReglagesDistribution.Charger().ConfirmerApres, Timeout.InfiniteTimeSpan);
        }

        private static int? GarderLaMiseAJour(string[] args)
        {
            // L'argument vient de l'exe qui nous a copiés : lu dans les réglages embarqués, puis ceux du launcher gardé.
            int i = Array.IndexOf(args, Distribution.ReglagesDistribution.Charger().ArgumentGardien);
            if (i < 0 || i + 2 >= args.Length) return null;
            string dossier = args[i + 1];
            if (!int.TryParse(args[i + 2], out int pid)) return 1;
            Rapports.JournalLanceur.Actuel = Rapports.JournalLanceur.Depuis(Rapports.ReglagesRapports.Charger(dossier));
            var journal = Rapports.JournalLanceur.Actuel;
            journal.RecopierLaConsole();
            try
            {
                var issue = new Distribution.Bascule(dossier).Garder(pid);
                Console.WriteLine($"[Launcher] Garde de la mise à jour : {issue}.");
                return issue == Distribution.IssueBascule.RetourImpossible ? 1 : 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Launcher] Garde de la mise à jour interrompue : {ex.GetType().Name} : {ex.Message}");
                return 1;
            }
        }

        /// <summary>Un retour arrière du launcher : dit au joueur, et rangé pour l'équipe (part avec le prochain jeton).</summary>
        private static void PrendreLeRetour(string dossier)
        {
            if (_bascule?.PrendreRetour() is not { } retour) return;
            var t = Socle.TextesLanceur.Actuels;
            AnnonceAuDemarrage = t.T("demarrage.retour", retour.VersionDe, retour.VersionVers);
            var r = Rapports.ReglagesRapports.Charger(dossier);
            if (!r.EnvoiAutomatique) return;
            string paquet = Distribution.ReglagesDistribution.Charger(dossier).PaquetLauncher;
            new Rapports.EnvoiRapports(reglages: r).Garder(r.RouteRetourArriere, new System.Collections.Generic.Dictionary<string, object?>
            {
                ["versionDe"] = paquet + " " + retour.VersionDe,
                ["versionVers"] = paquet + " " + retour.VersionVers,
                ["motif"] = t.T("demarrage.retourMotif", retour.VersionDe, retour.VersionVers),
                ["versionLauncher"] = retour.VersionVers,
                ["langue"] = Socle.ReglagesLanceur.Actuels.Langue,
            });
        }

        /// <summary>Le seul écran d'un exe neuf ; installé, il ouvre le launcher installé (qui attend notre fin).</summary>
        private static int Installer(string[] args, Distribution.ReglagesDistribution distribution)
        {
            Assistant = new Installation.AssistantInstallation();
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            if (Assistant.Faite is not { } faite) return 0;
            if (Relancer(faite.Exe, faite.DossierLauncher, distribution)) return 0;
            Avertir(Socle.TextesLanceur.Actuels.T("demarrage.installeNonLance", faite.Exe));
            return 1;
        }

        private static bool Relancer(string exe, string dossier, Distribution.ReglagesDistribution distribution)
        {
            try
            {
                var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = dossier };
                info.ArgumentList.Add(distribution.ArgumentApresMaj);
                info.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                using var p = Process.Start(info);
                return p != null;
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
            {
                Console.WriteLine($"[Launcher] {Path.GetFileName(exe)} non démarré : {ex.Message}");
                return false;
            }
        }

        private static void Avertir(string phrase)
        {
            try { _ = MessageBoxW(IntPtr.Zero, phrase, Socle.TextesLanceur.Actuels.T("demarrage.titre"), 0x30); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { Console.WriteLine(phrase); }
        }

        // ─── Étape D1b-207 : les demandes « --jouer » ───────────────────────────────────────

        private static readonly object _verrouJouer = new();
        private static string? _demandeEnAttente;
        private static Action<string>? _recevoirJouer;

        /// <summary>Une demande (ce démarrage ou un suivant) : à la fenêtre si elle écoute, sinon gardée pour son ouverture.</summary>
        internal static void DeposerDemandeJouer(string compte)
        {
            Action<string>? recevoir;
            lock (_verrouJouer)
            {
                recevoir = _recevoirJouer;
                if (recevoir == null) _demandeEnAttente = compte; // la plus récente gagne
            }
            recevoir?.Invoke(compte);
        }

        /// <summary>La fenêtre ouverte écoute les demandes ; rend celle qui attendait (ou null).</summary>
        internal static string? BrancherDemandesJouer(Action<string> recevoir)
        {
            lock (_verrouJouer)
            {
                _recevoirJouer = recevoir;
                string? d = _demandeEnAttente;
                _demandeEnAttente = null;
                return d;
            }
        }

        /// <summary>Si la fenêtre ouverte est la nouvelle (DL-02) ou l'ancienne.</summary>
        public static bool NouvelleFenetre { get; private set; }

        /// <summary>
        /// La fenêtre à ouvrir : <c>--nouvelle-fenetre</c> ou <c>--ancienne-fenetre</c> passent devant le réglage
        /// <c>fenetre.par_defaut</c> (« nouvelle » depuis D1b-165).
        /// </summary>
        public static bool ChoixDeFenetre(string[] args, string parDefaut)
        {
            foreach (string a in args)
            {
                if (string.Equals(a, "--nouvelle-fenetre", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(a, "--ancienne-fenetre", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return string.Equals(parDefaut, "nouvelle", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>La question avant de désinstaller (sans --oui) : textes <c>desinstallation.*</c>, boîte de Windows.</summary>
        private static bool ConfirmerDesinstallation(int fichiers)
        {
            var t = Socle.TextesLanceur.Actuels;
            try { return MessageBoxW(IntPtr.Zero, t.T("desinstallation.question", fichiers), t.T("desinstallation.titre"), 0x4 | 0x20) == 6; }
            catch { return false; }
        }

        public static AppBuilder BuildAvaloniaApp()
            => AppBuilder.Configure<App>()
                .UsePlatformDetect()

                .LogToTrace();

        /// <summary>
        /// Si no hay servidor escuchando, arranca el de al lado y espera a que conteste.
        ///
        /// Esperar importa: el mod del cliente decide UNA sola vez, al inicializarse, si redirige al
        /// emulador, sondeando el puerto de mando con 100 ms de paciencia. Si en ese instante no hay
        /// nadie, el cliente no da ningún error —se conecta a los servidores de Ankama—, así que más
        /// vale que la ventana no se abra hasta que haya alguien al otro lado.
        /// </summary>
        /// <summary>
        /// La recherche ou le démarrage du serveur d'à côté (<paramref name="asegurar"/>) : en arrière-plan si la fenêtre
        /// s'ouvre tout de suite (<paramref name="immediate"/>), sinon avant elle, comme avant DL-16. Dans les deux cas,
        /// <paramref name="demarrage"/> devient « prêt » quand c'est fini.
        /// </summary>
        /// <returns>Une tâche finie tout de suite si <paramref name="immediate"/> ; sinon celle du démarrage.</returns>
        internal static Task PreparerServeur(bool immediate, Func<Task> asegurar, Lancement.DemarrageServeur demarrage)
        {
            if (!immediate) return demarrage.Faire(asegurar);
            demarrage.Commencer(asegurar);
            return Task.CompletedTask;
        }

        private static async Task AsegurarQueHayServidor()
        {
            var rapides = Lancement.ReglagesRapides.Actuels;

            // DL-16 (L2) : le verrou du serveur dit en millisecondes si son processus existe, même s'il lit encore ses
            // cartes et ne répond pas en HTTP. Sonder un port fermé coûtait 2 s (Windows réessaie avant d'abandonner),
            // à CHAQUE démarrage à froid, avant même de lancer le serveur.
            if (Lancement.DemarrageServeur.ProcessusDuServeur(rapides.VerrouServeur))
            {
                Precalentado.Registro.Escribir(Socle.TextesLanceur.Actuels.Journal("attenteServeur"));
                bool contesta = await Task.Run(() => Network.ControlClient.EsperarAlServidor(Network.ControlClient.PlazoDeArranque));
                Precalentado.Registro.Escribir(contesta ? Socle.TextesLanceur.Actuels.Journal("serveurRepond") : Socle.TextesLanceur.Actuels.Journal("serveurMuet"));
                return;
            }

            if (Network.ControlClient.ServidorVivo())
            {
                Precalentado.Registro.Escribir(Socle.TextesLanceur.Actuels.Journal("serveurExistant"));
                return;
            }

            string? aquí = Path.GetDirectoryName(Environment.ProcessPath ?? "");
            string servidor = Path.Combine(aquí ?? "", EjecutableDelServidor);
            if (!File.Exists(servidor))
            {
                // Que no esté no es un error del que haya que morirse: un jugador con sólo el
                // lanzador es el caso normal el día que el servidor esté en otra máquina. La
                // ventana ya sabe enseñar «fuera de línea» y dejar los botones apagados.
                Console.WriteLine(Socle.TextesLanceur.Actuels.Journal("serveurAbsent", EjecutableDelServidor));
                return;
            }

            Precalentado.Registro.Escribir(Socle.TextesLanceur.Actuels.Journal("demarrageServeur"));
            try
            {
                // Suelto de verdad: lo arranca el sistema, sin heredar la consola ni los
                // descriptores del lanzador, así que cerrar el lanzador después no se lo lleva por
                // delante.
                Process.Start(new ProcessStartInfo
                {
                    FileName = servidor,
                    WorkingDirectory = aquí ?? "",
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine(Socle.TextesLanceur.Actuels.Journal("demarrageServeurErreur", ex.Message));
                return;
            }

            // Con paciencia: el servidor lee la base, los managers y los mapas antes de abrir un
            // solo puerto, y eso son varios segundos en frío.
            if (!await Task.Run(() => Network.ControlClient.EsperarAlServidor(Network.ControlClient.PlazoDeArranque)))
            {
                Precalentado.Registro.Escribir(Socle.TextesLanceur.Actuels.Journal("serveurMuet"));
            }
            else
            {
                Precalentado.Registro.Escribir(Socle.TextesLanceur.Actuels.Journal("serveurRepond"));
            }
        }

        // ─── El cierre ──────────────────────────────────────────────────────────────────────

        private static int _yaPedido;

        /// <summary>
        /// La ventana avisa de que se ha cerrado. Ya no apaga nada.
        ///
        /// Aquí estaba el cable. Esto llamaba a un RequestShutdown que paraba los cinco servicios,
        /// así que cerrar la ventana echaba del juego a todo el que estuviera dentro.
        /// </summary>
        public static void RequestShutdown(string motivo)
        {
            if (Interlocked.Exchange(ref _yaPedido, 1) != 0) return;
            Console.WriteLine(Socle.TextesLanceur.Actuels.Journal("fermeture", motivo));
        }

        /// <summary>El registro de depuración del lanzador, que es corto y va a su consola.</summary>
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int MessageBoxW(IntPtr ventana, string texto, string titulo, uint tipo);

        public static void LogDebug(string mensaje)
            => Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {mensaje}");
    }
}
