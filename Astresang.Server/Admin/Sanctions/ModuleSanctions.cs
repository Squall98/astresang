using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Admin.SanctionsDuJeu
{
    /// <summary>
    /// Le module des sanctions (étape DP-21) : ouvre les tables de <c>auth.db</c> (types, sanctions), inscrit
    /// le malus au registre des taux et écoute la fin des combats pour le décompter.
    /// </summary>
    internal sealed class ModuleSanctions : IFournitModules
    {
        private static bool _ecoute;

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Sanctions",
                "les sanctions du staff : muet, malus de gains décompté par les combats, interdiction de l'Émissaire, barème proposé",
                Demarrer) { Apres = new[] { "Database", "Comptes" } };
        }

        private static void Demarrer()
        {
            var magasin = new MagasinSanctions(Paths.AuthConnectionString);
            ServiceSanctions.Brancher(magasin);

            // Les bannissements (DP-21b) : la table unique, et le point de contrôle de l'entrée qui la lit.
            var bans = new MagasinBannissements(Paths.AuthConnectionString);
            ServiceBannissements.Brancher(bans);
            // Les réseaux mobiles (DP-43) : un fichier de données, jamais bannis.
            string fichierMobiles = ReglagesServeur.Valeur(ReglagesBannissements.IpMobilesFichier).Trim();
            if (fichierMobiles.Length == 0) fichierMobiles = ReseauxMobiles.FichierParDefaut;
            int mobiles = ReseauxMobiles.Charger(Paths.Resolve(fichierMobiles.Replace('/', System.IO.Path.DirectorySeparatorChar)));
            Console.WriteLine(mobiles > 0
                ? $"[Sanctions] {mobiles} réseau(x) d'opérateurs mobiles chargé(s) ({fichierMobiles}) : leurs IP ne se bannissent jamais."
                : $"[Sanctions] Aucun réseau d'opérateur mobile chargé ({fichierMobiles} absent ou vide) : seul le réglage bannissements.ip_mobiles compte.");
            ServiceContestations.Brancher(new MagasinContestations(Paths.AuthConnectionString));
            if (Comptes.ServiceComptes.Actuel is { } comptes) comptes.Bannissements = bans;
            else Console.WriteLine("[Sanctions] Comptes absents : les bannissements sont posables, mais aucune entrée ne les contrôle.");
            RegistreTaux.Actuel.Inscrire(ServiceSanctions.SourceTaux());
            if (!_ecoute)
            {
                FightEvents.AlRepartir += ServiceSanctions.ApresRepartir;
                // DP-42 : le rappel des sanctions en cours à chaque entrée dans le monde.
                Astresang.Server.Ajouts.Commun.Accroches.EntreeDansLeMonde += ServiceSanctions.AEntreeDansLeMonde;
                _ecoute = true;
            }

            var enCours = magasin.Dernieres(1000, enCoursSeulement: true);
            Console.WriteLine($"[Sanctions] {magasin.Types().Count(t => t.Actif)} type(s) actif(s), {enCours.Count} sanction(s) en cours " +
                              $"dont {enCours.Count(s => s.MalusActif)} malus de gains ; {bans.Dernieres(1000, actifsSeulement: true).Count} bannissement(s) actif(s).");
        }
    }
}
