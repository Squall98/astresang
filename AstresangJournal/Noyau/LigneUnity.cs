using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace AstresangJournal.Noyau
{
    /// <summary>
    /// Transforme un message reçu de Unity (<c>Application.logMessageReceivedThreaded</c>) en entrée
    /// du journal. Les journaux d'Ankama arrivent par là, tag compris (FAISABILITE.md, point 1) :
    /// <c>ERROR [chat:TcpConnectionLayer#4040375920] (TcpConnectionLayer:203) - Unable to write… - 14:28:28.360</c>.
    /// </summary>
    public static class LigneUnity
    {
        // Les valeurs de UnityEngine.LogType.
        public const int TypeErreur = 0, TypeAssert = 1, TypeAvert = 2, TypeLog = 3, TypeException = 4;

        private static readonly Regex Ankama = new Regex(
            @"^(?<niv>ERROR|EXCEPTION|WARNING|WARN|INFO|DEBUG|ASSERT|FATAL) (?:\[(?<tag>[^\]]+)\] )?\((?<src>[^:()]+):(?<l>\d+)\) - (?<msg>.*?)(?: - \d\d:\d\d:\d\d\.\d{3})?\s*$",
            RegexOptions.Singleline | RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex NumeroDeTag = new Regex(@"#\d+", RegexOptions.Compiled);
        private static readonly Regex HeureFinale = new Regex(@" - \d\d:\d\d:\d\d\.\d{3}\s*$", RegexOptions.Compiled);
        private static readonly Regex Generique = new Regex(@"`\d+", RegexOptions.Compiled);
        // « (at <00000000000000000000000000000000>:0) » de Unity : rien d'utile en IL2CPP.
        private static readonly Regex AtFinal = new Regex(@"\s*\(at <[0-9a-fA-F]*>:\d+\)$", RegexOptions.Compiled);

        private static readonly Regex Reseau = new Regex(
            @"(?i)tcp|spin|connection|socket|http|webrequest|zaap|network|reseau|curl|dns|ssl|tls|disconnect|cannot connect|unable to write|failed to send",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex VersionDofus = new Regex(@"^Dofus Version : (?<v>\S+)", RegexOptions.Compiled);

        // Fonctions du système de journal, retirées du haut de la pile : elles sont dans toutes.
        private static readonly string[] PileInutile =
        {
            "fzg:", "Ankama.Logging.", "UnityEngine.Debug", "UnityEngine.Logger", "UnityEngine.DebugLogHandler",
            "UnityEngine.StackTraceUtility", "Sentry.", "Il2CppSentry."
        };

        public const int PileMax = 12;

        /// <summary>
        /// L'entrée à journaliser, ou null si le message ne sert pas (un simple INFO du jeu : il reste
        /// dans Player.log ; seuls quelques repères du lancement sont gardés).
        /// </summary>
        public static Entree Lire(DateTime heure, string texte, string pile, int type)
        {
            texte = (texte ?? "").TrimEnd();
            Match m = Ankama.Match(texte);

            string niveau, categorie, ecrit, cle;
            if (m.Success)
            {
                string niv = m.Groups["niv"].Value;
                string tag = m.Groups["tag"].Success ? m.Groups["tag"].Value : null;
                string src = m.Groups["src"].Value;
                string msg = m.Groups["msg"].Value.Trim();
                // Une exception d'Ankama porte sa pile dans le texte, à la ligne : elle va avec la pile.
                int saut = msg.IndexOf('\n');
                if (saut > 0)
                {
                    pile = msg.Substring(saut + 1) + "\n" + pile;
                    msg = msg.Substring(0, saut).TrimEnd();
                }
                niveau = niv switch
                {
                    "EXCEPTION" or "FATAL" => Niveaux.Exception,
                    "ERROR" or "ASSERT" => Niveaux.Erreur,
                    "WARNING" or "WARN" => Niveaux.Avert,
                    _ => Niveaux.Info,
                };
                if (type == TypeException) niveau = Niveaux.Exception;

                if (niveau == Niveaux.Info) return Repere(heure, src, msg);

                string module = Module(tag, src);
                categorie = Reseau.IsMatch(src + " " + (tag ?? "") + " " + msg) ? Categories.Reseau : Categories.Jeu;
                ecrit = module + " : " + msg;
                cle = niveau + "|" + categorie + "|" + (tag == null ? "" : NumeroDeTag.Replace(tag, "")) + "|" + src + ":" + m.Groups["l"].Value + "|" + msg;
            }
            else
            {
                switch (type)
                {
                    case TypeException: niveau = Niveaux.Exception; break;
                    case TypeErreur:
                    case TypeAssert: niveau = Niveaux.Erreur; break;
                    case TypeAvert: niveau = Niveaux.Avert; break;
                    default: return null; // Debug.Log ordinaire
                }
                categorie = Reseau.IsMatch(texte) ? Categories.Reseau : Categories.Unity;
                ecrit = texte;
                cle = niveau + "|" + categorie + "|" + HeureFinale.Replace(texte, "");
            }

            return new Entree
            {
                Heure = heure,
                Niveau = niveau,
                Categorie = categorie,
                Texte = ecrit,
                Cle = cle,
                Pile = Niveaux.EstErreur(niveau) ? DecouperPile(pile) : null,
            };
        }

        /// <summary>« chat » pour [chat:TcpConnectionLayer#…], « SpinConnection » pour [SpinConnection`2].</summary>
        public static string Module(string tag, string src)
        {
            if (string.IsNullOrEmpty(tag)) return src;
            int deux = tag.IndexOf(':');
            string t = deux > 0 ? tag.Substring(0, deux) : tag;
            t = Generique.Replace(NumeroDeTag.Replace(t, ""), "");
            return t.Length > 0 ? t : src;
        }

        /// <summary>Les messages INFO qui marquent une étape du lancement.</summary>
        private static Entree Repere(DateTime heure, string src, string msg)
        {
            if (src == "AddressableUtility" && msg.Contains("Loading Data Catalog"))
            {
                bool fini = msg.Contains("Succeeded");
                return new Entree
                {
                    Heure = heure, Niveau = Niveaux.Etape, Categorie = Categories.Lancement,
                    Texte = fini ? "catalogue des données chargé" : "chargement du catalogue des données",
                    Jalon = fini ? "catalogue_charge" : "catalogue_debut",
                };
            }
            if (src == "DataCenterModule")
            {
                // Une ligne par famille de données : le jalon garde la dernière heure, sans ligne
                // à chaque fois.
                return new Entree
                {
                    Heure = heure, Niveau = Niveaux.Etape, Categorie = Categories.Lancement,
                    Jalon = "donnees_chargees", JalonDernier = true, Silencieuse = true,
                };
            }
            if (src == "ConfigurationService")
            {
                Match v = VersionDofus.Match(msg);
                if (v.Success)
                {
                    string version = v.Groups["v"].Value;
                    return new Entree
                    {
                        Heure = heure, Niveau = Niveaux.Info, Categorie = Categories.Contexte,
                        Texte = "version du jeu : " + version,
                        Effet = r => r.VersionClient = version,
                    };
                }
            }
            return null;
        }

        /// <summary>
        /// Les fonctions de la pile, sans celles du système de journal, au plus <see cref="PileMax"/>.
        /// Accepte les deux formes : <c>Classe:Methode(…)</c> (Unity) et <c>  at Classe.Methode (…) [0x…] in …</c> (exception).
        /// </summary>
        public static string[] DecouperPile(string pile)
        {
            if (string.IsNullOrWhiteSpace(pile)) return null;
            var sortie = new List<string>();
            foreach (string brute in pile.Split('\n'))
            {
                string l = brute.Trim();
                if (l.Length == 0) continue;
                if (l.StartsWith("at ")) l = l.Substring(3);
                int crochet = l.IndexOf(" [0x", StringComparison.Ordinal);
                if (crochet > 0) l = l.Substring(0, crochet);
                int dans = l.IndexOf(" in <", StringComparison.Ordinal);
                if (dans > 0) l = l.Substring(0, dans);
                l = AtFinal.Replace(l, "");
                if (l.StartsWith("--- End of stack trace", StringComparison.Ordinal)) { sortie.Add("---"); continue; }
                // Le système de journal : en tête de pile, ou après la pile d'une exception d'Ankama.
                if (EstInutile(l)) continue;
                sortie.Add(l);
                if (sortie.Count >= PileMax) break;
            }
            return sortie.Count > 0 ? sortie.ToArray() : null;
        }

        private static bool EstInutile(string l)
        {
            foreach (string p in PileInutile)
                if (l.StartsWith(p, StringComparison.Ordinal)) return true;
            return false;
        }
    }
}
