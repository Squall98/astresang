using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Astresang.Server.Admin.ChatDuJeu;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.StaffDuJeu
{
    /// <summary>Pourquoi un nom est refusé : le motif (pour le journal et le panel) et une phrase simple.</summary>
    public sealed record RefusNom(string Motif, string Message, string Mot);

    /// <summary>Un passe-droit : ce compte (login) peut prendre ce nom malgré la liste.</summary>
    public sealed record PasseDroitNom(string Nom, string Login);

    /// <summary>Tout ce qu'il faut pour juger un nom, lu une fois (réglages, staff) : les tests le fabriquent à la main.</summary>
    public sealed record ListesNoms(
        IReadOnlyList<string> Interdits,
        IReadOnlyList<PasseDroitNom> PasseDroits,
        IReadOnlyList<string> MotsDuChat,
        IReadOnlyList<(string Nom, long Compte)> NomsDuStaff,
        bool FormeDuJeu = true,
        IReadOnlySet<string>? Innocents = null);

    /// <summary>
    /// Les noms de personnages interdits (étape DP-20, cahier 2.9 et 5.4) [S7.14, F2] : une liste de mots que le
    /// panel règle (« admin », « modo »…), les insultes du filtre du chat, et les noms qui ressemblent à ceux du
    /// staff. Les chiffres déguisés, les accents, les majuscules et les lettres répétées ne comptent pas :
    /// « M0d0 », « Môdo » et « Moddo » sont « modo ». Un passe-droit par personne laisse un compte prendre un nom
    /// de la liste (un modérateur peut s'appeler « Modo »).
    ///
    /// Le serveur revérifie aussi la forme du nom comme le jeu (règle 1 des NamingRules du client) : sans ça, un
    /// jeu modifié pourrait créer « [MJ]Bob » et imiter la marque du staff.
    /// </summary>
    public static class NomsInterdits
    {
        public const string MotifForme = "forme";
        public const string MotifInterdit = "interdit";
        public const string MotifInsulte = "insulte";
        public const string MotifRessemblance = "ressemble-au-staff";

        /// <summary>La règle 1 des NamingRules du client : majuscule, minuscules, jusqu'à deux morceaux de plus après un tiret.</summary>
        private static readonly Regex FormeJeu = new(@"^[A-Z][a-z]+(-[A-Za-z][a-z]*){0,2}$", RegexOptions.CultureInvariant);

        private static readonly Regex Mot = new(@"^[\p{L}\p{N}@$ \-]{2,40}$", RegexOptions.CultureInvariant);
        private static readonly Regex Login = new(@"^[A-Za-z0-9_.\-@]{1,64}$", RegexOptions.CultureInvariant);
        private static readonly Regex NomLarge = new(@"^[\p{L}][\p{L}\-]{1,19}$", RegexOptions.CultureInvariant);

        /// <summary>Le plus court et le plus long nom accepté par le serveur.</summary>
        public const int Min = 2, Max = 20;

        // ─── Le verdict ─────────────────────────────────────────────────────

        /// <summary>
        /// Pourquoi ce compte ne peut pas prendre ce nom, ou null s'il le peut.
        /// </summary>
        /// <param name="compte">Le compte qui crée : un membre du staff peut garder un nom qui ressemble au sien.</param>
        public static RefusNom? Juger(string nom, string login, long compte, ListesNoms l)
        {
            string recu = nom ?? "";
            nom = recu.Trim();
            if (nom.Length == 0) return new RefusNom(MotifForme, TextesStaffEnJeu.Get(TextesStaffEnJeu.NomVide), "");
            // Étape D1b-141b (faille 17) : le nom se jugeait sans ses espaces, mais se créait tel quel. « Bob » suivi
            // d'un espace ou d'un saut de ligne passait et s'affichait comme un autre « Bob ». Le jeu n'en envoie jamais.
            if (recu.Length != nom.Length || recu.Any(char.IsControl))
                return new RefusNom(MotifForme, TextesStaffEnJeu.Get(TextesStaffEnJeu.NomForme), "");

            bool passeDroit = l.PasseDroits.Any(p => Cle(p.Nom) == Cle(nom) && string.Equals(p.Login, login ?? "", StringComparison.OrdinalIgnoreCase));

            string forme = Forme(nom);
            var bruts = nom.Split(Separateurs, StringSplitOptions.RemoveEmptyEntries);
            var morceaux = bruts.Select(Forme).ToArray();
            string cherchee = SansLesInnocents(forme, bruts, morceaux, l.Innocents);

            if (!passeDroit)
            {
                foreach (string brut in l.Interdits)
                {
                    string mot = Forme(brut);
                    if (mot.Length == 0) continue;
                    if (Contient(cherchee, morceaux, mot))
                        return new RefusNom(MotifInterdit, TextesStaffEnJeu.Get(TextesStaffEnJeu.NomInterdit), brut);
                }

                foreach (var (staff, proprietaire) in l.NomsDuStaff)
                {
                    if (proprietaire == compte && compte > 0) continue;
                    if (Ressemble(forme, Forme(staff)))
                        return new RefusNom(MotifRessemblance, TextesStaffEnJeu.Get(TextesStaffEnJeu.NomRessemble), staff);
                }
            }

            foreach (string brut in l.MotsDuChat)
            {
                string mot = Forme(brut);
                if (mot.Length < 4) { if (morceaux.Contains(mot) || forme == mot) return Insulte(brut); continue; }
                if (cherchee.Contains(mot, StringComparison.Ordinal)) return Insulte(brut);
            }

            if (nom.Length < Min || nom.Length > Max || (l.FormeDuJeu ? !FormeJeu.IsMatch(nom) : !NomLarge.IsMatch(nom)))
                return new RefusNom(MotifForme, TextesStaffEnJeu.Get(TextesStaffEnJeu.NomForme), "");

            return null;
        }

        private static readonly char[] Separateurs = { '-', ' ', '_', '.' };

        /// <summary>
        /// Le nom où chercher les mots interdits, sans ses morceaux innocents (D1b-130) : « Veronique » et
        /// « Jean-Dominique » contiennent un gros mot par hasard. Seulement un morceau entier de la liste
        /// (<c>datos/comptes/noms-innocents.txt</c>) : « Niquedominique » et « Nique-Dominique » restent refusés.
        /// </summary>
        private static string SansLesInnocents(string forme, string[] bruts, string[] morceaux, IReadOnlySet<string>? innocents)
        {
            if (innocents == null || innocents.Count == 0) return forme;
            bool[] innocent = bruts.Select(b => innocents.Contains(Forme(b.TrimEnd("0123456789".ToCharArray())))).ToArray();
            if (!innocent.Contains(true)) return forme;
            // La barre coupe : deux morceaux autour d'un innocent ne forment pas un mot.
            return string.Concat(morceaux.Select((m, i) => innocent[i] ? "|" : m));
        }

        /// <summary>
        /// Le pseudo d'un compte qu'on crée (D1b-130, INV-174) : les noms réservés, puis les règles des noms sans la
        /// forme du jeu (un pseudo peut avoir des chiffres et des espaces). Null : permis.
        /// </summary>
        public static string? RefusPseudo(string pseudo, string login, ListesNoms l,
                                          IReadOnlyList<OuvertureDuServeur.PseudoReserve> reserves)
        {
            if (OuvertureDuServeur.PseudosReserves.Refus(pseudo, login, staff: false, reserves) != null)
                return TextesStaffEnJeu.Get(TextesStaffEnJeu.NomInterdit);
            var refus = Juger(pseudo, login, 0, l with { FormeDuJeu = false });
            return refus == null || refus.Motif == MotifForme ? null : refus.Message;
        }

        /// <summary>Le même, avec les listes du serveur ; null si le réglage <c>noms.pseudo_compte</c> est coupé.</summary>
        public static string? RefusPseudo(string pseudo, string login)
        {
            if (string.IsNullOrWhiteSpace(pseudo) || !OuiNon(ReglagesStaffEnJeu.PseudoDuCompte, true)) return null;
            return RefusPseudo(pseudo, login, Actuelles(), OuvertureDuServeur.PseudosReserves.Actuels());
        }

        private static RefusNom Insulte(string mot) => new(MotifInsulte, TextesStaffEnJeu.Get(TextesStaffEnJeu.NomInsulte), mot);

        /// <summary>
        /// Un mot de la liste dans un nom : entier (le nom ou un de ses morceaux) pour les mots courts (« mj »,
        /// « gm » : sinon « Amjad » tomberait), n'importe où pour un mot de 4 lettres ou plus.
        /// </summary>
        private static bool Contient(string forme, string[] morceaux, string mot)
            => mot.Length >= 4 ? forme.Contains(mot, StringComparison.Ordinal) : forme == mot || morceaux.Contains(mot);

        /// <summary>
        /// Deux noms qui se ressemblent : la même forme simple, ou une seule lettre d'écart (ajoutée, retirée,
        /// changée) quand le nom du staff a au moins 5 lettres (sinon trop de noms courts tomberaient).
        /// </summary>
        public static bool Ressemble(string a, string b)
        {
            if (a.Length == 0 || b.Length == 0) return false;
            if (a == b) return true;
            if (b.Length < 5) return false;
            return Ecart(a, b) <= 1;
        }

        /// <summary>La forme qu'on compare : celle du filtre du chat (« M0d0 » → « modo »), sans tiret ni espace.</summary>
        public static string Forme(string texte)
        {
            // Les lettres cyrilliques et grecques d'allure latine d'abord : « Аdmin » est « admin » (D1b-130).
            string f = FiltreChat.Normaliser(Comptes.Briques.LettresRessemblantes.EnLatin(texte ?? ""));
            var sb = new StringBuilder(f.Length);
            foreach (char c in f) if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        /// <summary>Sans casse ni accents, comme les pseudos réservés.</summary>
        internal static string Cle(string nom) => OuvertureDuServeur.PseudosReserves.Cle(nom);

        /// <summary>L'écart de Levenshtein, arrêté dès qu'il dépasse 1.</summary>
        private static int Ecart(string a, string b)
        {
            if (Math.Abs(a.Length - b.Length) > 1) return 2;
            var prec = new int[b.Length + 1];
            var cour = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) prec[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                cour[0] = i;
                int min = cour[0];
                for (int j = 1; j <= b.Length; j++)
                {
                    int cout = a[i - 1] == b[j - 1] ? 0 : 1;
                    cour[j] = Math.Min(Math.Min(prec[j] + 1, cour[j - 1] + 1), prec[j - 1] + cout);
                    if (cour[j] < min) min = cour[j];
                }
                if (min > 1) return 2;
                (prec, cour) = (cour, prec);
            }
            return prec[b.Length];
        }

        // ─── Les réglages ───────────────────────────────────────────────────

        /// <summary>Les mots, un par ligne, sans doublon (forme simple) ; null si un mot ne va pas.</summary>
        public static string? NormaliserMots(string brute)
        {
            var vus = new HashSet<string>(StringComparer.Ordinal);
            var lignes = new List<string>();
            foreach (string morceau in (brute ?? "").Split(new[] { '\n', '\r', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string m = morceau.Trim();
                if (m.Length == 0) continue;
                if (!Mot.IsMatch(m) || Forme(m).Length < 2) return null;
                if (vus.Add(Forme(m))) lignes.Add(m);
            }
            return string.Join("\n", lignes);
        }

        /// <summary>Les passe-droits « Nom:login », un par ligne ; null si une ligne ne va pas.</summary>
        public static string? NormaliserPasseDroits(string brute)
        {
            var vus = new HashSet<string>(StringComparer.Ordinal);
            var lignes = new List<string>();
            foreach (string morceau in (brute ?? "").Split(new[] { '\n', '\r', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string e = morceau.Trim();
                if (e.Length == 0) continue;
                int deux = e.IndexOf(':');
                if (deux <= 0) return null;
                string nom = e[..deux].Trim(), login = e[(deux + 1)..].Trim();
                if (!NomLarge.IsMatch(nom) || !Login.IsMatch(login)) return null;
                if (vus.Add(Cle(nom) + ":" + login.ToLowerInvariant())) lignes.Add($"{nom}:{login}");
            }
            return string.Join("\n", lignes);
        }

        public static List<string> LireMots(string? texte)
            => (texte ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        public static List<PasseDroitNom> LirePasseDroits(string? texte)
            => (texte ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => l.IndexOf(':') is var i and > 0 ? new PasseDroitNom(l[..i], l[(i + 1)..]) : null)
                .Where(p => p != null).Select(p => p!).ToList();

        // ─── Le vrai serveur ────────────────────────────────────────────────

        /// <summary>Les mots innocents du fichier, lus une fois. Fichier absent : aucun, donc la règle la plus sévère.</summary>
        private static readonly Lazy<IReadOnlySet<string>> Innocents = new(
            () => LireInnocents(Astresang.Launcher.Paths.Resolve(System.IO.Path.Combine("comptes", "noms-innocents.txt"))));

        internal static IReadOnlySet<string> LireInnocents(string chemin)
        {
            var mots = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (string ligne in System.IO.File.ReadAllLines(chemin))
                {
                    string forme = ligne.TrimStart().StartsWith('#') ? "" : Forme(ligne);
                    if (forme.Length > 0) mots.Add(forme);
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
            {
                Console.WriteLine($"[Noms] Liste des mots innocents illisible : {ex.Message}");
            }
            return mots;
        }

        private static string Valeur(string cle, string defaut)
        {
            try { return ReglagesServeur.Valeur(cle); } catch (Exception) { return defaut; }
        }

        private static bool OuiNon(string cle, bool defaut)
        {
            try { return ReglagesServeur.Booleen(cle); } catch (Exception) { return defaut; }
        }

        /// <summary>Les listes du serveur, lues maintenant (réglages, membres du staff et leurs personnages).</summary>
        public static ListesNoms Actuelles()
        {
            var interdits = LireMots(Valeur(ReglagesStaffEnJeu.Interdits, ReglagesStaffEnJeu.InterditsDeDepart));
            var passe = LirePasseDroits(Valeur(ReglagesStaffEnJeu.PasseDroits, ""));
            var chat = OuiNon(ReglagesStaffEnJeu.FiltreChat, true)
                ? ReglagesChat.Liste(Valeur(ReglagesChat.FiltreMots, ""))
                : new List<string>();
            var staff = OuiNon(ReglagesStaffEnJeu.RessemblanceStaff, true) ? NomsDuStaff() : new List<(string, long)>();
            return new ListesNoms(interdits, passe, chat, staff, OuiNon(ReglagesStaffEnJeu.FormeDuJeu, true), Innocents.Value);
        }

        /// <summary>Le pseudo de chaque membre du staff et le nom de ses personnages (hors Bêta-testeurs).</summary>
        public static List<(string Nom, long Compte)> NomsDuStaff()
        {
            var noms = new List<(string, long)>();
            try
            {
                if (Droits.Autorisations.Magasin is not { } magasin) return noms;
                foreach (var m in magasin.Equipe())
                {
                    if (!Ajouts.Mondes.Mondes.EstStaff(m.Compte)) continue;
                    if (!string.IsNullOrWhiteSpace(m.Pseudo)) noms.Add((m.Pseudo, m.Compte));
                    foreach (var p in DatabaseManager.GetCharactersByAccountId(m.Compte))
                        if (!string.IsNullOrWhiteSpace(p.Name)) noms.Add((p.Name, m.Compte));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Noms] Noms du staff illisibles : {ex.Message}");
            }
            return noms;
        }

        /// <summary>
        /// Les personnages déjà créés que les règles refuseraient aujourd'hui, 500 au plus. La forme du nom n'est pas
        /// rejugée : elle ne trompe personne une fois le nom créé.
        /// </summary>
        public static List<(long Personnage, long Compte, string Nom, RefusNom Refus)> Existants()
        {
            var listes = Actuelles() with { FormeDuJeu = false };
            var comptes = Comptes.ServiceComptes.Actuel?.Magasin;
            var logins = new Dictionary<long, string>();
            var sortie = new List<(long, long, string, RefusNom)>();
            using var c = new Microsoft.Data.Sqlite.SqliteConnection(Astresang.Launcher.Paths.WorldConnectionString);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Id, IFNULL(AccountId, 0), IFNULL(Name, '') FROM Characters;";
            using var l = q.ExecuteReader();
            while (l.Read() && sortie.Count < 500)
            {
                long compte = l.GetInt64(1);
                if (!logins.TryGetValue(compte, out var login)) logins[compte] = login = comptes?.ParId(compte)?.Login ?? "";
                string nom = l.GetString(2);
                if (Juger(nom, login, compte, listes) is { } refus && refus.Motif != MotifForme) sortie.Add((l.GetInt64(0), compte, nom, refus));
            }
            return sortie;
        }

        /// <summary>Le verdict pour un compte du vrai serveur (login lu dans la base), ou null.</summary>
        public static RefusNom? Juger(string nom, long compte)
        {
            string login = "";
            try { login = Comptes.ServiceComptes.Actuel?.Magasin.ParId(compte)?.Login ?? ""; } catch (Exception) { }
            return Juger(nom, login, compte, Actuelles());
        }
    }
}
