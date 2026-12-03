using Astresang.Manifeste;
using Astresang.Server.Securite;

namespace Astresang.Publication
{
    /// <summary>
    /// L'outil de publication, en ligne de commande (toujours lancé à la main) [S9.19] :
    /// <c>cles creer|trousseau</c>, <c>noms etat</c>, <c>nettoyer</c>, <c>publier</c>, <c>revenir</c>,
    /// <c>verifier</c>, <c>servir</c>. Codes de sortie : 0 bon, 1 commande mal écrite, 2 refusé, 3 erreur.
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            var r = ReglagesPublication.Charger();
            var t = Textes.Charger();
            var a = new Arguments(args);
            try
            {
                return (a.Position(0), a.Position(1)) switch
                {
                    ("cles", "creer") => ClesCreer(a, r, t),
                    ("cles", "trousseau") => ClesTrousseau(a, t),
                    ("noms", "etat") => NomsEtat(a, r, t),
                    ("nettoyer", _) => Nettoyer(a, r, t),
                    ("publier", _) => Publier(a, AvecLigneDeCommande(a, r), t),
                    ("revenir", _) => Revenir(a, r, t),
                    ("verifier", _) => Verifier(a, r, t),
                    ("servir", _) => Servir(a, r, t),
                    ("preparer", _) => Preparer(a, t),
                    _ => Aide(t),
                };
            }
            catch (ArgumentException e)
            {
                Console.Error.WriteLine(t.F("erreur.argument", "Commande incomplète : {0}", e.Message));
                return 1;
            }
            catch (RefusAnonymat e)
            {
                EcrireRapports(e.Rapports, t);
                Console.Error.WriteLine(t["refus.anonymat", "Publication refusée : des traces restent (voir plus haut). Rien n'a été écrit dans le dépôt."]);
                return 2;
            }
            catch (PublicationException e)
            {
                Console.Error.WriteLine(t.F("refus." + e.Motif, "Refusé ({0}) {1}", e.Motif, e.Detail));
                return 2;
            }
            catch (ManifesteException e)
            {
                Console.Error.WriteLine(t.F("manifeste." + e.Motif, "Refusé ({0}) {1}", e.Motif, e.Detail));
                return 2;
            }
        }

        /// <summary>Lot L01 : <c>--adresse</c> (dépôt), <c>--relais</c> et <c>--empreinte</c> passent devant publication.json.</summary>
        private static ReglagesPublication AvecLigneDeCommande(Arguments a, ReglagesPublication r)
        {
            var adresses = a.Toutes("--adresse").ToList();
            var empreintes = a.Toutes("--empreinte").ToList();
            string? relais = a.Option("--relais");
            return r with
            {
                Adresses = adresses.Count > 0 ? adresses : r.Adresses,
                Relais = new ReglagesRelais { Adresse = relais ?? r.Relais.Adresse, Empreintes = empreintes.Count > 0 ? empreintes : r.Relais.Empreintes },
            };
        }

        private static int Aide(Textes t)
        {
            Console.WriteLine(t["aide", "Astresang.Publication : cles creer | cles trousseau | noms etat | nettoyer | publier | revenir | verifier | servir"]);
            return 1;
        }

        // ─── Clés ──────────────────────────────────────────────────────────────

        private static int ClesCreer(Arguments a, ReglagesPublication r, Textes t)
        {
            string role = a.Exiger("--role");
            string sortie = a.Exiger("--sortie");
            Directory.CreateDirectory(sortie);
            string prive = Path.Combine(sortie, $"cle-{role}.pem");
            string publique = Path.Combine(sortie, $"cle-{role}.publique.json");
            if (File.Exists(prive)) throw new PublicationException("cle-existe", prive);

            char[] mdp = MotDePasse.Lire(t["mdp.nouveau", "Mot de passe de la clé : "], t["mdp.confirmer", "Encore une fois : "], t);
            try
            {
                if (mdp.Length < r.Signature.MotDePasseMin) throw new PublicationException("mdp-court", r.Signature.MotDePasseMin.ToString());
                var (pem, pub) = Signatures.FabriquerPaire(mdp, role, r.Signature.IterationsPbkdf2);
                File.WriteAllText(prive, pem);
                File.WriteAllBytes(publique, Json.Ecrire(pub));
                Console.WriteLine(t.F("cles.creee", "Clé « {0} » créée (id {1}). Partie privée chiffrée : {2}. Partie publique : {3}.", role, pub.Id, prive, publique));
                return 0;
            }
            finally { Array.Clear(mdp); }
        }

        private static int ClesTrousseau(Arguments a, Textes t)
        {
            string sortie = a.Exiger("--sortie");
            var cles = a.Restants(2).Select(f => Json.Lire<ClePublique>(File.ReadAllBytes(f))).ToList();
            if (cles.Count == 0) throw new ArgumentException("<cle-…publique.json>");
            var trousseau = new Trousseau(cles);   // refuse une clé dont l'id ne va pas
            File.WriteAllBytes(sortie, Json.Ecrire(new FichierTrousseau { Cles = trousseau.Cles.ToList() }));
            Console.WriteLine(t.F("cles.trousseau", "Trousseau écrit : {0} clé(s) dans {1}.", cles.Count, sortie));
            return 0;
        }

        // ─── Anonymat ──────────────────────────────────────────────────────────

        private static ISourceSecrets Coffre(Arguments a)
            => a.Option("--coffre-dossier") is { } dossier ? new FichierProtege(dossier) : Secrets.Source;

        private static ContexteAnonymat Anonymat(Arguments a, ReglagesPublication r)
        {
            string? chemins = a.Option("--chemins")
                ?? ContexteAnonymat.ChercherVersLeHaut(AppContext.BaseDirectory, r.Anonymat.ReglagesAChercher)
                ?? ContexteAnonymat.ChercherVersLeHaut(Environment.CurrentDirectory, r.Anonymat.ReglagesAChercher);
            return ContexteAnonymat.Charger(Coffre(a), r, chemins);
        }

        private static int NomsEtat(Arguments a, ReglagesPublication r, Textes t)
        {
            ContexteAnonymat c = Anonymat(a, r);
            Console.WriteLine(t.F("noms.etat", "Coffre : {0} nom(s) interdit(s) (nom d'utilisateur compris), {1} chemin(s) interdit(s). Aucun n'est affiché.", c.Noms.Count, c.Chemins.Count));
            return 0;
        }

        private static int Nettoyer(Arguments a, ReglagesPublication r, Textes t)
        {
            string source = a.Exiger("--source");
            string sortie = a.Exiger("--sortie");
            var rapport = new Nettoyage(r, Anonymat(a, r)).NettoyerDossier(source, sortie);
            EcrireRapports(new Dictionary<string, RapportNettoyage> { ["nettoyer"] = rapport }, t);
            Console.WriteLine(rapport.Propre ? t["nettoyer.propre", "Propre : aucune trace."] : t["nettoyer.sale", "Des traces restent : à corriger à la source."]);
            return rapport.Propre ? 0 : 2;
        }

        private static void EcrireRapports(IReadOnlyDictionary<string, RapportNettoyage> rapports, Textes t)
        {
            foreach (var (paquet, rapport) in rapports)
            {
                foreach (Retouche x in rapport.Retouches)
                    Console.WriteLine(t.F("rapport.retouche", "[{0}] nettoyé : {1} ({2})", paquet, x.Fichier, x.Quoi));
                foreach (string x in rapport.Refuses)
                    Console.WriteLine(t.F("rapport.refuse", "[{0}] refusé : {1}", paquet, x));
                foreach (Trace x in rapport.Traces)
                {
                    // Un nom interdit dans le nom du fichier : le chemin n'est pas affiché.
                    string fichier = x.Ou == "nom-de-fichier" ? t["rapport.masque", "(nom de fichier masqué)"] : x.Fichier;
                    Console.WriteLine(t.F("rapport.trace", "[{0}] trace : {1} n°{2} dans {3} ({4}, position {5})", paquet, x.Type, x.Numero, fichier, x.Ou, x.Position));
                }
            }
        }

        // ─── Publier, revenir, vérifier, servir ───────────────────────────────

        private static Signataire OuvrirCle(Arguments a, Textes t)
        {
            string pem = File.ReadAllText(a.Exiger("--cle"));
            char[] mdp = MotDePasse.Lire(t["mdp.cle", "Mot de passe de la clé : "], null, t);
            try { return Signataire.Ouvrir(pem, mdp); }
            finally { Array.Clear(mdp); }
        }

        private static int Publier(Arguments a, ReglagesPublication r, Textes t)
        {
            string depot = a.Exiger("--depot");
            Trousseau trousseau = Trousseau.ChargerFichier(a.Exiger("--trousseau"));
            var paquets = a.Toutes("--paquet").Select(p =>
            {
                string[] m = p.Split('=', 3);
                if (m.Length != 3) throw new ArgumentException("--paquet nom=version=dossier");
                return new PaquetAPublier(m[0], m[1], m[2]);
            }).ToList();
            ContexteAnonymat anonymat = Anonymat(a, r);   // avant le mot de passe : un coffre vide refuse tout de suite
            using Signataire s = OuvrirCle(a, t);
            // DL-11 : la copie de nettoyage se fait à côté du dépôt (même disque : clonage ReFS), pas dans %TEMP%.
            string travail = a.Option("--travail") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(depot)) ?? depot, ".travail-publication");
            var exemptions = Exemptions.Charger(a.Option("--exemptions"));
            ResultatPublication res;
            try { res = new Publieur(r) { DossierTravail = travail, Exemptions = exemptions }.Publier(depot, paquets, anonymat, s, trousseau, DateTimeOffset.UtcNow); }
            catch (RefusAnonymat e) when (a.Option("--proposer-exemptions") is { } proposition)
            {
                // Rien n'est exempté seul : on écrit ce qu'il faudrait, pour que le responsable le relise.
                var liste = e.Rapports.SelectMany(kv => Exemptions.Proposer(paquets.First(p => p.Nom == kv.Key).Dossier, kv.Value, "à relire : fichier de tiers ?")).ToList();
                Exemptions.Ecrire(proposition, liste, "Proposition de l'outil, à relire fichier par fichier ; jamais appliquée sans --exemptions.");
                Console.Error.WriteLine(t.F("exemptions.proposees", "{0} exemption(s) proposée(s) dans {1} : à relire, puis --exemptions.", liste.Count, proposition));
                throw;
            }
            foreach (var (paquet, rapport) in res.Rapports)
                foreach (string x in rapport.Exemptes ?? Array.Empty<string>())
                    Console.WriteLine(t.F("rapport.exempte", "[{0}] exempté (fichier de tiers validé) : {1}", paquet, x));
            EcrireRapports(res.Rapports, t);
            Console.WriteLine(t.F("publier.fait", "Publié : série {0}, {1} paquet(s), {2} fichier(s) neuf(s) déposé(s).", res.Serie, res.Liste.Paquets.Count, res.ObjetsNeufs));
            return 0;
        }

        private static int Revenir(Arguments a, ReglagesPublication r, Textes t)
        {
            string depot = a.Exiger("--depot");
            Trousseau trousseau = Trousseau.ChargerFichier(a.Exiger("--trousseau"));
            long serie = long.Parse(a.Exiger("--serie"));
            using Signataire s = OuvrirCle(a, t);
            ListePaquets l = new Publieur(r).Revenir(depot, serie, s, trousseau, DateTimeOffset.UtcNow);
            Console.WriteLine(t.F("revenir.fait", "Revenu au contenu de la série {0} : nouvelle série {1}.", serie, l.Serie));
            return 0;
        }

        private static int Verifier(Arguments a, ReglagesPublication r, Textes t)
        {
            string depot = a.Exiger("--depot");
            Trousseau trousseau = Trousseau.ChargerFichier(a.Exiger("--trousseau"));
            var problemes = new Publieur(r).Verifier(depot, trousseau, a.Drapeau("--profond"));
            foreach (string p in problemes) Console.WriteLine(t.F("verifier.probleme", "Problème : {0}", p));
            Console.WriteLine(problemes.Count == 0 ? t["verifier.bon", "Dépôt vérifié : tout est bon."] : t.F("verifier.mauvais", "{0} problème(s).", problemes.Count));
            return problemes.Count == 0 ? 0 : 2;
        }

        /// <summary>
        /// DL-11 : <c>preparer --sortie &lt;dossier&gt; --source client=&lt;dossier&gt; --source mod=… [--regles paquets-joueur.json]
        /// [--paquets client,chargeur]</c> : un dossier par paquet joueur, prêt pour <c>publier</c>, et
        /// <c>reference.json</c> (ce qui a été préparé, ce qui n'est allé nulle part).
        /// </summary>
        private static int Preparer(Arguments a, Textes t)
        {
            string sortie = a.Exiger("--sortie");
            var regles = ReglesPaquets.Charger(a.Option("--regles"));
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string s in a.Toutes("--source"))
            {
                string[] m = s.Split('=', 2);
                if (m.Length != 2) throw new ArgumentException("--source nom=dossier");
                sources[m[0]] = m[1];
            }
            var seulement = a.Option("--paquets")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var res = new Preparation(regles, sources).Preparer(sortie, seulement);
            foreach (PaquetPrepare p in res.Paquets)
                Console.WriteLine(t.F("preparer.paquet", "Paquet {0} : {1} fichier(s), {2:N0} octets.", p.Nom, p.Fichiers, p.Taille));
            foreach (string n in res.NonClasses)
                Console.WriteLine(t.F("preparer.non-classe", "Dans aucun paquet : {0}", n));
            File.WriteAllBytes(Path.Combine(sortie, "reference.json"), System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
            {
                prepareLe = DateTimeOffset.UtcNow,
                paquets = res.Paquets.Select(p => new { nom = p.Nom, fichiers = p.Fichiers, taille = p.Taille }),
                horsPaquets = res.HorsPaquets,
                nonClasses = res.NonClasses,
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine(t.F("preparer.fait", "Préparé : {0} paquet(s) dans {1} ; {2} fichier(s) laissés hors des paquets exprès, {3} dans aucun.", res.Paquets.Count, sortie, res.HorsPaquets, res.NonClasses.Count));
            return res.NonClasses.Count == 0 ? 0 : 2;
        }

        private static int Servir(Arguments a, ReglagesPublication r, Textes t)
        {
            string depot = a.Exiger("--depot");
            int port = a.Option("--port") is { } p ? int.Parse(p) : r.Servir.Port;
            using var serveur = new ServeurDepot(depot, port);
            serveur.Demarrer();
            Console.WriteLine(t.F("servir.pret", "Dépôt servi sur http://127.0.0.1:{0}/ (Ctrl+C pour arrêter).", serveur.Port));
            var fin = new ManualResetEventSlim();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; fin.Set(); };
            fin.Wait();
            return 0;
        }
    }

    /// <summary>Les arguments : positions, options <c>--x valeur</c> (répétables) et drapeaux.</summary>
    internal sealed class Arguments
    {
        private readonly List<string> _positions = new();
        private readonly List<(string Nom, string? Valeur)> _options = new();
        private static readonly HashSet<string> Drapeaux = new(StringComparer.Ordinal) { "--profond" };

        public Arguments(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    if (Drapeaux.Contains(args[i]) || i + 1 >= args.Length) _options.Add((args[i], null));
                    else _options.Add((args[i], args[++i]));
                }
                else _positions.Add(args[i]);
            }
        }

        public string? Position(int i) => i < _positions.Count ? _positions[i] : null;
        public IEnumerable<string> Restants(int depuis) => _positions.Skip(depuis);
        public string? Option(string nom) => _options.LastOrDefault(o => o.Nom == nom).Valeur;
        public IEnumerable<string> Toutes(string nom) => _options.Where(o => o.Nom == nom && o.Valeur != null).Select(o => o.Valeur!);
        public bool Drapeau(string nom) => _options.Any(o => o.Nom == nom);
        public string Exiger(string nom) => Option(nom) ?? throw new ArgumentException(nom);
    }

    /// <summary>
    /// Le mot de passe de la clé : tapé à la main (masqué), jamais en argument ni en variable, jamais
    /// écrit. Entrée redirigée (essais) : une ligne par question.
    /// </summary>
    internal static class MotDePasse
    {
        public static char[] Lire(string invite, string? confirmer, Textes t)
        {
            char[] un = LireUne(invite);
            if (confirmer == null) return un;
            char[] deux = LireUne(confirmer);
            try
            {
                if (!un.AsSpan().SequenceEqual(deux)) { Array.Clear(un); throw new PublicationException("mdp-different"); }
                return un;
            }
            finally { Array.Clear(deux); }
        }

        private static char[] LireUne(string invite)
        {
            Console.Error.Write(invite);
            if (Console.IsInputRedirected)
            {
                string ligne = Console.In.ReadLine() ?? "";
                Console.Error.WriteLine();
                return ligne.ToCharArray();
            }
            var lu = new List<char>();
            while (true)
            {
                ConsoleKeyInfo k = Console.ReadKey(intercept: true);
                if (k.Key == ConsoleKey.Enter) break;
                if (k.Key == ConsoleKey.Backspace) { if (lu.Count > 0) lu.RemoveAt(lu.Count - 1); continue; }
                if (!char.IsControl(k.KeyChar)) lu.Add(k.KeyChar);
            }
            Console.Error.WriteLine();
            char[] r = lu.ToArray();
            lu.Clear();
            return r;
        }
    }
}
