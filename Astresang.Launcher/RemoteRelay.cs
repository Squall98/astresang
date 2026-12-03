using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Astresang.Launcher.Network
{
    /// <summary>Un certificat refusé par le relais : quand, pour quel serveur, quel service (étape DL-10 : un vrai message, pas « Hors ligne »).</summary>
    public sealed record RefusCertificat(DateTimeOffset Le, string Hote, string Service);

    /// <summary>
    /// Relays the loopback endpoints expected by AstresangFix to a server on another machine.
    ///
    /// Dofus still talks to 127.0.0.1: that is an invariant of the client mod and keeps the local
    /// setup unchanged. In remote mode these four listeners (game, chat, HAAPI, Zaap: the
    /// copy's own ports, see Instancia) bridge those connections to the host
    /// stored in the launcher preferences. It needs neither administrator rights nor persistent
    /// netsh port-proxy rules.
    ///
    /// Astresang (D1a-28, S9.15): chaque connexion traverse le réseau dans une liaison TLS vers le
    /// terminal du serveur (Network/TerminalTls.cs), qui reçoit le service voulu par ALPN. Le
    /// certificat n'est accepté que si l'empreinte de sa clé publique est dans la liste
    /// (LauncherPreferences.EmpreintesTls) : sinon, rien ne part, même pas le mot de passe.
    /// </summary>
    internal static class RemoteRelay
    {
        // Los de esta copia (instancia.json): el mod del cliente los recibe del lanzador. Cada uno
        // con el nombre de su servicio al otro lado del terminal.
        private static IEnumerable<(int Puerto, string Servicio)> Ports
        {
            get
            {
                yield return (Instancia.Actual.PuertoJuego, LienTls.Jeu);
                yield return (Instancia.Actual.PuertoChat, LienTls.Chat);
                yield return (Instancia.Actual.PuertoHaapi, LienTls.Haapi);
                yield return (Instancia.Actual.PuertoZaap, LienTls.Zaap);
                foreach (var plus in PortsEnPlus(Socle.ReglagesLanceur.Actuels.Liste("relais.ports_en_plus"), Instancia.Actual.PuertoJuego))
                    yield return plus;
            }
        }

        /// <summary>
        /// Les ports en plus du relais (étape DL-10) : le second monde (D1b-04, monde de test sur le port de jeu + 50)
        /// que le jeu rejoint en <c>127.0.0.1</c> après le choix du serveur. Réglage <c>relais.ports_en_plus</c> de
        /// <c>reglages-lanceur.json</c> : « décalage depuis le port de jeu = service ALPN » (« 50=jeu-test/1 »). Le
        /// terminal TLS du serveur doit connaître ce service (sinon il refuse cette liaison, et elle seule).
        /// </summary>
        internal static List<(int Puerto, string Servicio)> PortsEnPlus(IEnumerable<string> lignes, int puertoJuego)
        {
            var sortie = new List<(int, string)>();
            foreach (string ligne in lignes)
            {
                int egal = ligne.IndexOf('=');
                if (egal <= 0) continue;
                string service = ligne[(egal + 1)..].Trim();
                if (!int.TryParse(ligne[..egal].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int decalage)
                    || decalage == 0 || service.Length == 0) continue;
                int port = puertoJuego + decalage;
                if (port is > 0 and <= 65535) sortie.Add((port, service));
            }
            return sortie;
        }

        private static RefusCertificat? _dernierRefus;

        /// <summary>Le dernier refus de certificat, ou null ; effacé dès qu'une liaison passe à nouveau.</summary>
        public static RefusCertificat? DernierRefus => Volatile.Read(ref _dernierRefus);
        private static readonly object Gate = new object();
        private static readonly List<TcpListener> Listeners = new List<TcpListener>();
        private static CancellationTokenSource? _stop;
        private static string _host = "";
        private static string[] _empreintes = Array.Empty<string>();

        public static bool IsRunning
        {
            get { lock (Gate) return _stop != null; }
        }

        public static void Start(string host, string[] empreintes)
        {
            if (string.IsNullOrWhiteSpace(host))
                throw new ArgumentException("A remote server host is required.", nameof(host));

            lock (Gate)
            {
                if (_stop != null)
                {
                    if (string.Equals(_host, host.Trim(), StringComparison.OrdinalIgnoreCase)) return;
                    throw new InvalidOperationException("The remote relay is already running for another host.");
                }

                _host = host.Trim();
                _empreintes = empreintes;
                if (empreintes.Length == 0)
                    Noter($"No key fingerprint for {_host} (empreintesTls): every connection will be refused.");
                _stop = new CancellationTokenSource();
                try
                {
                    foreach ((int port, string service) in Ports)
                    {
                        var listener = new TcpListener(IPAddress.Loopback, port);
                        listener.Start();
                        Listeners.Add(listener);
                        _ = AcceptAsync(listener, _host, service, _stop.Token);
                    }
                }
                catch
                {
                    StopLocked();
                    throw;
                }
            }
        }

        public static void Stop()
        {
            lock (Gate) StopLocked();
        }

        private static void StopLocked()
        {
            _stop?.Cancel();
            foreach (var listener in Listeners)
            {
                try { listener.Stop(); } catch { }
            }
            Listeners.Clear();
            _stop?.Dispose();
            _stop = null;
            _host = "";
        }

        private static async Task AcceptAsync(TcpListener listener, string host, string service,
                                              CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var client = await listener.AcceptTcpClientAsync(stop);
                    _ = ForwardAsync(client, host, service, stop);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    break;
                }
                catch (ObjectDisposedException) when (stop.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"Remote relay accept for {service} failed: {ex.Message}");
                }
            }
        }

        private static async Task ForwardAsync(TcpClient local, string host, string service,
                                               CancellationToken stop)
        {
            string[] empreintes = _empreintes;
            using (local)
            using (var remote = new TcpClient())
            {
                try
                {
                    local.NoDelay = true;
                    remote.NoDelay = true;
                    await remote.ConnectAsync(host, Instancia.Actual.PuertoTls, stop);

                    using var tls = new SslStream(remote.GetStream(), leaveInnerStreamOpen: false);
                    await tls.AuthenticateAsClientAsync(Options(host, service, empreintes), stop);
                    Volatile.Write(ref _dernierRefus, null);

                    await LienTls.Relier(local.GetStream(), tls, stop);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                catch (System.Security.Authentication.AuthenticationException ex)
                {
                    // Le seul refus à garder pour plus tard : quelqu'un se fait passer pour le serveur,
                    // ou la clé du serveur a changé sans prévenir.
                    Volatile.Write(ref _dernierRefus, new RefusCertificat(DateTimeOffset.UtcNow, host, service));
                    Noter($"Certificate of {host} refused for {service}: {ex.Message}");
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"Remote relay {host} ({service}) failed: {ex.Message}");
                }
            }
        }

        internal static SslClientAuthenticationOptions Options(string host, string service, string[] empreintes)
            => new SslClientAuthenticationOptions
            {
                TargetHost = host,
                EnabledSslProtocols = LienTls.Protocoles,
                ApplicationProtocols = new List<SslApplicationProtocol> { new SslApplicationProtocol(service) },
                // Ni le nom ni l'autorité : seule compte la clé, et elle est épinglée.
                RemoteCertificateValidationCallback = (_, certificat, _, _) => LienTls.Accepte(certificat, empreintes),
            };

        /// <summary>Dans le journal, et le dernier dans un fichier du profil : ce launcher n'a pas de console, et il réessaie toutes les 2 s.</summary>
        private static void Noter(string message)
        {
            Program.LogDebug("[TLS] " + message);
            try
            {
                File.WriteAllText(Path.ChangeExtension(LienTls.FichierEmpreinte, ".refus"),
                                  $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
