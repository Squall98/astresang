using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>
    /// Les règles des missions de guilde (étape D1b-280), toutes réglables dans le panel.
    /// </summary>
    /// <remarks>
    /// Valeurs de départ : l'officiel Dofus 3 tel que le décrit le guide des guildes (dofuspourlesnoobs.com/guildes.html,
    /// mis à jour en octobre 2026) : 12 missions par semaine, au moins 2 rangs et 3 catégories cochés, remise à zéro le
    /// mardi à 7 h, relance payée en kamas de guilde selon le palier (50 à 750, la table <c>rerollCost</c> du client).
    /// </remarks>
    public sealed record ReglesMissionsGuilde
    {
        public bool Actif { get; init; } = true;
        public int TailleReserve { get; init; } = 12;
        public int MardiHeure { get; init; } = 7;
        public int RangsMin { get; init; } = 2;
        public int CategoriesMin { get; init; } = 3;
        public int PalierDepart { get; init; } = 1;
        public bool RelancePayante { get; init; } = true;

        /// <summary>Les objectifs se suivent en combat (FightEvents) et une mission finie remplit la jauge (D1b-281).</summary>
        public bool SuiviObjectifs { get; init; } = true;

        /// <summary>
        /// XP de guilde d'un jalon = colonne <c>xp</c> du client (40, puis 4 par jalon au palier 1 : 52 par semaine au plus)
        /// multipliée par ce nombre. 1 = valeur du client telle quelle (supposée en XP brute, D1b-281).
        /// </summary>
        public int MultiplicateurXp { get; init; } = 1;

        /// <summary>
        /// Les supercatégories que la réserve tire (1 Donjon, 2 Régulation, 3 Anomalie, 4 Songes infinis, 5 Contrats).
        /// La 6 (Événements, « missions spéciales ») s'ajoute à part quand un événement tourne : lot M4, après E1.
        /// </summary>
        public string CategoriesTirablesTexte { get; init; } = "1,2,3,4,5";

        // ─── Récompenses et missions liées (étape D1b-282) ───────────────────────

        /// <summary>Guildatons qu'un membre peut gagner par semaine (officiel : 250, plafond de la jauge personnelle).</summary>
        public int PlafondGuildatons { get; init; } = 250;

        /// <summary>Heures dans la guilde avant de gagner des guildatons (officiel : 24 h).</summary>
        public int HeuresAvantGains { get; init; } = 24;

        /// <summary>Les reconnaissances des jalons de la semaine vont au coffre de la guilde à la remise du mardi.</summary>
        public bool RecompensesAuCoffre { get; init; } = true;

        /// <summary>L'onglet du coffre de guilde qui les reçoit.</summary>
        public int OngletCoffre { get; init; } = 1;

        /// <summary>L'objet « Guildaton » (client 3.6.10.11 : 32441).</summary>
        public int ObjetGuildaton { get; init; } = RecompensesMissionsGuilde.Guildaton;

        /// <summary>L'objet « Reconnaissance de guilde » (client 3.6.10.11 : 32442).</summary>
        public int ObjetReconnaissance { get; init; } = RecompensesMissionsGuilde.Reconnaissance;

        /// <summary>Les missions d'événement (supercatégorie 6) s'ajoutent à la réserve quand leur événement est ouvert.</summary>
        public bool MissionsEvenements { get; init; } = true;

        public IReadOnlyList<int> CategoriesTirables() => Liste(CategoriesTirablesTexte);

        /// <summary>« 1, 2,x,3 » → 1, 2, 3 (sans doublon, dans l'ordre).</summary>
        public static IReadOnlyList<int> Liste(string? texte)
            => (texte ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0)
                .Where(n => n > 0).Distinct().ToList();

        public static string Texte(IEnumerable<int> l) => string.Join(",", l);
    }

    internal sealed class ReglagesMissionsGuilde : IDeclareReglages
    {
        public const string Module = "Guilde : missions";
        public const string Actif = "missions_guilde.actif";
        public const string Taille = "missions_guilde.taille_reserve";
        public const string Heure = "missions_guilde.mardi_heure";
        public const string RangsMin = "missions_guilde.rangs_min";
        public const string CategoriesMin = "missions_guilde.categories_min";
        public const string PalierDepart = "missions_guilde.palier_depart";
        public const string RelancePayante = "missions_guilde.relance_payante";
        public const string Categories = "missions_guilde.categories_tirees";
        public const string Suivi = "missions_guilde.suivi_objectifs";
        public const string MultiXp = "missions_guilde.multiplicateur_xp";
        public const string PlafondJetons = "missions_guilde.plafond_guildatons";
        public const string Heures = "missions_guilde.heures_avant_gains";
        public const string AuCoffre = "missions_guilde.recompenses_au_coffre";
        public const string Onglet = "missions_guilde.onglet_coffre";
        public const string ObjetJeton = "missions_guilde.objet_guildaton";
        public const string ObjetReco = "missions_guilde.objet_reconnaissance";
        public const string Evenements = "missions_guilde.missions_evenements";

        public IEnumerable<Reglage> Declarer()
        {
            var d = new ReglesMissionsGuilde();
            yield return Reglage.OuiNon(Actif, Module, "Les missions de guilde existent (réserve de la semaine, relance, remise à zéro du mardi).", d.Actif);
            yield return Reglage.Nombre(Taille, Module, "Missions tirées dans la réserve de chaque guilde, chaque semaine (officiel : 12).", d.TailleReserve, 1, 60);
            yield return Reglage.Nombre(Heure, Module, "Heure du mardi (heure du serveur) où la semaine des missions recommence (officiel : 7 h).", d.MardiHeure, 0, 23);
            yield return Reglage.Nombre(RangsMin, Module, "Rangs de mission (1 à 5) qu'une guilde doit cocher au moins (officiel : 2).", d.RangsMin, 1, 5);
            yield return Reglage.Nombre(CategoriesMin, Module, "Catégories de mission qu'une guilde doit cocher au moins (officiel : 3).", d.CategoriesMin, 1, 5);
            yield return Reglage.Nombre(PalierDepart, Module, "Palier d'activité d'une guilde qui n'en a pas encore choisi (1 à 5).", d.PalierDepart, 1, 5);
            yield return Reglage.OuiNon(RelancePayante, Module, "Relancer une mission coûte des kamas de guilde selon le palier (50 à 750, table du client) ; non : gratuit.", d.RelancePayante);
            yield return Reglage.OuiNon(Suivi, Module, "Les objectifs des missions avancent en combat (monstres, familles, donjons) ; une mission finie remplit la jauge d'activité, et chaque jalon donne son XP de guilde.", d.SuiviObjectifs);
            yield return Reglage.Nombre(MultiXp, Module, "XP de guilde d'un jalon = XP du client (40 puis 4 par jalon au palier 1) multipliée par ce nombre (1 = client).", d.MultiplicateurXp, 0, 100000);
            yield return Reglage.Nombre(PlafondJetons, Module, "Guildatons qu'un membre peut gagner par semaine avec les missions (officiel : 250).", d.PlafondGuildatons, 0, 100000);
            yield return Reglage.Nombre(Heures, Module, "Heures dans la guilde avant de gagner des guildatons (officiel : 24 ; 0 = tout de suite).", d.HeuresAvantGains, 0, 720);
            yield return Reglage.OuiNon(AuCoffre, Module, "À la remise du mardi, les reconnaissances des jalons de la semaine vont au coffre de la guilde.", d.RecompensesAuCoffre);
            yield return Reglage.Nombre(Onglet, Module, "Onglet du coffre de guilde qui reçoit les récompenses de la semaine.", d.OngletCoffre, 1, 8);
            yield return Reglage.Nombre(ObjetJeton, Module, "Objet des guildatons gagnés par les missions (client : 32441).", d.ObjetGuildaton, 1, 1000000);
            yield return Reglage.Nombre(ObjetReco, Module, "Objet des reconnaissances de guilde versées au coffre (client : 32442).", d.ObjetReconnaissance, 1, 1000000);
            yield return Reglage.OuiNon(Evenements, Module, "Les missions d'événement s'ajoutent à la réserve tant que leur événement est ouvert (Pwâk, Halouine…).", d.MissionsEvenements);
            yield return Reglage.Texte(Categories, Module, "Catégories tirées dans la réserve (1 Donjon, 2 Régulation, 3 Anomalie, 4 Songes infinis, 5 Contrats de guilde ; séparées par des virgules).", d.CategoriesTirablesTexte);
        }

        internal static ReglesMissionsGuilde Actuelles()
        {
            var d = new ReglesMissionsGuilde();
            return new ReglesMissionsGuilde
            {
                Actif = Lire(() => ReglagesServeur.Booleen(Actif), d.Actif),
                TailleReserve = (int)Lire(() => ReglagesServeur.Entier(Taille), d.TailleReserve),
                MardiHeure = (int)Lire(() => ReglagesServeur.Entier(Heure), d.MardiHeure),
                RangsMin = (int)Lire(() => ReglagesServeur.Entier(RangsMin), d.RangsMin),
                CategoriesMin = (int)Lire(() => ReglagesServeur.Entier(CategoriesMin), d.CategoriesMin),
                PalierDepart = (int)Lire(() => ReglagesServeur.Entier(PalierDepart), d.PalierDepart),
                RelancePayante = Lire(() => ReglagesServeur.Booleen(RelancePayante), d.RelancePayante),
                SuiviObjectifs = Lire(() => ReglagesServeur.Booleen(Suivi), d.SuiviObjectifs),
                MultiplicateurXp = (int)Lire(() => ReglagesServeur.Entier(MultiXp), d.MultiplicateurXp),
                PlafondGuildatons = (int)Lire(() => ReglagesServeur.Entier(PlafondJetons), d.PlafondGuildatons),
                HeuresAvantGains = (int)Lire(() => ReglagesServeur.Entier(Heures), d.HeuresAvantGains),
                RecompensesAuCoffre = Lire(() => ReglagesServeur.Booleen(AuCoffre), d.RecompensesAuCoffre),
                OngletCoffre = (int)Lire(() => ReglagesServeur.Entier(Onglet), d.OngletCoffre),
                ObjetGuildaton = (int)Lire(() => ReglagesServeur.Entier(ObjetJeton), d.ObjetGuildaton),
                ObjetReconnaissance = (int)Lire(() => ReglagesServeur.Entier(ObjetReco), d.ObjetReconnaissance),
                MissionsEvenements = Lire(() => ReglagesServeur.Booleen(Evenements), d.MissionsEvenements),
                CategoriesTirablesTexte = Lire(() => ReglagesServeur.Valeur(Categories), d.CategoriesTirablesTexte) ?? d.CategoriesTirablesTexte,
            };
        }

        /// <summary>Sans service de réglages (tests, outil), la valeur de départ.</summary>
        private static T Lire<T>(Func<T> lire, T defaut)
        {
            try { return lire(); }
            catch { return defaut; }
        }
    }
}
