using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Astresang.Launcher.Socle
{
    /// <summary>
    /// Les textes du nouveau launcher, par clé et par écran (<c>Donnees/textes.fr.json</c> : un objet par écran,
    /// <c>accueil.titre</c>, <c>connexion.seConnecter</c>…). Aucun texte affiché n'est écrit dans le code ni dans
    /// un XAML : tout passe par <see cref="T"/>. Une clé absente se voit tout de suite (<c>⟦clé⟧</c>) et les
    /// tests par écran la cherchent.
    /// </summary>
    public sealed class TextesLanceur
    {
        /// <summary>Ce qu'affiche une clé qui manque : visible à l'écran, cherché par les tests.</summary>
        public const string MarqueManquant = "⟦";

        private readonly JsonObject _racine;
        private readonly HashSet<string> _demandees = new(StringComparer.Ordinal);

        public TextesLanceur(JsonObject racine, string langue)
        {
            _racine = racine;
            Langue = langue;
        }

        /// <summary>La langue de ces textes (<c>fr</c> pour l'instant : la seule demandée).</summary>
        public string Langue { get; }

        /// <summary>Les textes en cours (chargés une fois ; remplaçables par les tests).</summary>
        public static TextesLanceur Actuels { get; set; } = Charger("fr");

        /// <summary><c>textes.&lt;langue&gt;.json</c> embarqué, recouvert par celui d'à côté de l'exe s'il existe.</summary>
        public static TextesLanceur Charger(string langue, string? dossier = null)
            => new(FichierJson.Charger($"textes.{langue}.json", dossier), langue);

        /// <summary>Le texte de la clé, ou <c>⟦clé⟧</c> s'il manque.</summary>
        public string T(string cle)
        {
            lock (_demandees) _demandees.Add(cle);
            return FichierJson.Lire(_racine, cle) is JsonValue v && v.TryGetValue(out string? s) ? s : MarqueManquant + cle + "⟧";
        }

        /// <summary>Le texte de la clé, avec ses trous <c>{0}</c>, <c>{1}</c>… remplis.</summary>
        public string T(string cle, params object?[] valeurs) => string.Format(CultureInfo.GetCultureInfo(Langue), T(cle), valeurs);

        internal string Journal(string cle, params object?[] valeurs) => $"{T("journal.prefixe")} {T("journal." + cle, valeurs)}";

        /// <summary>Si la clé existe.</summary>
        public bool A(string cle) => FichierJson.Lire(_racine, cle) is JsonValue;

        /// <summary>Les clés demandées depuis le chargement (pour les tests : toutes doivent exister).</summary>
        public IReadOnlyCollection<string> Demandees { get { lock (_demandees) return new List<string>(_demandees); } }

        /// <summary>Toutes les clés d'un écran (<c>accueil</c>, <c>connexion</c>…).</summary>
        public IReadOnlyList<string> ClesDe(string ecran)
        {
            var sortie = new List<string>();
            if (FichierJson.Lire(_racine, ecran) is JsonObject obj) Parcourir(obj, ecran, sortie);
            return sortie;
        }

        /// <summary>Les écrans décrits dans le fichier (les objets du premier niveau).</summary>
        public IReadOnlyList<string> Ecrans()
        {
            var sortie = new List<string>();
            foreach (var (cle, valeur) in _racine) if (valeur is JsonObject) sortie.Add(cle);
            return sortie;
        }

        private static void Parcourir(JsonObject obj, string prefixe, List<string> sortie)
        {
            foreach (var (cle, valeur) in obj)
            {
                string chemin = prefixe + "." + cle;
                if (valeur is JsonObject sous) Parcourir(sous, chemin, sortie);
                else sortie.Add(chemin);
            }
        }

        /// <summary>
        /// La phrase d'un refus du serveur : le texte de <c>motifs.&lt;motif&gt;</c> (jamais le corps brut, règle du
        /// contrat) ; pour <c>attente</c> avec une durée connue, <c>motifs.attenteSecondes</c> ; un motif inconnu
        /// donne <c>motifs.inconnu</c> avec le motif entre parenthèses.
        /// </summary>
        public string Motif(string motif, int? attenteSecondes = null)
            => Motif(motif, attenteSecondes, null);

        internal string Motif(string motif, int? attenteSecondes, string? codeAppareil)
        {
            if (motif == ContratLanceur.MotifAttente && attenteSecondes is > 0)
                return T("motifs.attenteSecondes", Duree(attenteSecondes.Value));
            // Le monocompte (DL-13) : la phrase dit comment déclarer un foyer, avec le code d'appareil de ce PC.
            if (UI.Compte.RefusMonocompte.Gere(motif)) return UI.Compte.RefusMonocompte.Phrase(motif, codeAppareil);
            return A("motifs." + motif) ? T("motifs." + motif) : T("motifs.inconnu", motif);
        }

        /// <summary>Une durée lisible : « 45 s », « 5 min ».</summary>
        public string Duree(int secondes)
            => secondes < 60 ? T("duree.secondes", secondes) : T("duree.minutes", (secondes + 59) / 60);
    }
}
