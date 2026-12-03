using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;

namespace Astresang.Tests.Launcher
{
    /// <summary>Un serveur de théâtre pour le launcher : une réponse par route, et la trace de ce qui a été demandé.</summary>
    public sealed class FauxTransport : ITransportLanceur
    {
        private readonly ConcurrentDictionary<string, Queue<(bool, int, string)>> _reponses = new();

        public ConcurrentQueue<(string Route, string Corps)> Demandes { get; } = new();

        /// <summary>Vrai si une demande est arrivée sur le fil de l'interface (ce qui ne doit jamais arriver).</summary>
        public bool AppeleSurLeFilDeLInterface { get; private set; }

        /// <summary>Le fil de l'interface du test (posé par le test d'écran), sur lequel aucune demande ne doit partir.</summary>
        public int? FilDeLInterface { get; set; }

        /// <summary>Réponse pour la route (la dernière posée se répète).</summary>
        public FauxTransport Repondre(string route, int http, string json)
        {
            _reponses.GetOrAdd(route, _ => new Queue<(bool, int, string)>()).Enqueue((true, http, json));
            return this;
        }

        public FauxTransport Silence(string route)
        {
            _reponses.GetOrAdd(route, _ => new Queue<(bool, int, string)>()).Enqueue((false, 0, ""));
            return this;
        }

        public Task<(bool Arrivee, int Http, string Json)> Envoyer(HttpMethod methode, string route, string corps, TimeSpan delai, CancellationToken annuler)
        {
            // Jamais Dispatcher.UIThread ici : le toucher hors d'un test Avalonia le lierait au mauvais fil.
            if (FilDeLInterface is int fil && fil == Environment.CurrentManagedThreadId) AppeleSurLeFilDeLInterface = true;
            Demandes.Enqueue((route, corps));
            if (!_reponses.TryGetValue(route, out var file) || file.Count == 0) return Task.FromResult((false, 0, ""));
            lock (file) return Task.FromResult(file.Count > 1 ? file.Dequeue() : file.Peek());
        }

        public int Nombre(string route)
        {
            int n = 0;
            foreach (var d in Demandes) if (d.Route == route) n++;
            return n;
        }
    }

    /// <summary>Un jeu de théâtre : il « tourne » jusqu'à <see cref="Fermer"/>.</summary>
    public sealed class FauxDemarreur : IDemarreurJeu
    {
        private readonly TaskCompletionSource _fin = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Refuser { get; set; }
        public string Exe { get; private set; } = "";
        public string Arguments { get; private set; } = "";
        public IReadOnlyDictionary<string, string> Environnement { get; private set; } = new Dictionary<string, string>();
        public int Demarrages { get; private set; }

        public IProcessusJeu? Demarrer(string exe, string arguments, string dossier, IReadOnlyDictionary<string, string> environnement)
        {
            if (Refuser) return null;
            Demarrages++;
            Exe = exe;
            Arguments = arguments;
            Environnement = new Dictionary<string, string>(environnement);
            return new Processus(4242, _fin.Task);
        }

        public void Fermer() => _fin.TrySetResult();

        private sealed record Processus(int Id, Task Fin) : IProcessusJeu;
    }

    /// <summary>Un faux dossier de jeu : <c>Dofus.exe</c> et <c>Dofus_Data</c> dans un dossier temporaire.</summary>
    public sealed class FauxJeu : IDisposable
    {
        public FauxJeu(bool avecDonnees = true)
        {
            Dossier = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dl02-jeu-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Dossier);
            Exe = System.IO.Path.Combine(Dossier, "Dofus.exe");
            System.IO.File.WriteAllText(Exe, "");
            if (avecDonnees) System.IO.Directory.CreateDirectory(System.IO.Path.Combine(Dossier, "Dofus_Data"));
        }

        public string Dossier { get; }
        public string Exe { get; }

        public void Dispose()
        {
            try { System.IO.Directory.Delete(Dossier, true); } catch (Exception) { }
        }
    }
}
