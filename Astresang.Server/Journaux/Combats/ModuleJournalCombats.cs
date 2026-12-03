using System;
using System.Collections.Generic;
using System.Threading;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Journaux.Combats
{
    /// <summary>
    /// Les durées de garde des journaux de combat (cahier 5.8, RF.20), réglables dans le panel.
    /// Valeurs de départ : celles du cahier ; le chiffre final se fixe à l'ouverture, avec les
    /// données personnelles.
    /// </summary>
    internal sealed class ReglagesCombats : IDeclareReglages
    {
        public const string JoursSolo = "journaux.combats.jours_solo";
        public const string JoursAPlusieurs = "journaux.combats.jours_a_plusieurs";
        public const string JoursSignale = "journaux.combats.jours_signale";
        public const string MoisArchives = "journaux.combats.archives_mois";
        public const string HeuresPurge = "journaux.combats.purge_heures";

        public IEnumerable<Reglage> Declarer()
        {
            const string module = "Journaux de combat";
            yield return Reglage.Nombre(JoursSolo, module,
                "Jours qu'un combat solo, sans signalement, reste dans la base avant d'être effacé (pas archivé).",
                15, 1, 3650);
            yield return Reglage.Nombre(JoursAPlusieurs, module,
                "Jours qu'un combat à plusieurs (défi, Kolizéum) reste dans la base avant de partir aux archives.",
                15, 1, 3650);
            yield return Reglage.Nombre(JoursSignale, module,
                "Jours qu'un combat signalé reste dans la base avant de partir aux archives.",
                30, 1, 3650);
            yield return Reglage.Nombre(MoisArchives, module,
                "Mois de garde des archives de combats (2 ans au départ). Les combats gardés et ceux liés à une sanction en cours restent sans limite.",
                24, 1, 1200);
            yield return Reglage.Nombre(HeuresPurge, module,
                "Toutes les combien d'heures la purge des journaux de combat passe (aussi au démarrage).",
                6, 1, 168);
        }

        public static ReglesPurge Actuelles() => new ReglesPurge(
            (int)ReglagesServeur.Entier(JoursSolo),
            (int)ReglagesServeur.Entier(JoursAPlusieurs),
            (int)ReglagesServeur.Entier(JoursSignale),
            (int)ReglagesServeur.Entier(MoisArchives));
    }

    /// <summary>
    /// Le module du registre de démarrage : ouvre <c>bases\combats.db</c>, écoute les combats,
    /// et lance la purge au démarrage puis à intervalle régulier. Coupable par
    /// « module.journalcombats.actif » (au redémarrage).
    /// </summary>
    internal sealed class ModuleJournalCombats : IFournitModules
    {
        private static Timer? _minuterie;

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("JournalCombats",
                "les journaux de combat (chaque combat noté dans bases\\combats.db, purge régulière)",
                Demarrer);
        }

        private static void Demarrer()
        {
            var magasin = new MagasinCombats(Astresang.Launcher.Paths.CombatsDb,
                                             Astresang.Launcher.Paths.CombatsArchivesDir);
            JournalCombats.Brancher(magasin, new EcrivainCombats());
            Console.WriteLine($"[Journal des combats] {magasin.Chemin} (prochain n° {magasin.ProchainNumero()})");

            long heures = Math.Max(1, ReglagesServeur.Entier(ReglagesCombats.HeuresPurge));
            _minuterie = new Timer(_ => PurgerEnFond(), null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(heures));
        }

        /// <summary>La purge, sur la file d'écriture (jamais en même temps qu'une écriture).</summary>
        internal static void PurgerEnFond()
        {
            var magasin = JournalCombats.Magasin;
            var ecrivain = JournalCombats.Ecrivain;
            if (magasin == null || ecrivain == null) return;
            ecrivain.Deposer(() =>
            {
                var b = magasin.Purger(ReglagesCombats.Actuelles());
                Console.WriteLine($"[Journal des combats] Purge : {b.Supprimes} effacé(s), {b.Archives} archivé(s), " +
                                  $"{b.ArchivesExpirees} archive(s) expirée(s), {b.FichiersSupprimes} fichier(s) d'archive vidé(s), " +
                                  $"{b.Gardes} gardé(s) sans limite.");
            });
        }
    }
}
