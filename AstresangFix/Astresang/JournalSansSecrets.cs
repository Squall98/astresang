using System;
using System.Linq;
using HarmonyLib;
using Astresang.Core.Securite;
using AstresangFix.Astresang.Commun;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Masque les destinations des traces réseau de AstresangFix avant leur écriture par MelonLoader.
    /// Le registre des patchs écrit « [Astresang] Patchs › JournalSansSecrets … ».
    /// </summary>
    internal static class JournalSansSecrets
    {
        // Préfixes des messages d'origine de Class1 et des patchs de redirection.
        private static readonly string[] Destinations =
        {
            "Redirected HAAPI URI to: ", "[Astresang HAAPI REDIRECT] ",
            "UnityWebRequest.Get: ", "UnityWebRequest.Post: ",
            "Socket connecting to IP: ", "Socket.ConnectAsync(SocketAsyncEventArgs) to: ",
            "TcpClient.ConnectAsync to: ", "Ports : adresse redirigée vers ",
            "Cinématiques : absente du PC, bloquée : ", "Cinématiques : lue depuis le PC : ",
        };

        internal static void Brancher(HarmonyLib.Harmony harmony)
        {
            const string cible = "MelonLogger.Msg";
            try
            {
                var methodes = AccessTools.GetDeclaredMethods(typeof(MelonLogger))
                    .Where(m => m.IsStatic && m.Name == nameof(MelonLogger.Msg)
                        && m.GetParameters().Any(p => p.ParameterType == typeof(string))).ToArray();
                if (methodes.Length == 0) throw new MissingMethodException(cible);

                var prefixe = new HarmonyMethod(typeof(JournalSansSecrets), nameof(Masquer));
                foreach (var methode in methodes) harmony.Patch(methode, prefix: prefixe);
                RegistrePatchs.Noter(nameof(JournalSansSecrets), cible, true);
            }
            catch (Exception ex)
            {
                RegistrePatchs.Noter(nameof(JournalSansSecrets), cible, false, ex.GetType().Name);
            }
        }

        private static void Masquer(object[] __args)
        {
            for (int i = 0; i < __args.Length; i++)
            {
                if (__args[i] is not string ligne) continue;
                foreach (string prefixe in Destinations)
                {
                    if (!ligne.StartsWith(prefixe, StringComparison.Ordinal)) continue;
                    __args[i] = prefixe + MasquageJournal.Valeur(ligne.Substring(prefixe.Length));
                    return;
                }
            }
        }
    }
}
