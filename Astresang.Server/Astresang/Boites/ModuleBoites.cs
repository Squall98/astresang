using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.Boites
{
    /// <summary>
    /// Les boîtes de rangement (onglets d'inventaire du joueur, étape D1b-27), branchées par l'aiguillage
    /// du socle 1b : aucune ligne dans <c>GameNodeProxy</c>.
    /// </summary>
    internal sealed class ModuleBoites : IDeclareMessages, IFournitModules
    {
        public IEnumerable<RouteMessage> Messages()
        {
            foreach (var (op, quoi) in ServiceBoites.Routes)
            {
                string o = op;
                yield return new RouteMessage(o, quoi, m => ServiceBoites.RecevoirAsync(m, o));
            }
        }

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Boites",
                "boîtes de rangement : onglets d'inventaire créés par le joueur (D1b-27)",
                Demarrer) { Apres = new[] { "Database" } };
        }

        private static int _branche;

        private static void Demarrer()
        {
            if (System.Threading.Interlocked.Exchange(ref _branche, 1) == 1) return;
            Accroches.EntreeDansLeMonde += s =>
            {
                if (System.Threading.Interlocked.Exchange(ref EtatModules.De<DejaEntre>(s).Fait, 1) == 1) return;
                _ = Task.Run(async () =>
                {
                    try { await ServiceBoites.EntreeAsync(s); }
                    catch (Exception ex) { Console.WriteLine($"[Boîtes] entrée : {ex.Message}"); }
                });
            };
            Console.WriteLine("[Boîtes] Prêt.");
        }

        private sealed class DejaEntre { public int Fait; }
    }
}
