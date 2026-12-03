using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.Server.Securite;

namespace Astresang.Server.Admin.Socle
{
    internal sealed class ReglagesApiAdmin : IDeclareReglages
    {
        public const string SauvegardesGardees = "api_admin.sauvegardes_gardees";

        /// <summary>L'adresse du panel, pour le bouton « Ouvrir le panel » de la fenêtre du serveur (DP-13).</summary>
        public const string AdressePanel = "panel.adresse";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(SauvegardesGardees, "API d'administration",
                "Combien de sauvegardes faites depuis le panel on garde (les plus anciennes s'en vont).",
                5, 1, 100);
            yield return Reglage.Texte(AdressePanel, "API d'administration",
                "L'adresse du panel web, ouverte par le bouton « Ouvrir le panel » de la fenêtre du serveur (http ou https).",
                "http://127.0.0.1:8890/");
        }
    }

    /// <summary>
    /// Le module du registre : ouvre l'API d'administration sur 127.0.0.1. Coupable par
    /// « module.apiadmin.actif » (au redémarrage). Un écouteur qui ne s'ouvre pas ne fait pas tomber
    /// le jeu : la console le dit, et il réessaie (un redémarrage peut trouver le port encore pris).
    /// </summary>
    internal sealed class ModuleApiAdmin : IFournitModules
    {
        private const int Essais = 15;

        internal static EcouteurAdmin? Ecouteur { get; private set; }

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("ApiAdmin",
                "l'API d'administration (127.0.0.1, ce que le panel demande au serveur)",
                Demarrer) { Apres = new[] { "Database", "JournalStaff", "Comptes", "Droits" } };
        }

        private static void Demarrer()
        {
            // En développement, le serveur crée sa clé, comme le poivre : personne ne la voit.
            // En production, elle doit déjà être rangée, et sans elle la porte reste fermée.
            bool peutCreer = ReglagesServeur.Actuel.Profil == Profil.Developpement;
            try
            {
                Secrets.LireOuCreer(Secrets.ApiAdmin, peutCreer, out bool cree);
                if (cree) Console.WriteLine($"[API admin] Clé de service créée dans {Secrets.Source.Nom}.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[API admin] Pas de clé de service, l'API reste fermée : {ex.Message}");
                return;
            }

            var api = new ApiAdmin(() => Secrets.Lire(Secrets.ApiAdmin), new ComptesServeur(), new ActionsServeur(), () => Comptes.ServiceComptes.Actuel,
                () => Droits.DoubleValidation.Actuelle);
            Ecouteur = new EcouteurAdmin(Instancia.Actual.PuertoAdmin, api);
            _ = OuvrirAsync(Ecouteur);
        }

        private static async Task OuvrirAsync(EcouteurAdmin ecouteur)
        {
            for (int essai = 1; essai <= Essais; essai++)
            {
                try
                {
                    ecouteur.Demarrer();
                    Console.WriteLine($"[API admin] À l'écoute sur 127.0.0.1:{ecouteur.Port} (/admin/v1).");
                    return;
                }
                catch (Exception ex)
                {
                    if (essai == Essais)
                        Console.WriteLine($"[API admin] Port {ecouteur.Port} impossible à ouvrir : {ex.Message}");
                    await Task.Delay(TimeSpan.FromSeconds(2));
                }
            }
        }
    }
}
