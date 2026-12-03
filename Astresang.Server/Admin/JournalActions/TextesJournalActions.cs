using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Admin.JournalDesActions
{
    /// <summary>
    /// Les phrases de la frise des actions (étape DP-27), vues par le staff : alertes des gros transferts et des
    /// doublons, résumé de chaque ligne. Lues dans <c>datos/journal-actions/textes_journal_actions.json</c> (langue
    /// « fr ») ; une phrase de repli ici pour chaque clé : un fichier absent ou abîmé ne coupe rien.
    /// </summary>
    public static class TextesJournalActions
    {
        public const string Fichier = "textes_journal_actions.json";
        public const string Dossier = "journal-actions";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            ["compte"] = "{1} (n° {0})",
            ["kamas"] = "{0} kamas",
            ["alerte.gros_transfert"] = "💰 Gros transfert ({0}) : {1} → {2} : {3} kamas ({4}). {5}À voir dans la frise des actions du compte.",
            ["alerte.gros_transfert.renforcee"] = "⚠️ Alerte renforcée : le receveur est {0}. ",
            ["raison.montant"] = "au moins {0} kamas",
            ["raison.part"] = "{0} % de la fortune de qui donne (seuil {1} %)",
            ["receveur.recent"] = "un compte récent (créé il y a moins de {0} jours)",
            ["receveur.suspect"] = "un compte suspect ({0})",
            ["receveur.et"] = " et ",
            ["alerte.doublon"] = "🧊 Objet en double : objet {0} (n° unique {1}) trouvé {2} fois ({3}). Comptes gelés pour la vente et l'échange : {4}. Rien n'est supprimé ni banni : à vérifier, puis à débloquer dans le panel.",
            ["alerte.doublon.leve"] = "✅ Doublon débloqué : objet n° unique {0}, comptes {1}, par {2}.",
            ["doublon.motif"] = "objet {0} en double (n° unique {1})",
            ["alerte.kamas.sans_provenance"] = "🪙 Kamas sans provenance : {0} a gagné {1} kamas que la frise n'explique pas. Copie possible, don du staff ou très gros gain : à vérifier. Rien n'est gelé.",
            ["reglage.kamas_sans_provenance"] = "Seuil de kamas gagnés sans provenance entre deux relevés. 0 désactive les alertes.",
            ["reglage.kamas_releve_minutes"] = "Minutes entre deux relevés de kamas, indépendamment des recherches d’objets en double.",
            ["annuler.deja"] = "Déjà restaurée (par {0}) : jamais deux fois.",
            ["annuler.autre_victime"] = "Ligne d'un autre compte : à annuler depuis sa propre frise.",
            ["annuler.pas_une_perte"] = "Rien n'est parti de ce compte vers un autre : rien à annuler.",
            ["annuler.sans_instantane"] = "Le personnage a été supprimé avant que la frise garde sa copie : impossible de le remettre.",
            ["annuler.nom_pris"] = "Le nom « {0} » ou le numéro du personnage est repris : impossible de le remettre tel quel.",
            ["annuler.personnage"] = "Le personnage « {0} » est remis tel qu'il était, avec ses {1} objet(s).",
            ["annuler.detruit"] = "L'objet {0} × {1} détruit est recréé dans la banque du compte.",
            ["annuler.reprendre"] = "L'objet {0} × {1} est repris chez {2} ({3}) et rendu dans la banque du compte.",
            ["annuler.recreer"] = "L'objet {0} × {1} n'est plus chez {2} ni chez un compte lié : il est recréé dans la banque du compte, et {2} est à sanctionner.",
            ["annuler.kamas"] = "{0} kamas sont repris à {1} et rendus dans la banque du compte.",
            ["annuler.kamas_manquants"] = "{0} kamas sont repris à {1} ; {2} kamas déjà dépensés sont notés manquants sur sa fiche.",
            ["genre.Echange"] = "échange",
            ["genre.Hdv"] = "hôtel des ventes",
            ["genre.ModeMarchand"] = "mode marchand",
            ["genre.Banque"] = "banque",
            ["genre.Coffre"] = "coffre",
            ["genre.VentePnj"] = "vente à un PNJ",
            ["lieu.CharacterItems"] = "sac d'un personnage",
            ["lieu.BanqueObjets"] = "banque",
            ["lieu.HavenBagChest"] = "coffre de havre-sac",
            ["lieu.hdv_offres"] = "hôtel des ventes",
            ["lieu.CoffreGuildeObjets"] = "coffre de guilde",
            ["lieu.MaisonCoffreObjets"] = "coffre de maison",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, string>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier.</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

        public static string Get(string cle, params object[] valeurs)
        {
            string? modele = null;
            var lus = Lire();
            if (lus != null && lus.TryGetValue(cle, out var p) && !string.IsNullOrWhiteSpace(p)) modele = p;
            if (modele == null && !Repli.TryGetValue(cle, out modele)) return cle;
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.GetCultureInfo("fr-FR"), modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        private static Dictionary<string, string>? Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(System.IO.Path.Combine(Dossier, Fichier));
                if (!System.IO.File.Exists(chemin)) return null;
                var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lus != null && _chemin == chemin && _date == date) return _lus;
                    var lus = new Dictionary<string, string>(StringComparer.Ordinal);
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    if (doc.RootElement.TryGetProperty("fr", out var fr) && fr.ValueKind == JsonValueKind.Object)
                        foreach (var x in fr.EnumerateObject())
                            if (x.Value.ValueKind == JsonValueKind.String) lus[x.Name] = x.Value.GetString()!;
                    (_lus, _chemin, _date) = (lus, chemin, date);
                    return lus;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
