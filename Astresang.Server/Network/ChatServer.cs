using Astresang.Core.Securite;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;

namespace Astresang.Server.Network
{
    public static class ChatServer
    {
        private static TcpListener? _listener;
        private static bool _isRunning;
        private static X509Certificate2? _certificate;

        public static void Start(int port)
        {
            if (_isRunning) return;
            _isRunning = true;

            // El mismo que el terminal: el mod comprueba su clave y ya no se fabrica una en cada arranque (D1a-28).
            _certificate = Securite.CertificatServeur.Actuel;

            _listener = new TcpListener(ServerBinding.TcpAddress, port);
            _listener.Start();

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"[+] Serveur de chat (factice/TLS) à l'écoute sur le port TCP {port}");
            Console.ResetColor();

            _ = AcceptConnectionsAsync();
        }

        public static void Stop()
        {
            if (!_isRunning) return;
            _isRunning = false;
            _listener?.Stop();
            _listener = null;
            _certificate = null;
        }

        private static async Task AcceptConnectionsAsync()
        {
            while (_isRunning && _listener != null)
            {
                try
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync();
                    _ = HandleClientAsync(client);
                }
                catch (Exception ex)
                {
                    if (!_isRunning) break;
                    Console.WriteLine($"[Erreur du serveur de chat] {ex.Message}");
                }
            }
        }

        private static async Task HandleClientAsync(TcpClient client)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[Serveur de chat] Client connecté depuis {MasquageJournal.Valeur(client.Client.RemoteEndPoint?.ToString())}. Début de la poignée de main TLS...");
            Console.ResetColor();

            if (_certificate == null)
            {
                Console.WriteLine("[-] Serveur de chat : impossible de continuer, le certificat est vide.");
                client.Close();
                return;
            }

            try
            {
                // Wrap in SslStream with a callback that accepts any certificate
                var sslStream = new SslStream(client.GetStream(), false, (sender, cert, chain, errors) => true);
                
                // Authenticate as server
                await sslStream.AuthenticateAsServerAsync(_certificate);
                
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[Serveur de chat] Poignée de main TLS réussie avec {MasquageJournal.Valeur(client.Client.RemoteEndPoint?.ToString())} !");
                Console.ResetColor();

                _ = ReadLoopAsync(client, sslStream);
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"[-] Serveur de chat : échec de la poignée de main TLS avec {MasquageJournal.Valeur(client.Client.RemoteEndPoint?.ToString())} :");
                Console.WriteLine(ex.ToString());
                Console.ResetColor();
                client.Close();
            }
        }

        // Tramas del chat (protocolo « Spin » del cliente, Ankama.SpinConnection):
        //   [4 bytes: longitud big-endian, que SE CUENTA A SÍ MISMA][1 byte: tipo][carga]
        // Tipos (SpinProtocol.MessageType): 0 aplicación, 1 ping, 2 pong, 3 latido,
        // 4 aplicación comprimida, 5 capacidades. La primera trama del cliente es la
        // entrada (JSON con "token") y espera {"success":true} en una trama de tipo 0.
        // Antes la longitud escrita era la del JSON solo (16 en vez de 21): el cliente
        // leía 12 bytes y tomaba « true » (0x74727565 = 1953658213) por la longitud
        // siguiente, cortaba y la entrada al chat fallaba en cada entrada al juego.
        public const int TamanoMaximo = 131072;

        public enum TipoTrama : byte
        {
            Aplicacion = 0,
            Ping = 1,
            Pong = 2,
            Latido = 3,
            AplicacionComprimida = 4,
            Capacidades = 5,
        }

        public static byte[] Trama(TipoTrama tipo, byte[] carga)
        {
            int len = 4 + 1 + carga.Length;
            byte[] trama = new byte[len];
            trama[0] = (byte)((len >> 24) & 0xFF);
            trama[1] = (byte)((len >> 16) & 0xFF);
            trama[2] = (byte)((len >> 8) & 0xFF);
            trama[3] = (byte)(len & 0xFF);
            trama[4] = (byte)tipo;
            Array.Copy(carga, 0, trama, 5, carga.Length);
            return trama;
        }

        public static byte[] RespuestaEntrada() => Trama(TipoTrama.Aplicacion, Encoding.UTF8.GetBytes("{\"success\":true}"));

        /// <summary>
        /// Saca de <paramref name="pendiente"/> las tramas completas y deja el resto a la espera
        /// del siguiente trozo. Una longitud imposible lanza InvalidDataException (se corta).
        /// </summary>
        public static List<(TipoTrama Tipo, byte[] Carga)> SacarTramas(List<byte> pendiente)
        {
            var tramas = new List<(TipoTrama, byte[])>();
            while (pendiente.Count >= 4)
            {
                int len = (pendiente[0] << 24) | (pendiente[1] << 16) | (pendiente[2] << 8) | pendiente[3];
                if (len < 5 || len > TamanoMaximo)
                    throw new InvalidDataException($"Longitud de trama imposible: {len}");
                if (pendiente.Count < len) break;
                byte tipo = pendiente[4];
                byte[] carga = pendiente.GetRange(5, len - 5).ToArray();
                pendiente.RemoveRange(0, len);
                tramas.Add(((TipoTrama)tipo, carga));
            }
            return tramas;
        }

        /// <summary>Lo que el servidor contesta a una trama del cliente (null = nada).</summary>
        public static byte[]? Responder(TipoTrama tipo, byte[] carga, ref bool entrado)
        {
            if (!entrado)
            {
                // La primera trama es la entrada; se acepta cualquier token (todo es local).
                if (tipo == TipoTrama.Aplicacion && Encoding.UTF8.GetString(carga).Contains("\"token\""))
                {
                    entrado = true;
                    return RespuestaEntrada();
                }
                return null;
            }
            // El ping lleva dos enteros de 64 bits y se devuelve tal cual en un pong. El latido
            // no se contesta (devolverlo podría hacer rebotar latidos sin fin).
            return tipo == TipoTrama.Ping ? Trama(TipoTrama.Pong, carga) : null;
        }

        // Nombre del mensaje de aplicación (« type.ankama.com/… »), sin su contenido.
        private static string NombreMensaje(byte[] carga)
        {
            string texto = Encoding.ASCII.GetString(carga, 0, Math.Min(carga.Length, 256));
            int i = texto.IndexOf("type.ankama.com/", StringComparison.Ordinal);
            if (i < 0) return "?";
            int fin = i + "type.ankama.com/".Length;
            while (fin < texto.Length && texto[fin] > ' ' && texto[fin] < 127) fin++;
            return texto.Substring(i, fin - i);
        }

        private static async Task ReadLoopAsync(TcpClient client, SslStream sslStream)
        {
            using (client)
            using (sslStream)
            {
                byte[] buffer = new byte[4096];
                var pendiente = new List<byte>();
                bool entrado = false;
                while (_isRunning && client.Connected)
                {
                    try
                    {
                        int read = await sslStream.ReadAsync(buffer, 0, buffer.Length);
                        if (read == 0)
                        {
                            Console.WriteLine("[Serveur de chat] Client déconnecté de la session TLS.");
                            break;
                        }

                        // Un cliente WebSocket no habla Spin: se le contesta aparte.
                        if (pendiente.Count == 0 && !entrado && buffer[0] == (byte)'G')
                        {
                            string ascii = Encoding.ASCII.GetString(buffer, 0, read);
                            if (ascii.Contains("GET ") && ascii.Contains("Upgrade: websocket"))
                            {
                                Console.WriteLine("[Serveur de chat] Poignée de main WebSocket détectée ! Envoi de la réponse...");
                                byte[] responseBytes = Encoding.UTF8.GetBytes(BuildWebSocketResponse(ascii));
                                await sslStream.WriteAsync(responseBytes, 0, responseBytes.Length);
                                continue;
                            }
                        }

                        // Sin volcar el contenido: por aquí pasa el token de entrada al chat.
                        for (int i = 0; i < read; i++) pendiente.Add(buffer[i]);
                        foreach (var (tipo, carga) in SacarTramas(pendiente))
                        {
                            bool antes = entrado;
                            byte[]? respuesta = Responder(tipo, carga, ref entrado);
                            if (!antes && entrado)
                            {
                                Console.ForegroundColor = ConsoleColor.Green;
                                Console.WriteLine("[Serveur de chat] Entrée dans le chat acceptée.");
                                Console.ResetColor();
                            }
                            else if (!antes)
                                Console.WriteLine($"[Serveur de chat] Trame {Ajouts.Commun.MotsDuJournal.Mot(Ajouts.Commun.MotsDuJournal.TrameChat, tipo.ToString())} avant l'entrée : ignorée.");
                            else if (tipo == TipoTrama.Aplicacion || tipo == TipoTrama.AplicacionComprimida)
                                Console.WriteLine($"[Serveur de chat] Message {Ajouts.Commun.MotsDuJournal.Mot(Ajouts.Commun.MotsDuJournal.TrameChat, tipo.ToString())} {NombreMensaje(carga)} ({carga.Length} octets) : non traité.");
                            else if (tipo == TipoTrama.Capacidades)
                                Console.WriteLine($"[Serveur de chat] Capacités du client ({carga.Length} octets).");

                            if (respuesta != null)
                                await sslStream.WriteAsync(respuesta, 0, respuesta.Length);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Serveur de chat] Erreur de connexion TLS : {ex.Message}");
                        break;
                    }
                }
            }
        }

        private static string BuildWebSocketResponse(string request)
        {
            string key = "";
            string[] lines = request.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            foreach (var line in lines)
            {
                if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                {
                    key = line.Substring("Sec-WebSocket-Key:".Length).Trim();
                    break;
                }
            }

            if (string.IsNullOrEmpty(key)) return "";

            string guid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
            string concat = key + guid;
            byte[] sha1Bytes;
            using (var sha1 = SHA1.Create())
            {
                sha1Bytes = sha1.ComputeHash(Encoding.UTF8.GetBytes(concat));
            }
            string acceptKey = Convert.ToBase64String(sha1Bytes);

            return "HTTP/1.1 101 Switching Protocols\r\n" +
                   "Upgrade: websocket\r\n" +
                   "Connection: Upgrade\r\n" +
                   $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n";
        }
    }
}
