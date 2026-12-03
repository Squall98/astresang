using System;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang : Sentry, le service de rapports de plantage d'Ankama, est fermé dès le chargement
    /// du mod, quel que soit le serveur.
    /// </summary>
    /// <remarks>
    /// Recopié à la main de l'essai F2 (branche launcher-rapide, enregistrement f3042a2), sans la
    /// condition « serveur local actif » : rien ne doit partir chez Ankama, jamais (RF.4).
    ///
    /// Sentry démarre AVANT les mods (mesuré à l'étape D0-01) : ce qui l'empêche de prévenir Ankama
    /// au lancement, c'est la coupure dans Dofus_Data\resources.assets (son option « Enabled » à
    /// faux et son adresse neutralisée, outils\zero-ankama\couper_client.py). Ici, c'est la ceinture
    /// en plus des bretelles : si un client gardait son Sentry actif, il serait fermé ici, ses
    /// rapports .NET ne partiraient plus, et son gestionnaire de plantage ne figerait plus le jeu à
    /// la fermeture (cahier 11.2). Le jeu appelle lui-même SentrySdk.Close() dans d'autres cas.
    ///
    /// Journal : « [Astresang] Sentry : fermé en … ms ».
    /// </remarks>
    internal static class SentryCoupe
    {
        public static void Fermer(MelonLogger.Instance log)
        {
            try
            {
                var chrono = System.Diagnostics.Stopwatch.StartNew();
                Il2CppSentry.Unity.SentryUnity.Close();
                log.Msg($"Sentry : fermé en {chrono.ElapsedMilliseconds} ms, aucun rapport ne part chez Ankama.");
            }
            catch (Exception ex)
            {
                log.Warning($"Sentry : pas pu être fermé ({ex.Message}).");
            }
        }
    }
}
