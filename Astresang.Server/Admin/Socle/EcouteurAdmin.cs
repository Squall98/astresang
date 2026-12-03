using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Astresang.Server.Admin.Socle
{
    /// <summary>
    /// L'écouteur de l'API d'administration, à part du HAAPI et du canal du launcher : sur
    /// 127.0.0.1 et rien d'autre [E2]. Le terminal TLS n'y mène pas : depuis Internet, cette porte
    /// n'existe pas ; le panel la rejoint depuis la même machine.
    /// </summary>
    public sealed class EcouteurAdmin
    {
        private const int TopeDuCorps = 64 * 1024;

        private readonly ApiAdmin _api;
        private readonly SemaphoreSlim _aLaFois = new(8, 8);
        private HttpListener? _ecoute;
        private volatile bool _enMarche;

        public int Port { get; }

        public EcouteurAdmin(int port, ApiAdmin api)
        {
            Port = port;
            _api = api;
        }

        public void Demarrer()
        {
            _ecoute = new HttpListener();
            _ecoute.Prefixes.Add($"http://127.0.0.1:{Port}/");
            _ecoute.Start();
            _enMarche = true;
            _ = Task.Run(BoucleAsync);
        }

        public void Arreter()
        {
            _enMarche = false;
            try { _ecoute?.Stop(); _ecoute?.Close(); } catch (Exception) { }
            _ecoute = null;
        }

        private async Task BoucleAsync()
        {
            while (_enMarche && _ecoute != null)
            {
                try
                {
                    var contexte = await _ecoute.GetContextAsync();
                    _ = TraiterAsync(contexte);
                }
                catch (Exception ex)
                {
                    if (!_enMarche) break;
                    Console.WriteLine($"[API admin] Écoute : {ex.Message}");
                }
            }
        }

        private async Task TraiterAsync(HttpListenerContext contexte)
        {
            await _aLaFois.WaitAsync();
            try
            {
                ReponseAdmin reponse;
                var req = contexte.Request;
                if (!IPAddress.IsLoopback(req.RemoteEndPoint.Address))
                {
                    // http.sys ne devrait jamais laisser passer ça. Si un jour il le fait, on ne répond pas.
                    reponse = ReponseAdmin.Erreur(403, "local", "Cette porte n'est ouverte qu'à la machine du serveur.");
                }
                else
                {
                    string? corps = await LireAsync(req);
                    reponse = corps == null
                        ? ReponseAdmin.Erreur(413, "trop-gros", "Requête trop grosse.")
                        : await _api.RepondreAsync(new DemandeAdmin(req.HttpMethod, req.Url?.AbsolutePath ?? "/",
                              req.Url?.Query ?? "", req.Headers[ApiAdmin.EnTeteCle], req.Headers[ApiAdmin.EnTeteStaff],
                              corps, req.RemoteEndPoint.Address.ToString(),
                              req.Headers[Comptes.RoutesSite.EnTeteSession], req.Headers[Comptes.RoutesSite.EnTeteIp]));
                }

                byte[] octets = Encoding.UTF8.GetBytes(reponse.Json);
                contexte.Response.StatusCode = reponse.Code;
                contexte.Response.ContentType = "application/json; charset=utf-8";
                contexte.Response.ContentLength64 = octets.Length;
                contexte.Response.Headers["Cache-Control"] = "no-store";
                contexte.Response.Headers["X-Content-Type-Options"] = "nosniff";
                await contexte.Response.OutputStream.WriteAsync(octets);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[API admin] Réponse : {ex.GetType().Name}");
            }
            finally
            {
                _aLaFois.Release();
                try { contexte.Response.Close(); } catch (Exception) { }
            }
        }

        /// <summary>Le corps, ou null s'il dépasse le tope (on compte ce qui est lu : « chunked » ne dit pas sa taille).</summary>
        private static async Task<string?> LireAsync(HttpListenerRequest req)
        {
            var tampon = new byte[8192];
            using var lu = new MemoryStream();
            while (true)
            {
                int n = await req.InputStream.ReadAsync(tampon);
                if (n == 0) break;
                lu.Write(tampon, 0, n);
                if (lu.Length > TopeDuCorps) return null;
            }
            return Encoding.UTF8.GetString(lu.ToArray());
        }
    }
}
