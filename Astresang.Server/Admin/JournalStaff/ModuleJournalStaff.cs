using System;
using System.Collections.Generic;
using System.Threading;
using Astresang.Launcher;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.Server.Securite;

namespace Astresang.Server.Admin.JournalDuStaff
{
    /// <summary>
    /// Les réglages du journal du staff. Le seuil du don n'était pas décidé [S2.15] : valeurs
    /// prudentes, le fondateur les change dans le panel.
    /// </summary>
    internal sealed class ReglagesJournalStaff : IDeclareReglages
    {
        public const string SeuilKamas = "journal_staff.seuil_don_kamas";
        public const string SeuilObjets = "journal_staff.seuil_don_objets";
        public const string Fondateur = "journal_staff.compte_fondateur";
        public const string Discord = "journal_staff.discord";
        public const string DiscordCopie = "journal_staff.discord_depuis_une_copie";

        public IEnumerable<Reglage> Declarer()
        {
            const string module = "Journal du staff";
            yield return Reglage.Nombre(SeuilKamas, module,
                "Kamas donnés d'un coup par le staff à partir desquels une alerte part sur le Discord du staff.",
                1_000_000, 1, 1_000_000_000_000);
            yield return Reglage.Nombre(SeuilObjets, module,
                "Objets donnés d'un coup par le staff à partir desquels une alerte part sur le Discord du staff.",
                100, 1, 1_000_000);
            yield return Reglage.Nombre(Fondateur, module,
                "Numéro du compte du fondateur : ses dons n'envoient pas d'alerte (ils restent au journal). 0 = personne.",
                1, 0, long.MaxValue);
            yield return Reglage.OuiNon(Discord, module,
                "Envoyer sur le Discord du staff l'ancre quotidienne du journal et les alertes de don.", true) with
            {
                Dangereux = v => v == "false",
                PourquoiDangereux = "sans ancre, le journal du staff peut être réécrit sans que ça se voie",
            };
            yield return Reglage.OuiNon(DiscordCopie, module,
                "Laisser une copie d'essai (instancia.json) envoyer aussi sur Discord. Sinon, seul le vrai serveur envoie.", false);
        }
    }

    /// <summary>
    /// Le module du registre : ouvre <c>bases\journal-staff.db</c>, contrôle la chaîne au démarrage
    /// et passe l'ancre. Essentiel : pas d'interrupteur, le staff ne se coupe pas sa surveillance.
    /// </summary>
    internal sealed class ModuleJournalStaff : IFournitModules
    {
        private static readonly TimeSpan Tour = TimeSpan.FromMinutes(5);
        private static Timer? _minuterie;

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("JournalStaff",
                "le journal du staff (chaque geste noté et chaîné dans bases\\journal-staff.db, ancre quotidienne sur Discord)",
                Demarrer) { Essentiel = true, Apres = new[] { "Database" } };
        }

        private static void Demarrer()
        {
            var magasin = new MagasinJournalStaff(Paths.JournalStaffDb);
            JournalStaff.Brancher(magasin);
            JournauxDuServeur.AlertesDuStaff.Brancher(texte => EnvoiDiscord.EnvoyerAsync(Secrets.DiscordAlertes, texte));

            var controle = magasin.Controler();
            Console.WriteLine(controle.Ok
                ? $"[Journal du staff] {magasin.Chemin} : {controle.Lignes} ligne(s), chaîne intacte."
                : "[Journal du staff] " + AncrageStaff.TexteChaineCassee(controle));

            var ancrage = new AncrageStaff(magasin,
                texte => EnvoiDiscord.EnvoyerAsync(Secrets.DiscordAlertes, texte), permis: EnvoiDiscord.Permis);
            _minuterie = new Timer(_ =>
            {
                try { ancrage.TicAsync().GetAwaiter().GetResult(); }
                catch (Exception ex) { Console.WriteLine($"[Journal du staff] Ancre : {ex.Message}"); }
            }, null, TimeSpan.FromMinutes(1), Tour);
        }
    }
}
