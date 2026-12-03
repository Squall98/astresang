using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.Server.Securite;

namespace Astresang.Server.Admin.JournauxDuServeur
{
    /// <summary>
    /// Les durées des journaux (cahier 5.8, RF.20), réglables dans le panel. Valeurs de départ : celles
    /// du cahier ; le chiffre final se fixe à l'ouverture, avec les données personnelles.
    /// </summary>
    internal sealed class ReglagesJournaux : IDeclareReglages
    {
        public const string MoisBase = "journaux.base_mois";
        public const string MoisArchives = "journaux.archives_mois";
        public const string ExportAuto = "journaux.export_auto";
        public const string HeuresTour = "journaux.tour_heures";
        public const string Dossier = "journaux.archives_dossier";

        public IEnumerable<Reglage> Declarer()
        {
            const string module = "Journaux";
            yield return Reglage.Nombre(MoisBase, module,
                "Mois qu'une ligne de journal reste dans la base avant de partir aux archives (chaque mois entier part d'un coup).",
                3, 1, 120);
            yield return Reglage.Nombre(MoisArchives, module,
                "Mois de garde des archives du journal d'activité (2 ans au départ). Celles qui citent une sanction en cours restent ; celles du staff ne s'expirent pas.",
                24, 1, 1200);
            yield return Reglage.OuiNon(ExportAuto, module,
                "Exporter tout seul les mois qui ont fait leur temps. Sans ça, seul le bouton « Exporter et vider » les sort.", true);
            yield return Reglage.Nombre(HeuresTour, module,
                "Toutes les combien d'heures le serveur regarde s'il y a un mois à exporter ou une archive à expirer.",
                6, 1, 168);
            yield return Reglage.Texte(Dossier, module,
                "Où écrire les archives (vide : bases\\archives\\journaux, à côté de la base). Au redémarrage.", "");
        }
    }

    /// <summary>Où en sont les journaux dans ce serveur. Null : le module est coupé (outils, tests d'autres modules).</summary>
    public static class ServiceJournaux
    {
        public static MagasinJournaux? Magasin { get; private set; }
        public static ArchivesJournaux? Archives { get; private set; }

        internal static void Brancher(MagasinJournaux? magasin, ArchivesJournaux? archives)
        {
            Magasin = magasin;
            Archives = archives;
        }
    }

    /// <summary>
    /// Les alertes du staff [MA.25] : dans le panel et sur le Discord du staff, chacun avec son
    /// interrupteur. Sur Discord, elles passent par l'adresse du salon #alertes, comme l'ancre du
    /// journal du staff : le bot les reprendra dans un second temps (cahier 5.15).
    /// Pas d'alerte pour un compte de test (5.4).
    /// </summary>
    public static class AlertesDuStaff
    {
        public const string Panel = PaquetsImpossibles.AlertePanel;
        public const string Discord = PaquetsImpossibles.AlerteDiscord;

        // Rien tant que le serveur n'a pas démarré : un outil ou un test ne parle jamais à Discord.
        private static Func<string, Task<bool>>? _envoyer;
        private static Func<bool> _permis = EnvoiDiscord.Permis;
        private static Func<long, bool> _estTest = DatabaseManager.IsTestAccount;

        /// <summary>Le serveur qui démarre donne son envoi (<see cref="ModuleJournalStaff"/>, module essentiel).</summary>
        internal static void Brancher(Func<string, Task<bool>>? envoyer) => _envoyer = envoyer;

        internal static void PourLesTests(Func<bool>? permis = null, Func<long, bool>? estTest = null)
        {
            _permis = permis ?? _permis;
            _estTest = estTest ?? _estTest;
        }

        /// <param name="journal">Où noter la ligne : le journal du serveur, sauf en test.</param>
        public static void Alerter(string sujet, string texte, long compte = 0, long personnage = 0, ActivityJournal? journal = null)
        {
            try
            {
                if (compte > 0 && _estTest(compte)) return;

                if (ReglagesServeur.Booleen(Panel))
                    (journal ?? ActivityJournal.Current).Write("alerte.staff", compte, personnage, new { sujet, texte });

                if (!ReglagesServeur.Booleen(Discord)) return;
                if (_envoyer == null || !_permis())
                {
                    Console.WriteLine("[Alertes] Non envoyée (Discord coupé ici) : " + texte);
                    return;
                }
                _ = EnvoyerAsync(texte);
            }
            catch (Exception ex)
            {
                // Une alerte ne fait jamais tomber ce qu'elle signale.
                Console.WriteLine($"[Alertes] {sujet} : {ex.GetType().Name}");
            }
        }

