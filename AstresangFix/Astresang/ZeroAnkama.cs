using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using MelonLoader;
using MelonLoader.Utils;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang : rien ne sort du PC. Toute requête du jeu vers une adresse qui n'est ni ce PC ni
    /// la liste blanche est bloquée (elle part vers 127.0.0.1:9, où rien n'écoute, donc elle échoue
    /// tout de suite) et notée dans UserData\zero-ankama.log.
    /// </summary>
    /// <remarks>
    /// Étape D0-05 (décisions RF.4, MA.7, S8.1) : couper tous les envois vers Ankama et les tiers.
    /// Repris du garde d'essai de l'étape D0-01 (banc-essai\garde-envois), dont les cibles ont été
    /// éprouvées en jeu. Les patchs passent APRÈS ceux de AstresangFix (priorité la plus basse) : ils
    /// voient donc la destination finale, une fois les redirections faites.
    ///
    /// Ce que ce garde ne voit pas, parce que ce n'est pas du C# du jeu : MelonLoader avant les mods
    /// (coupé par force_offline_generation dans UserData\Loader.cfg), Sentry au démarrage (coupé dans
    /// Dofus_Data\resources.assets, outils\zero-ankama\couper_client.py) et le natif d'Unity.
    ///
    /// Réglage : UserData\MelonPreferences.cfg, catégorie [ZeroAnkama]. ListeBlanche = noms ou
    /// adresses autorisés, séparés par des virgules ; « *.exemple.fr » autorise aussi ses
    /// sous-domaines. Ce PC (127.x, ::1, localhost) et les fichiers locaux sont toujours autorisés.
    /// Le jour où le serveur sera en ligne, son nom s'ajoute ici.
    ///
    /// Les cibles des [HarmonyPatch] ci-dessous existent toutes dans le client figé 3.6.10.11 :
    /// elles ont tourné dans le garde d'essai (D0-01, mission essai-rea-client) puis ici (D0-05).
    ///
    /// Journal : « [Astresang] Zéro Ankama : tout envoi hors de ce PC est bloqué… » au lancement,
    /// puis « [Astresang] Zéro Ankama : envoi bloqué (…) : … » (les 3 premiers par adresse).
    /// </remarks>
    internal static class ZeroAnkama
    {
        internal const string Bloque = "http://127.0.0.1:9/zero-ankama-bloque";

        private static readonly object Verrou = new object();
        private static readonly Dictionary<string, int> ParHote = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static HashSet<string> _autorises = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static List<string> _suffixes = new List<string>();
        private static bool _journalActif = true;
        private static string _journal;

        public static void Charger(MelonLogger.Instance log)
        {
            try
            {
                var categorie = MelonPreferences.CreateCategory("ZeroAnkama", "Astresang : rien ne sort du PC");
                var liste = categorie.CreateEntry("ListeBlanche", "localhost, 127.0.0.1, ::1", "Liste blanche",
                    "Noms ou adresses que le jeu a le droit de joindre, séparés par des virgules (*.exemple.fr pour " +
                    "un domaine et ses sous-domaines). Ce PC et les fichiers locaux sont toujours autorisés.");
                var journal = categorie.CreateEntry("Journal", true, "Journal",
                    "Noter chaque envoi bloqué dans UserData\\zero-ankama.log.");

                var autorises = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var suffixes = new List<string>();
                foreach (string brut in (liste.Value ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string nom = brut.Trim().Trim('[', ']').ToLowerInvariant();
                    if (nom.StartsWith("*.")) suffixes.Add(nom.Substring(1));
                    else if (nom.Length > 0) autorises.Add(nom);
                }
                _autorises = autorises;
                _suffixes = suffixes;
                _journalActif = journal.Value;
                _journal = Path.Combine(MelonEnvironment.UserDataDirectory, "zero-ankama.log");
                Ecrire($"=== Lancement du {DateTime.Now:dd/MM/yyyy HH:mm:ss} · liste blanche : {liste.Value} ===");
                log.Msg($"Zéro Ankama : tout envoi hors de ce PC est bloqué (liste blanche : {liste.Value}).");
            }
            catch (Exception ex)
            {
                // Sans réglages, on garde le plus strict : ce PC seulement.
                log.Warning($"Zéro Ankama : réglages illisibles ({ex.Message}), seul ce PC est autorisé.");
            }
        }

        /// <summary>Note un envoi. Renvoie true s'il faut le bloquer.</summary>
        internal static bool ABloquer(string api, string destination)
        {
            try
            {
                if (EstAutorise(destination)) return false;
                string hote = Hote(destination);
                int n;
                lock (Verrou) { ParHote[hote] = n = ParHote.TryGetValue(hote, out int avant) ? avant + 1 : 1; }
                Ecrire($"{DateTime.Now:HH:mm:ss.fff} BLOQUÉ  {api,-28} {destination}");
                if (n <= 3) MelonLogger.Msg($"Zéro Ankama : envoi bloqué ({api}) : {destination}");
                return true;
            }
            catch
            {
                return true;
            }
        }

        private static void Ecrire(string ligne)
        {
            if (!_journalActif || _journal == null) return;
            try
            {
                lock (Verrou) File.AppendAllText(_journal, ligne + Environment.NewLine);
            }
            catch { }
        }

        private static string Hote(string destination)
        {
            if (Uri.TryCreate(destination, UriKind.Absolute, out Uri u) && !string.IsNullOrEmpty(u.Host)) return u.Host;
            return destination;
        }

        /// <summary>Une adresse web, un nom ou « ip:port » : ce PC, un fichier local, ou la liste blanche ?</summary>
        internal static bool EstAutorise(string destination)
        {
            if (string.IsNullOrWhiteSpace(destination)) return true;
            string d = destination.Trim();
            if (Uri.TryCreate(d, UriKind.Absolute, out Uri u) && u.Scheme.Length > 1)
            {
                if (u.IsFile || u.Scheme == "jar" || u.Scheme == "about") return true;
                return HoteAutorise(u.Host);
            }
            if (d.IndexOf("://", StringComparison.Ordinal) < 0 && (d.StartsWith("/") || d.Contains("\\")))
                return true; // chemin de fichier
            // « 1.2.3.4:443 », « [::1]:5555 », « Unspecified/host:port », « host »
            int barre = d.LastIndexOf('/');
            if (barre >= 0) d = d.Substring(barre + 1);
            if (d.StartsWith("["))
            {
                int fin = d.IndexOf(']');
                return HoteAutorise(fin > 0 ? d.Substring(1, fin - 1) : d);
            }
            int deuxPoints = d.LastIndexOf(':');
            if (deuxPoints > 0 && d.IndexOf(':') == deuxPoints) d = d.Substring(0, deuxPoints);
            return HoteAutorise(d);
        }

        private static bool HoteAutorise(string hote)
        {
            if (string.IsNullOrEmpty(hote)) return true;
            string h = hote.Trim('[', ']').ToLowerInvariant();
            if (h == "localhost" || h == "::1" || h.StartsWith("127.")) return true;
            if (_autorises.Contains(h)) return true;
            foreach (string suffixe in _suffixes)
                if (h.EndsWith(suffixe, StringComparison.Ordinal) || "." + h == suffixe) return true;
            return false;
        }
    }

    // --- Requêtes web d'Unity (configuration, useractivities, Zendesk, icônes...) ---

    [HarmonyPatch(typeof(UnityEngine.Networking.UnityWebRequest), nameof(UnityEngine.Networking.UnityWebRequest.SendWebRequest))]
    public static class ZeroAnkamaUnityWebRequest
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(UnityEngine.Networking.UnityWebRequest __instance)
        {
            try
            {
                string url = __instance.url;
                if (Cinematiques.VersFichier(ref url, enUri: true)) __instance.url = url;
                if (ZeroAnkama.ABloquer($"UnityWebRequest {__instance.method}", url)) __instance.url = ZeroAnkama.Bloque;
            }
            catch { }
        }
    }

    // --- Vidéos lues en streaming (cinématiques, vidéos des classes et des mises à jour) ---

    [HarmonyPatch(typeof(UnityEngine.Video.VideoPlayer), "set_url")]
    public static class ZeroAnkamaVideo
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(ref string value)
        {
            try
            {
                Cinematiques.VersFichier(ref value, enUri: false);
                if (ZeroAnkama.ABloquer("VideoPlayer.url", value)) value = ZeroAnkama.Bloque;
            }
            catch { }
        }
    }

    // --- Liens ouverts dans le navigateur (abonnement, site, liste des bugs, liens du chat...) ---

    [HarmonyPatch(typeof(UnityEngine.Application), nameof(UnityEngine.Application.OpenURL))]
    public static class ZeroAnkamaLien
    {
        /// <summary>Un lien bloqué n'ouvre rien du tout (pas même une page d'erreur locale).</summary>
        [HarmonyPriority(Priority.Last)]
        public static bool Prefix(string url)
        {
            try { return !ZeroAnkama.ABloquer("Application.OpenURL", url); } catch { return false; }
        }
    }

    // --- HttpClient du jeu (Sentry .NET, Zendesk...) ---

    internal static class ZeroAnkamaHttp
    {
        internal static void Verifier(string api, Il2CppSystem.Net.Http.HttpRequestMessage request)
        {
            try
            {
                if (request?.RequestUri == null) return;
                if (ZeroAnkama.ABloquer($"{api} {request.Method?.Method}", request.RequestUri.ToString()))
                    request.RequestUri = new Il2CppSystem.Uri(ZeroAnkama.Bloque);
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Http.HttpClient), "SendAsync", new[] { typeof(Il2CppSystem.Net.Http.HttpRequestMessage) })]
    public static class ZeroAnkamaHttpClient1
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(Il2CppSystem.Net.Http.HttpRequestMessage request) => ZeroAnkamaHttp.Verifier("HttpClient.SendAsync", request);
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Http.HttpClient), "SendAsync", new[] { typeof(Il2CppSystem.Net.Http.HttpRequestMessage), typeof(Il2CppSystem.Threading.CancellationToken) })]
    public static class ZeroAnkamaHttpClient2
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(Il2CppSystem.Net.Http.HttpRequestMessage request) => ZeroAnkamaHttp.Verifier("HttpClient.SendAsync", request);
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Http.HttpClient), "SendAsync", new[] { typeof(Il2CppSystem.Net.Http.HttpRequestMessage), typeof(Il2CppSystem.Net.Http.HttpCompletionOption), typeof(Il2CppSystem.Threading.CancellationToken) })]
    public static class ZeroAnkamaHttpClient3
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(Il2CppSystem.Net.Http.HttpRequestMessage request) => ZeroAnkamaHttp.Verifier("HttpClient.SendAsync", request);
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Http.HttpMessageInvoker), "SendAsync", new[] { typeof(Il2CppSystem.Net.Http.HttpRequestMessage), typeof(Il2CppSystem.Threading.CancellationToken) })]
    public static class ZeroAnkamaHttpInvoker
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(Il2CppSystem.Net.Http.HttpRequestMessage request) => ZeroAnkamaHttp.Verifier("HttpMessageInvoker.SendAsync", request);
    }

    // --- WebRequest (ancienne API) ---

    [HarmonyPatch(typeof(Il2CppSystem.Net.WebRequest), "Create", new[] { typeof(string) })]
    public static class ZeroAnkamaWebRequest1
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(ref string requestUriString)
        {
            try { if (ZeroAnkama.ABloquer("WebRequest.Create", requestUriString)) requestUriString = ZeroAnkama.Bloque; } catch { }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.WebRequest), "Create", new[] { typeof(Il2CppSystem.Uri) })]
    public static class ZeroAnkamaWebRequest2
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(ref Il2CppSystem.Uri requestUri)
        {
            try { if (requestUri != null && ZeroAnkama.ABloquer("WebRequest.Create", requestUri.ToString())) requestUri = new Il2CppSystem.Uri(ZeroAnkama.Bloque); } catch { }
        }
    }

    // --- Connexions directes (sockets) : jeu, chat, Sentry, tout le reste ---

    internal static class ZeroAnkamaPrise
    {
        internal static Il2CppSystem.Net.IPEndPoint Bloque()
            => new Il2CppSystem.Net.IPEndPoint(Il2CppSystem.Net.IPAddress.Parse("127.0.0.1"), 9);

        internal static bool ABloquer(string api, Il2CppSystem.Net.EndPoint ep)
        {
            try { return ep != null && ZeroAnkama.ABloquer(api, ep.ToString()); } catch { return false; }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.Socket), "Connect", new[] { typeof(Il2CppSystem.Net.EndPoint) })]
    public static class ZeroAnkamaSocket
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(ref Il2CppSystem.Net.EndPoint remoteEP)
        {
            if (ZeroAnkamaPrise.ABloquer("Socket.Connect", remoteEP)) remoteEP = ZeroAnkamaPrise.Bloque();
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.Socket), "Connect", new[] { typeof(Il2CppSystem.Net.IPAddress), typeof(int) })]
    public static class ZeroAnkamaSocketIp
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(ref Il2CppSystem.Net.IPAddress address, ref int port)
        {
            try
            {
                if (address != null && ZeroAnkama.ABloquer("Socket.Connect", $"{address}:{port}"))
                {
                    address = Il2CppSystem.Net.IPAddress.Parse("127.0.0.1");
                    port = 9;
                }
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.Socket), "ConnectAsync", new[] { typeof(Il2CppSystem.Net.Sockets.SocketAsyncEventArgs) })]
    public static class ZeroAnkamaSocketAsync
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(Il2CppSystem.Net.Sockets.SocketAsyncEventArgs e)
        {
            try { if (e != null && ZeroAnkamaPrise.ABloquer("Socket.ConnectAsync", e.RemoteEndPoint)) e.RemoteEndPoint = ZeroAnkamaPrise.Bloque(); } catch { }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.Socket), "BeginConnect", new[] { typeof(Il2CppSystem.Net.EndPoint), typeof(Il2CppSystem.AsyncCallback), typeof(Il2CppSystem.Object) })]
    public static class ZeroAnkamaSocketBegin
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(ref Il2CppSystem.Net.EndPoint remoteEP)
        {
            if (ZeroAnkamaPrise.ABloquer("Socket.BeginConnect", remoteEP)) remoteEP = ZeroAnkamaPrise.Bloque();
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.Socket), "BeginConnect", new[] { typeof(string), typeof(int), typeof(Il2CppSystem.AsyncCallback), typeof(Il2CppSystem.Object) })]
    public static class ZeroAnkamaSocketBeginHote
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(ref string host, ref int port)
        {
            try { if (ZeroAnkama.ABloquer("Socket.BeginConnect", $"{host}:{port}")) { host = "127.0.0.1"; port = 9; } } catch { }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.Socket), "SendToAsync", new[] { typeof(Il2CppSystem.Net.Sockets.SocketAsyncEventArgs) })]
    public static class ZeroAnkamaSocketUdp
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(Il2CppSystem.Net.Sockets.SocketAsyncEventArgs e)
        {
            try { if (e != null && ZeroAnkamaPrise.ABloquer("Socket.SendToAsync", e.RemoteEndPoint)) e.RemoteEndPoint = ZeroAnkamaPrise.Bloque(); } catch { }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.TcpClient), "Connect", new[] { typeof(string), typeof(int) })]
    public static class ZeroAnkamaTcp
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(ref string hostname, ref int port)
        {
            try { if (ZeroAnkama.ABloquer("TcpClient.Connect", $"{hostname}:{port}")) { hostname = "127.0.0.1"; port = 9; } } catch { }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.TcpClient), "Connect", new[] { typeof(Il2CppSystem.Net.IPEndPoint) })]
    public static class ZeroAnkamaTcpEp
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(ref Il2CppSystem.Net.IPEndPoint remoteEP)
        {
            try { if (remoteEP != null && ZeroAnkama.ABloquer("TcpClient.Connect", remoteEP.ToString())) remoteEP = ZeroAnkamaPrise.Bloque(); } catch { }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.TcpClient), "ConnectAsync", new[] { typeof(string), typeof(int) })]
    public static class ZeroAnkamaTcpAsync
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(ref string host, ref int port)
        {
            try { if (ZeroAnkama.ABloquer("TcpClient.ConnectAsync", $"{host}:{port}")) { host = "127.0.0.1"; port = 9; } } catch { }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.TcpClient), "BeginConnect", new[] { typeof(string), typeof(int), typeof(Il2CppSystem.AsyncCallback), typeof(Il2CppSystem.Object) })]
    public static class ZeroAnkamaTcpBegin
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(ref string host, ref int port)
        {
            try { if (ZeroAnkama.ABloquer("TcpClient.BeginConnect", $"{host}:{port}")) { host = "127.0.0.1"; port = 9; } } catch { }
        }
    }

    // --- Côté .NET des mods (AstresangFix, mods à venir) ---

    [HarmonyPatch(typeof(System.Net.Http.HttpClient), "SendAsync", new[] { typeof(System.Net.Http.HttpRequestMessage), typeof(System.Net.Http.HttpCompletionOption), typeof(System.Threading.CancellationToken) })]
    public static class ZeroAnkamaHttpMods
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(System.Net.Http.HttpRequestMessage request)
        {
            try
            {
                if (request?.RequestUri != null && ZeroAnkama.ABloquer($"mods HttpClient {request.Method}", request.RequestUri.ToString()))
                    request.RequestUri = new Uri(ZeroAnkama.Bloque);
            }
            catch { }
        }
    }
}
