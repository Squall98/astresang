using System;
using System.Collections.Generic;
using System.Threading;
using Astresang.Launcher;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Admin.Suspects
{
    /// <summary>
    /// Le module des comptes suspects (étape DP-26) : ouvre le score sur <c>auth.db</c> et <c>journaux.db</c>, branche
    /// les traces de jeu sur les comptes liés, puis refait le calcul toutes les <c>suspects.verification_minutes</c>
    /// minutes pour alerter le staff au passage au rouge. Coupé : la page répond 503, rien d'autre ne change.
    /// </summary>
    internal sealed class ModuleSuspects : IFournitModules
    {
        private static Timer? _minuterie;

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("ComptesSuspects",
                "les comptes suspects : score réglable, badge vert / orange / rouge, alerte du staff au rouge (rien d'automatique)",
                Demarrer) { Apres = new[] { "Database", "Comptes", "Journaux" }, Avant = new[] { "ApiAdmin" } };
        }

        private static void Demarrer()
        {
            var magasin = new MagasinSuspects(Paths.AuthConnectionString, Paths.JournauxDb);
            var service = new ServiceSuspects(magasin, vpn: ip => Comptes.ModuleComptes.Lieu(ip) is { } i && (i.Vpn || i.Hebergeur));
            ServiceSuspects.Brancher(service);
            Console.WriteLine($"[Suspects] Score des comptes suspects ouvert ({magasin.EmailsProches().Count} groupe(s) d'adresses proches).");

            long minutes = ReglagesSuspects.Actuelles().VerificationMinutes;
            if (minutes > 0)
                _minuterie = new Timer(_ => Tour(service), null, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(minutes));
        }

        private static void Tour(ServiceSuspects service)
        {
            try
            {
                var alertes = service.Verifier();
                if (alertes.Count > 0) Console.WriteLine($"[Suspects] {alertes.Count} compte(s) passé(s) au rouge : staff alerté.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Suspects] Calcul impossible : {ex.GetType().Name}");
            }
        }
    }
}
