using System;
using System.Collections.Generic;
using Astresang.Launcher;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Admin.ProfilPublic
{
    /// <summary>
    /// Le module du profil public et des classements (étape D4-13) : branche sa base, puis publie au mod du jeu (canal, sujet
    /// <c>voir-profil</c>) l'adresse du profil sur le site, pour « Voir le profil » du menu d'un joueur (IV.16). Rien de privé.
    /// </summary>
    internal sealed class ModuleProfil : IFournitModules
    {
        public const string Sujet = "voir-profil";

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Profil",
                "classements et profil public du site (D4-13) ; « Voir le profil » du jeu ouvre le profil sur le site", Demarrer)
            { Apres = new[] { "Database" } };
        }

        private static void Demarrer()
        {
            ServiceProfil.Magasin = new MagasinProfil(DatabaseManager.WorldConnectionString, Paths.AuthConnectionString,
                FichesPersonnages.MagasinPersonnages.NomObjetDuMonde);
            try { CanalMod.Publier(Sujet, PourLeMod); }
            catch (Exception ex) { Console.WriteLine($"[Profil] Canal du mod : {ex.Message}"); }
            Console.WriteLine($"[Profil] Classements et profils {(ServiceProfil.Ouvert() ? "ouverts" : "fermés")} ; « Voir le profil » du jeu : {PourLeModBrut().adresse}.");
        }

        /// <summary>Ce que le mod lit : l'interrupteur et le début de l'adresse (le mod ajoute le nom du personnage).</summary>
        internal static (bool actif, string adresse) PourLeModBrut()
        {
            string site = ReglagesProfil.Valeur(Astresang.Server.Comptes.ReglagesComptes.AdresseSite, "https://127.0.0.1:8891").Trim().TrimEnd('/');
            string chemin = ReglagesProfil.Valeur(ReglagesProfil.CheminSite, "/profil/").Trim();
            if (!chemin.StartsWith('/')) chemin = "/" + chemin;
            if (!chemin.EndsWith('/')) chemin += "/";
            bool actif = ServiceProfil.Ouvert() && ReglagesProfil.Oui(ReglagesProfil.VoirProfilJeu, true) && site.Length > 0;
            return (actif, site + chemin);
        }

        private static object PourLeMod()
        {
            var (actif, adresse) = PourLeModBrut();
            return new { actif, adresse };
        }
    }
}
