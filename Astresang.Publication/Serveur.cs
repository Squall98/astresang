using System.Net;
using System.Net.Sockets;
using System.Text;
using Astresang.Manifeste;

namespace Astresang.Publication
{
    /// <summary>
    /// « Servir » : le dépôt en lecture seule sur 127.0.0.1, pour essayer le launcher sur ce PC (DL-08)
    /// sans rien mettre en ligne. GET et HEAD, une plage <c>Range</c> (reprise des téléchargements).
    /// Jamais d'écoute sur le réseau : seulement l'adresse de bouclage.
    /// </summary>
    public sealed class ServeurDepot : IDisposable
    {
        private readonly string _racine;
        private readonly TcpListener _ecoute;
        private readonly CancellationTokenSource _fin = new();
        private Task? _boucle;

        public int Port => ((IPEndPoint)_ecoute.LocalEndpoint).Port;

        public ServeurDepot(string racine, int port)
        {
            _racine = Path.GetFullPath(racine);
            _ecoute = new TcpListener(IPAddress.Loopback, port);
        }

        public void Demarrer()
        {
            _ecoute.Start();
            _boucle = Task.Run(Boucle);
        }

        public Task Attendre() => _boucle ?? Task.CompletedTask;

        private async Task Boucle()
        {
            while (!_fin.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _ecoute.AcceptTcpClientAsync(_fin.Token); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { break; }
                _ = Task.Run(() => Servir(client));
            }
        }

        private async Task Servir(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 10_000;
                    NetworkStream flux = client.GetStream();
                    string? ligne;
                    var entetes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    using var lecteur = new StreamReader(flux, Encoding.ASCII, false, 4096, leaveOpen: true);
                    ligne = await lecteur.ReadLineAsync();
                    if (ligne == null) return;
                    string? l;
                    while (!string.IsNullOrEmpty(l = await lecteur.ReadLineAsync()))
                    {
                        int i = l.IndexOf(':');
                        if (i > 0) entetes[l[..i].Trim()] = l[(i + 1)..].Trim();
                        if (entetes.Count > 50) { await Repondre(flux, 400); return; }
                    }

                    string[] morceaux = ligne.Split(' ');
                    if (morceaux.Length != 3) { await Repondre(flux, 400); return; }
                    string methode = morceaux[0];
                    if (methode != "GET" && methode != "HEAD") { await Repondre(flux, 405); return; }

                    string chemin = Uri.UnescapeDataString(morceaux[1].Split('?')[0]).TrimStart('/');
                    if (!CheminSur.EstValide(chemin, out _)) { await Repondre(flux, 400); return; }
                    string fichier;
                    try { fichier = CheminSur.Resoudre(_racine, chemin); }
                    catch (ManifesteException) { await Repondre(flux, 400); return; }
                    if (!File.Exists(fichier) || fichier.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) { await Repondre(flux, 404); return; }

                    using var source = new FileStream(fichier, FileMode.Open, FileAccess.Read, FileShare.Read);
                    long taille = source.Length, debut = 0, fin = taille - 1;
                    int code = 200;
                    if (entetes.TryGetValue("Range", out string? plage))
                    {
                        if (!LirePlage(plage, taille, out debut, out fin))
                        {
                            await Repondre(flux, 416, extra: $"Content-Range: bytes */{taille}\r\n");
                            return;
                        }
                        code = 206;
                    }
                    long longueur = taille == 0 ? 0 : fin - debut + 1;
                    string extra = "Accept-Ranges: bytes\r\n" + (code == 206 ? $"Content-Range: bytes {debut}-{fin}/{taille}\r\n" : "");
                    await Repondre(flux, code, longueur, extra);
                    if (methode == "GET" && longueur > 0)
                    {
                        source.Position = debut;
                        byte[] tampon = new byte[1 << 16];
                        long reste = longueur;
                        while (reste > 0)
                        {
                            int n = await source.ReadAsync(tampon.AsMemory(0, (int)Math.Min(tampon.Length, reste)));
                            if (n == 0) break;
                            await flux.WriteAsync(tampon.AsMemory(0, n));
                            reste -= n;
                        }
                    }
                }
                catch (IOException) { }
                catch (SocketException) { }
            }
        }

        internal static bool LirePlage(string plage, long taille, out long debut, out long fin)
        {
            debut = 0; fin = taille - 1;
            if (!plage.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || plage.Contains(',')) return false;
            string[] p = plage[6..].Split('-');
            if (p.Length != 2) return false;
            if (p[0].Length == 0)
            {
                if (!long.TryParse(p[1], out long dernier) || dernier <= 0) return false;
                debut = Math.Max(0, taille - dernier);
                return taille > 0;
            }
            if (!long.TryParse(p[0], out debut) || debut < 0 || debut >= taille) return false;
            if (p[1].Length > 0)
            {
                if (!long.TryParse(p[1], out fin) || fin < debut) return false;
                fin = Math.Min(fin, taille - 1);
            }
            return true;
        }

        private static async Task Repondre(NetworkStream flux, int code, long longueur = 0, string extra = "")
        {
            string raison = code switch { 200 => "OK", 206 => "Partial Content", 400 => "Bad Request", 404 => "Not Found", 405 => "Method Not Allowed", 416 => "Range Not Satisfiable", _ => "Error" };
            string entete = $"HTTP/1.1 {code} {raison}\r\nContent-Length: {longueur}\r\nContent-Type: application/octet-stream\r\nConnection: close\r\n{extra}\r\n";
            await flux.WriteAsync(Encoding.ASCII.GetBytes(entete));
        }

        public void Dispose()
        {
            _fin.Cancel();
            _ecoute.Stop();
            try { _boucle?.Wait(2000); } catch (AggregateException) { }
            _fin.Dispose();
        }
    }
}
