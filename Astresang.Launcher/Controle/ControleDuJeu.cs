using System;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;

namespace Astresang.Launcher.Controle
{
    /// <summary>
    /// Branche le contrôle des fichiers du jeu dans la chaîne de lancement (DL-12), sans toucher aux autres étapes :
    /// « controle » juste après « client », « modules » juste après « demarrage ».
    /// </summary>
    public static class ControleDuJeu
    {
        public static ChaineLancement Brancher(ChaineLancement chaine, ITransportLanceur? transport = null, ReglagesControle? reglages = null,
            Func<IReferenceJeu?>? reference = null, ILecteurModules? lecteur = null)
        {
            var r = reglages ?? ReglagesControle.Actuels;
            if (!r.Actif) return chaine;
            var client = new ClientControle(transport, r);
            chaine.InsererApres(EtapesParDefaut.Client, new EtapeControle(client, r, reference ?? ReferenceParDefaut));
            if (r.ModulesActif) chaine.InsererApres(EtapesParDefaut.Demarrage, new EtapeModules(client, r, lecteur));
            return chaine;
        }

        /// <summary>La liste signée de DL-08 (paquets de base, et HD/4K s'ils sont choisis) ; null sans clé ni dépôt.</summary>
        public static IReferenceJeu? ReferenceParDefaut()
            => ReferenceSignee.SiConfiguree(UI.LauncherPreferences.PackHd, UI.LauncherPreferences.Pack4k);
    }
}
