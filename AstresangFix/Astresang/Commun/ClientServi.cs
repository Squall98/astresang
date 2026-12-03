using System;
using System.Threading;
using System.Threading.Tasks;
using AstresangJournal.Noyau;
using MelonLoader;

namespace AstresangFix.Astresang.Commun
{
    /// <summary>
    /// Astresang (étape DL-21) : les réglages et les textes du mod servis par le sujet « client » du canal
    /// (<see cref="ReglagesClient"/>), lus une fois au démarrage, en fond, pour tous les patchs.
    /// </summary>
    /// <remarks>
    /// La langue du jeu est lue sur le fil de l'image seulement (<see cref="Langue"/> touche au client).
    /// Journal : « [Astresang] ClientServi : réglages et textes du serveur » ou « … valeurs de repli ».
    /// </remarks>
    internal static class ClientServi
    {
        private static volatile ReglagesClient _r = new ReglagesClient();
        private static int _branche;

        public static ReglagesClient Actuels => _r;

        public static void Brancher(MelonLogger.Instance log)
        {
            if (Interlocked.Exchange(ref _branche, 1) == 1) return;
            Task.Run(() =>
            {
                string json = null;
                for (int essai = 1; essai <= 3 && json == null; essai++)
                {
                    json = CanalServeur.Lire(ReglagesClient.Sujet, frais: true);
                    if (json == null) Thread.Sleep(5000);
                }
                _r = ReglagesClient.Lire(json);
                log.Msg($"ClientServi : {(_r.DuServeur ? "réglages et textes du serveur" : "valeurs de repli (serveur muet)")}.");
            });
        }

        /// <summary>La langue choisie dans le jeu, sinon celle que le mod a reconnue, sinon le français.</summary>
        public static string Langue()
        {
            try
            {
                string choisie = Il2CppCore.Localization.LocalizedStringUtilities.SelectedLocale;
                if (!string.IsNullOrEmpty(choisie)) return choisie;
            }
            catch (Exception)
            {
                // Pas encore initialisée : la langue reconnue par le mod.
            }
            return AstresangLanguage.Current ?? ReglagesClient.LangueDeRepli;
        }
    }
}
