using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Admin.DiscordDuJeu
{
    /// <summary>
    /// L'écouteur de la porte du bot : 127.0.0.1 et rien d'autre, comme l'API d'administration. Le bot tourne sur la même
    /// machine (VPS) ; depuis Internet, cette porte n'existe pas.
    /// </summary>
    public sealed class EcouteurBot
    {
        private const int TopeDuCorps = 32 * 1024;

        private readonly PorteBot _porte;
        private readonly SemaphoreSlim _aLaFois = new(4, 4);
        private HttpListener? _ecoute;
        private volatile bool _enMarche;

        public int Port { get; }

        public EcouteurBot(int port, PorteBot porte)
        {
            Port = port;
            _porte = porte;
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
                    Console.WriteLine($"[Discord] Écoute : {ex.Message}");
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
                    reponse = ReponseAdmin.Erreur(403, "local", "local");
                }
                else
                {
                    string? corps = await LireAsync(req);
                    reponse = corps == null
                        ? ReponseAdmin.Erreur(413, "trop-gros", "413")
                        : await _porte.RepondreAsync(new DemandeBot(req.HttpMethod, req.Url?.AbsolutePath ?? "/",
                              req.Headers[PorteBot.EnTeteCle], corps, req.RemoteEndPoint.Address.ToString()));
                }

                byte[] octets = Encoding.UTF8.GetBytes(reponse.Json);
                contexte.Response.StatusCode = reponse.Code;
                contexte.Response.ContentType = "application/json; charset=utf-8";
                contexte.Response.ContentLength64 = octets.Length;
                contexte.Response.Headers["Cache-Control"] = "no-store";
                await contexte.Response.OutputStream.WriteAsync(octets);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Discord] Réponse : {ex.GetType().Name}");
            }
            finally
            {
                _aLaFois.Release();
                try { contexte.Response.Close(); } catch (Exception) { }
            }
        }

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
