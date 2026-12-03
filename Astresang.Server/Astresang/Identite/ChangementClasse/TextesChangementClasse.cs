using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Identite.ChangementClasse
{
    /// <summary>
    /// Les textes du changement de classe (étape D1b-295) : <c>datos\textes_changement_classe.json</c>, une langue par
    /// objet, relu quand il change ; ce qui manque prend le français, puis la phrase de repli ci-dessous (même modèle
    /// que <c>TextesModeEssai</c>). Les noms des classes y sont aussi (« classe.nom.&lt;n°&gt; », plusieurs noms
    /// séparés par des virgules, le premier est l'affiché).
    /// </summary>
    public static class TextesChangementClasse
    {
        public const string Fichier = "textes_changement_classe.json";

        public const string Nom = "commande.nom";
        public const string Alias = "commande.alias";
        public const string Syntaxe = "commande.syntaxe";
        public const string Description = "commande.description";

        public const string Usage = "classe.usage";
        public const string Inconnue = "classe.inconnue";
        public const string EnCombat = "classe.en_combat";
        public const string MemeClasse = "classe.meme_classe";
        public const string Invalide = "classe.invalide";
        public const string Erreur = "classe.erreur";
        public const string PasDePersonnage = "classe.pas_de_personnage";
        public const string Fait = "classe.fait";
        public const string ObjetsAuSac = "classe.objets_au_sac";
        public const string NomClasse = "classe.nom.";

        // Étape D1b-296 : les potions de remodelage et la fenêtre du jeu.
        public const string PotionCe = "potion.ce.";
        public const string PotionBue = "potion.bue";
        public const string RemodelageFait = "remodelage.fait";
        public const string RemodelageRefuse = "remodelage.refuse.";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [Nom] = ".classe",
            [Alias] = ".changerclasse .breed .clase",
            [Syntaxe] = ".classe <n° ou nom de la classe>",
            [Description] = "Staff : change la classe de son personnage en une fois (sorts et barre de la nouvelle classe, capital rendu, apparence par défaut, équipements interdits remis au sac). Hors combat.",
            [Usage] = "Syntaxe : .classe <n° ou nom de la classe> (ex. .classe 8 ou .classe iop). Classes : {0}.",
            [Inconnue] = "Classe « {0} » inconnue. Classes : {1}.",
            [EnCombat] = "Pas de changement de classe en combat.",
            [MemeClasse] = "Ton personnage est déjà {0}.",
            [Invalide] = "La classe {0} n'est pas jouable.",
            [Erreur] = "Le changement de classe n'a pas pu se faire ; rien n'a changé.",
            [PasDePersonnage] = "Aucun personnage en jeu.",
            [Fait] = "Te voilà {1} (avant : {0}) : {2} points de capital à répartir, sorts et barre de la nouvelle classe, apparence par défaut.",
            [ObjetsAuSac] = "{0} objet(s) réservé(s) à une autre classe remis au sac.",
            [NomClasse + "1"] = "Féca", [NomClasse + "2"] = "Osamodas", [NomClasse + "3"] = "Enutrof",
            [NomClasse + "4"] = "Sram", [NomClasse + "5"] = "Xélor", [NomClasse + "6"] = "Ecaflip",
            [NomClasse + "7"] = "Eniripsa", [NomClasse + "8"] = "Iop", [NomClasse + "9"] = "Crâ",
            [NomClasse + "10"] = "Sadida", [NomClasse + "11"] = "Sacrieur", [NomClasse + "12"] = "Pandawa",
            [NomClasse + "13"] = "Roublard", [NomClasse + "14"] = "Zobal", [NomClasse + "15"] = "Steamer",
            [NomClasse + "16"] = "Eliotrope", [NomClasse + "17"] = "Huppermage", [NomClasse + "18"] = "Ouginak",
            [NomClasse + "20"] = "Forgelance",
            [PotionCe + "854"] = "ta nouvelle classe (et, si tu veux, ton sexe, ton visage et tes couleurs)",
            [PotionCe + "850"] = "ton nouveau nom",
            [PotionCe + "851"] = "tes couleurs",
            [PotionCe + "852"] = "ton sexe",
            [PotionBue] = "La potion fait effet : choisis {0} dans la fenêtre. Fermée sans valider, elle se rouvre à ta prochaine connexion.",
            [RemodelageFait] = "Changement fait : {0}.",
            [RemodelageRefuse + "rien_en_attente"] = "Aucune potion de changement n'attend ce personnage.",
            [RemodelageRefuse + "classe_obligatoire"] = "Choisis une autre classe que la tienne.",
            [RemodelageRefuse + "nom_obligatoire"] = "Choisis un nouveau nom.",
            [RemodelageRefuse + "sexe_obligatoire"] = "Choisis l'autre sexe.",
            [RemodelageRefuse + "nom_forme"] = "Ce nom n'a pas la forme d'un nom du jeu.",
            [RemodelageRefuse + "nom_refuse"] = "Ce nom est déjà pris ou interdit.",
            [RemodelageRefuse + "en_combat"] = "Pas de changement en combat.",
        };

        /// <summary>Les classes que la commande connaît (celles qui ont un nom).</summary>
        public static readonly int[] Classes = Enumerable.Range(1, 20).Where(n => n != MoteurChangementClasse.ClasseDesSortsCommuns).ToArray();

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        internal static IEnumerable<string> Cles => Repli.Keys;

        public static string Get(string cle, params object[] valeurs)
        {
            string? modele = DuFichier("fr", cle);
            if (modele == null && !Repli.TryGetValue(cle, out modele)) return cle;
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        public static string[] LesAlias()
            => Get(Alias).Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Where(a => a.StartsWith('.')).ToArray();

        /// <summary>Le nom affiché d'une classe (le premier de sa liste), ou son numéro.</summary>
        public static string NomDe(int classe)
        {
            string noms = Get(NomClasse + classe);
            if (noms == NomClasse + classe) return classe.ToString(CultureInfo.InvariantCulture);
            return noms.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? noms;
        }

        /// <summary>« 1 Féca, 2 Osamodas… » pour les réponses.</summary>
        public static string Liste() => string.Join(", ", Classes.Select(c => $"{c} {NomDe(c)}"));

        /// <summary>La classe d'un numéro ou d'un nom tapé (accents et majuscules ignorés), ou 0.</summary>
        public static int Trouver(string? tape)
        {
            string t = Handlers.CommandesCaracteristiques.Simple(tape ?? "");
            if (t.Length == 0) return 0;
            if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return n;
            foreach (int c in Classes)
            {
                var noms = Get(NomClasse + c).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (noms.Any(x => Handlers.CommandesCaracteristiques.Simple(x) == t)) return c;
            }
            return 0;
        }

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
