using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using Astresang.Launcher;
using Astresang.Server.Admin;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Comptes.Briques;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.Server.Securite;
using Astresang.Server.Securite.ListesIp;

namespace Astresang.Server.Comptes
{
    /// <summary>Le vrai jeu : couper les connexions et oublier les jetons d'un compte.</summary>
    internal sealed class JeuComptes : IJeuComptes
    {
        public void Deconnecter(long compte)
        {
            ClientLaunchRegistry.OublierCompte(compte);
            foreach (var session in GameNodeProxy.SesionesVivas.Values.Where(s => s.AccountId == compte).ToList())
            {
                try { session.Stream?.Socket?.Close(); } catch (Exception) { }
                try { session.Stream?.Close(); } catch (Exception) { }
            }
        }
    }

    /// <summary>
    /// Le module du registre : charge les listes d'IP (DP-05), lit la clé des comptes et ouvre le
    /// service. Sans clé en production, les routes répondent 503 mais le jeu tourne : le launcher
    /// n'en dépend pas encore (DP-15).
    /// </summary>
    internal sealed class ModuleComptes : IFournitModules
    {
        private static ListesIp? _listes;
        private static PlanificateurListesIp? _planificateur;

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Comptes",
                "les comptes (inscription, sessions, double authentification, appareils de confiance, restrictions, emails en boîte de test)",
                Demarrer) { Apres = new[] { "Database", "JournalStaff" }, Avant = new[] { "ApiAdmin" } };
        }

        private static void Demarrer()
        {
            var magasin = new MagasinComptes(Paths.AuthConnectionString);
            var restrictions = new Restrictions(Paths.AuthConnectionString);
            Restrictions.Actuel = restrictions;
            // DP-34 : le joueur voit ses restrictions en entrant dans le monde, même sans la clé des comptes.
            RestrictionsEnJeu.Brancher();
            // D1b-208 : un compte sans PIN se le voit proposer dès la première carte en jeu.
            Pin.PropositionPin.Brancher();
            // D1b-215 (DV.169) : le PIN obligatoire à l'entrée en jeu (choisi à la première, puis redemandé hors IP de confiance).
            Pin.PinObligatoire.Brancher();

            byte[] cle;
            try
            {
                bool peutCreer = ReglagesServeur.Actuel.Profil == Profil.Developpement;
                string texte = Secrets.LireOuCreer(Secrets.Comptes, peutCreer, out bool cree);
                if (cree) Console.WriteLine($"[Comptes] Clé des comptes créée dans {Secrets.Source.Nom}.");
                cle = Convert.FromBase64String(texte);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Comptes] Pas de clé, les routes du site restent fermées : {ex.Message}");
                return;
            }

            ChargerListesIp();
            // La ville de « Dernière connexion : …, Lyon » à l'entrée en jeu (DP-32).
            Admin.Entree.Accueil.VilleDe = ip => Lieu(ip)?.Ville;

            var sansPoints = ReglagesServeur.Valeur(ReglagesComptes.SansPoints)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var normalisation = new NormalisationEmail(new ReglagesEmail
            {
                RetirerSuffixePlus = ReglagesServeur.Booleen(ReglagesComptes.SansPlus),
                DomainesSansPoints = sansPoints,
            });

            ServiceComptes.Actuel = new ServiceComptes(magasin, restrictions, cle, new BoiteDeTest(magasin),
                ReglagesComptes.Actuelles, lieu: Lieu, captcha: null, jeu: new JeuComptes(), alerteStaff: AlerterStaff,
                jetables: EmailsJetables.Charger(Paths.Resolve(Path.Combine("comptes", "jetables.txt"))),
                force: ForceMotDePasse.ChargerCourants(Paths.Resolve(Path.Combine("comptes", "mots-de-passe-courants.txt"))),
                normalisation: normalisation);
            ServiceComptes.Actuel.RefusDuPseudo = Admin.StaffDuJeu.NomsInterdits.RefusPseudo;

            Console.WriteLine("[Comptes] Prêts. Emails : boîte de test (aucun ne part). Captcha : aucun fournisseur branché.");
        }

        /// <summary>
        /// Les listes d'IP (DP-05) : absentes, le lieu est simplement inconnu. Zéro sortie (D1b-145) : elles ne se
        /// téléchargent plus d'elles-mêmes ; ce sont des fichiers locaux posés à la main. Le téléchargement de la
        /// semaine (S8.11) ne repart que si <c>TelechargementAutomatique</c> est vrai dans
        /// <c>reglages-listes-ip.json</c>, sur le vrai serveur seulement, et chaque source doit être dans la liste
        /// blanche des sorties.
        /// </summary>
        private static void ChargerListesIp()
        {
            try
            {
                string dossier = Path.Combine(Paths.DatabaseDir, "listes-ip");
                Directory.CreateDirectory(dossier);
                _listes = ListesIp.Charger(dossier);
                if (DoitTelecharger(_listes.Reglages, Instancia.Actual.Nombre))
                {
                    var client = Securite.SortiesDuServeur.Client(TimeSpan.FromMinutes(10));
                    _planificateur = new PlanificateurListesIp(_listes, new MiseAJourListes(dossier, client, _listes.Reglages), Console.WriteLine);
                    _planificateur.Demarrer();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Comptes] Listes d'IP non chargées : {ex.Message}");
            }
        }

        /// <summary>Le téléchargement automatique des listes : jamais par défaut, jamais sur une copie nommée.</summary>
        internal static bool DoitTelecharger(ReglagesListesIp reglages, string nomInstance)
            => reglages.TelechargementAutomatique && string.IsNullOrEmpty(nomInstance);

        internal static InfosIp? Lieu(string ip) => _listes?.Chercher(ip); // aussi lu par les comptes suspects (DP-26)

        private static void AlerterStaff(string texte) => Admin.JournauxDuServeur.AlertesDuStaff.Alerter("compte", texte);
    }
}
