using System;
using System.Collections.Concurrent;
using System.Reflection;
using HarmonyLib;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape DL-21) : les textes du jeu remplacés par clé, servis par le serveur
    /// (<c>datos/identite/client.json</c>, <c>textes_du_jeu</c>) : le libellé « question secrète » de la suppression
    /// d'un personnage, qui demande en fait le code PIN, et le nom de l'icône du malus.
    /// </summary>
    /// <remarks>
    /// Une clé est un nom (<c>ui.charSel.secretQuestion</c>) ou un numéro (1147964).
    /// Journal : « [Astresang] TextesDuClient : N patch(s) posé(s) », puis « … : texte CLÉ remplacé » une fois par clé.
    /// </remarks>
    internal static class TextesDuClient
    {
        private static readonly ConcurrentDictionary<string, bool> Dits = new ConcurrentDictionary<string, bool>();
        private static MelonLogger.Instance _log;

        public static void Brancher(HarmonyLib.Harmony harmony, MelonLogger.Instance log)
        {
            _log = log;
            var type = typeof(Il2CppCore.Localization.LocalizedStringUtilities);
            int poses = 0;
            poses += Poser(harmony, type, "Localized", typeof(string), nameof(ParNom));
            poses += Poser(harmony, type, "GetLocalized", typeof(string), nameof(ParNom));
            poses += Poser(harmony, type, "GetLocalized", typeof(int), nameof(ParNumero));
            poses += Poser(harmony, type, "GetLocalized", typeof(uint), nameof(ParNumeroNonSigne));
            log.Msg($"TextesDuClient : {poses} patch(s) posé(s).");
        }

        private static int Poser(HarmonyLib.Harmony harmony, Type type, string methode, Type parametre, string suite)
        {
            string nom = $"{methode}({parametre.Name})";
            try
            {
                var cible = AccessTools.Method(type, methode, new[] { parametre });
                if (cible == null)
                {
                    Commun.RegistrePatchs.Noter("TextesDuClient", nom, false, "méthode absente");
                    return 0;
                }
                harmony.Patch(cible, postfix: new HarmonyMethod(typeof(TextesDuClient).GetMethod(suite, BindingFlags.Static | BindingFlags.NonPublic)));
                Commun.RegistrePatchs.Noter("TextesDuClient", nom, true);
                return 1;
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter("TextesDuClient", nom, false, ex.Message);
                return 0;
            }
        }

        // Appelées pour chaque texte du jeu : rien d'autre qu'une recherche tant que la clé n'est pas visée.
        private static void ParNom(string __0, ref string __result)
        {
            var r = Commun.ClientServi.Actuels;
            if (!r.Remplace(__0)) return;
            if (r.TexteDuJeu(__0, Commun.ClientServi.Langue()) is string texte) Remplacer(__0, texte, ref __result);
        }

        private static void ParNumero(int __0, ref string __result) => Numero(__0, ref __result);

        private static void ParNumeroNonSigne(uint __0, ref string __result) => Numero(unchecked((int)__0), ref __result);

        private static void Numero(int cle, ref string resultat)
        {
            var r = Commun.ClientServi.Actuels;
            if (!r.Remplace(cle)) return;
            if (r.TexteDuJeu(cle, Commun.ClientServi.Langue()) is string texte) Remplacer(cle.ToString(), texte, ref resultat);
        }

        private static void Remplacer(string cle, string texte, ref string resultat)
        {
            resultat = texte;
            if (Dits.TryAdd(cle, true)) _log?.Msg($"TextesDuClient : texte {cle} remplacé.");
        }
    }
}
