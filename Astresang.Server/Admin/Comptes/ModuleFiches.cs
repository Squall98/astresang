using System;
using System.Collections.Generic;
using System.Threading;
using Astresang.Server.Comptes;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Admin.ComptesDeJeu
{
    /// <summary>
    /// Le module du registre : ouvre la fiche des comptes sur le service des comptes, et passe une
    /// fois par heure effacer les comptes dont la suppression est arrivée au bout de son délai.
    /// </summary>
    internal sealed class ModuleFiches : IFournitModules
    {
        private static readonly TimeSpan Tour = TimeSpan.FromHours(1);
        private static Timer? _minuterie;

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("FichesComptes",
                "la fiche des comptes pour le staff (liste, notes, adresse changée, suppression à 30 jours)",
                Demarrer) { Apres = new[] { "Comptes" }, Avant = new[] { "ApiAdmin" } };
        }

        private static void Demarrer()
        {
            if (ServiceComptes.Actuel is not { } service)
            {
                Console.WriteLine("[Fiches des comptes] Pas de service des comptes : la fiche reste fermée.");
                return;
            }
            var fiches = FichesComptes.Depuis(service);
            FichesComptes.Actuel = fiches;
            try
            {
                int remis = fiches.Magasin.RetirerRolesDesSupprimes();
                if (remis > 0) Console.WriteLine($"[Fiches des comptes] {remis} compte(s) supprimé(s) n'ont plus de rôle du staff.");
            }
            catch (Exception ex) { Console.WriteLine($"[Fiches des comptes] Rôles des comptes supprimés : {ex.Message}"); }
            _minuterie = new Timer(_ =>
            {
                try
                {
                    int faits = fiches.Purger();
                    if (faits > 0) Console.WriteLine($"[Fiches des comptes] {faits} compte(s) supprimé(s) au bout de leur délai.");
                }
                catch (Exception ex) { Console.WriteLine($"[Fiches des comptes] Suppressions : {ex.Message}"); }
            }, null, TimeSpan.FromMinutes(2), Tour);
            Console.WriteLine("[Fiches des comptes] Prêtes.");
        }
    }
}
