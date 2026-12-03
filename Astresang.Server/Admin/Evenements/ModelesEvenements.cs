using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.Evenements
{
    /// <summary>
    /// Un champ du formulaire d'un modèle d'événement : le panel fabrique le formulaire depuis cette description (rien n'y est
    /// écrit en dur). <paramref name="Genre"/> : « facteur » (nombre décimal), « nombre » (entier) ou « texte ».
    /// </summary>
    public sealed record ChampModele(string Cle, string Libelle, string Genre, string Defaut, decimal Min, decimal Max, string Aide = "");

    /// <summary>
    /// Un modèle d'événement inscrit au registre (étape DP-33, S2.19) : son formulaire, sa vérification, et ce qu'il fait au
    /// début et à la fin. Le premier est le bonus de taux (<see cref="ModeleBonusTaux"/>) ; l'Ombre de l'Éclipse, l'Invasion, la
    /// capture et les Kroma viendront avec les Altérés (D2) en s'inscrivant ici, sans toucher au planificateur.
    /// </summary>
    public interface IModeleEvenement
    {
        /// <summary>Le nom technique, gardé avec l'événement (« bonus_taux »).</summary>
        string Cle { get; }

        /// <summary>Le droit qu'il faut pour le lancer (<c>evenements.gerer</c> en général).</summary>
        string Droit { get; }

        /// <summary>Un seul événement de ce modèle à la fois (deux bonus de taux ne se cumulent pas).</summary>
        bool UnSeulALaFois { get; }

        string Nom(string? langue);
        string Description(string? langue);
        string TitreParDefaut(string? langue);
        IReadOnlyList<ChampModele> Champs();

        /// <summary>Les paramètres propres (normalisés), ou le message de refus.</summary>
        (Dictionary<string, string>? Propres, string Erreur) Verifier(IReadOnlyDictionary<string, string> parametres);

        /// <summary>Ce qu'il donne, en une ligne pour les joueurs (« XP ×2, butin ×1,5 »).</summary>
        string Resume(string? langue, IReadOnlyDictionary<string, string> parametres);

        /// <summary>L'événement commence (le planificateur l'appelle à l'heure, ou tout de suite).</summary>
        void Commencer(EvenementServeur e, DateTime maintenantUtc, string qui);

        /// <summary>L'événement finit (à l'heure, ou arrêté par le staff).</summary>
        void Terminer(EvenementServeur e, DateTime maintenantUtc, string qui);
    }

    /// <summary>Le registre des modèles : chaque modèle s'y inscrit ; le panel les liste.</summary>
    public static class ModelesEvenements
    {
        private static readonly object Verrou = new();
        private static List<IModeleEvenement> _modeles = new() { new ModeleBonusTaux(), new ModeleEvenementJeu() };

        public static IReadOnlyList<IModeleEvenement> Tous => _modeles;

        /// <summary>Inscrit un modèle ; un modèle de même clé est remplacé.</summary>
        public static void Inscrire(IModeleEvenement modele)
        {
            lock (Verrou) _modeles = _modeles.Where(m => m.Cle != modele.Cle).Append(modele).ToList();
        }

        public static IModeleEvenement? Trouver(string? cle) => _modeles.FirstOrDefault(m => m.Cle == (cle ?? "").Trim());

        /// <summary>Pour les tests : revenir aux modèles de départ.</summary>
        internal static void Remettre() { lock (Verrou) _modeles = new() { new ModeleBonusTaux(), new ModeleEvenementJeu() }; }

        /// <summary>« 2 », « 1,5 », « 1.5 » → 2, 1.5 ; null si illisible.</summary>
        internal static decimal? LireFacteur(string? texte)
            => decimal.TryParse((texte ?? "").Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal d)
                ? d : null;

        internal static string EcrireFacteur(decimal d) => d.ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>Un facteur comme le dit le joueur (« 1,5 » en français).</summary>
        internal static string DireFacteur(string? langue, string valeur)
            => LireFacteur(valeur) is decimal d ? d.ToString("0.##", TextesEvenements.CultureDe(langue)) : valeur;
    }

    /// <summary>
    /// Le premier modèle : le <b>bonus de taux</b> (cahier 3.1 et 4.3, « ×2 un week-end »). Il programme l'événement serveur de
    /// D1a-19 : au début, il écrit les réglages <c>taux.evenement.*</c> (multiplicateurs, nom, début, fin) ; à la fin, il les
    /// remet à 1. Le calcul des gains (<c>RegistreTaux</c>, couche « Événement ») et <c>.taux</c> n'ont rien à changer. Les dates
    /// écrites gardent l'événement juste même si le serveur s'arrête pendant : il s'éteint seul à sa fin.
    /// </summary>
    public sealed class ModeleBonusTaux : IModeleEvenement
    {
        public const string CleModele = "bonus_taux";

        /// <summary>Les gains, dans l'ordre du formulaire, et la valeur de départ (week-end XP ×2).</summary>
        internal static readonly (string Gain, string Defaut)[] Gains =
        {
            ("xp", "2"), ("butin", "1"), ("kamas", "1"), ("xp_metier", "1"),
        };

        public string Cle => CleModele;
        public string Droit => "evenements.gerer";
        public bool UnSeulALaFois => true;

        public string Nom(string? langue) => TextesEvenements.Get(langue, "modele.bonus_taux.nom");
        public string Description(string? langue) => TextesEvenements.Get(langue, "modele.bonus_taux.description");
        public string TitreParDefaut(string? langue) => TextesEvenements.Get(langue, "modele.bonus_taux.titre");

        private static decimal Max()
        {
            try { return ReglagesServeur.Entier(ReglagesEvenements.FacteurMax); }
            catch (Exception) { return 10; }
        }

        public IReadOnlyList<ChampModele> Champs()
            => Gains.Select(g => new ChampModele(g.Gain, TextesEvenements.Fr("bonus_taux.champ." + g.Gain), "facteur", g.Defaut, 1, Max())).ToList();

        public (Dictionary<string, string>? Propres, string Erreur) Verifier(IReadOnlyDictionary<string, string> parametres)
        {
            var propres = new Dictionary<string, string>(StringComparer.Ordinal);
            decimal max = Max();
            foreach (var (gain, defaut) in Gains)
            {
                string brut = parametres.TryGetValue(gain, out var v) && v.Trim().Length > 0 ? v : defaut;
                if (ModelesEvenements.LireFacteur(brut) is not decimal d || d < 1 || d > max)
                    return (null, TextesEvenements.Fr(TextesEvenements.ErreurFacteur, TextesEvenements.Fr("bonus_taux.champ." + gain), max));
                propres[gain] = ModelesEvenements.EcrireFacteur(d);
            }
            return (propres, "");
        }

        public string Resume(string? langue, IReadOnlyDictionary<string, string> parametres)
        {
            var parties = Gains
                .Where(g => parametres.TryGetValue(g.Gain, out var v) && ModelesEvenements.LireFacteur(v) is decimal d && d != 1)
                .Select(g => TextesEvenements.Get(langue, "bonus_taux." + g.Gain, ModelesEvenements.DireFacteur(langue, parametres[g.Gain])))
                .ToList();
            return parties.Count == 0 ? TextesEvenements.Get(langue, TextesEvenements.ResumeVide)
                : string.Join(TextesEvenements.Get(langue, TextesEvenements.Separateur), parties);
        }

        /// <summary>Le format des dates des réglages de D1a-19 (heure du serveur, à la minute).</summary>
        private const string FormatReglage = "dd/MM/yyyy HH:mm";

        private static string Instant(DateTime utc, bool arrondirAuDessus)
        {
            var local = utc.ToLocalTime();
            var minute = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, local.Kind);
            if (arrondirAuDessus && minute < local) minute = minute.AddMinutes(1);
            return minute.ToString(FormatReglage, CultureInfo.InvariantCulture);
        }

        public void Commencer(EvenementServeur e, DateTime maintenantUtc, string qui)
        {
            var r = ReglagesServeur.Actuel;
            string motif = $"événement n° {e.Id}";
            var p = e.LesParametres();
            foreach (var (gain, _) in Gains)
                Changer(r, "taux.evenement." + gain, p.TryGetValue(gain, out var v) ? v : "1", qui, motif);
            Changer(r, "taux.evenement.nom", e.Titre, qui, motif);
            Changer(r, "taux.evenement.debut", Instant(e.Debut, false), qui, motif);
            Changer(r, "taux.evenement.fin", Instant(e.Fin, true), qui, motif);
        }

        public void Terminer(EvenementServeur e, DateTime maintenantUtc, string qui)
        {
            var r = ReglagesServeur.Actuel;
            // Un autre bonus déjà commencé (impossible : un seul à la fois) ne serait pas effacé : on ne remet que le nôtre.
            if (r.Valeur("taux.evenement.nom") != e.Titre && r.Valeur("taux.evenement.nom").Length > 0) return;
            string motif = $"fin de l'événement n° {e.Id}";
            foreach (var (gain, _) in Gains) Changer(r, "taux.evenement." + gain, "1", qui, motif);
            Changer(r, "taux.evenement.nom", "", qui, motif);
            Changer(r, "taux.evenement.debut", "", qui, motif);
            Changer(r, "taux.evenement.fin", "", qui, motif);
        }

        private static void Changer(ServiceReglages r, string cle, string valeur, string qui, string motif)
        {
            if (r.Valeur(cle) == valeur) return;
            var res = r.Changer(cle, valeur, qui, motif);
            if (!res.Ok) Console.WriteLine($"[Événements] Réglage {cle} non changé : {res.Erreur}");
        }
    }
}
