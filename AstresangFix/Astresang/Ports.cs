using System;
using System.Globalization;
using HarmonyLib;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang : le jeu parle aux ports du serveur de SA copie, plus forcément à 8888 et 5555.
    /// </summary>
    /// <remarks>
    /// Étape D1a-02 (S9.37 : plusieurs étapes en même temps, chacune avec son serveur et son
    /// client). Chaque copie de l'émulateur peut avoir ses ports (<c>instancia.json</c>) ; son
    /// launcher les passe au jeu dans l'environnement :
    ///   ASTRESANG_HAAPI_PORT (8888 par défaut) et ASTRESANG_GAME_PORT (5555 par défaut).
    /// Le mod s'en sert partout où il visait 127.0.0.1:8888 ou :5555 (Class1.cs), et réécrit en plus
    /// les adresses du client qui visent encore 127.0.0.1:8888 (par exemple ConfigUrl dans
    /// StreamingAssets\version), pour qu'une copie du client n'ait aucun fichier à retoucher.
    /// Sans ces variables (jeu lancé par l'ancien launcher, ou à la main) : 8888 et 5555, comme avant.
    ///
    /// Journal : « [Astresang] Ports : HAAPI …, jeu … ».
    /// </remarks>
    internal static class Ports
    {
        internal const int HaapiDeSiempre = 8888;
        internal const int JuegoDeSiempre = 5555;

        internal static int Haapi { get; private set; } = HaapiDeSiempre;
        internal static int Jeu { get; private set; } = JuegoDeSiempre;

        /// <summary>« http://127.0.0.1:&lt;port HAAPI&gt; ».</summary>
        internal static string HaapiUrl => "http://127.0.0.1:" + Haapi.ToString(CultureInfo.InvariantCulture);

        public static void Charger(MelonLogger.Instance log)
        {
            Haapi = Lire("ASTRESANG_HAAPI_PORT", HaapiDeSiempre);
            Jeu = Lire("ASTRESANG_GAME_PORT", JuegoDeSiempre);
            log.Msg($"Ports : HAAPI {Haapi}, jeu {Jeu}" +
                    (Haapi == HaapiDeSiempre && Jeu == JuegoDeSiempre ? " (ceux de toujours)." : " (copie à part)."));
        }

        private static int Lire(string variable, int parDefaut)
        {
            string brut = Environment.GetEnvironmentVariable(variable);
            return int.TryParse(brut, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0 && n <= 65535
                ? n : parDefaut;
        }

        /// <summary>Une adresse qui vise le 8888 de ce PC vise le HAAPI de cette copie.</summary>
        internal static bool Reecrire(ref string url)
        {
            if (Haapi == HaapiDeSiempre || string.IsNullOrEmpty(url)) return false;
            string nouvelle = url.Replace("127.0.0.1:8888", "127.0.0.1:" + Haapi.ToString(CultureInfo.InvariantCulture))
                                 .Replace("localhost:8888", "localhost:" + Haapi.ToString(CultureInfo.InvariantCulture));
            if (nouvelle == url) return false;
            url = nouvelle;
            return true;
        }
    }

    // Même cible que le garde Zéro Ankama (éprouvée dans le client figé), mais en premier : la
    // garde voit ensuite l'adresse déjà corrigée.
    [HarmonyPatch(typeof(UnityEngine.Networking.UnityWebRequest), nameof(UnityEngine.Networking.UnityWebRequest.SendWebRequest))]
    public static class PortsUnityWebRequest
    {
        [HarmonyPriority(Priority.First)]
        public static void Prefix(UnityEngine.Networking.UnityWebRequest __instance)
        {
            try
            {
                string url = __instance.url;
                if (Ports.Reecrire(ref url))
                {
                    __instance.url = url;
                    MelonLogger.Msg($"Ports : adresse redirigée vers {url}");
                }
            }
            catch { }
        }
    }
}
