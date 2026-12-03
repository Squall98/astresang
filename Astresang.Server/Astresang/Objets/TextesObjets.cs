using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Les phrases dites au joueur quand il utilise un objet (étape D1b-199 : un objet sans effet connu ne disait
    /// rien, la confirmation puis rien). Elles se lisent dans <c>datos	extes_objets.json</c>, une langue par objet
    /// (« fr », « es », « en »), une phrase par clé ; le fichier est relu quand il change. Ce qui manque prend le
    /// français du fichier, puis la phrase de repli ci-dessous (même modèle que les marchands PNJ).
    /// </summary>
    public static class TextesObjets
    {
        public const string Fichier = "textes_objets.json";

        public const string SansEffet = "objet.sans_effet";

        // Étape D1b-304 : packs de smileys (2797), fée à tête chercheuse d'archimonstres (4031).
        public const string PackSmileys = "objet.pack_smileys";
        public const string FeeTrouve = "objet.fee_archimonstre";
        public const string FeeRien = "objet.fee_archimonstre_rien";

        // Étape D1b-306 : emballage (1082, 1087, .emballer) et potions de guilde (725, 1107, 1108).
        public const string EmballageFait = "emballage.fait";
        public const string EmballageRate = "emballage.rate";
        public const string EmballagePasDePapier = "emballage.pas_de_papier";
        public const string EmballagePasDObjet = "emballage.pas_d_objet";
        public const string EmballageQuantite = "emballage.quantite";
        public const string EmballageLie = "emballage.lie";
        public const string EmballageDeja = "emballage.deja";
        public const string EmballageSansEtiquette = "emballage.sans_etiquette";
        public const string EmballageSyntaxe = "emballage.syntaxe";
        public const string CadeauVide = "emballage.cadeau_vide";
        public const string EtiquetteEcrite = "emballage.etiquette_ecrite";
        public const string EtiquettePersonne = "emballage.etiquette_personne";
        public const string GuildePasChef = "guilde.potion_pas_chef";
        public const string GuildeModifiee = "guilde.potion_modifiee";
        public const string GuildeNomRefuse = "guilde.potion_nom_refuse";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            [SansEffet] = ("Cet objet n'a pas encore d'effet sur ce serveur : il reste dans votre sac.",
                           "Este objeto aún no tiene efecto en este servidor: se queda en tu bolsa.",
                           "This item has no effect on this server yet: it stays in your bag."),
            [PackSmileys] = ("Le pack d'émoticônes {0} est débloqué.",
                             "El paquete de emoticonos {0} está desbloqueado.",
                             "Emoticon pack {0} unlocked."),
            [FeeTrouve] = ("La fée a repéré un archimonstre : [{0},{1}]. Sa position est indiquée sur la carte.",
                           "El hada ha localizado un archimonstruo: [{0},{1}]. Su posición se indica en el mapa.",
                           "The fairy spotted an archmonster: [{0},{1}]. Its position is shown on the map."),
            [FeeRien] = ("La fée n'a trouvé aucun archimonstre dans cette zone.",
                         "El hada no ha encontrado ningún archimonstruo en esta zona.",
                         "The fairy found no archmonster in this area."),
            [EmballageFait] = ("Emballé : {0} × objet {1} dans le cadeau {2}.",
                               "Envuelto: {0} × objeto {1} en el regalo {2}.",
                               "Wrapped: {0} × item {1} in gift {2}."),
            [EmballageRate] = ("L'emballage n'a pas pu se faire.", "No se ha podido envolver.", "The wrapping failed."),
            [EmballagePasDePapier] = ("Il faut un papier cadeau dans le sac (objet {1}).",
                                      "Necesitas un papel de regalo en la bolsa (objeto {1}).",
                                      "You need wrapping paper in your bag (item {1})."),
            [EmballagePasDObjet] = ("L'objet {0} n'est pas dans le sac.", "El objeto {0} no está en la bolsa.", "Item {0} is not in your bag."),
            [EmballageQuantite] = ("Vous n'avez pas assez d'exemplaires de l'objet {0}.",
                                   "No tienes suficientes ejemplares del objeto {0}.",
                                   "You do not have enough of item {0}."),
            [EmballageLie] = ("Un objet lié ne s'emballe pas.", "Un objeto ligado no se puede envolver.", "A bound item cannot be wrapped."),
            [EmballageDeja] = ("On n'emballe ni un cadeau, ni un papier, ni une étiquette.",
                               "No se envuelve un regalo, un papel ni una etiqueta.",
                               "Gifts, wrapping paper and labels cannot be wrapped."),
            [EmballageSansEtiquette] = ("Il faut une étiquette écrite dans le sac (écrivez d'abord une étiquette vierge à côté du destinataire).",
                                        "Necesitas una etiqueta escrita en la bolsa (escribe antes una etiqueta virgen junto al destinatario).",
                                        "You need a written label in your bag (write a blank label next to the recipient first)."),
            [EmballageSyntaxe] = ("Syntaxe : {0}", "Sintaxis: {0}", "Syntax: {0}"),
            [CadeauVide] = ("Ce que contenait ce cadeau a cessé d'exister : il était vide.",
                            "Lo que contenía este regalo ha dejado de existir: estaba vacío.",
                            "What this gift contained has ceased to exist: it was empty."),
            [EtiquetteEcrite] = ("L'étiquette est écrite : « Pour : {0} ».", "La etiqueta está escrita: «Para: {0}».", "The label is written: \"For: {0}\"."),
            [EtiquettePersonne] = ("Pour écrire le nom sur l'étiquette, la personne doit être juste à côté de vous.",
                                   "Para escribir el nombre en la etiqueta, la persona debe estar justo a tu lado.",
                                   "To write the name on the label, the person must be right next to you."),
            [GuildePasChef] = ("Seul le meneur d'une guilde peut utiliser cette potion.",
                               "Solo el líder de un gremio puede usar esta pócima.",
                               "Only a guild leader can use this potion."),
            [GuildeModifiee] = ("La guilde s'appelle désormais « {0} ».", "El gremio se llama ahora «{0}».", "The guild is now called \"{0}\"."),
            [GuildeNomRefuse] = ("Ce nom de guilde n'est pas possible : la potion reste dans le sac.",
                                 "Este nombre de gremio no es posible: la pócima se queda en la bolsa.",
                                 "This guild name is not allowed: the potion stays in your bag."),
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>La phrase dans la langue du joueur (fr, es, en ; le français sinon), avec ses valeurs.</summary>
        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            string? modele = DuFichier(l, cle) ?? DuFichier("fr", cle);
            if (modele == null)
            {
                if (!Repli.TryGetValue(cle, out var t)) return cle;
                modele = l switch { "es" => t.Es, "en" => t.En, _ => t.Fr };
            }
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

        private static string? DuFichier(string langue, string cle)
        {
            var lus = Lire();
            return lus != null && lus.TryGetValue(langue, out var phrases) && phrases.TryGetValue(cle, out var phrase)
                   && !string.IsNullOrWhiteSpace(phrase)
                ? phrase
                : null;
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
