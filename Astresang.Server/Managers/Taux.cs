using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Managers
{
    /// <summary>Ce qu'un taux multiplie.</summary>
    public enum GainTaux { Xp, Butin, Kamas, XpMetier, Capture }

    /// <summary>Les couches de la formule, dans son ordre [S4.5].</summary>
    /// <remarks>
    /// La dernière, <see cref="Malus"/>, est celle des sanctions (étape DP-21) : un facteur comme le serveur
    /// et l'événement, hors plafond, que rien ne compense (XP et butin ÷2 pendant 50 combats [S5.68]).
    /// </remarks>
    public enum CoucheTaux { Serveur, Monstre, Personnel, Evenement, Defis, Malus }

    /// <summary>Qui gagne, et dans quelles conditions.</summary>
    public sealed record ContexteTaux
    {
        /// <summary>Le niveau du personnage : il choisit la tranche des taux du serveur.</summary>
        public int Niveau { get; init; } = 1;

        public long Personnage { get; init; }

        /// <summary>« eclipse » ou « ardent » pour ce monstre-là, sinon rien [S5.23].</summary>
        public string? EtatMonstre { get; init; }

        /// <summary>Le bonus d'XP des défis réussis et du songe, en pour cent : déjà cumulés [MA.15].</summary>
        public int DefisXp { get; init; }

        /// <summary>Le bonus de butin des défis réussis et du songe, en pour cent [S10.54].</summary>
        public int DefisButin { get; init; }

        /// <summary>Les bonus temporaires d'XP et de butin du monde ne s'appliquent pas à une âme libérée.</summary>
        public bool EnAreneDAmes { get; init; }

        public int? BonusGroupeArene { get; init; }

        /// <summary>Le modèle du monstre qui donne ce gain (0 : aucun, ou la somme d'un combat) ; lu par l'Almanax (D1b-36).</summary>
        public int Monstre { get; init; }

        /// <summary>La carte où se gagne ce gain (0 : inconnue) ; l'Almanax en tire la sous-zone et la zone (D1b-36).</summary>
        public long Carte { get; init; }

        /// <summary>Le métier qui gagne cette XP (0 : aucun) ; lu par l'Almanax (D1b-36).</summary>
        public int Metier { get; init; }

        /// <summary>Null = l'heure du serveur ; donné par les tests.</summary>
        public DateTime? Maintenant { get; init; }

        /// <summary>Null = les réglages du serveur qui tourne ; donné par les tests.</summary>
        public ServiceReglages? Reglages { get; init; }

        internal ServiceReglages LesReglages => Reglages ?? ReglagesServeur.Actuel;
    }

    /// <summary>
    /// Ce qu'un module inscrit au registre : son nom, sa couche et ce qu'il donne.
    /// La valeur est un facteur dans les couches Serveur et Événement (1 = rien), des pour cent
    /// dans les autres (0 = rien).
    /// </summary>
    public sealed record SourceTaux(string Nom, CoucheTaux Couche, Func<GainTaux, ContexteTaux, decimal> Valeur);

    /// <summary>Une source qui compte dans un calcul.</summary>
    public sealed record LigneTaux(string Source, decimal Valeur);

    /// <summary>Une couche calculée : son facteur, ce qui le compose, et si le plafond l'a rabotée.</summary>
    public sealed record CoucheCalculee(CoucheTaux Couche, decimal Facteur, IReadOnlyList<LigneTaux> Lignes, bool Plafonnee);

    /// <summary>Le calcul complet : le total et le détail couche par couche, celui que montre <c>.taux</c>.</summary>
    public sealed record CalculTaux(GainTaux Gain, decimal Total, IReadOnlyList<CoucheCalculee> Couches);

    /// <summary>
    /// La seule formule de cumul du serveur [S4.5, S5.37, RF.37, cahier 4.3] :
    /// taux du serveur × bonus du monstre × (1 + somme des bonus personnels, plafonnée) ×
    /// événement serveur × (1 + somme des défis).
    /// </summary>
    /// <remarks>
    /// Le registre ne connaît pas les bonus : chaque module inscrit sa source
    /// (<see cref="Inscrire"/>), et une nouvelle potion n'a rien à changer ici. Les défis sont une
    /// couche à part, hors plafond : ils se gagnent à chaque combat [S10.54, MA.15].
    /// Hors de cette formule : les clefs [S4.13], les ventes aux PNJ [S4.4], ce que paie le Kolizéum.
    /// </remarks>
    public sealed class RegistreTaux
    {
        private readonly object _verrou = new();
        private List<SourceTaux> _sources = new();

        /// <summary>Le registre du serveur, avec ses sources de base.</summary>
        public static RegistreTaux Actuel { get; } = AvecLesSourcesDeBase();

        /// <summary>Un registre avec les sources de toujours (les tests s'en font un à eux).</summary>
        public static RegistreTaux AvecLesSourcesDeBase()
        {
            var registre = new RegistreTaux();
            foreach (var source in ReglagesTaux.SourcesDeBase()) registre.Inscrire(source);
            return registre;
        }

        /// <summary>Inscrit une source ; une source du même nom est remplacée.</summary>
        public void Inscrire(SourceTaux source)
        {
            lock (_verrou)
            {
                var nouvelles = _sources.Where(s => s.Nom != source.Nom).ToList();
                nouvelles.Add(source);
                _sources = nouvelles;
            }
        }

        public void Retirer(string nom)
        {
            lock (_verrou) _sources = _sources.Where(s => s.Nom != nom).ToList();
        }

        /// <summary>Le total d'un gain, couche par couche.</summary>
        public CalculTaux Calculer(GainTaux gain, ContexteTaux contexte)
        {
            var sources = _sources;
            var couches = new List<CoucheCalculee>();
            decimal total = 1m;

            foreach (CoucheTaux couche in Enum.GetValues<CoucheTaux>())
            {
                bool facteurs = couche is CoucheTaux.Serveur or CoucheTaux.Evenement or CoucheTaux.Malus;
                decimal neutre = facteurs ? 1m : 0m;
                bool ignorerEvenement = contexte.EnAreneDAmes && couche == CoucheTaux.Evenement
                    && gain is GainTaux.Xp or GainTaux.Butin;
                var lignes = sources.Where(s => s.Couche == couche && !ignorerEvenement)
                    .Select(s => new LigneTaux(s.Nom, s.Valeur(gain, contexte)))
                    .Where(l => l.Valeur != neutre)
                    .ToList();

                decimal facteur;
                bool plafonnee = false;
                if (facteurs)
                {
                    facteur = lignes.Aggregate(1m, (produit, l) => produit * l.Valeur);
                }
                else
                {
                    decimal somme = lignes.Sum(l => l.Valeur);
                    if (couche == CoucheTaux.Personnel && ReglagesTaux.Plafond(gain, contexte.LesReglages) is decimal plafond
                        && somme > plafond)
                    {
                        somme = plafond;
                        plafonnee = true;
                    }
                    facteur = 1m + somme / 100m;
                }

                total *= facteur;
                couches.Add(new CoucheCalculee(couche, facteur, lignes, plafonnee));
            }

            return new CalculTaux(gain, total, couches);
        }

        /// <summary>Une quantité avec ses taux, arrondie en dessous, jamais sous zéro.</summary>
        public long Appliquer(GainTaux gain, ContexteTaux contexte, long quantite)
        {
            if (quantite <= 0) return 0;
            decimal resultat = Math.Floor(quantite * Calculer(gain, contexte).Total);
            return resultat >= long.MaxValue ? long.MaxValue : (long)resultat;
        }

        /// <summary>
        /// La chance qu'un objet tombe : c'est la probabilité que les taux montent, jamais la
        /// quantité (un tirage par objet et par monstre) ; 100 % au plus.
        /// </summary>
        public double Chance(GainTaux gain, ContexteTaux contexte, double pourcent)
            => Math.Min(100.0, pourcent * (double)Calculer(gain, contexte).Total);
    }

    /// <summary>
    /// Les réglages des taux [3.1, cahier 4.2] et les sources qui les lisent.
    /// Un taux s'écrit <c>2</c> ou par tranche de niveau, <c>1-49:3;50-200:2</c> ; un niveau hors
    /// des tranches vaut ×1.
    /// </summary>
    internal sealed class ReglagesTaux : IDeclareReglages
    {
        internal const string Module = "Taux";
        private const decimal FacteurMax = 100m;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Facteur("taux.xp", "XP du personnage, sans les métiers.", "1-49:3;50-200:2");
            yield return Facteur("taux.butin", "Butin, global : jamais de coefficient par type d'objet.", "1.5");
            yield return Facteur("taux.kamas", "Kamas des monstres : ne touche jamais les ventes aux PNJ.", "1");
            yield return FacteurSimple("taux.xp_metier", "XP des métiers (un seul nombre). À tester et ajuster.", "2");

            yield return Reglage.Nombre("taux.plafond_personnel.xp", Module,
                "Plafond de la somme des bonus personnels sur l'XP, en %.", 50, 0, 1000);
            yield return Reglage.Nombre("taux.plafond_personnel.butin", Module,
                "Plafond de la somme des bonus personnels sur le butin, en %.", 50, 0, 1000);

            yield return Facteur("taux.evenement.xp", "Événement serveur : multiplie l'XP (ex. 2 pour un week-end ×2).", "1");
            yield return Facteur("taux.evenement.butin", "Événement serveur : multiplie le butin.", "1");
            yield return Facteur("taux.evenement.kamas", "Événement serveur : multiplie les kamas des monstres.", "1");
            yield return FacteurSimple("taux.evenement.xp_metier", "Événement serveur : multiplie l'XP des métiers.", "1");
            yield return Reglage.Texte("taux.evenement.nom", Module,
                "Nom de l'événement, montré par .taux (vide : « événement »).", "");
            yield return Instant("taux.evenement.debut", "Début de l'événement (vide : tout de suite).");
            yield return Instant("taux.evenement.fin", "Fin de l'événement (vide : jusqu'à ce qu'on le remette à 1).");

            // Prévu dans le calcul, vide au départ, rempli aux tests de combat [MA.14].
            yield return Reglage.Nombre("taux.bonus_du_jour.xp", Module, "Bonus du jour sur l'XP, en %.", 0, 0, 1000);
            yield return Reglage.Nombre("taux.bonus_du_jour.butin", Module, "Bonus du jour sur le butin, en %.", 0, 0, 1000);

            // Les Altérés arrivent plus tard : ces réglages attendent ce qui les lira.
            yield return Reglage.Nombre("taux.monstre.eclipse", Module,
                "Éclipsé : bonus d'XP et de butin sur ce monstre, en %.", 25, 0, 1000) with { Branche = false };
            yield return Reglage.Nombre("taux.monstre.ardent", Module,
                "Ardent : bonus d'XP et de butin sur ce monstre, en %.", 100, 0, 1000) with { Branche = false };
            yield return Reglage.Nombre("taux.potion.xp_alteres_1h", Module,
                "Potion d'XP des Altérés, 1 h : bonus personnel, en %.", 15, 0, 1000) with { Branche = false };
            yield return Reglage.Nombre("taux.potion.xp_alteres_2h", Module,
                "Potion d'XP des Altérés, 2 h : bonus personnel, en %.", 25, 0, 1000) with { Branche = false };
            yield return Reglage.Nombre("taux.potion.xp_metier_1h", Module,
                "Potion d'XP de métier, 1 h : bonus personnel, en %.", 15, 0, 1000) with { Branche = false };
            yield return Reglage.Nombre("taux.potion.plus_d_eclipses_1h", Module,
                "Potion « plus d'Éclipsés », 1 h : rencontres en plus, en %.", 50, 0, 1000) with { Branche = false };
            yield return Reglage.Nombre("taux.potion.plus_d_ardents_1h", Module,
                "Potion « plus d'Ardents », 1 h : rencontres en plus, en %.", 50, 0, 1000) with { Branche = false };

            // Le choix qui se lit réussite par réussite : c'est l'étape des défis qui le branche.
            yield return Reglage.OuiNon("taux.defis.additionner", Module,
                "Deux défis réussis : leurs bonus s'additionnent (non : on garde le meilleur).", true);
        }

        private static Reglage Facteur(string cle, string libelle, string defaut)
            => Reglage.Texte(cle, Module, libelle, defaut) with
            {
                Verifier = Normaliser,
                Attendu = "un nombre (2 ou 1,5) ou des tranches de niveau (1-49:3;50-200:2), de 0 à 100",
            };

        private static Reglage FacteurSimple(string cle, string libelle, string defaut)
            => Reglage.Texte(cle, Module, libelle, defaut) with
            {
                Verifier = v => LireNombre(v, out decimal n) && n >= 0m && n <= FacteurMax ? Ecrire(n) : null,
                Attendu = "un nombre de 0 à 100 (2 ou 1,5)",
            };

        private static Reglage Instant(string cle, string libelle)
            => Reglage.Texte(cle, Module, libelle, "") with
            {
                Verifier = v => v.Trim().Length == 0 ? "" : LireInstant(v, out DateTime t) ? t.ToString(FormatInstant, CultureInfo.InvariantCulture) : null,
                Attendu = "une date et une heure, jj/mm/aaaa hh:mm, ou rien",
            };

        private const string FormatInstant = "dd/MM/yyyy HH:mm";

        private static bool LireInstant(string texte, out DateTime instant)
            => DateTime.TryParseExact(texte.Trim(), FormatInstant, CultureInfo.InvariantCulture,
                                      DateTimeStyles.None, out instant);

        private static bool LireNombre(string texte, out decimal nombre)
            => decimal.TryParse(texte.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                                CultureInfo.InvariantCulture, out nombre);

        private static string Ecrire(decimal nombre)
            => nombre.ToString("0.####", CultureInfo.InvariantCulture);

        /// <summary>Lit un taux : un nombre, ou des tranches. Null s'il ne va pas.</summary>
        internal static List<(int Min, int Max, decimal Facteur)>? LireTranches(string texte)
        {
            var tranches = new List<(int, int, decimal)>();
            string propre = (texte ?? "").Trim();
            if (LireNombre(propre, out decimal seul))
            {
                if (seul > FacteurMax) return null;
                tranches.Add((int.MinValue, int.MaxValue, seul));
                return tranches;
            }

            foreach (string morceau in propre.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parties = morceau.Split(':', 2, StringSplitOptions.TrimEntries);
                if (parties.Length != 2 || !LireNombre(parties[1], out decimal facteur) || facteur > FacteurMax) return null;

                var bornes = parties[0].Split('-', 2, StringSplitOptions.TrimEntries);
                if (bornes.Length != 2 || !int.TryParse(bornes[0], out int min) || !int.TryParse(bornes[1], out int max) || min > max)
                    return null;
                if (tranches.Any(t => min <= t.Item2 && t.Item1 <= max)) return null;
                tranches.Add((min, max, facteur));
            }
            return tranches.Count == 0 ? null : tranches;
        }

        /// <summary>Remet un taux tapé sous sa forme écrite, ou null.</summary>
        private static string? Normaliser(string texte)
        {
            var tranches = LireTranches(texte);
            if (tranches == null) return null;
            return tranches.Count == 1 && tranches[0].Min == int.MinValue
                ? Ecrire(tranches[0].Facteur)
                : string.Join(";", tranches.Select(t => $"{t.Min}-{t.Max}:{Ecrire(t.Facteur)}"));
        }

        /// <summary>Le facteur d'un taux pour un niveau.</summary>
        internal static decimal FacteurDe(string valeur, int niveau)
        {
            var tranches = LireTranches(valeur);
            if (tranches == null) return 1m;
            foreach (var (min, max, facteur) in tranches)
                if (niveau >= min && niveau <= max) return facteur;
            // D1b-216 : un niveau Oméga hors des tranches garde le taux du niveau 200 (« 50-200:2 » vaut
            // aussi pour lui) ; une tranche écrite pour les niveaux Oméga passe avant.
            int deJeu = NiveauxOmega.NiveauDeJeu(niveau);
            if (deJeu != niveau)
                foreach (var (min, max, facteur) in tranches)
                    if (deJeu >= min && deJeu <= max) return facteur;
            return 1m;
        }

        /// <summary>Le plafond des bonus personnels, en pour cent ; null s'il n'y en a pas (capture, kamas) [RF.37].</summary>
        internal static decimal? Plafond(GainTaux gain, ServiceReglages reglages) => gain switch
        {
            GainTaux.Xp or GainTaux.XpMetier => reglages.Entier("taux.plafond_personnel.xp"),
            GainTaux.Butin => reglages.Entier("taux.plafond_personnel.butin"),
            _ => null,
        };

        /// <summary>Si l'événement est dans ses dates.</summary>
        internal static bool EvenementEnCours(ServiceReglages reglages, DateTime maintenant)
        {
            if (LireInstant(reglages.Valeur("taux.evenement.debut"), out DateTime debut) && maintenant < debut) return false;
            if (LireInstant(reglages.Valeur("taux.evenement.fin"), out DateTime fin) && maintenant >= fin) return false;
            return true;
        }

        private static string? SuffixeDe(GainTaux gain) => gain switch
        {
            GainTaux.Xp => "xp",
            GainTaux.Butin => "butin",
            GainTaux.Kamas => "kamas",
            GainTaux.XpMetier => "xp_metier",
            _ => null,
        };

        /// <summary>Ce que le serveur sait tout seul : ses taux, son événement, le bonus du jour, les monstres, les défis.</summary>
        internal static IEnumerable<SourceTaux> SourcesDeBase()
        {
            yield return new SourceTaux("serveur", CoucheTaux.Serveur, (gain, c) =>
                SuffixeDe(gain) is string suffixe ? FacteurDe(c.LesReglages.Valeur("taux." + suffixe), c.Niveau) : 1m);

            yield return new SourceTaux("evenement", CoucheTaux.Evenement, (gain, c) =>
                SuffixeDe(gain) is string suffixe && EvenementEnCours(c.LesReglages, c.Maintenant ?? DateTime.Now)
                    ? FacteurDe(c.LesReglages.Valeur("taux.evenement." + suffixe), c.Niveau)
                    : 1m);

            yield return new SourceTaux("bonus_du_jour", CoucheTaux.Personnel, (gain, c) => (gain, c.EnAreneDAmes) switch
            {
                (GainTaux.Xp, false) => c.LesReglages.Entier("taux.bonus_du_jour.xp"),
                (GainTaux.Butin, false) => c.LesReglages.Entier("taux.bonus_du_jour.butin"),
                _ => 0m,
            });

            yield return new SourceTaux("groupe_en_arene", CoucheTaux.Monstre, (gain, c) =>
                c.EnAreneDAmes && gain is GainTaux.Xp or GainTaux.Butin
                    ? c.BonusGroupeArene ?? c.LesReglages.Entier(Ajouts.Combat.AreneDAmes.CleBonus)
                    : 0m);

            yield return new SourceTaux("etat_du_monstre", CoucheTaux.Monstre, (gain, c) =>
            {
                if (gain is not (GainTaux.Xp or GainTaux.Butin)) return 0m;
                return c.EtatMonstre switch
                {
                    "eclipse" => c.LesReglages.Entier("taux.monstre.eclipse"),
                    "ardent" => c.LesReglages.Entier("taux.monstre.ardent"),
                    _ => 0m,
                };
            });

            // Un défi donne de l'XP et du butin, pas de kamas [S10.54 ; S4.4 : kamas x1].
            yield return new SourceTaux("defis", CoucheTaux.Defis, (gain, c) => gain switch
            {
                GainTaux.Xp => c.DefisXp,
                GainTaux.Butin => c.DefisButin,
                _ => 0m,
            });
        }
    }

    /// <summary>
    /// <c>.taux [niveau]</c> : le vrai total de chaque gain, couche par couche [S4.5]. Pour tout le
    /// monde : un joueur a le droit de savoir ce qu'il gagne.
    /// </summary>
    public static class CommandesTaux
    {
        /// <summary>Le niveau le plus haut qu'on peut demander.</summary>
        private static int NiveauMax => Experiencia.NiveauMaximum;   // D1b-211 (n° 12) : le niveau maximum, le seul

        public static bool Connait(string commande)
            => string.Equals(commande, ".taux", StringComparison.OrdinalIgnoreCase)
               || string.Equals(commande, ".tasas", StringComparison.OrdinalIgnoreCase)
               || string.Equals(commande, ".rates", StringComparison.OrdinalIgnoreCase);

        public static async Task TraiterAsync(NetworkStream stream, string reste)
        {
            var etat = SessionContext.State;
            // Un seul message : une seule heure devant, et le bloc se lit d'un coup dans le chat.
            string bloc = string.Join("\n", Lignes(reste, etat.CharacterLevel, etat.CharacterId, etat.Language));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(bloc)));
        }

        /// <summary>Le cœur de la commande, sans réseau (testé tel quel).</summary>
        internal static List<string> Lignes(string reste, int niveau, long personnage, string? langue,
                                            RegistreTaux? registre = null, ServiceReglages? reglages = null,
                                            DateTime? maintenant = null)
        {
            string demande = (reste ?? "").Trim();
            if (demande.Length > 0 && (!int.TryParse(demande, out niveau) || niveau < 1 || niveau > NiveauMax))
                return new() { TextesTaux.Get(langue, "usage", NiveauMax) };

            registre ??= RegistreTaux.Actuel;
            var contexte = new ContexteTaux
            {
                Niveau = niveau, Personnage = personnage, Reglages = reglages, Maintenant = maintenant,
            };

            var lignes = new List<string> { TextesTaux.Get(langue, "titre", niveau) };
            foreach (var (gain, cle) in new[]
                     {
                         (GainTaux.Xp, "gain.xp"), (GainTaux.Butin, "gain.butin"),
                         (GainTaux.Kamas, "gain.kamas"), (GainTaux.XpMetier, "gain.xp_metier"),
                     })
            {
                var calcul = registre.Calculer(gain, contexte);
                lignes.Add(TextesTaux.Get(langue, "ligne", TextesTaux.Get(langue, cle),
                                          TextesTaux.Facteur(langue, calcul.Total)));
                lignes.AddRange(Detail(calcul, langue, contexte.LesReglages));
            }
            lignes.Add(TextesTaux.Get(langue, "note"));
            return lignes;
        }

        /// <summary>Les couches qui font quelque chose, une ligne chacune. Une seule, le serveur : le total suffit.</summary>
        private static List<string> Detail(CalculTaux calcul, string? langue, ServiceReglages reglages)
        {
            var parties = new List<string>();
            foreach (var couche in calcul.Couches)
            {
                if (couche.Lignes.Count == 0) continue;
                switch (couche.Couche)
                {
                    case CoucheTaux.Serveur:
                        parties.Add(TextesTaux.Get(langue, "couche.serveur", TextesTaux.Facteur(langue, couche.Facteur)));
                        break;
                    case CoucheTaux.Evenement:
                        string nom = reglages.Valeur("taux.evenement.nom").Trim();
                        parties.Add(TextesTaux.Get(langue, nom.Length > 0 ? "couche.evenement_nomme" : "couche.evenement",
                                                   TextesTaux.Facteur(langue, couche.Facteur), nom));
                        break;
                    case CoucheTaux.Personnel:
                        parties.Add(TextesTaux.Get(langue, couche.Plafonnee ? "couche.personnel_plafond" : "couche.personnel",
                                                   TextesTaux.Pourcent(langue, couche.Facteur)));
                        break;
                    case CoucheTaux.Monstre:
                        parties.Add(TextesTaux.Get(langue, "couche.monstre", TextesTaux.Pourcent(langue, couche.Facteur)));
                        break;
                    case CoucheTaux.Defis:
                        parties.Add(TextesTaux.Get(langue, "couche.defis", TextesTaux.Pourcent(langue, couche.Facteur)));
                        break;
                    case CoucheTaux.Malus:
                        parties.Add(TextesTaux.Get(langue, "couche.malus", TextesTaux.Facteur(langue, couche.Facteur)));
                        break;
                }
            }
            return parties.Count <= 1
                ? new List<string>()
                : parties.Select(p => TextesTaux.Get(langue, "detail", p)).ToList();
        }
    }

    /// <summary>
    /// Ce que répond <c>.taux</c>, dans les trois langues du serveur, au vouvoiement comme les
    /// textes validés. Premier jet, à faire valider.
    /// </summary>
    public static class TextesTaux
    {
        private static readonly Dictionary<string, string> Fr = new()
        {
            ["titre"] = "<color=#7fd4ff><b>Vos taux au niveau {0}</b></color>",
            ["ligne"] = "<color=#ffffff><b>{0} : x{1}</b></color>",
            ["detail"] = "<color=#c9c9c9>   - {0}</color>",
            ["gain.xp"] = "XP",
            ["gain.butin"] = "Butin",
            ["gain.kamas"] = "Kamas des monstres",
            ["gain.xp_metier"] = "XP des métiers",
            ["couche.serveur"] = "serveur x{0}",
            ["couche.monstre"] = "monstre +{0} %",
            ["couche.personnel"] = "bonus personnels +{0} %",
            ["couche.personnel_plafond"] = "bonus personnels +{0} %, au plafond",
            ["couche.evenement"] = "événement x{0}",
            ["couche.evenement_nomme"] = "{1} x{0}",
            ["couche.defis"] = "défis +{0} %",
            ["couche.malus"] = "malus de sanction x{0}",
            ["defi.choisi"] = "Défi choisi : réussi, il donne +{0} % d'XP et +{1} % de butin.",
            ["note"] = "<i>Les défis réussis et le bonus d'un monstre s'y ajoutent pendant le combat.</i>",
            ["usage"] = "Usage : .taux, ou .taux <niveau> pour voir un autre niveau (de 1 à {0}).",
        };

        private static readonly Dictionary<string, string> Es = new()
        {
            ["titre"] = "<color=#7fd4ff><b>Sus tasas en el nivel {0}</b></color>",
            ["ligne"] = "<color=#ffffff><b>{0}: x{1}</b></color>",
            ["detail"] = "<color=#c9c9c9>   - {0}</color>",
            ["gain.xp"] = "Experiencia",
            ["gain.butin"] = "Botín",
            ["gain.kamas"] = "Kamas de los monstruos",
            ["gain.xp_metier"] = "Experiencia de los oficios",
            ["couche.serveur"] = "servidor x{0}",
            ["couche.monstre"] = "monstruo +{0} %",
            ["couche.personnel"] = "bonus personales +{0} %",
            ["couche.personnel_plafond"] = "bonus personales +{0} %, en el tope",
            ["couche.evenement"] = "evento x{0}",
            ["couche.evenement_nomme"] = "{1} x{0}",
            ["couche.defis"] = "retos +{0} %",
            ["couche.malus"] = "penalización x{0}",
            ["defi.choisi"] = "Reto elegido: si lo cumples, da +{0} % de experiencia y +{1} % de botín.",
            ["note"] = "<i>Los retos cumplidos y el bonus de un monstruo se suman durante el combate.</i>",
            ["usage"] = "Uso: .taux, o .taux <nivel> para ver otro nivel (de 1 a {0}).",
        };

        private static readonly Dictionary<string, string> En = new()
        {
            ["titre"] = "<color=#7fd4ff><b>Your rates at level {0}</b></color>",
            ["ligne"] = "<color=#ffffff><b>{0}: x{1}</b></color>",
            ["detail"] = "<color=#c9c9c9>   - {0}</color>",
            ["gain.xp"] = "XP",
            ["gain.butin"] = "Loot",
            ["gain.kamas"] = "Monster kamas",
            ["gain.xp_metier"] = "Job XP",
            ["couche.serveur"] = "server x{0}",
            ["couche.monstre"] = "monster +{0}%",
            ["couche.personnel"] = "personal bonuses +{0}%",
            ["couche.personnel_plafond"] = "personal bonuses +{0}%, at the cap",
            ["couche.evenement"] = "event x{0}",
            ["couche.evenement_nomme"] = "{1} x{0}",
            ["couche.defis"] = "challenges +{0}%",
            ["couche.malus"] = "sanction penalty x{0}",
            ["defi.choisi"] = "Challenge chosen: completing it gives +{0}% XP and +{1}% loot.",
            ["note"] = "<i>Completed challenges and a monster's bonus are added during the fight.</i>",
            ["usage"] = "Usage: .taux, or .taux <level> to see another level (1 to {0}).",
        };

        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            string format = Catalogue(langue).TryGetValue(cle, out string? f) ? f : Fr[cle];
            return valeurs.Length == 0 ? format : string.Format(CultureInfo.InvariantCulture, format, valeurs);
        }

        /// <summary>Un facteur comme on l'écrit dans cette langue : 1,5 ou 1.5.</summary>
        internal static string Facteur(string? langue, decimal facteur)
        {
            string texte = Math.Round(facteur, 2).ToString("0.##", CultureInfo.InvariantCulture);
            return Catalogue(langue) == En ? texte : texte.Replace('.', ',');
        }

        /// <summary>Le bonus d'un facteur additif, en pour cent : 1,35 donne 35.</summary>
        internal static string Pourcent(string? langue, decimal facteur)
            => Facteur(langue, (facteur - 1m) * 100m);

        internal static IEnumerable<string> Langues => new[] { "fr", "es", "en" };

        internal static IReadOnlyDictionary<string, string> Catalogue(string? langue)
            => (langue ?? "").Trim().ToLowerInvariant() switch
            {
                "es" => Es,
                "en" => En,
                _ => Fr,
            };
    }
}
