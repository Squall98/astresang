using System.Collections.Concurrent;
using System.Net.Http;
using Astresang.Manifeste;
using Astresang.Publication;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Socle;
using Astresang.Tests.Manifeste;

namespace Astresang.Tests.Launcher.MisesAJour
{
    /// <summary>
    /// Un dépôt signé par des clés jetables (celles des tests DL-03), servi en vrai HTTP sur 127.0.0.1 par l'outil de
    /// publication, et un launcher qui le lit (étape DL-08). Le client HTTP note chaque requête (Range, simultanées).
    /// </summary>
    internal sealed class DepotEssai : IDisposable
    {
        public static readonly DateTimeOffset T0 = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

        public EssaiPublication E { get; } = new();
        public ServeurDepot Serveur { get; }
        public Espion Http { get; }
        public HttpClient Client { get; }
        public string Jeu { get; }
        public string Etat { get; }
        private int _minutes;

        public DepotEssai()
        {
            Directory.CreateDirectory(E.Depot);
            Serveur = new ServeurDepot(E.Depot, 0);
            Serveur.Demarrer();
            Http = new Espion(new SocketsHttpHandler());
            Client = new HttpClient(Http) { Timeout = Timeout.InfiniteTimeSpan };
            Jeu = Path.Combine(E.Racine, "jeu");
            Etat = Path.Combine(E.Racine, "etat");
        }

        public string Adresse => $"http://127.0.0.1:{Serveur.Port}/";

        public ResultatPublication Publier(params PaquetAPublier[] paquets) => E.Publier(T0.AddMinutes(++_minutes), paquets);

        public PaquetAPublier Paquet(string nom, string version, params (string Chemin, byte[] Contenu)[] fichiers)
            => new(nom, version, E.Source(nom, fichiers));

        public static ReglagesDistribution Reglages(string json = "{}")
            => new(new ReglagesLanceur((System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(json)!));

        public ServiceDistribution Service(string reglages = "{ \"telechargement\": { \"attente_entre_essais_secondes\": 0 } }",
            Func<string, long?>? libre = null, Func<string, bool>? jeuOuvert = null)
            => new(Reglages(reglages), E.Trousseau, new[] { Adresse }, Client, Etat)
            {
                Horloge = () => T0.AddHours(1),
                Libre = libre ?? PlaceDisque.Libre,
                JeuOuvert = jeuOuvert ?? (_ => false),
            };

        public string Chemin(string relatif) => Path.Combine(Jeu, relatif.Replace('/', Path.DirectorySeparatorChar));

        public static byte[] Octets(int taille, int graine)
        {
            var b = new byte[taille];
            for (int i = 0; i < taille; i++) b[i] = (byte)((i * 31 + graine * 7) ^ (i >> 8));
            return b;
        }

        public void Dispose()
        {
            Client.Dispose();
            Serveur.Dispose();
            E.Dispose();
        }

        /// <summary>Le client HTTP qui note les requêtes : chemins, plages, nombre en cours en même temps.</summary>
        internal sealed class Espion : DelegatingHandler
        {
            private int _enCours;
            public int MaxEnCours;
            public ConcurrentQueue<(string Chemin, long? Debut)> Demandes { get; } = new();
            public TimeSpan Retard { get; set; } = TimeSpan.Zero;

            /// <summary>Coupe la réponse après ce nombre d'octets, une fois par chemin (simule une coupure de connexion).</summary>
            public ConcurrentDictionary<string, long> CouperApres { get; } = new();

            /// <summary>DL-08b : les N prochains objets demandés sont refusés comme par un dépôt tombé (connexion refusée).</summary>
            public int PanneObjets;
            public bool DepotHorsLigne { get; set; }

            public Func<string, CancellationToken, Task>? AvantRequete { get; set; }

            public Espion(HttpMessageHandler interieur) : base(interieur) { }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage demande, CancellationToken cancel)
            {
                Demandes.Enqueue((demande.RequestUri!.AbsolutePath, demande.Headers.Range?.Ranges.FirstOrDefault()?.From));
                if (DepotHorsLigne ||
                    (demande.RequestUri.AbsolutePath.Contains("/" + Depot.DossierObjets + "/") && Interlocked.Decrement(ref PanneObjets) >= 0))
                    throw new HttpRequestException("dépôt tombé (essai)", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused));
                int n = Interlocked.Increment(ref _enCours);
                int vu;
                while ((vu = MaxEnCours) < n && Interlocked.CompareExchange(ref MaxEnCours, n, vu) != vu) { }
                try
                {
                    if (AvantRequete != null) await AvantRequete(demande.RequestUri.AbsolutePath, cancel);
                    if (Retard > TimeSpan.Zero) await Task.Delay(Retard, cancel);
                    var r = await base.SendAsync(demande, cancel);
                    if (CouperApres.TryRemove(demande.RequestUri.AbsolutePath, out long coupe))
                    {
                        byte[] tout = await r.Content.ReadAsByteArrayAsync(cancel);
                        var coupee = new HttpResponseMessage(r.StatusCode) { Content = new StreamContent(new FluxCoupe(tout, (int)coupe)) };
                        foreach (var h in r.Content.Headers) coupee.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
                        r.Dispose();
                        return coupee;
                    }
                    return r;
                }
                finally { Interlocked.Decrement(ref _enCours); }
            }
        }

        /// <summary>Un flux qui donne les premiers octets puis lâche (« connexion coupée »).</summary>
        private sealed class FluxCoupe : MemoryStream
        {
            private readonly int _limite;
            public FluxCoupe(byte[] tout, int limite) : base(tout) => _limite = limite;

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (Position >= _limite) throw new IOException("coupure d'essai");
                return base.Read(buffer, offset, (int)Math.Min(count, _limite - Position));
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
            {
                if (Position >= _limite) throw new IOException("coupure d'essai");
                return base.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _limite - Position)], cancel);
            }
        }
    }
}
