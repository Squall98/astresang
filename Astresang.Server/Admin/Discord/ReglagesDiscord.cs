using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.DiscordDuJeu
{
    /// <summary>
    /// Les réglages de la porte du bot Discord (étape DP-24 ; sanctions et modules : DP-24b). Valeurs prudentes, toutes réglables dans le panel.
    /// </summary>
    internal sealed class ReglagesDiscord : IDeclareReglages
    {
        public const string Module = "Discord";

        public const string DecalagePort = "discord_bot.decalage_port";
        public const string BugsParHeure = "discord_bot.bugs_par_heure";
        public const string SecondesPanel = "discord_bot.secondes_panel";
        public const string MinutesCode = "discord_bot.minutes_code";
        public const string ExclusionMinutesMax = "discord_bot.exclusion_minutes_max";
        public const string EssaisSanction = "discord_bot.essais_sanction";
        public const string TachesParTour = "discord_bot.taches_par_tour";
        public const string SecondesAbsent = "discord_bot.secondes_absent";

        /// <summary>Le nom du secret (coffre <c>astresang/bot-serveur</c>) : la clé que le bot présente au serveur.</summary>
        public const string NomCle = "bot-serveur";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(DecalagePort, Module,
                "Porte du bot Discord : son port est celui de l'API d'administration plus ce décalage (127.0.0.1 seulement). Au redémarrage.",
                10, 1, 1000);
            yield return Reglage.Nombre(BugsParHeure, Module,
                "Combien de /bug une même personne de Discord peut envoyer en une heure.", 3, 1, 100);
            yield return Reglage.Nombre(SecondesPanel, Module,
                "Combien de secondes le serveur attend le panel quand il lui relaie un /bug.", 10, 1, 120);
            yield return Reglage.Nombre(MinutesCode, Module,
                "Durée de vie, en minutes, d'un code de liaison entre un compte de jeu et un compte Discord.", 10, 1, 1440);
            yield return Reglage.Nombre(ExclusionMinutesMax, Module,
                "Exclusion Discord (muet) la plus longue que le staff peut poser, en minutes (Discord n'accepte pas plus de 28 jours).",
                40320, 1, 40320);
            yield return Reglage.Nombre(EssaisSanction, Module,
                "Combien de fois le bot réessaie une sanction Discord qu'il n'a pas pu appliquer ou lever, avant de la marquer « échec ».",
                3, 1, 20);
            yield return Reglage.Nombre(TachesParTour, Module,
                "Combien de sanctions Discord le bot reçoit au plus à chaque tour.", 20, 1, 100);
            yield return Reglage.Nombre(SecondesAbsent, Module,
                "Après combien de secondes sans tour du bot le panel du bot le dit absent.", 120, 10, 3600);
        }
    }
}
