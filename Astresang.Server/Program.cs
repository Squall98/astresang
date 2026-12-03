using Astresang.Launcher;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Network;
using Astresang.Server.Handlers;

namespace Astresang.Server
{
    class Program
    {
        // Los puertos de ESTA copia: los de siempre (8888, 15881, 5555, 5556, 6337) o los de su
        // instancia.json. Propiedades y no campos: un fichero mal escrito tiene que dar su error
        // dentro del try de Main, no reventar el constructor estático de Program antes de nada.
        public static int haapiPort => Instancia.Actual.PuertoHaapi;
        public static int port => Instancia.Actual.PuertoZaap;
        public static int gamePort => Instancia.Actual.PuertoJuego;
        public static int gameNodePort => Instancia.Actual.PuertoNodo;
        public static int chatPort => Instancia.Actual.PuertoChat;

        private static readonly object LogLock = new object();

        /// <summary>
        /// El servidor. Sin ventanas: desde que el lanzador es otro ejecutable, aquí dentro no
        /// queda ni una línea de WinForms.
        ///
        /// Antes esto arrancaba los cinco servicios y después abría la ventana del lanzador, y la
        /// vida del proceso quedaba enchufada al ciclo de vida de un Form: cerrar la ventana
        /// llamaba a RequestShutdown y se apagaba todo, con los jugadores que hubiera dentro.
        /// </summary>
        static async Task Main(string[] args)
        {
            ConsoleLogBuffer.Initialize();

            // Antes que el candado: su nombre sale de aquí, y un instancia.json mal escrito tiene
            // que parar el arranque diciendo por qué, no seguir con los puertos de otro.
            try
            {
                _ = Instancia.Actual;
            }
            catch (Exception ex)
            {
                Environment.ExitCode = 1;
                string failure = StartupFailure(ex);
                Console.WriteLine(failure);
                LogFile.Debug.WriteLine(failure);
                return;
            }

            if (!Contract.CogerElSitio("AstresangServidor"))
            {
                Console.WriteLine("[!] Un serveur Astresang tourne déjà dans cette copie. Celui-ci se ferme.");
                await Task.Delay(2500);
                return;
            }

            try
            {
                await ArrancarTodoYEsperar();
            }
            catch (Reglages.RefusDeDemarrage refus)
            {
                // En producción con un réglage peligroso: no es un fallo del programa, es el
                // servidor negándose a propósito. Se dice cuál y cómo arreglarlo, sin pila.
                Environment.ExitCode = 2;
                Console.WriteLine("[!] " + refus.Message);
                LogFile.Debug.WriteLine("[!] " + refus.Message);
            }
            catch (Exception ex)
            {
                Environment.ExitCode = 1;
                string failure = StartupFailure(ex);
                Console.WriteLine(failure);
                LogFile.Debug.WriteLine(failure);
            }
            finally
            {
                Contract.SoltarElSitio();
            }

            // El reinicio planificado: el candado ya está suelto, así que el nuevo servidor puede
            // cogerlo. Se relanza este mismo ejecutable con los mismos argumentos.
            if (_restartRequested != 0) Relanzar(args);
        }

        /// <summary>Arranca otra vez este mismo servidor, después de haberse apagado del todo.</summary>
        private static void Relanzar(string[] args)
        {
            try
            {
                string exe = Environment.ProcessPath ?? "";
                var argumentos = new System.Collections.Generic.List<string>(args);
                // Lanzado como «dotnet Astresang Server.dll»: el ejecutable es dotnet y la dll va delante.
                if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                    argumentos.Insert(0, Environment.GetCommandLineArgs()[0]);

                var inicio = new System.Diagnostics.ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    WorkingDirectory = Environment.CurrentDirectory,
                };
                foreach (string a in argumentos) inicio.ArgumentList.Add(a);
                System.Diagnostics.Process.Start(inicio);
                LogFile.Debug.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [Redémarrage] Nouveau serveur lancé : {exe}");
            }
            catch (Exception ex)
            {
                LogFile.Debug.WriteLine($"[!] Impossible de relancer le serveur : {ex.Message}");
            }
        }

