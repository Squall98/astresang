using System;
using System.Collections.Generic;
using Astresang.Launcher;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Admin.Actualites
{
    /// <summary>
    /// Le module des actualités (étape DP-18) : ouvre sa table dans <c>auth.db</c>. Coupé, le panel et le site disent
    /// « pas ouvertes » et rien ne part sur Discord.
    /// </summary>
    internal sealed class ModuleActualites : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Actualites",
                "les actualités et notes de mise à jour écrites dans le panel, lues par le site et le launcher, résumées sur Discord",
                Demarrer) { Apres = new[] { "Database" } };
        }

        private static void Demarrer()
        {
            var magasin = new MagasinActualites(Paths.AuthConnectionString);
            ServiceActualites.Brancher(magasin);
            Console.WriteLine($"[Actualités] {magasin.Compter()} texte(s), dont {magasin.Compter(true)} publié(s).");
        }
    }
}
