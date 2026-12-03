using Astresang.Core.Securite;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Reglages;
using Astresang.Server.Securite;

namespace Astresang.Server.Network
{
    /// <summary>
    /// Le terminal TLS : la seule porte du serveur ouverte au réseau (étape D1a-28, S9.15, B3).
    /// </summary>
    /// <remarks>
    /// Le relais du launcher (<c>RemoteRelay</c>) ouvre ici une liaison TLS et dit par ALPN quel
    /// service il veut (<see cref="LienTls"/>) ; le terminal renvoie vers ce service, sur cette
    /// machine, en clair. Jeu, chat, HAAPI et Zaap restent donc écrits comme avant, et le
    /// <c>NetworkStream</c> en dur de leurs gestionnaires n'a pas à changer.
    ///
    /// Comme les services voient tous arriver 127.0.0.1, le terminal note, pour chaque connexion
    /// qu'il ouvre vers eux, la vraie adresse du joueur : <see cref="IpReelle"/>. Elle se note AVANT
    /// de se connecter, pour que le service ne puisse jamais demander trop tôt. Rien ne voyage en
    /// plus sur le fil : tout se passe dans ce processus.
    /// </remarks>
    public sealed class TerminalTls
    {
        private static readonly ConcurrentDictionary<int, IPAddress> AdressesReelles = new();
        private static TerminalTls? _lance;

        private readonly TcpListener _ecoute;
        private readonly X509Certificate2 _certificat;
        private readonly IReadOnlyDictionary<string, int> _services;
        private readonly Func<string, bool> _ouvert;
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentDictionary<string, int> _parAdresse = new();

        /// <param name="ouvert">Un service connu mais coupé en ce moment (le monde de test éteint) : redemandé à chaque liaison.</param>
        public TerminalTls(IPAddress adresse, int port, X509Certificate2 certificat, IReadOnlyDictionary<string, int> services,
                           Func<string, bool>? ouvert = null)
        {
            _ecoute = new TcpListener(adresse, port);
            _certificat = certificat;
            _services = services;
            _ouvert = ouvert ?? (_ => true);
        }

        /// <summary>Le port réellement écouté (utile avec le port 0 des tests).</summary>
        public int Port => ((IPEndPoint)_ecoute.LocalEndpoint).Port;

        /// <summary>Le service de ce nom d'ALPN et son port sur cette machine, pour cette copie.</summary>
        internal static IReadOnlyDictionary<string, int> ServicesDeCetteCopie()
        {
            Instancia i = Instancia.Actual;
            var services = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [LienTls.Jeu] = i.Interno(i.PuertoJuego),
                [LienTls.Chat] = i.Interno(i.PuertoChat),
                [LienTls.Haapi] = i.Interno(i.PuertoHaapi),
                [LienTls.Zaap] = i.Interno(i.PuertoZaap),
            };
            // Le second monde (D1b-130, INV-052) : l'officiel seul y mène, et seulement monde de test allumé (OuvertIci).
            if (!i.EsMondeTest && Ajouts.Mondes.Mondes.PortDuTest is int port and > 0 and <= 65535)
                services[LienTls.JeuTest] = i.Interno(port);
            return services;
        }

        internal static bool OuvertIci(string service) => service != LienTls.JeuTest || Ajouts.Mondes.Mondes.TestActif;

