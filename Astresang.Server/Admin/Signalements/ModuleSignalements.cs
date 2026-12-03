using System;
using System.Collections.Generic;
using Astresang.Launcher;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Admin.SignalementsDuJeu
{
    /// <summary>
    /// Le module des signalements (étape DP-22) : ouvre ses deux tables dans <c>auth.db</c>. Après le chat (les messages
    /// joints) et les sanctions (juger et sanctionner d'un geste). Coupé, <c>.signaler</c> et le site répondent
    /// « pas ouverts » et le panel le dit.
    /// </summary>
    internal sealed class ModuleSignalements : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Signalements",
                "les signalements des joueurs (.signaler, site, Discord) avec les derniers messages du chat, et le score de fiabilité",
                Demarrer) { Apres = new[] { "Database", "Comptes", "Chat", "Sanctions" } };
        }

        private static void Demarrer()
        {
            var magasin = new MagasinSignalements(Paths.AuthConnectionString);
            ServiceSignalements.Brancher(magasin);
            Console.WriteLine($"[Signalements] {magasin.Compter()} signalement(s), dont {magasin.Compter(EtatSignalement.Nouveau)} à traiter.");
        }
    }
}
