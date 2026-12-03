using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Astresang.Server.Admin.ChatDuJeu
{
    /// <summary>
    /// Ce qu'on cherche dans une ligne de chat, sans rien savoir du serveur : les liens [C7, S4.25] et
    /// les mots du filtre classique [S7.26]. Tout est pur : les tests le prennent tel quel.
    /// </summary>
    public static class FiltreChat
    {
        // Les extensions des liens qu'on bloque sans « http » ni « www » devant. Volontairement sans
        // « .me », « .co » ni « .ly » : trop de phrases ordinaires (« Mr.Me ») les touchent.
        private const string Extensions =
            "com|fr|net|org|gg|io|be|ch|ca|eu|xyz|ru|tk|tv|info|biz|app|dev|link|shop|site|online|store|top|click|cc|ws|pw|de";

        private static readonly Regex Lien = new(
            @"(?ix)
              (?:https?://|www\.)[^\s]+                                   # une adresse écrite en entier
            | (?<![\w@.])[a-z0-9](?:[a-z0-9-]*[a-z0-9])?                   # ou un nom…
              (?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)*                       # …ses sous-domaines…
              \.(?:" + Extensions + @")(?![a-z0-9])                         # …et une extension connue
              (?:/[^\s]*)?",
            RegexOptions.Compiled);

        /// <summary>Les liens trouvés, tels qu'écrits. « site . com » (espaces autour du point) passe : trop de fins de phrase y ressemblent (« nul. Top »).</summary>
        public static List<string> Liens(string? texte)
            => string.IsNullOrEmpty(texte) ? new List<string>() : Lien.Matches(texte).Select(m => m.Value).ToList();

        /// <summary>
        /// Un lien est permis s'il vise un domaine de la liste (ou un de ses sous-domaines), ou s'il
        /// commence par une entrée qui a un chemin (« discord.gg/abcd »).
        /// </summary>
        public static bool LienPermis(string lien, IEnumerable<string> listeBlanche)
        {
            string l = Simplifier(lien);
            int slash = l.IndexOf('/');
            string hote = slash < 0 ? l : l[..slash];
            foreach (string brute in listeBlanche)
            {
                string e = Simplifier(brute);
                if (e.Length == 0) continue;
                if (e.Contains('/'))
                {
                    if (l == e || l.StartsWith(e.TrimEnd('/') + "/", StringComparison.Ordinal)) return true;
                }
                else if (hote == e || hote.EndsWith("." + e, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>Le premier lien interdit de la ligne, ou null.</summary>
        public static string? LienInterdit(string? texte, IEnumerable<string> listeBlanche)
        {
            var liste = listeBlanche.ToList();
            return Liens(texte).FirstOrDefault(l => !LienPermis(l, liste));
        }

        /// <summary>« HTTPS://www.Site.fr/ » → « site.fr/ » : sans schéma, sans « www. », sans espaces.</summary>
        private static string Simplifier(string adresse)
        {
            string s = new string((adresse ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();
            if (s.StartsWith("https://", StringComparison.Ordinal)) s = s[8..];
            else if (s.StartsWith("http://", StringComparison.Ordinal)) s = s[7..];
            if (s.StartsWith("www.", StringComparison.Ordinal)) s = s[4..];
            return s;
        }

        // ─── Le filtre de mots ──────────────────────────────────────────────────────────────

        private static readonly Regex Morceau = new(@"[\p{L}\p{N}@$]+", RegexOptions.Compiled);

        /// <summary>
        /// La forme qu'on compare : minuscules, sans accent, chiffres et signes ramenés aux lettres
        /// (0→o, 1→i, 3→e, 4→a, 5→s, 7→t, @→a, $→s), lettres répétées réduites (« saloooope » → « salope »).
        /// </summary>
        public static string Normaliser(string mot)
        {
            var sb = new StringBuilder(mot.Length);
            foreach (char brut in (mot ?? "").Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(brut) == UnicodeCategory.NonSpacingMark) continue;
                char c = char.ToLowerInvariant(brut) switch
                {
                    '0' => 'o', '1' => 'i', '3' => 'e', '4' => 'a', '5' => 's', '7' => 't', '@' => 'a', '$' => 's',
                    var x => x,
                };
                if (sb.Length > 0 && sb[^1] == c && char.IsLetter(c)) continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>Le résultat du filtre : le texte masqué, et les mots trouvés (forme simple).</summary>
        public sealed record Resultat(string Texte, List<string> Trouves)
        {
            public bool Touche => Trouves.Count > 0;
        }

        /// <summary>
        /// Masque chaque mot de la liste par des étoiles. Une entrée de plusieurs mots (« sale juif »)
        /// se cherche comme une suite de mots entiers. Le reste du texte ne bouge pas.
        /// </summary>
        public static Resultat Filtrer(string? texte, IEnumerable<string> mots)
        {
            if (string.IsNullOrEmpty(texte)) return new Resultat(texte ?? "", new List<string>());

            var entrees = mots.Select(m => Morceau.Matches(m).Select(x => Normaliser(x.Value)).Where(x => x.Length > 0).ToArray())
                              .Where(m => m.Length > 0)
                              .ToList();
            if (entrees.Count == 0) return new Resultat(texte, new List<string>());

            var morceaux = Morceau.Matches(texte).ToList();
            var formes = morceaux.Select(m => Normaliser(m.Value)).ToArray();
            var cache = new bool[morceaux.Count];
            var trouves = new List<string>();

            for (int i = 0; i < morceaux.Count; i++)
            {
                foreach (var entree in entrees)
                {
                    if (i + entree.Length > morceaux.Count) continue;
                    bool pareil = true;
                    for (int k = 0; k < entree.Length && pareil; k++)
                        pareil = Egal(formes[i + k], entree[k]);
                    if (!pareil) continue;
                    for (int k = 0; k < entree.Length; k++) cache[i + k] = true;
                    string nom = string.Join(" ", entree);
                    if (!trouves.Contains(nom)) trouves.Add(nom);
                }
            }

            if (trouves.Count == 0) return new Resultat(texte, trouves);

            var sb = new StringBuilder(texte);
            for (int i = 0; i < morceaux.Count; i++)
            {
                if (!cache[i]) continue;
                for (int p = morceaux[i].Index; p < morceaux[i].Index + morceaux[i].Length; p++) sb[p] = '*';
            }
            return new Resultat(sb.ToString(), trouves);
        }

        /// <summary>Le mot, ou son pluriel en « s » / « x ».</summary>
        private static bool Egal(string forme, string mot)
            => forme == mot
               || (forme.Length == mot.Length + 1 && forme.StartsWith(mot, StringComparison.Ordinal) && (forme[^1] == 's' || forme[^1] == 'x'));
    }

    /// <summary>
    /// Le compteur de l'anti-flood [C6] : par compte, les heures des derniers messages. En mémoire :
    /// un redémarrage remet les compteurs à zéro, pas les muets, qui sont dans la base.
    /// </summary>
    public sealed class CompteurFlood
    {
        private readonly Dictionary<long, Queue<DateTime>> _messages = new();
        private readonly object _verrou = new();

        /// <summary>Note un message ; vrai s'il fait déborder (le <paramref name="limite"/>-ième en <paramref name="fenetre"/>).</summary>
        public bool Noter(long compte, DateTime quand, int limite, TimeSpan fenetre)
        {
            lock (_verrou)
            {
                if (!_messages.TryGetValue(compte, out var file))
                    _messages[compte] = file = new Queue<DateTime>();
                while (file.Count > 0 && quand - file.Peek() >= fenetre) file.Dequeue();
                file.Enqueue(quand);
                if (file.Count < Math.Max(2, limite)) return false;
                file.Clear();
                return true;
            }
        }

        public void Oublier(long compte)
        {
            lock (_verrou) _messages.Remove(compte);
        }
    }
}
