using System;
using System.Threading;
using System.Threading.Tasks;
using AstresangJournal.Noyau;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1b-201) : après un redémarrage du serveur, le jeu dit au joueur de le relancer par le launcher.
    /// </summary>
    /// <remarks>
    /// Le service Zaap (Thrift), qui donne au jeu son jeton à chaque JOUER, vit dans le processus du serveur : il meurt
    /// avec lui, le jeu ne rouvre jamais sa connexion, et le JOUER de l'écran de connexion ne mène plus nulle part. En
    /// fond, toutes les <c>lien_lanceur.secondes</c>, le mod relit <c>/astresang/mod/sujets.json</c> ; quand son
    /// <c>demarrage</c> change (<see cref="LienDuLanceur"/>), il montre le bandeau « lanceur.relancer » (texte servi par
    /// <c>datos\identite\client.json</c>), puis le redit toutes les <c>lien_lanceur.rappel_secondes</c>. Aucun patch
    /// Harmony : rien du jeu n'est changé.
    ///
    /// Journal : « [Astresang] LienDuLanceur : le serveur a redémarré, le jeu doit être relancé par le launcher. »
    /// </remarks>
    internal static class LienDuLanceurJeu
    {
        private static int _branche;

        public static void Brancher(MelonLogger.Instance log)
        {
            if (Interlocked.Exchange(ref _branche, 1) == 1) return;
            Commun.RegistrePatchs.Noter("LienDuLanceur", "redémarrage du serveur (en fond)", true);
            Task.Run(async () =>
            {
                LienDuLanceur lien = null;
                bool annonce = false;
                while (true)
                {
                    var r = Commun.ClientServi.Actuels;
                    try
                    {
                        if (lien == null) lien = new LienDuLanceur(r.RappelLienSecondes);
                        string json = Commun.CanalServeur.Lire("sujets", frais: true);
                        if (lien.Observer(json, DateTime.UtcNow))
                        {
                            if (!annonce)
                            {
                                annonce = true;
                                log.Msg("LienDuLanceur : le serveur a redémarré, le jeu doit être relancé par le launcher.");
                            }
                            MessageEnJeu.Dire("lanceur.relancer");
                        }
                    }
                    catch (Exception ex)
                    {
                        log.Warning($"LienDuLanceur : lecture impossible ({ex.GetType().Name}).");
                    }
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(2, r.SecondesLien)));
                }
            });
        }
    }
}
