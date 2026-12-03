using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace AstresangJournal.Noyau
{
    /// <summary>
    /// Astresang (étape DL-21) : ce que le serveur sert au mod par le sujet « client » du canal
    /// (<c>datos/identite/client.json</c>), sans Unity ni MelonLoader : compilé aussi dans AstresangFix et dans les tests.
    /// Un champ absent ou hors bornes garde sa valeur de repli : le mod marche serveur muet.
    /// </summary>
    public sealed class ReglagesClient
    {
        public const string Sujet = "client";
        public const string LangueDeRepli = "fr";

        public int SecondesEnvoi = 15;
        public int MinutesClic = 15;
        public int SecondesMessage = 8;
        public string Variable = "ASTRESANG_ENTREE_DIRECTE";
        public int AttenteMs = 800;
        public int AbandonSecondes = 120;
        /// <summary>Lien du jeu avec le launcher (D1b-201) : toutes les combien de secondes le mod regarde si le serveur a redémarré.</summary>
        public int SecondesLien = 10;
        /// <summary>Après un redémarrage, toutes les combien de secondes le mod redit au joueur de relancer par le launcher.</summary>
        public int RappelLienSecondes = 30;
        /// <summary>Vrai si ces valeurs viennent du serveur.</summary>
        public bool DuServeur;

        private readonly Dictionary<string, Dictionary<string, string>> _textes =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, string>> _duJeuParNom =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        private readonly Dictionary<int, Dictionary<string, string>> _duJeuParNumero =
            new Dictionary<int, Dictionary<string, string>>();

        /// <summary>Les phrases de repli (le français du fichier) : le serveur muet est justement un cas à dire.</summary>
        private static readonly Dictionary<string, string> Repli = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["bug.envoi_impossible"] = "Votre signalement de bug n'est pas parti : le serveur ne répond pas. Réessayez dans un moment.",
            ["bug.refus"] = "Votre signalement de bug a été refusé. Réessayez plus tard ou passez par le site.",
            ["bug.adresse"] = "Le formulaire du bug n'a pas pu s'ouvrir. Passez par le site.",
            ["signaler.envoi_impossible"] = "Votre signalement n'est pas parti. Réessayez dans un moment, ou utilisez .signaler.",
            ["signaler.refus"] = "Votre signalement a été refusé.",
            ["signaler.coupe"] = "Les signalements depuis le jeu sont fermés pour le moment : utilisez .signaler ou le site.",
            ["signaler.consigne"] = "Décrivez précisément ce qu'il s'est passé.",
            ["signaler.annonce"] = "Une annonce de groupe ne se signale pas ici : signalez le joueur avec .signaler.",
            ["lanceur.relancer"] = "Le serveur a redémarré : ce jeu a perdu son lien avec le launcher et ne peut plus se connecter. Fermez-le, puis cliquez sur JOUER dans le launcher.",
        };

        public static IEnumerable<string> Cles => Repli.Keys;

        public static ReglagesClient Lire(string json)
        {
            var r = new ReglagesClient();
            if (string.IsNullOrWhiteSpace(json)) return r;
            try
            {
                using (var doc = JsonDocument.Parse(json))
                {
                    var e = doc.RootElement;
                    if (e.ValueKind != JsonValueKind.Object) return r;
                    r.SecondesEnvoi = Entier(e, "signaler", "secondes_envoi", r.SecondesEnvoi, 1, 120);
                    r.MinutesClic = Entier(e, "signaler", "minutes_clic", r.MinutesClic, 1, 240);
                    r.SecondesMessage = Entier(e, "message", "secondes", r.SecondesMessage, 2, 60);
                    r.AttenteMs = Entier(e, "entree_directe", "attente_ms", r.AttenteMs, 0, 10000);
                    r.AbandonSecondes = Entier(e, "entree_directe", "abandon_secondes", r.AbandonSecondes, 5, 900);
                    r.SecondesLien = Entier(e, "lien_lanceur", "secondes", r.SecondesLien, 2, 300);
                    r.RappelLienSecondes = Entier(e, "lien_lanceur", "rappel_secondes", r.RappelLienSecondes, 5, 3600);
                    if (Champ(e, "entree_directe", "variable", out var v) && v.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(v.GetString()))
                        r.Variable = v.GetString();

                    foreach (var t in Table(e, "textes")) r._textes[t.Key] = t.Value;
                    foreach (var t in Table(e, "textes_du_jeu"))
                    {
                        if (int.TryParse(t.Key, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) r._duJeuParNumero[n] = t.Value;
                        else r._duJeuParNom[t.Key] = t.Value;
                    }
                    r.DuServeur = r._textes.Count > 0;
                }
            }
            catch (JsonException)
            {
                return new ReglagesClient();
            }
            return r;
        }

        /// <summary>Une phrase du mod, dans la langue du jeu, sinon en français, sinon le repli.</summary>
        public string Texte(string cle, string langue)
        {
            if (_textes.TryGetValue(cle, out var t) && DansLaLangue(t, langue, true) is string s) return s;
            return Repli.TryGetValue(cle, out var r) ? r : cle;
        }

        /// <summary>Le remplacement d'un texte du jeu, ou null. Une langue non fournie garde le texte du jeu.</summary>
        public string TexteDuJeu(string cle, string langue)
            => cle != null && _duJeuParNom.TryGetValue(cle, out var t) ? DansLaLangue(t, langue, false) : null;

        public string TexteDuJeu(int cle, string langue)
            => _duJeuParNumero.TryGetValue(cle, out var t) ? DansLaLangue(t, langue, false) : null;

        public bool Remplace(string cle) => cle != null && _duJeuParNom.ContainsKey(cle);

        public bool Remplace(int cle) => _duJeuParNumero.ContainsKey(cle);

        /// <summary>« fr », « fr-FR », « FR » deviennent « fr ».</summary>
        public static string Langue(string brute)
        {
            string l = (brute ?? "").Trim().ToLowerInvariant();
            return l.Length >= 2 ? l.Substring(0, 2) : LangueDeRepli;
        }

        /// <summary>Le personnage demandé par le launcher (la valeur de la variable), ou 0.</summary>
        public static long Personnage(string valeur)
            => long.TryParse(valeur, NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > 0 ? id : 0;

        /// <summary>
        /// Le serveur à valider pour l'entrée directe, ou 0 pour laisser le joueur choisir. La liste du jeu ne porte pas
        /// les numéros des personnages : le seul serveur qui en a, sinon celui que le jeu présélectionne s'il en a.
        /// </summary>
        public static int ServeurAChoisir(IReadOnlyList<KeyValuePair<int, int>> personnagesParServeur, int preselectionne)
        {
            if (personnagesParServeur == null) return 0;
            int seul = 0, avec = 0;
            bool preselectionneEnA = false;
            foreach (var s in personnagesParServeur)
            {
                if (s.Key <= 0 || s.Value <= 0) continue;
                avec++;
                seul = s.Key;
                if (s.Key == preselectionne) preselectionneEnA = true;
            }
            if (avec == 1) return seul;
            return preselectionneEnA ? preselectionne : 0;
        }

        private static string DansLaLangue(Dictionary<string, string> t, string langue, bool replierEnFrancais)
        {
            if (t.TryGetValue(Langue(langue), out var s) && !string.IsNullOrEmpty(s)) return s;
            return replierEnFrancais && t.TryGetValue(LangueDeRepli, out s) && !string.IsNullOrEmpty(s) ? s : null;
        }

        private static bool Champ(JsonElement e, string bloc, string nom, out JsonElement v)
        {
            v = default;
            return e.TryGetProperty(bloc, out var b) && b.ValueKind == JsonValueKind.Object && b.TryGetProperty(nom, out v);
        }

        private static int Entier(JsonElement e, string bloc, string nom, int repli, int min, int max)
            => Champ(e, bloc, nom, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n >= min && n <= max
                ? n : repli;

        private static Dictionary<string, Dictionary<string, string>> Table(JsonElement e, string nom)
        {
            var table = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            if (!e.TryGetProperty(nom, out var t) || t.ValueKind != JsonValueKind.Object) return table;
            foreach (var cle in t.EnumerateObject())
            {
                if (cle.Value.ValueKind != JsonValueKind.Object) continue;
                var langues = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var l in cle.Value.EnumerateObject())
                    if (l.Value.ValueKind == JsonValueKind.String) langues[l.Name] = l.Value.GetString();
                table[cle.Name] = langues;
            }
            return table;
        }
    }
}
