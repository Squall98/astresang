using System;
using System.Collections.Generic;
using Astresang.Launcher;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Admin.Droits
{
    /// <summary>
    /// Le module du registre : remplit les rôles au premier passage et ouvre la double validation.
    /// Essentiel : sans lui, les droits ne suivraient plus la page du panel.
    /// </summary>
    internal sealed class ModuleDroits : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Droits",
                "les rôles et les droits du staff (matrice dans auth.db, double validation)",
                Demarrer) { Essentiel = true, Apres = new[] { "Database", "JournalStaff" }, Avant = new[] { "Comptes" } };
        }

        private static void Demarrer()
        {
            var magasin = new MagasinDroits(Paths.AuthConnectionString);
            magasin.Semer();
            Autorisations.Brancher(magasin);

            var validation = new DoubleValidation(magasin,
                heures: () => (int)ReglagesServeur.Entier(ReglagesDroits.ValidationHeures),
                minutesCommande: () => (int)ReglagesServeur.Entier(ReglagesDroits.ValidationCommandeMinutes));
            DoubleValidation.Actuelle = validation;

            int perdues = validation.ExpirerAuDemarrage();
            Console.WriteLine($"[Droits] {magasin.Roles().Count} rôles, {magasin.Regles().Count} droits."
                              + (perdues > 0 ? $" {perdues} demande(s) de double validation à refaire : le serveur a redémarré." : ""));
        }
    }
}