        private static async Task EnvoyerAsync(string texte)
        {
            try { await _envoyer!("🚨 " + texte); }
            catch (Exception ex) { Console.WriteLine($"[Alertes] Non envoyée : {ex.GetType().Name}"); }
        }
    }

    /// <summary>
    /// Le module du registre : ouvre <c>bases\journaux.db</c>, y recopie chaque ligne du journal
    /// d'activité et passe l'export et l'expiration. Coupable par « module.journaux.actif ».
    /// </summary>
    internal sealed class ModuleJournaux : IFournitModules
    {
        private static Timer? _minuterie;

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Journaux",
                "les journaux du panel (journal d'activité dans bases\\journaux.db, archives chiffrées chaque mois)",
                Demarrer) { Apres = new[] { "Database", "JournalStaff" } };
        }

        private static void Demarrer()
        {
            var magasin = new MagasinJournaux(Paths.JournauxDb);

            bool peutCreer = ReglagesServeur.Actuel.Profil == Profil.Developpement;
            try
            {
                Secrets.LireOuCreer(Secrets.ArchivesJournaux, peutCreer, out bool cree);
                if (cree) Console.WriteLine($"[Journaux] Clé des archives créée dans {Secrets.Source.Nom}.");
            }
            catch (Exception ex)
            {
                // Sans clé, rien ne part : la base grossit, elle ne perd rien.
                Console.WriteLine($"[Journaux] Pas de clé des archives, aucune archive ne se fera : {ex.Message}");
            }

            string dossier = ReglagesServeur.Valeur(ReglagesJournaux.Dossier);
            var archives = new ArchivesJournaux(magasin, () => JournalStaff.Magasin,
                string.IsNullOrWhiteSpace(dossier) ? Paths.JournauxArchivesDir : dossier.Trim(),
                () => Secrets.Lire(Secrets.ArchivesJournaux) is { } s ? CoffreArchive.Cle(s) : null);
            ServiceJournaux.Brancher(magasin, archives);

            ActivityJournal.Current.Copie = magasin.Deposer;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => magasin.Vider(TimeSpan.FromSeconds(2));
            Console.WriteLine($"[Journaux] {magasin.Chemin} : {magasin.Compter()} ligne(s).");

            long heures = Math.Max(1, ReglagesServeur.Entier(ReglagesJournaux.HeuresTour));
            _minuterie = new Timer(_ => Tour(archives), null, TimeSpan.FromMinutes(2), TimeSpan.FromHours(heures));
        }

        /// <summary>Un tour : ce qui a fait son temps part aux archives, ce qui est trop vieux s'en va.</summary>
        private static void Tour(ArchivesJournaux archives)
        {
            try
            {
                archives.FermerLesOubliees();
                if (ReglagesServeur.Booleen(ReglagesJournaux.ExportAuto))
                    archives.Exporter(ArchivesJournaux.LimiteDeGarde(DateTime.UtcNow, (int)ReglagesServeur.Entier(ReglagesJournaux.MoisBase)));

                var (effacees, gardees) = archives.Expirer((int)ReglagesServeur.Entier(ReglagesJournaux.MoisArchives), SanctionEnCours);
                if (effacees + gardees > 0)
                    Console.WriteLine($"[Journaux] Archives expirées : {effacees} effacée(s), {gardees} gardée(s) pour une sanction en cours.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Journaux] Tour raté : {ex.Message}");
            }
        }

        /// <summary>Sans magasin de sanctions, on garde : dans le doute, une archive reste.</summary>
        internal static bool SanctionEnCours(long compte)
            => Restrictions.Actuel is not { } r || r.Actives(compte).Count > 0;
    }
}
