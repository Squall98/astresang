using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.World.Quests;

namespace Astresang.Server.Ajouts.AvisRecherche
{
    /// <summary>Où en est un personnage sur un avis.</summary>
    public enum EtatAvis
    {
        /// <summary>Pas pris (ou pas encore).</summary>
        Libre,
        /// <summary>Pris : le recherché est à trouver et à vaincre.</summary>
        ACapturer,
        /// <summary>Vaincu : il reste à le livrer à la milice.</summary>
        ALivrer,
        /// <summary>Livré, prime touchée.</summary>
        Fini,
    }

    /// <summary>
    /// Les règles des avis de recherche (étape D1b-38), sans réseau ni base : elles se testent seules.
    /// Le fonctionnement officiel (guides de la base Dofus 3.7, « On recherche Culbutœuf », « On
    /// recherche Ganos »…) : on prend l'avis (une quête), on trouve le recherché dans sa zone, on le
    /// bat, on le livre à la milice, la quête donne la prime. Battu, il disparaît plusieurs heures ;
    /// battu sans que personne dans le combat n'ait l'avis, il revient tout de suite.
    /// </summary>
    public static class ReglesAvis
    {
        public static EtatAvis Etat(QuestLog log, Avis avis)
        {
            if (log.Finished(avis.Quete)) return EtatAvis.Fini;
            var run = log.Run(avis.Quete);
            if (run == null) return EtatAvis.Libre;
            return run.Done.Contains(avis.ObjectifCapture) ? EtatAvis.ALivrer : EtatAvis.ACapturer;
        }

        /// <summary>Si ce personnage chasse ce recherché (avis pris, pas encore capturé).</summary>
        public static bool Chasse(QuestLog log, Avis avis) => Etat(log, avis) == EtatAvis.ACapturer;

        /// <summary>
        /// Si arriver sur cette carte livre le recherché : capturé, livraison pas faite, et c'est la
        /// carte de la milice. Une livraison sans carte (0) se fait à la capture, jamais ici.
        /// </summary>
        public static bool LivreIci(QuestLog log, Avis avis, long carte)
        {
            if (avis.CarteLivraison == 0 || carte != avis.CarteLivraison) return false;
            if (Etat(log, avis) != EtatAvis.ALivrer) return false;
            var run = log.Run(avis.Quete);
            return run != null && !run.Done.Contains(avis.ObjectifLivraison);
        }

        /// <summary>Les avis que ce personnage peut prendre maintenant (pas pris, pas finis, condition remplie), du plus bas niveau au plus haut.</summary>
        public static List<Avis> Disponibles(QuestLog log, CatalogueAvis catalogue)
            => catalogue.Tous.Where(a => Etat(log, a) == EtatAvis.Libre && log.CanStart(a.Quete, out _))
                             .OrderBy(a => a.Niveau).ThenBy(a => a.Quete).ToList();

        /// <summary>
        /// Si ce compte peut prendre un avis par <c>.avis prendre</c> (étape D1b-104) : un avis se prend sur
        /// son affiche, comme l'officiel ; la commande reste au staff (le droit du réglage
        /// <c>avis.droit_prendre</c>), ou à tous si le réglage est vide ou si l'avis n'a aucune affiche.
        /// </summary>
        public static bool PeutPrendreParCommande(string droit, bool aUneAffiche, Func<string, bool> aLeDroit)
            => string.IsNullOrWhiteSpace(droit) || !aUneAffiche || aLeDroit(droit.Trim());

        /// <summary>Les avis en cours de ce personnage.</summary>
        public static List<Avis> EnCours(QuestLog log, CatalogueAvis catalogue)
            => catalogue.Tous.Where(a => Etat(log, a) is EtatAvis.ACapturer or EtatAvis.ALivrer)
                             .OrderBy(a => a.Niveau).ThenBy(a => a.Quete).ToList();

        /// <summary>
        /// Le délai avant que le recherché revienne après avoir été battu : celui du réglage si un
        /// chasseur de l'avis était dans le combat, sinon celui « sans chasseur » (officiel : tout de suite).
        /// </summary>
        public static TimeSpan DelaiRetour(bool unChasseurEtaitLa, long minutesAvecChasseur, long minutesSansChasseur)
            => TimeSpan.FromMinutes(Math.Max(0, unChasseurEtaitLa ? minutesAvecChasseur : minutesSansChasseur));

        /// <summary>Une carte au hasard parmi celles où le recherché peut se montrer, ou null.</summary>
        public static CarteAvis? ChoisirCarte(IReadOnlyList<CarteAvis> cartes, Func<long, bool> utilisable, Random hasard)
        {
            var bonnes = cartes.Where(c => utilisable(c.Carte)).ToList();
            return bonnes.Count == 0 ? null : bonnes[hasard.Next(bonnes.Count)];
        }

        /// <summary>
        /// Les liaisons du moteur des quêtes : « Localiser et neutraliser X » se ferme en battant X ;
        /// une livraison sans carte se ferme au même combat. Une liaison déjà écrite à la main
        /// (<c>content/quests/objectives.json</c>) passe avant : elle n'est pas remplacée.
        /// Une affiche donne sa quête quand on la clique (clé d'objectif négative : elle ne ferme rien).
        /// </summary>
        public static List<QuestBinding> Liaisons(CatalogueAvis catalogue, Func<int, bool> dejaLiee, bool avecAffiches = true)
        {
            var liaisons = new List<QuestBinding>();
            foreach (var a in catalogue.Tous)
            {
                if (!dejaLiee(a.ObjectifCapture))
                    liaisons.Add(new QuestBinding
                    {
                        ObjectiveId = a.ObjectifCapture, QuestId = a.Quete, Kind = QuestBindingKind.Beat, MonsterId = a.Monstre,
                        Why = "D1b-38 : avis de recherche, neutraliser le recherché",
                    });
                if (a.CarteLivraison == 0 && !dejaLiee(a.ObjectifLivraison))
                    liaisons.Add(new QuestBinding
                    {
                        ObjectiveId = a.ObjectifLivraison, QuestId = a.Quete, Kind = QuestBindingKind.Beat, MonsterId = a.Monstre,
                        Why = "D1b-38 : avis de recherche sans carte de milice, livré à la capture",
                    });
            }
            foreach (var f in avecAffiches ? catalogue.Affiches : Array.Empty<AfficheAvis>())
            {
                liaisons.Add(new QuestBinding
                {
                    ObjectiveId = -f.Quete, QuestId = f.Quete, Kind = QuestBindingKind.Click, Starts = f.Quete,
                    Elements = new[] { (f.Carte, f.Element) },
                    Why = "D1b-104 : affiche de milice, donne l'avis",
                });
            }
            return liaisons;
        }
    }
}
