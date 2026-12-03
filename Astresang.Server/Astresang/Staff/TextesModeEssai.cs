using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Staff
{
    /// <summary>
    /// Les textes du mode essai (étape D1a-83) : lus dans <c>datos\textes_mode_essai.json</c>, une langue par objet,
    /// une phrase par clé, relu quand il change. Le nom de la commande et ses autres noms y sont aussi (« commande.* »
    /// du français). Ce qui manque prend le français du fichier, puis la phrase de repli ci-dessous (même modèle que
    /// <c>TextesStaffEnJeu</c>).
    /// </summary>
    public static class TextesModeEssai
    {
        public const string Fichier = "textes_mode_essai.json";

        public const string Nom = "commande.nom";
        public const string Alias = "commande.alias";
        public const string Syntaxe = "commande.syntaxe";
        public const string Description = "commande.description";

        public const string RefusCoupe = "essai.refus_coupe";
        public const string RefusPasStaff = "essai.refus_pas_staff";
        public const string Mauvais = "essai.syntaxe";
        public const string Active = "essai.active";
        public const string Desactive = "essai.desactive";
        public const string EnCombat = "essai.en_combat";
        public const string Critique = "essai.critique";

        // Le sort imposé (étape D1a-84, SortImpose) : sa commande et ses réponses, dans le même fichier.
        public const string LancerNom = "lancer.commande.nom";
        public const string LancerAlias = "lancer.commande.alias";
        public const string LancerSyntaxe = "lancer.commande.syntaxe";
        public const string LancerDescription = "lancer.commande.description";
        public const string LancerMotsMoi = "lancer.mots_moi";
        public const string LancerMauvais = "lancer.syntaxe";
        public const string LancerPasEnCombat = "lancer.pas_en_combat";
        public const string LancerMonstreInconnu = "lancer.monstre_inconnu";
        public const string LancerHorsListe = "lancer.sort_hors_liste";
        public const string LancerCibleInconnue = "lancer.cible_inconnue";
        public const string LancerImpose = "lancer.impose";
        public const string LancerCibleNormale = "lancer.cible_normale";

        // Le placement du staff (étape D1a-86, PlacementStaff) : sa commande et ses réponses, dans le même fichier.
        public const string PlacerNom = "placer.commande.nom";
        public const string PlacerAlias = "placer.commande.alias";
        public const string PlacerSyntaxe = "placer.commande.syntaxe";
        public const string PlacerDescription = "placer.commande.description";
        public const string PlacerMauvais = "placer.syntaxe";
        public const string PlacerPasTonTour = "placer.pas_ton_tour";
        public const string PlacerHorsCarte = "placer.hors_carte";
        public const string PlacerNonMarchable = "placer.non_marchable";
        public const string PlacerOccupee = "placer.occupee";
        public const string PlacerPorte = "placer.porte";
        public const string PlacerFait = "placer.fait";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [Nom] = ".essai",
            [Alias] = ".modeessai .prueba .testmode",
            [Syntaxe] = ".essai [oui | non]",
            [Description] = "Staff, copies d'essai seulement : ton personnage entre en combat avec beaucoup de PV et ne fait presque pas de dégâts (pour voir les mécaniques des boss), jusqu'à « .essai non » ou la déconnexion. Sans mot : bascule.",
            [RefusCoupe] = "Le mode essai est coupé sur ce serveur (réglage essai.ouvert).",
            [RefusPasStaff] = "Le mode essai est réservé au staff.",
            [Mauvais] = "Syntaxe : .essai [oui | non]",
            [Active] = "Mode essai : à ton prochain combat, {0} PV et {1} % de tes dégâts. « .essai non » pour revenir à la normale.",
            [Desactive] = "Mode essai coupé : tes combats suivants se font avec ta vie et tes dégâts normaux.",
            [EnCombat] = "Le changement vaudra pour ton prochain combat (celui en cours ne change pas).",
            [Critique] = "Coup critique forcé : tous tes sorts sortent en critique (réglage essai.critique_force).",
            [LancerNom] = ".fairelancer",
            [LancerAlias] = ".imposersort .hacerlanzar .forcecast",
            [LancerSyntaxe] = ".fairelancer <monstre> <sort> [cible | moi]",
            [LancerDescription] = "Staff, copies d'essai seulement (réglage essai.ouvert) : le monstre de ton combat (numéro de combattant ou de monstre) lance au début de son prochain tour ce sort de sa liste, à son grade, sur la cible dite ou celle de l'IA.",
            [LancerMotsMoi] = "moi me yo",
            [LancerMauvais] = "Syntaxe : .fairelancer <monstre> <sort> [cible | moi]",
            [LancerPasEnCombat] = "Tu n'es pas en combat.",
            [LancerMonstreInconnu] = "Aucun monstre vivant « {0} » dans ton combat (numéro de combattant ou de monstre).",
            [LancerHorsListe] = "Le sort {0} n'est pas dans la liste de sorts de {1} ({2}) : {3}.",
            [LancerCibleInconnue] = "Aucun combattant vivant « {0} » dans ton combat.",
            [LancerImpose] = "{1} ({2}) lancera le sort {0} (grade {3}) au début de son prochain tour, sur {4}.",
            [LancerCibleNormale] = "la cible que choisirait l'IA",
            [PlacerNom] = ".placer",
            [PlacerAlias] = ".placercombattant .colocar .putfighter",
            [PlacerSyntaxe] = ".placer <combattant | moi> <case>",
            [PlacerDescription] = "Staff, copies d'essai seulement (réglage essai.ouvert), pendant ton tour : pose ce combattant de ton combat (numéro de combattant ou de monstre, ou moi) sur une case libre et marchable de la carte, comme une téléportation, sans rien déclencher.",
            [PlacerMauvais] = "Syntaxe : .placer <combattant | moi> <case>",
            [PlacerPasTonTour] = "Seulement pendant ton tour de combat.",
            [PlacerHorsCarte] = "La case « {0} » n'est pas sur la carte (0 à 559).",
            [PlacerNonMarchable] = "La case {0} ne se marche pas en combat sur cette carte.",
            [PlacerOccupee] = "La case {0} est déjà prise par un combattant.",
            [PlacerPorte] = "{0} porte ou est porté : pose-le d'abord.",
            [PlacerFait] = "{0} ({1}) passe de la case {2} à la case {3}.",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

        public static string Get(string cle, params object[] valeurs) => GetEn("fr", cle, valeurs);

        public static string GetEn(string? langue, string cle, params object[] valeurs)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            if (l.Length > 2) l = l[..2];
            string? modele = DuFichier(l, cle) ?? DuFichier("fr", cle);
            if (modele == null && !Repli.TryGetValue(cle, out modele)) return cle;
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        /// <summary>Les autres noms de la commande (séparés par des espaces dans le fichier).</summary>
        public static string[] LesAlias(string cle = Alias)
            => Mots(cle).Where(a => a.StartsWith('.')).ToArray();

        /// <summary>Une liste de mots du français (séparés par des espaces, virgules ou points-virgules).</summary>
        public static string[] Mots(string cle)
            => Get(cle).Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);

        private static string? DuFichier(string langue, string cle)
        {
            var lus = Lire();
            return lus != null && lus.TryGetValue(langue, out var phrases) && phrases.TryGetValue(cle, out var phrase)
                   && !string.IsNullOrWhiteSpace(phrase) ? phrase : null;
        }

        private static Dictionary<string, Dictionary<string, string>>? Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                if (!System.IO.File.Exists(chemin)) return null;
                var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lus != null && _chemin == chemin && _date == date) return _lus;
                    var lus = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    foreach (var langue in doc.RootElement.EnumerateObject())
                    {
                        if (langue.Value.ValueKind != JsonValueKind.Object) continue;
                        var phrases = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var p in langue.Value.EnumerateObject())
                            if (p.Value.ValueKind == JsonValueKind.String) phrases[p.Name] = p.Value.GetString()!;
                        lus[langue.Name] = phrases;
                    }
                    (_lus, _chemin, _date) = (lus, chemin, date);
                    return lus;
                }
            }
            catch (Exception)
            {
                return null;   // un fichier abîmé ne coupe rien : les phrases de repli prennent le relais
            }
        }
    }
}
