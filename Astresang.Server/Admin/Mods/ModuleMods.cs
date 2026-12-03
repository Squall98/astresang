using System;
using System.Collections.Generic;
using Astresang.Launcher;
using Astresang.Server.Admin.ComptesDeJeu;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Admin.ModsDuJeu
{
    /// <summary>
    /// Le module du contrôle du jeu (étape DP-30) : ouvre la table des signaux du launcher dans <c>auth.db</c> et la
    /// branche sur les notes de la fiche des comptes. Coupé : le launcher reçoit 503 sur ses routes de contrôle
    /// (les listes, elles, se lisent toujours : ce sont des réglages).
    /// </summary>
    internal sealed class ModuleMods : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("ControleDuJeu",
                "le contrôle du jeu : mods autorisés, fichiers interdits, signaux du launcher (note et badge, rien d'automatique)",
                Demarrer) { Apres = new[] { "Database", "Comptes", "FichesComptes" }, Avant = new[] { "ApiAdmin" } };
        }

        private static void Demarrer()
        {
            var magasin = new MagasinSignaux(Paths.AuthConnectionString);
            ServiceControle.Brancher(magasin, FichesComptes.Actuel?.Magasin);
            var l = ListesControle.Actuelles();
            Console.WriteLine($"[Controle] {l.ModsAutorises.Count} mod(s) autorisé(s), {l.FichiersInterdits.Count} fichier(s) interdit(s), " +
                              $"{magasin.CompterEtat(EtatSignal.Nouveau)} signal(aux) à classer, {magasin.Badges().Count} badge(s) « suspect ».");
        }
    }
}
