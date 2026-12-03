using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.Evenements
{
    /// <summary>
    /// Les réglages des événements et du planificateur d'annonces (étape DP-33, S2.19, S2.20, cahier 5.10). Valeurs de départ
    /// prudentes, toutes réglables dans le panel. Discord ne part de toute façon que si le serveur en a le droit ici
    /// (<c>EnvoiDiscord.Permis</c> : coupé dans une copie d'essai).
    /// </summary>
    internal sealed class ReglagesEvenements : IDeclareReglages
    {
        public const string Module = "Evenements";

        public const string Discord = "evenements.discord";
        public const string ReboursMinutes = "evenements.rebours_minutes";
        public const string RappelDiscordMinutes = "evenements.rappel_discord_minutes";
        public const string FinEnJeu = "evenements.fin_en_jeu";
        public const string FinDiscord = "evenements.fin_discord";
        public const string DureeMaxHeures = "evenements.duree_max_heures";
        public const string ProgrammerMaxJours = "evenements.programmer_max_jours";
        public const string RetardMaxMinutes = "evenements.retard_max_minutes";
        public const string TicSecondes = "evenements.tic_secondes";
        public const string Fuseau = "evenements.fuseau";
        public const string SiteJoursFinis = "evenements.site_jours_finis";
        public const string AnnonceMax = "evenements.annonce_max";
        public const string TitreMax = "evenements.titre_max";
        public const string FacteurMax = "evenements.facteur_max";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Discord, Module,
                "Poster sur le salon des annonces du Discord les annonces des événements « annoncés » et les annonces programmées qui le demandent.", true);
            yield return Reglage.Texte(ReboursMinutes, Module,
                "Compte à rebours en jeu d'un événement programmé et annoncé : quand le redire, en minutes avant le début (séparées par des virgules).",
                "1440,60,30,10,5,1") with
            {
                Verifier = t => Minutes(t, true),
                Attendu = "des minutes séparées par des virgules, par exemple 1440,60,30,10,5,1",
            };
            yield return Reglage.Texte(RappelDiscordMinutes, Module,
                "Rappels sur Discord d'un événement programmé et annoncé, en minutes avant le début (vide : aucun rappel ; le message de départ a déjà son compte à rebours).",
                "60") with
            {
                Verifier = t => Minutes(t, true),
                Attendu = "des minutes séparées par des virgules, ou rien",
            };
            yield return Reglage.OuiNon(FinEnJeu, Module, "Dire en jeu qu'un événement annoncé est terminé.", true);
            yield return Reglage.OuiNon(FinDiscord, Module, "Dire aussi sur Discord qu'un événement annoncé est terminé.", false);
            yield return Reglage.Nombre(DureeMaxHeures, Module, "Durée la plus longue d'un événement, en heures.", 168, 1, 24 * 60);
            yield return Reglage.Nombre(ProgrammerMaxJours, Module, "Jusqu'à combien de jours à l'avance on peut programmer.", 60, 1, 400);
            yield return Reglage.Nombre(RetardMaxMinutes, Module,
                "Une annonce de compte à rebours en retard de plus de tant de minutes (serveur éteint à ce moment) ne part plus.", 10, 1, 1440);
            yield return Reglage.Nombre(TicSecondes, Module, "Toutes les combien de secondes le planificateur regarde ce qui est à faire.", 5, 1, 60);
            yield return Reglage.Texte(Fuseau, Module,
                "Fuseau horaire des dates tapées dans le panel et des heures dites aux joueurs.", "Europe/Paris");
            yield return Reglage.Nombre(SiteJoursFinis, Module, "Combien de jours le site montre encore un événement annoncé une fois fini.", 7, 0, 90);
            yield return Reglage.Nombre(AnnonceMax, Module, "Longueur la plus grande d'une annonce programmée (caractères).", 500, 20, 2000);
            yield return Reglage.Nombre(TitreMax, Module, "Longueur la plus grande du nom d'un événement (caractères).", 80, 10, 200);
            yield return Reglage.Nombre(FacteurMax, Module, "Multiplicateur le plus grand d'un événement de bonus de taux.", 10, 1, 100);
        }

        /// <summary>« 60, 30,10 » → « 60,30,10 » (du plus grand au plus petit), ou null si un morceau ne va pas.</summary>
        internal static string? Minutes(string texte, bool videPermis)
        {
            var liste = LireMinutes(texte);
            if (liste == null) return null;
            if (liste.Count == 0) return videPermis ? "" : null;
            return string.Join(",", liste);
        }

        internal static List<int>? LireMinutes(string? texte)
        {
            var liste = new List<int>();
            foreach (var morceau in (texte ?? "").Split(new[] { ',', ';', ' ' }, System.StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(morceau, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int m)
                    || m < 1 || m > 60 * 24 * 60) return null;
                if (!liste.Contains(m)) liste.Add(m);
            }
            liste.Sort((a, b) => b.CompareTo(a));
            return liste;
        }
    }
}
