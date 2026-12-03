using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.Prereglages
{
    /// <summary>
    /// Les préréglages d'équipement (fenêtre « Ensembles » de l'inventaire, étape D1b-16), branchés par
    /// l'aiguillage du socle 1b : aucune ligne dans <c>GameNodeProxy</c>.
    /// </summary>
    internal sealed class ModulePrereglages : IDeclareMessages, IFournitModules
    {
        public IEnumerable<RouteMessage> Messages()
        {
            foreach (var (op, quoi) in ServicePrereglages.Routes)
            {
                string o = op;
                yield return new RouteMessage(o, quoi, m => ServicePrereglages.RecevoirAsync(m, o));
            }
        }

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Prereglages",
                "préréglages d'équipement : créer, renommer, appliquer (D1b-16)",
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
                    try { await ServicePrereglages.EntreeAsync(s); }
                    catch (Exception ex) { Console.WriteLine($"[Préréglages] entrée : {ex.Message}"); }
                });
            };
            Console.WriteLine("[Préréglages] Prêt.");
        }

        private sealed class DejaEntre { public int Fait; }
    }
}