        public static void Demarrer()
        {
            if (_lance != null) return;
            Instancia i = Instancia.Actual;
            _lance = new TerminalTls(ServerBinding.TerminalAddress, i.PuertoTls, CertificatServeur.Actuel, ServicesDeCetteCopie(), OuvertIci);
            _lance.Lancer();
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"[+] Terminal TLS sur le port {i.PuertoTls} ({ServerBinding.Description}).");
            Console.ResetColor();
        }

        public static void Arreter()
        {
            _lance?.Fermer();
            _lance = null;
        }

        /// <summary>
        /// L'adresse du joueur derrière cette connexion : la vraie si elle vient du terminal, sinon
        /// celle du point donné. À appeler partout où un service lit l'adresse de son client.
        /// </summary>
        public static string IpReelle(IPEndPoint? point)
        {
            if (point == null) return "";
            return IPAddress.IsLoopback(point.Address) && AdressesReelles.TryGetValue(point.Port, out IPAddress? vraie)
                ? Normalisee(vraie).ToString()
                : point.Address.ToString();
        }

        private static IPAddress Normalisee(IPAddress a) => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;

        public void Lancer()
        {
            _ecoute.Start();
            _ = AccepterAsync();
        }

        public void Fermer()
        {
            _stop.Cancel();
            try { _ecoute.Stop(); } catch (SocketException) { }
        }

        private async Task AccepterAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _ecoute.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (SocketException ex)
                {
                    if (_stop.IsCancellationRequested) return;
                    Console.WriteLine($"[TLS] Acceptation : {ex.Message}");
                    continue;
                }
                _ = AtteindreAsync(client);
            }
        }

        private async Task AtteindreAsync(TcpClient client)
        {
            IPAddress adresse = Normalisee(((IPEndPoint)client.Client.RemoteEndPoint!).Address);
            string cle = adresse.ToString();
            long plafond = ReglagesServeur.Entier(ReglagesTls.ConnexionsParAdresse);

            // Le plafond passe avant la poignée de main : c'est elle qui coûte.
            if (_parAdresse.AddOrUpdate(cle, 1, (_, n) => n + 1) > plafond)
            {
                Sortir(cle);
                Console.WriteLine($"[TLS] {MasquageJournal.Valeur(cle)} : plus de {plafond} connexions ouvertes, refusée.");
                client.Dispose();
                return;
            }

            try
            {
                using (client)
                using (var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false))
                {
                    client.NoDelay = true;
                    string? service = await PoigneeAsync(tls, cle).ConfigureAwait(false);
                    if (service == null) return;
                    await VersLeServiceAsync(tls, adresse, service).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
            {
                Console.WriteLine($"[TLS] {MasquageJournal.Valeur(cle)} : {ex.GetType().Name}");
            }
            finally
            {
                Sortir(cle);
            }
        }

        private void Sortir(string cle)
        {
            if (_parAdresse.AddOrUpdate(cle, 0, (_, n) => n - 1) <= 0) _parAdresse.TryRemove(cle, out _);
        }

        /// <summary>La poignée de main, avec un délai : qui ne dit rien ne garde pas la porte. Le service demandé, ou null.</summary>
        private async Task<string?> PoigneeAsync(SslStream tls, string cle)
        {
            using var delai = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            delai.CancelAfter(TimeSpan.FromSeconds(ReglagesServeur.Entier(ReglagesTls.DelaiPoigneeSecondes)));
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _certificat,
                    ClientCertificateRequired = false,
                    EnabledSslProtocols = LienTls.Protocoles,
                    ApplicationProtocols = _services.Keys.Select(s => new SslApplicationProtocol(s)).ToList(),
                }, delai.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is System.Security.Authentication.AuthenticationException or IOException or OperationCanceledException)
            {
                // Le cas ordinaire d'un port ouvert sur Internet : on note une ligne et c'est tout.
                Console.WriteLine($"[TLS] {MasquageJournal.Valeur(cle)} : poignée de main refusée ({ex.GetType().Name}).");
                return null;
            }

            string service = tls.NegotiatedApplicationProtocol.ToString();
            if (_services.ContainsKey(service))
            {
                if (_ouvert(service)) return service;
                Console.WriteLine($"[TLS] {MasquageJournal.Valeur(cle)} : service {service} coupé, connexion fermée.");
                return null;
            }
            Console.WriteLine($"[TLS] {MasquageJournal.Valeur(cle)} : aucun service demandé, connexion fermée.");
            return null;
        }

        private async Task VersLeServiceAsync(SslStream tls, IPAddress adresse, string service)
        {
            // Lié au port avant la connexion : le service ne peut pas lire l'adresse trop tôt.
            using var versService = new TcpClient(new IPEndPoint(IPAddress.Loopback, 0)) { NoDelay = true };
            int portLocal = ((IPEndPoint)versService.Client.LocalEndPoint!).Port;
            AdressesReelles[portLocal] = adresse;
            try
            {
                await versService.ConnectAsync(IPAddress.Loopback, _services[service], _stop.Token).ConfigureAwait(false);
                await LienTls.Relier(tls, versService.GetStream(), _stop.Token).ConfigureAwait(false);
            }
            finally
            {
                AdressesReelles.TryRemove(portLocal, out _);
            }
        }
    }

    /// <summary>Les réglages du terminal TLS.</summary>
    public sealed class ReglagesTls : IDeclareReglages
    {
        public const string ConnexionsParAdresse = "tls.connexions_par_adresse";
        public const string DelaiPoigneeSecondes = "tls.delai_poignee_secondes";
        public const string CertificatPem = "tls.certificat_pem";
        public const string ClePem = "tls.cle_pem";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(ConnexionsParAdresse, "Lien chiffré",
                "Connexions ouvertes en même temps par une même adresse sur le terminal TLS (un jeu en ouvre 4 ; 8 jeux par PC).",
                64, 8, 1000);
            yield return Reglage.Nombre(DelaiPoigneeSecondes, "Lien chiffré",
                "Secondes laissées à une connexion pour finir sa poignée de main TLS.", 10, 2, 60);
            yield return Reglage.Texte(CertificatPem, "Lien chiffré",
                "Le vrai certificat (fichier PEM), à la mise en ligne. Vide : le certificat local. Pris en compte au redémarrage.", "");
            yield return Reglage.Texte(ClePem, "Lien chiffré",
                "La clé de ce certificat (fichier PEM protégé). Vide : la clé du coffre. Pris en compte au redémarrage.", "");
        }
    }
}
