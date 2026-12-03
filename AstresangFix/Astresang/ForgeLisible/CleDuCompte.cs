using System;
using HarmonyLib;
using MelonLoader;

namespace AstresangFix.Astresang.ForgeLisible
{
    /// <summary>
    /// Astresang (étape D1b-26) : la clé du compte, relevée au passage : le jeton de jeu que le launcher
    /// donne au jeu (Zaap, le cas courant), ou celle que le jeu donnerait au HAAPI (en-tête <c>apikey</c>
    /// ou <c>Authorization: Bearer</c>), pour que le mod lise la forge
    /// de CE joueur (<c>/astresang/forge/</c>, qui la demande). Elle ne sert qu'à ça, ne part que vers
    /// le HAAPI d'où elle vient, et n'est jamais écrite au journal (« clé du compte reçue », sans elle).
    /// </summary>
    internal static class CleDuCompte
    {
        internal static volatile string Cle;
        private static bool _dit;

        /// <summary>Relève la clé dans un bloc d'en-têtes HTTP (« Nom: valeur », une par ligne).</summary>
        internal static void Relever(string entetes)
        {
            if (string.IsNullOrEmpty(entetes)) return;
            try
            {
                string trouvee = null;
                foreach (string brute in entetes.Split('\n'))
                {
                    string ligne = brute.Trim();
                    int deux = ligne.IndexOf(':');
                    if (deux <= 0) continue;
                    string nom = ligne.Substring(0, deux).Trim();
                    string valeur = ligne.Substring(deux + 1).Trim();
                    if (nom.Equals("apikey", StringComparison.OrdinalIgnoreCase)) trouvee = valeur;
                    else if (nom.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && valeur.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) && trouvee == null)
                        trouvee = valeur.Substring(7).Trim();
                }
                Prendre(trouvee);
            }
            catch { }
        }

        internal static void Prendre(string cle)
        {
            if (string.IsNullOrWhiteSpace(cle) || cle == Cle) return;
            Cle = cle.Trim();
            if (_dit) return;
            _dit = true;
            MelonLogger.Msg("ForgeLisible : clé du compte reçue (pour lire la forge du joueur).");
        }

        /// <summary>
        /// Seulement vers notre HAAPI (ou l'adresse d'Ankama que le mod y redirige) : une clé envoyée
        /// ailleurs (ce qui n'arrive pas) n'est pas relevée.
        /// </summary>
        internal static bool VersNotreHaapi(string adresse)
            => !string.IsNullOrEmpty(adresse) &&
               (adresse.StartsWith(Ports.HaapiUrl, StringComparison.OrdinalIgnoreCase) || adresse.IndexOf("haapi.ankama", StringComparison.OrdinalIgnoreCase) >= 0);
    }

    /// <summary>
    /// Le jeton de jeu que le launcher (Zaap) donne au jeu : le serveur l'inscrit au nom du compte
    /// (<c>ClientLaunchRegistry.RegisterToken</c>). C'est par là que le jeu obtient sa clé (vu le
    /// 08/11/2026 : aucun appel HAAPI avec en-tête de clé pendant la connexion).
    /// </summary>
    [HarmonyPatch(typeof(Il2Cppcom.ankama.zaap.ZaapService.Client), nameof(Il2Cppcom.ankama.zaap.ZaapService.Client.auth_getGameToken))]
    public static class ForgeLisibleCleZaap
    {
        public static void Postfix(string __result) => CleDuCompte.Prendre(__result);
    }

    [HarmonyPatch(typeof(Il2Cppcom.ankama.zaap.ZaapService.Client), nameof(Il2Cppcom.ankama.zaap.ZaapService.Client.auth_getGameTokenWithWindowId))]
    public static class ForgeLisibleCleZaapFenetre
    {
        public static void Postfix(string __result) => CleDuCompte.Prendre(__result);
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Http.HttpClient), "SendAsync", new[] { typeof(Il2CppSystem.Net.Http.HttpRequestMessage), typeof(Il2CppSystem.Threading.CancellationToken) })]
    public static class ForgeLisibleCleHttp
    {
        public static void Prefix(Il2CppSystem.Net.Http.HttpClient __instance, Il2CppSystem.Net.Http.HttpRequestMessage request)
        {
            try
            {
                string adresse = request?.RequestUri?.ToString();
                if (!CleDuCompte.VersNotreHaapi(adresse)) return;
                CleDuCompte.Relever(request?.Headers?.ToString());
                CleDuCompte.Relever(__instance?.DefaultRequestHeaders?.ToString());
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(UnityEngine.Networking.UnityWebRequest), nameof(UnityEngine.Networking.UnityWebRequest.SetRequestHeader))]
    public static class ForgeLisibleCleWeb
    {
        public static void Prefix(UnityEngine.Networking.UnityWebRequest __instance, string name, string value)
        {
            try
            {
                if (!CleDuCompte.VersNotreHaapi(__instance?.url)) return;
                if (name != null && name.Equals("apikey", StringComparison.OrdinalIgnoreCase)) CleDuCompte.Prendre(value);
                else if (name != null && name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && value != null && value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                    CleDuCompte.Prendre(value.Substring(7));
            }
            catch { }
        }
    }
}
