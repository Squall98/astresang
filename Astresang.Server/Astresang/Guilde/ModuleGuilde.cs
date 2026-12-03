using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.Guilde
{
    /// <summary>
    /// La guilde branchée par l'aiguillage et les accroches (étape D1b-122) : les boutons que la chaîne de
    /// <c>GameNodeProxy</c> ne connaît pas, et l'entrée en jeu d'un membre. Aucune ligne dans le socle.
    /// </summary>
    internal sealed class ModuleGuilde : IDeclareMessages, IFournitModules
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(GuildProtocol.AssignRank, "guilde : donner un rang à un membre",
                c => GuildHandler.AssignRankAsync(c.Session.Stream, c.Payload));
            yield return new RouteMessage(GuildProtocol.DeleteRank, "guilde : supprimer un rang",
                c => GuildHandler.DeleteRankAsync(c.Session.Stream, c.Payload));
            yield return new RouteMessage(GuildProtocol.ReorderRanks, "guilde : ranger les rangs",
                c => GuildHandler.ReorderRanksAsync(c.Session.Stream, c.Payload));
            yield return new RouteMessage(GuildProtocol.SubmitApplication, "guilde : postuler",
                c => GuildHandler.SubmitApplicationAsync(c.Session.Stream, c.Payload));
            yield return new RouteMessage(GuildProtocol.UpdateApplication, "guilde : changer sa candidature",
                c => GuildHandler.UpdateApplicationAsync(c.Session.Stream, c.Payload));
            yield return new RouteMessage(GuildProtocol.CancelApplication, "guilde : retirer sa candidature",
                c => GuildHandler.CancelApplicationAsync(c.Session.Stream, c.Payload));
            yield return new RouteMessage(GuildProtocol.MyApplicationRequest, "guilde : voir sa candidature",
                c => GuildHandler.MyApplicationAsync(c.Session.Stream, c.Payload));
        }

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Guilde",
                "rangs, membres et présence à l'entrée en jeu ; coffre de guilde dans les banques (D1b-122)",
                Demarrer) { Apres = new[] { "Database" } };
        }

        private static int _branche;

        /// <summary>L'entrée est publiée deux fois par connexion : une fois par personnage suffit.</summary>
        private sealed class DejaEntre
        {
            public long Personnage;
        }

        internal static void Demarrer()
        {
            if (Interlocked.Exchange(ref _branche, 1) != 0) return;
            Accroches.EntreeDansLeMonde += s =>
            {
                var vu = EtatModules.De<DejaEntre>(s);
                long perso = s.CharacterId;
                if (perso == 0 || Interlocked.Exchange(ref vu.Personnage, perso) == perso) return;
                EnFond("entrée", () => GuildHandler.EnteredWorldAsync(s));
            };
            Accroches.SortieDuMonde += s =>
            {
                long perso = s.CharacterId;
                EtatModules.Retirer<DejaEntre>(s);
                EnFond("sortie", () => GuildHandler.LeftWorldAsync(perso));
            };
            CoffreGuilde.CoffreDesBanques.Demarrer();
            Console.WriteLine("[Guilde] Prête : droits des rangs, invitations, candidatures, présence.");
        }

        private static void EnFond(string quoi, Func<Task> geste)
        {
            _ = Task.Run(async () =>
            {
                try { await geste(); }
                catch (Exception ex) { Console.WriteLine($"[Guilde] {quoi} : {ex.Message}"); }
            });
        }
    }
}