        /// <summary>The complete failure written before a WinExe exits during startup.</summary>
        internal static string StartupFailure(Exception error)
            => $"[!] Erreur fatale au démarrage du serveur Astresang :{Environment.NewLine}{error}";

        private static async Task ArrancarTodoYEsperar()
        {
            try { Console.Clear(); } catch { }
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("======================================================================");
            Console.WriteLine("                        ASTRESANG — SERVEUR                              ");
            Console.WriteLine("======================================================================");
            Console.ResetColor();

            // 0. Resolved data paths. Everything the emulator needs now lives inside its own
            //    folder; the root is derived from the assembly location, not hardcoded.
            Paths.LogResolvedPaths();

            // 1. Los réglages, antes que nada: el perfil (desarrollo o producción), bases\reglages.db,
            //    y en producción el arranque se para aquí si un réglage es peligroso (S9.16).
            var reglages = Reglages.ChargementReglages.Charger(ServerBinding.Public);

            // 2. Los módulos. La lista y su orden ya no viven aquí sino en el registro de arranque
            //    (Reglages\Demarrage): uno nuevo trae su propia clase y nadie toca este fichero.
            Reglages.Demarrage.RegistreDemarrage.ToutDemarrer(
                Reglages.Demarrage.RegistreDemarrage.Decouvrir(typeof(Program).Assembly), reglages);



            // 3. Start Emulation Servers
            Console.WriteLine("[+] Démarrage des services...");
            try
            {
                Console.WriteLine($"[+] Liaison réseau : {ServerBinding.Description}.");
                // La llave con la que el lanzador podrá hablarle a este servidor. Una por arranque:
                // así un lanzador de una sesión anterior no se queda con llave de la de ahora.
                ControlApi.NuevoSecreto();
                Console.WriteLine($"[+] Clé du canal de commande dans {Contract.FicheroDelSecreto}");
                Instancia i = Instancia.Actual;
                HaapiServer.Start(i.Interno(haapiPort));
                ZaapServer.Start(i.Interno(port));
                GameServerProxy.Start(i.Interno(gamePort));
                GameNodeProxy.Start(i.Interno(gameNodePort));
                ChatServer.Start(i.Interno(chatPort));
                TerminalTls.Demarrer();
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"[!] Erreur critique au démarrage des serveurs : {ex.Message}");
                Console.ResetColor();
                return;
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine("\n[+] TOUS LES SERVICES D'ÉMULATION SONT EN LIGNE ET PRÊTS !");
            Console.ResetColor();

            // Les auto-tests gardés pour après l'ouverture des ports (étape DL-19).
            _ = Reglages.Demarrage.DemarrageRapide.LancerApresPortsAsync(Console.WriteLine, motif =>
            {
                Environment.ExitCode = 1;
                RequestShutdown(motif);
            });

            // El reinicio planificado con sus anuncios en el juego (3.6): .redemarrage, el botón
            // de la ventana, y más tarde el panel.
            Reglages.PlanificateurRedemarrage.BrancherServeur(
                texto => Reglages.AnnonceJoueurs.ATousAsync(texto), RequestRestart);

            // Aquí también se invitaba a escribir /help. No hay dónde: esto es un WinExe sin
            // consola y nadie lee la entrada estándar —no queda un solo Console.ReadLine en el
            // servidor—. Los comandos de verdad son los del chat del juego, y los reparte
            // CommandHandler según el rol de quien los escribe.

            AppDomain.CurrentDomain.ProcessExit += (s, e) => StopServices();
            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                RequestShutdown("Ctrl+C");
            };

