using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Appareil
{
    /// <summary>Les réglages de l'empreinte (<c>Donnees/appareil.json</c>) ; valeurs de repli dans le code.</summary>
    public sealed record ReglagesAppareil
    {
        public string Version { get; init; } = EmpreinteAppareil.VersionFormat;
        public int SeuilLocal { get; init; } = 3;
        public int LongueurCode { get; init; } = 12;
        public IReadOnlyCollection<string> ValeursIgnorees { get; init; } = Array.Empty<string>();
        public IReadOnlyList<RegleVm> ReglesVm { get; init; } = Array.Empty<RegleVm>();

        /// <summary>Une règle de machine virtuelle : toutes ses conditions (champ → texte contenu, sans casse).</summary>
        public sealed record RegleVm(string Nom, IReadOnlyDictionary<string, string> Si);

        public static ReglagesAppareil Actuels { get; set; } = Charger();

        public static ReglagesAppareil Charger(string? dossier = null) => Depuis(FichierJson.Charger("appareil.json", dossier));

        public static ReglagesAppareil Depuis(JsonObject j)
        {
            var r = new ReglagesAppareil();
            int Entier(string cle, int repli, int min, int max)
                => j[cle] is JsonValue v && v.TryGetValue(out int n) ? Math.Clamp(n, min, max) : repli;
            var ignorees = (j["valeursIgnorees"] as JsonArray)?.Select(n => (n as JsonValue)?.TryGetValue(out string? s) == true ? s! : null)
                .Where(s => s != null).Select(s => Normaliser(s!)).ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>();
            var regles = new List<RegleVm>();
            foreach (var n in (j["reglesVm"] as JsonArray) ?? new JsonArray())
            {
                if (n is not JsonObject o || o["si"] is not JsonObject si) continue;
                string nom = (o["nom"] as JsonValue)?.TryGetValue(out string? s) == true ? s! : "vm";
                var conditions = si.Where(p => p.Value is JsonValue)
                    .ToDictionary(p => p.Key, p => p.Value!.GetValue<string>().Trim().ToLowerInvariant(), StringComparer.Ordinal);
                if (conditions.Count > 0) regles.Add(new RegleVm(nom, conditions));
            }
            return r with
            {
                Version = (j["version"] as JsonValue)?.TryGetValue(out string? ver) == true && ver!.Length > 0 ? ver : r.Version,
                SeuilLocal = Entier("seuilLocal", r.SeuilLocal, 1, EmpreinteAppareil.NombreElements),
                LongueurCode = Entier("longueurCode", r.LongueurCode, 8, 24),
                ValeursIgnorees = ignorees,
                ReglesVm = regles,
            };
        }

        internal static string Normaliser(string s) => s.Trim().ToLowerInvariant();
    }

    /// <summary>Ce que le launcher envoie et montre : la chaîne <c>appareil</c> du contrat, le code d'appareil, la machine virtuelle.</summary>
    public sealed record ResultatAppareil(string Appareil, string Code, bool MachineVirtuelle, string IndiceVm, IReadOnlyList<string> Elements);

    /// <summary>
    /// L'empreinte du PC (étape DL-09) [S8.10, V.11, RF.11, S8.14]. Quatre éléments : carte mère, processeur, disque,
    /// installation du système. Chacun part en empreinte (SHA-256 tronqué à 128 bits), jamais en clair. La chaîne
    /// <c>appareil</c> du contrat (<c>docs/api-launcher.md</c>) devient :
    /// <code>m1.&lt;code&gt;.&lt;système&gt;.&lt;vm&gt;.&lt;carte mère&gt;.&lt;processeur&gt;.&lt;disque&gt;.&lt;installation&gt;</code>
    /// (<c>vm</c> : <c>0</c>, ou <c>1-&lt;indice&gt;</c>). Le <b>serveur</b> reconnaît le PC tant que 3 éléments sur 4
    /// (son réglage) sont les mêmes ; le launcher, lui, garde le même <b>code d'appareil</b> avec la même tolérance
    /// (<c>seuilLocal</c>), pour que le code donné au staff (foyer déclaré) ne change pas pour un disque remplacé.
    /// </summary>
    public sealed class EmpreinteAppareil
    {
        public const string VersionFormat = "m1";
        public const int NombreElements = 4;
        public static readonly string[] NomsElements = { "carteMere", "processeur", "disque", "installation" };

        public const string CleCode = "appareilCode";
        public const string CleElements = "appareilElements";

        private const string SelElement = "astresang-materiel-v1|";
        private const string SelCode = "astresang-code-v1|";
        private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"; // Crockford : ni I, L, O, U

        private readonly ISourceMateriel _source;
        private readonly ReglagesAppareil _r;

        public EmpreinteAppareil(ISourceMateriel? source = null, ReglagesAppareil? reglages = null)
        {
            _source = source ?? SourcesMateriel.DuSysteme();
            _r = reglages ?? ReglagesAppareil.Actuels;
        }

        /// <summary>
        /// Lit le matériel et rend l'empreinte. <paramref name="magasin"/> garde le code et les éléments de la dernière
        /// fois (préférences du profil) : avec <c>seuilLocal</c> éléments identiques, le code reste le même. Null si
        /// rien n'est lisible (aucun élément) : l'appelant garde alors sa valeur tirée au hasard.
        /// </summary>
        public ResultatAppareil? Calculer(Reseau.IMagasinPreferences? magasin = null)
        {
            MaterielLu m;
            try { m = _source.Lire(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Console.WriteLine($"[Launcher] Empreinte du PC illisible ({ex.GetType().Name}).");
                return null;
            }
            var elements = Elements(m);
            if (elements.All(e => e.Length == 0)) return null;

            string code = CodeDe(elements);
            if (magasin != null)
            {
                string ancienCode = magasin.Lire(CleCode);
                var anciens = magasin.Lire(CleElements).Split('.');
                if (ancienCode.Length > 0 && anciens.Length == NombreElements && Communs(anciens, elements) >= _r.SeuilLocal)
                    code = ancienCode;
                if (ancienCode != code) magasin.Ecrire(CleCode, code);
                magasin.Ecrire(CleElements, string.Join(".", elements));
            }

            string indice = IndiceVm(m);
            string sys = m.Systeme is "win" or "lin" or "mac" ? m.Systeme : "inc";
            string vm = indice.Length > 0 ? "1-" + indice : "0";
            string appareil = string.Join(".", new[] { _r.Version, code, sys, vm }.Concat(elements));
            return new ResultatAppareil(appareil, code, indice.Length > 0, indice, elements);
        }

        /// <summary>Les quatre éléments, chacun en empreinte (vide s'il n'y a rien de propre à ce PC).</summary>
        public IReadOnlyList<string> Elements(MaterielLu m)
        {
            string carteMere = Joindre(m.CarteMereSerie, m.SystemeUuid, m.SystemeSerie);
            string processeur = Joindre(m.ProcesseurNom, m.ProcesseurId) is { Length: > 0 } p ? p + "|" + m.ProcesseurCoeurs : "";
            string disque = Joindre(m.DisqueSerie);
            string installation = Joindre(m.Installation);
            return new[] { Empreinte("carteMere", carteMere), Empreinte("processeur", processeur), Empreinte("disque", disque), Empreinte("installation", installation) };
        }

        /// <summary>Le nom de la première règle de machine virtuelle qui colle, ou vide. Jamais « hyperviseur présent ».</summary>
        public string IndiceVm(MaterielLu m)
        {
            foreach (var regle in _r.ReglesVm)
            {
                bool toutes = regle.Si.All(c => m.Champ(c.Key).ToLowerInvariant().Contains(c.Value, StringComparison.Ordinal));
                if (toutes) return Propre(regle.Nom);
            }
            return "";
        }

        /// <summary>Le code d'appareil, lisible et à dicter : <c>K7Q2-9XMB-3HTD</c>.</summary>
        public string CodeDe(IReadOnlyList<string> elements)
        {
            byte[] h = SHA256.HashData(Encoding.UTF8.GetBytes(SelCode + string.Join(".", elements)));
            var sb = new StringBuilder();
            for (int i = 0; i < _r.LongueurCode; i++)
            {
                if (i > 0 && i % 4 == 0) sb.Append('-');
                sb.Append(Alphabet[h[i] & 31]);
            }
            return sb.ToString();
        }

        public static int Communs(IReadOnlyList<string> a, IReadOnlyList<string> b)
        {
            int n = 0;
            for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
                if (a[i].Length > 0 && a[i] == b[i]) n++;
            return n;
        }

        private string Joindre(params string[] valeurs)
        {
            var propres = valeurs.Select(v => v ?? "").Where(v => !_r.ValeursIgnorees.Contains(ReglagesAppareil.Normaliser(v)) && !QueDesZeros(v)).Select(v => v.Trim());
            return string.Join("|", propres);
        }

        private static bool QueDesZeros(string v) => v.Trim().All(c => c is '0' or '-' or ' ' or 'F' or 'f' or '.') && v.Trim().Distinct().Count() <= 2;

        private static string Empreinte(string nom, string valeur)
        {
            if (valeur.Length == 0) return "";
            byte[] h = SHA256.HashData(Encoding.UTF8.GetBytes(SelElement + nom + "|" + valeur.ToUpperInvariant()));
            return Convert.ToBase64String(h, 0, 16).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static string Propre(string nom)
        {
            var s = new string(nom.ToLowerInvariant().Where(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-').ToArray());
            return s.Length == 0 ? "vm" : s.Length > 24 ? s[..24] : s;
        }
    }
}
