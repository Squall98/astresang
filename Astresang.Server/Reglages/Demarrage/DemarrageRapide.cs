using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Astresang.Server.Reglages.Demarrage
{
    /// <summary>
    /// Démarrage plus rapide du serveur, partie b de L8 (étape DL-19, choix tranché le 21/11 d'après
    /// DL-16) : les auto-tests du serveur (<c>RegressionGuardTests</c>) passent juste après l'ouverture
    /// des ports au lieu de la retarder. Leur résultat va au journal comme avant ; s'ils échouent, le
    /// serveur s'arrête comme avant (code de sortie 1), seulement quelques secondes plus tard.
    /// Réglage <c>demarrage.autotests_apres_ports</c> (non : ils repassent avant les ports).
    /// </summary>
    public static class DemarrageRapide
    {
        public const string CleAutotests = "demarrage.autotests_apres_ports";

        private static Action? _differes;
        private static readonly object Verrou = new();

        /// <summary>Les auto-tests mis de côté jusqu'à l'ouverture des ports (null : aucun).</summary>
        public static bool AttendLesPorts { get { lock (Verrou) return _differes != null; } }

        /// <summary>
        /// Appelé par le module « RegressionGuard » : lance les auto-tests tout de suite, ou les garde
        /// pour <see cref="LancerApresPortsAsync"/> si le réglage le demande.
        /// </summary>
        public static void AutotestsOuDiffere(Action autotests, bool apresPorts, Action<string>? journal = null)
        {
            ArgumentNullException.ThrowIfNull(autotests);
            if (!apresPorts) { autotests(); return; }
            lock (Verrou) _differes = autotests;
            (journal ?? Console.WriteLine)("[Démarrage] Auto-tests du serveur : après l'ouverture des ports.");
        }

        /// <summary>Le réglage, lu sans planter si les réglages ne sont pas chargés (repli : oui).</summary>
        public static bool ApresPorts()
        {
            try { return ReglagesServeur.Booleen(CleAutotests); }
            catch { return true; }
        }

        /// <summary>
        /// Appelé une fois les ports ouverts : passe les auto-tests gardés, sur un autre fil. Réussis :
        /// une ligne au journal avec leur durée. En échec : le motif au journal, puis <paramref name="arreter"/>.
        /// Rend la tâche (finie tout de suite s'il n'y avait rien à passer).
        /// </summary>
        public static Task<bool> LancerApresPortsAsync(Action<string> journal, Action<string> arreter)
        {
            Action? autotests;
            lock (Verrou) { autotests = _differes; _differes = null; }
            if (autotests == null) return Task.FromResult(true);

            return Task.Run(() =>
            {
                var chrono = Stopwatch.StartNew();
                try
                {
                    autotests();
                    journal($"[Démarrage] Auto-tests du serveur passés en {chrono.Elapsed.TotalSeconds:0.00} s (après l'ouverture des ports).");
                    return true;
                }
                catch (Exception ex)
                {
                    journal($"[Démarrage][ERREUR] Auto-tests du serveur en échec : {ex.Message}");
                    journal(Program.StartupFailure(ex));
                    arreter("auto-tests du serveur en échec");
                    return false;
                }
            });
        }

        /// <summary>Pour les tests : oublie ce qui attendait.</summary>
        internal static void Vider() { lock (Verrou) _differes = null; }
    }

    /// <summary>Les réglages du démarrage rapide (étape DL-19), module « Serveur » du panel.</summary>
    internal sealed class ReglagesDemarrageRapide : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(DemarrageRapide.CleAutotests, "Serveur",
                "Les auto-tests du serveur passent juste après l'ouverture des ports (démarrage plus rapide ; en échec, le serveur s'arrête quelques secondes plus tard). Non : avant l'ouverture, comme avant. Au prochain démarrage.",
                true);
        }
    }
}