            // Los lanzamientos que se quedan colgados.
            //
            // Un cliente que arranca y nunca llega a conectar al 5555 —o un lanzador que se cierra
            // justo en medio— dejaba la cuenta marcada como ocupada PARA SIEMPRE, y el registro la
            // rechazaba en cada intento posterior. El CreatedAtUtc llevaba puesto desde el principio
            // sin que lo leyera nadie; ahora es lo que las suelta.
            var barrendero = new System.Threading.Timer(
                _ => { try { Network.ClientLaunchRegistry.SoltarLosCaducados(TimeSpan.FromMinutes(5)); } catch { } },
                null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

            // Y su ventana: el registro y las cifras. Si no se pudiera abrir —sin escritorio, por
            // ejemplo— el servidor sigue funcionando igual: la ventana es para mirar, no para que
            // las cosas pasen.
            UI.ServerWindow.Abrir();

            // Aquí se anunciaba «el servidor está en marcha, Ctrl+C para pararlo» y «cerrar el
            // lanzador ya no apaga esto». Eran avisos para quien miraba una consola de texto:
            // ahora hay una ventana con un botón de parar, y lo que el registro tiene que contar
            // es lo que pasa en el servidor, no cómo se maneja.

            await _shutdown.Task;
            await barrendero.DisposeAsync();

            StopServices();

            // Safety net: if something gets stuck and the process does not end on its own, force
            // the exit. It used to have to be killed by hand from the task manager.
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                Console.WriteLine("[!] L'arrêt propre n'a pas fini à temps. Sortie forcée.");
                Environment.Exit(0);
            });
        }

        private static readonly TaskCompletionSource _shutdown =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Si ya se ha pedido el apagado, para que la ventana no vuelva a preguntar.</summary>
        public static bool ApagandoYa => _shutdownRequested != 0;

    private static int _shutdownRequested;
        private static int _servicesStopped;
        private static int _restartRequested;

        /// <summary>Si el apagado en curso es un reinicio: el servidor se vuelve a lanzar solo.</summary>
        public static bool Reiniciando => _restartRequested != 0;

        /// <summary>
        /// Apaga el servidor y lo vuelve a lanzar (el reinicio planificado, al llegar la hora). Lo
        /// mismo que <see cref="RequestShutdown"/>, más el relanzamiento al final de Main.
        /// </summary>
        public static void RequestRestart(string reason)
        {
            Interlocked.Exchange(ref _restartRequested, 1);
            RequestShutdown("redémarrage : " + reason);
        }

        /// <summary>
        /// Requests a graceful shutdown of the emulator. The launcher window calls it when closing.
        /// It is idempotent: it does not matter how many times it is called.
        /// </summary>
        public static void RequestShutdown(string reason)
        {
            if (Interlocked.Exchange(ref _shutdownRequested, 1) != 0) return;
            Console.WriteLine($"[+] Arrêt de l'émulateur ({reason})...");
            _shutdown.TrySetResult();
        }

        private static void StopServices()
        {
            if (Interlocked.Exchange(ref _servicesStopped, 1) != 0) return;
            Console.WriteLine("[+] Arrêt des services...");
            try { HaapiServer.Stop(); } catch { }
            try { ZaapServer.Stop(); } catch { }
            try { GameServerProxy.Stop(); } catch { }
            try { GameNodeProxy.Stop(); } catch { }
            // Les écoutes fermées, ceux qui jouent sont enregistrés et coupés (étape D1b-123).
            try { GameNodeProxy.CouperLesJoueurs(Reglages.ReglagesDuRedemarrage.AttenteDeLaCoupure()); } catch { }
            try { ChatServer.Stop(); } catch { }
            try { TerminalTls.Arreter(); } catch { }
            Console.WriteLine("[+] Services arrêtés.");
        }

        /// <summary>
        /// Una línea en el registro de depuración.
        ///
        /// Escribía con File.AppendAllText, que abre el fichero, escribe y lo cierra, en CADA
        /// línea; y la ruta se resolvía cada vez, con su Directory.Exists dentro. Esto se llama
        /// constantemente durante un combate. Ahora el manejador se queda abierto y la ruta se
        /// resuelve una sola vez, pero se sigue vaciando línea a línea: un registro de depuración
        /// tiene que tener escrito lo último que pasó justo cuando el servidor se muere.
        /// </summary>
        public static void LogDebug(string message)
        {
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
            Console.WriteLine(line);
            LogFile.Debug.WriteLine(line);
        }
    }
}
