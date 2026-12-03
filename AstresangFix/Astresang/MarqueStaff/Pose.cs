using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
#if NET6_0 // Les tests .NET 10 exercent la sélection des signatures sans charger le client.
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Il2CppCore.Chat.Messages;
using MelonLoader;
#endif

namespace AstresangFix.Astresang.MarqueStaff
{
    /// <summary>
    /// Marque du staff dans le chat : pose le patch sur Il2Cpp.hau, le formateur du client 3.6.10.11.
    /// La marque et sa couleur viennent du sujet « marque-staff » du serveur.
    /// Journal : « [Astresang] MarqueStaff : N méthode(s) du chat patchée(s). »
    /// puis « [Astresang] MarqueStaff : première marque colorée. »
    /// </summary>
    public static class Pose
    {
        internal static IEnumerable<MethodInfo> Cibles(Type formateur, Type message)
            => formateur.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(m =>
                {
                    if (m.ReturnType != typeof(string) || m.IsGenericMethod) return false;
                    var parametres = m.GetParameters();
                    return parametres.Length is 1 or 2 && parametres[0].ParameterType == message
                        && (parametres.Length == 1 || parametres[1].ParameterType == typeof(string));
                });

        internal static bool PorteMarque(string nom, Texte.Reglage reglage)
            => nom?.StartsWith(reglage.Marque + " ", StringComparison.Ordinal) == true;

#if NET6_0
        private static volatile Texte.Reglage _reglage = new Texte.Reglage();
        private static MelonLogger.Instance _log;
        private static int _premiereVue;

        public static void Brancher(HarmonyLib.Harmony harmony, MelonLogger.Instance log)
        {
            _log = log;
            int poses = 0;
            try
            {
                var postfix = new HarmonyMethod(typeof(Pose).GetMethod(nameof(Apres), BindingFlags.Static | BindingFlags.NonPublic));
                foreach (var cible in Cibles(typeof(Il2Cpp.hau), typeof(ChatMessage)))
                {
                    string nom = $"{cible.DeclaringType?.Name}.{cible.Name}";
                    try
                    {
                        harmony.Patch(cible, postfix: postfix);   // relevé ensuite par RegistrePatchs.Relever
                        poses++;
                    }
                    catch (Exception ex)
                    {
                        Commun.RegistrePatchs.Noter("MarqueStaff", nom, false, ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter("MarqueStaff", "ChatMessage → texte", false, ex.Message);
            }
            log.Msg($"MarqueStaff : {poses} méthode(s) du chat patchée(s).");

            // La couleur vient du serveur : lue hors du fil de l'image (le canal bloque jusqu'à 3 s).
            _ = Task.Run(async () =>
            {
                string json = Commun.CanalServeur.Lire("marque-staff");
                for (int essai = 0; essai < 2 && json == null; essai++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2));
                    json = Commun.CanalServeur.Lire("marque-staff");
                }
                _reglage = Texte.Lire(json);
                log.Msg(_reglage.Actif ? $"MarqueStaff : marque {_reglage.Marque} en {_reglage.Couleur}."
                                       : "MarqueStaff : sans couleur (réglage vide ou serveur muet).");
            });
        }

        private static void Apres(ChatMessage __0, ref string __result)
        {
            try
            {
                var r = _reglage;
                if (!r.Actif || string.IsNullOrEmpty(__result)) return;
                var entete = __0?.eaqt;
                if (entete == null || !(PorteMarque(entete.easp, r) || PorteMarque(entete.easq, r) || PorteMarque(entete.easr, r)))
                    return;

                string avant = __result;
                __result = Texte.Colorer(avant, r);
                if (avant != __result && Interlocked.Exchange(ref _premiereVue, 1) == 0)
                    _log?.Msg("MarqueStaff : première marque colorée.");
            }
            catch (Exception) { }
        }
#endif
    }
}
