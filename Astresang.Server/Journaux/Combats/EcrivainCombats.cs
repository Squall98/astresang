using System;
using System.Collections.Concurrent;
using System.Threading;

namespace Astresang.Server.Journaux.Combats
{
    /// <summary>
    /// La file d'écriture du journal : le combat dépose, un seul fil écrit dans la base, dans
    /// l'ordre. Le bus des combats le demande (« quien tenga algo lento que hacer, que lo encole y
    /// vuelva ») : un combat n'attend jamais le disque.
    /// </summary>
    /// <remarks>
    /// Un travail qui plante est noté au journal du serveur et n'arrête pas les suivants : on perd
    /// une ligne du journal, jamais un combat.
    /// </remarks>
    public sealed class EcrivainCombats : IDisposable
    {
        private readonly BlockingCollection<Action> _file = new BlockingCollection<Action>(new ConcurrentQueue<Action>());
        private readonly Thread? _fil;
        private readonly bool _direct;

        /// <param name="direct">Vrai : chaque travail s'exécute tout de suite, sur place (tests).</param>
        public EcrivainCombats(bool direct = false)
        {
            _direct = direct;
            if (direct) return;
            _fil = new Thread(Boucle) { IsBackground = true, Name = "Journal des combats" };
            _fil.Start();
        }

        public void Deposer(Action travail)
        {
            if (_direct)
            {
                Executer(travail);
                return;
            }
            try { _file.Add(travail); }
            catch (InvalidOperationException) { /* fermé : le serveur s'arrête */ }
        }

        /// <summary>Attend que tout ce qui est déposé soit écrit (commandes, purge, arrêt).</summary>
        public bool Vider(TimeSpan delai)
        {
            if (_direct) return true;
            using var fait = new ManualResetEventSlim(false);
            Deposer(() => fait.Set());
            return fait.Wait(delai);
        }

        private void Boucle()
        {
            foreach (var travail in _file.GetConsumingEnumerable()) Executer(travail);
        }

        private static void Executer(Action travail)
        {
            try
            {
                travail();
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Journal des combats] Écriture ratée : {ex.Message}");
            }
        }

        public void Dispose()
        {
            _file.CompleteAdding();
            _fil?.Join(TimeSpan.FromSeconds(5));
        }
    }
}
