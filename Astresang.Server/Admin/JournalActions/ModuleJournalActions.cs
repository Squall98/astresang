using System;
using System.Collections.Generic;
using System.Threading;
using Astresang.Launcher;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Admin.JournalDesActions
{
    /// <summary>
    /// Le module de la frise des actions (étape DP-27) : ouvre <c>ActionsEnJeu</c> dans <c>bases\journaux.db</c>, s'abonne
    /// à la garde des transactions, puis cherche les objets en double toutes les <c>doublons.verification_minutes</c>
    /// minutes. Coupé : rien n'est noté, rien n'est gelé, les routes répondent 503 ; le jeu ne change pas.
    /// </summary>
    internal sealed class ModuleJournalActions : IFournitModules
    {
        private static Timer? _minuterieDoublons;
        private static Timer? _minuterieKamas;
        private static KamasSansProvenance? _kamas;

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("JournalActions",
                "la frise des actions en jeu (échanges, HDV, banque, objets détruits, personnages supprimés), l'alerte des gros transferts et le gel des objets en double",
                Demarrer) { Apres = new[] { "Database", "Comptes", "Journaux" }, Avant = new[] { "ApiAdmin" } };
        }

        private static void Demarrer()
        {
            var magasin = new MagasinActions(Paths.JournauxDb);
            JournalActions.Brancher(magasin, Paths.WorldConnectionString, Paths.AuthConnectionString);
            Console.WriteLine($"[Frise] Frise des actions ouverte ({magasin.Compter()} ligne(s)).");

            try
            {
                _kamas = new KamasSansProvenance(Paths.WorldConnectionString, magasin.Connexion);
                _kamas.Commencer();
            }
            catch (Exception ex) { Console.WriteLine($"[Kamas] Relevé impossible : {ex.GetType().Name} {ex.Message}"); }

            var (kamas, doublons) = Cadences(ReglagesJournalActions.Actuelles());
            if (doublons is { } periode)
                _minuterieDoublons = new Timer(_ => VerifierDoublons(), null, TimeSpan.FromMinutes(2), periode);
            _minuterieKamas = new Timer(_ => ReleverKamas(), null, kamas, kamas);
        }

        internal static (TimeSpan Kamas, TimeSpan? Doublons) Cadences(ReglesJournalActions regles)
            => (TimeSpan.FromMinutes(regles.KamasReleveMinutes),
                regles.DoublonsMinutes > 0 ? TimeSpan.FromMinutes(regles.DoublonsMinutes) : null);

        private static void ReleverKamas()
        {
            try
            {
                if (_kamas is { } kamas)
                    foreach (var e in kamas.Relever(ReglagesJournalActions.Actuelles().SeuilSansProvenance))
                        JournalActions.SignalerSansProvenance(e);
            }
            catch (Exception ex) { Console.WriteLine($"[Kamas] Relevé impossible : {ex.GetType().Name} {ex.Message}"); }
        }

        private static void VerifierDoublons()
        {
            try
            {
                if (JournalActions.Doublons is not { } d || !ReglagesJournalActions.Actuelles().GelDoublons) return;
                var gels = d.Verifier();
                if (gels.Count > 0) Console.WriteLine($"[Doublons] {gels.Count} objet(s) en double : comptes gelés, staff alerté.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Doublons] Recherche impossible : {ex.GetType().Name}");
            }
        }
    }
}
