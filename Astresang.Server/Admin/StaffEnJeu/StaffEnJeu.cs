using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.StaffDuJeu
{
    /// <summary>Ce que le staff a choisi pour lui en jeu : invisible, messages privés bloqués.</summary>
    public sealed record EtatStaff(bool Invisible, bool MpBloques);

    /// <summary>
    /// Le staff en jeu (étape DP-20) [V.10, S7.14, F2] :
    /// <list type="bullet">
    /// <item><b>Invisible</b> (droit « Se rendre invisible ») : les joueurs ne le voient plus sur la carte (liste des
    /// acteurs par l'accroche « qui voit qui » du socle, et les annonces d'arrivée, de départ et de marche filtrées dans
    /// <see cref="SessionRegistry.BroadcastToMapAsync"/>) ; lui voit tout, les autres membres du staff le voient.</item>
    /// <item><b>Messages privés bloqués</b> (droit « Bloquer ses messages privés ») : ils n'arrivent plus, sauf de qui il
    /// vient d'écrire lui-même (30 min) ; un joueur qui ne le voit pas lit « pas connecté ».</item>
    /// <item><b>La marque</b> (« [MJ] ») : posée par le serveur devant le nom de tout membre du staff qui parle, invisible
    /// ou non ; elle reste quand il parle (V.10).</item>
    /// </list>
    /// L'état est gardé par compte dans <c>auth.db</c> : un MJ invisible qui se reconnecte arrive invisible.
    /// </summary>
    public static class StaffEnJeu
    {
        public const string DroitInvisible = "staff.invisible";
        public const string DroitBloquerMp = "staff.bloquer_mp";

        /// <summary>Le temps pendant lequel un joueur à qui le MJ a écrit peut lui répondre malgré le blocage.</summary>
        public static readonly TimeSpan Reponse = TimeSpan.FromMinutes(30);

        private static readonly ConcurrentDictionary<long, EtatStaff> Etats = new();
        private static readonly ConcurrentDictionary<long, (bool Staff, DateTime Quand)> CacheStaff = new();
        private static readonly ConcurrentDictionary<(long Mj, long Personnage), DateTime> EcritA = new();
        private static readonly TimeSpan DureeCache = TimeSpan.FromSeconds(30);

        /// <summary>Pour les tests : qui est du staff, sans base.</summary>
        internal static Func<long, bool>? StaffEssai;

        /// <summary>Pour les tests : la marque, sans réglages.</summary>
        internal static string? MarqueEssai;

        private static string? _conexion;

        // ─── Qui est du staff ───────────────────────────────────────────────

        /// <summary>Un compte du staff (rôle de staff ou fondateur), relu toutes les 30 s.</summary>
        public static bool EstStaff(long compte)
        {
            if (compte <= 0) return false;
            if (StaffEssai is { } essai) return essai(compte);
            if (CacheStaff.TryGetValue(compte, out var c) && DateTime.UtcNow - c.Quand < DureeCache) return c.Staff;
            bool staff = false;
            try { staff = Ajouts.Mondes.Mondes.EstStaff(compte); } catch (Exception) { }
            CacheStaff[compte] = (staff, DateTime.UtcNow);
            return staff;
        }

        // ─── L'état de chaque membre ────────────────────────────────────────

        public static EtatStaff Etat(long compte) => Etats.TryGetValue(compte, out var e) ? e : new EtatStaff(false, false);

        /// <summary>Invisible pour de vrai : il l'a choisi et il est toujours du staff (un rôle retiré le rend visible).</summary>
        public static bool EstInvisible(long compte) => compte > 0 && Etat(compte).Invisible && EstStaff(compte);

        public static bool MpBloques(long compte) => compte > 0 && Etat(compte).MpBloques && EstStaff(compte);

        /// <summary>
        /// Hors de la carte (étape DP-41) : un membre du staff invisible n'apparaît pas en ligne dans la liste d'amis, la
        /// guilde, l'annuaire des artisans, ni pour une invitation par le nom (groupe, guilde). Le même pour tous les joueurs :
        /// ces listes ne savent pas qui les regarde.
        /// </summary>
        public static bool CacheHorsCarte(long compte) => EstInvisible(compte);

        public static void Poser(long compte, EtatStaff etat)
        {
            if (etat.Invisible || etat.MpBloques) Etats[compte] = etat;
            else Etats.TryRemove(compte, out _);
            Ecrire(compte, etat);
        }

        /// <summary>Si ce personnage (qui regarde) voit cette session sur sa carte.</summary>
        public static bool Voit(long observateur, GameSession acteur)
        {
            if (!EstInvisible(acteur.AccountId)) return true;
            var lui = SessionRegistry.FindByCharacter(observateur);
            return lui != null && EstStaff(lui.AccountId);
        }

        // ─── La marque ──────────────────────────────────────────────────────

        /// <summary>La marque du serveur (« [MJ] »), ou vide si elle est éteinte.</summary>
        public static string Marque()
        {
            if (MarqueEssai != null) return MarqueEssai;
            try
            {
                return ReglagesServeur.Booleen(ReglagesStaffEnJeu.MarqueActive) ? ReglagesServeur.Valeur(ReglagesStaffEnJeu.Marque).Trim() : "";
            }
            catch (Exception) { return "[MJ]"; }
        }

        /// <summary>Pour les tests : la couleur de la marque, sans réglages.</summary>
        internal static string? CouleurEssai;

        /// <summary>Le sujet du canal serveur → mod qui donne la marque et sa couleur au mod (patch MarqueStaff).</summary>
        public const string SujetMod = "marque-staff";

        /// <summary>
        /// La couleur de la marque (« #E8A33D »), ou vide : sans couleur (étape DP-41). Le serveur n'écrit jamais de couleur
        /// dans le nom (elle casserait le lien que le jeu met autour, essai du 08/11/2026) : c'est le mod du jeu
        /// (<c>AstresangFix\Astresang\MarqueStaff</c>) qui la pose à l'affichage.
        /// </summary>
        public static string Couleur()
        {
            if (CouleurEssai != null) return CouleurEssai;
            try { return ReglagesStaffEnJeu.CouleurValide(ReglagesServeur.Valeur(ReglagesStaffEnJeu.MarqueCouleur)) ?? ""; }
            catch (Exception) { return ""; }
        }

        /// <summary>Ce que le mod lit au canal (<see cref="SujetMod"/>) : la marque telle qu'elle s'affiche et sa couleur.</summary>
        public static object PourLeMod() => new { marque = Marque(), couleur = Couleur() };

        /// <summary>Le nom montré quand ce compte parle : « [MJ] Nom » pour le staff, le nom tel quel sinon.</summary>
        public static string NomQuiParle(long compte, string nom)
        {
            nom ??= "";
            if (!EstStaff(compte)) return nom;
            string marque = Marque();
            return marque.Length == 0 ? nom : $"{marque} {nom}";
        }

        /// <summary>Une marque devant un nom (« [MJ] », même colorée) : ce qu'il faut retirer pour retrouver le personnage.</summary>
        private static readonly Regex MarqueDevant = new(@"^\s*(<[^>]{1,40}>)*\[[^\]]{1,20}\](<[^>]{1,40}>)*\s*", RegexOptions.CultureInvariant);

        /// <summary>« [MJ] Nom » → « Nom » (un joueur qui répond à un MP du staff écrit au nom affiché).</summary>
        public static string SansMarque(string nom) => MarqueDevant.Replace(nom ?? "", "");

        // ─── Les messages privés ────────────────────────────────────────────

        /// <summary>Le MJ vient d'écrire à ce personnage : celui-ci peut lui répondre pendant 30 min.</summary>
        public static void NoterEcrit(long compteMj, long personnage)
        {
            if (compteMj > 0 && personnage > 0 && EstStaff(compteMj)) EcritA[(compteMj, personnage)] = DateTime.UtcNow;
        }

        /// <summary>Si un message privé de ce personnage à ce compte du staff est refusé.</summary>
        public static bool MpRefuse(long compteDestinataire, long personnageQuiEcrit)
        {
            if (!MpBloques(compteDestinataire)) return false;
            return !(EcritA.TryGetValue((compteDestinataire, personnageQuiEcrit), out var quand) && DateTime.UtcNow - quand < Reponse);
        }

        /// <summary>
        /// Après un changement d'invisibilité (étape DP-41) : ses amis connectés reçoivent leur liste à jour (il y paraît hors
        /// ligne quand il est invisible, comme un statut masqué). Rend le nombre d'amis prévenus ; une base illisible : 0.
        /// </summary>
        public static async Task<int> PrevenirAmisAsync(long compte)
        {
            if (compte <= 0) return 0;
            int n = 0;
            try
            {
                foreach (var ami in Ajouts.Social.ServiceSocial.Amis(compte))
                {
                    if (Ajouts.Social.ServiceSocial.SessionDuCompte(ami.Compte) is not { } lui) continue;
                    await Ajouts.Social.ServiceSocial.EnvoyerAmisAsync(lui.SendAsync, ami.Compte);
                    n++;
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Staff] Amis du compte {compte} non prévenus : {ex.Message}"); }
            return n;
        }

        // ─── Devenir invisible ou visible ───────────────────────────────────

        /// <summary>
        /// Après un changement d'invisibilité : ceux de la carte qui ne le voient plus reçoivent son départ, ceux qui
        /// le voient de nouveau son arrivée. Rien en combat (il n'est pas sur la carte du jeu de rôle).
        /// </summary>
        public static async Task<int> AnnoncerAsync(GameSession lui)
        {
            if (lui == null || !lui.IsInWorld || lui.CharacterId <= 0 || lui.State.IsInFight) return 0;
            byte[] depart = ConnectionProtocol.BuildActorLeft(lui.CharacterId);
            byte[]? arrivee = null;
            var ficha = DatabaseManager.GetCharacterById(lui.CharacterId);
            if (ficha != null)
                arrivee = ConnectionProtocol.Push(Op.Jsn, ConnectionProtocol.BuildActorRefreshed(ficha, lui.State.CellId, lui.State.Orientation, lui.AccountId));

            int n = 0;
            foreach (var autre in SessionRegistry.OnMap(lui.MapId).Where(s => s.Id != lui.Id && s.CharacterId > 0 && !s.State.IsInFight).ToList())
            {
                bool voit = Accroches.Voit(autre.CharacterId, lui);
                byte[]? paquet = voit ? arrivee : depart;
                if (paquet == null) continue;
                try { await autre.SendAsync(paquet); n++; }
                catch (Exception ex) { Program.LogDebug($"[Staff] Envoi à {autre.Id} : {ex.Message}"); }
                // Essayé en jeu le 08/11/2026 : le départ (jsd) seul laisse le personnage à l'écran du joueur, comme
                // pour un PNJ (D1b-18) ; la carte rechargée à sa case, si (la liste des acteurs est filtrée).
                if (!voit && RechargerCarte != null) await RechargerCarte(autre);
            }
            return n;
        }

        /// <summary>
        /// Recharge la carte d'un joueur à sa case, dans sa session (comme les commandes sur place du staff) ; sans
        /// attendre la fin. Null dans les tests.
        /// </summary>
        internal static Func<GameSession, Task>? RechargerCarte = s =>
        {
            long perso = s.CharacterId, carte = s.MapId;
            int cellule = s.State.CellId;
            _ = Task.Run(async () =>
            {
                try { await FichesPersonnages.EnJeu.Faire(perso, new FichesPersonnages.OrdrePersonnage("deplacer") { Carte = carte, Cellule = cellule }); }
                catch (Exception ex) { Console.WriteLine($"[Staff] Carte {carte} pas rechargée pour {perso} : {ex.Message}"); }
            });
            return Task.CompletedTask;
        };

        // ─── La base ────────────────────────────────────────────────────────

        /// <summary>Ouvre la table <c>StaffEnJeu</c> d'<c>auth.db</c> et relit les états gardés.</summary>
        public static void Ouvrir(string conexion)
        {
            _conexion = conexion;
            using var c = new SqliteConnection(conexion);
            c.Open();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "CREATE TABLE IF NOT EXISTS StaffEnJeu (Compte INTEGER PRIMARY KEY, Invisible INTEGER NOT NULL DEFAULT 0, " +
                                  "MpBloques INTEGER NOT NULL DEFAULT 0, Depuis TEXT NOT NULL DEFAULT '')";
                cmd.ExecuteNonQuery();
            }
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT Compte, Invisible, MpBloques FROM StaffEnJeu WHERE Invisible = 1 OR MpBloques = 1";
                using var r = cmd.ExecuteReader();
                while (r.Read()) Etats[r.GetInt64(0)] = new EtatStaff(r.GetInt64(1) == 1, r.GetInt64(2) == 1);
            }
        }

        private static void Ecrire(long compte, EtatStaff etat)
        {
            if (_conexion == null) return;
            try
            {
                using var c = new SqliteConnection(_conexion);
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "INSERT INTO StaffEnJeu (Compte, Invisible, MpBloques, Depuis) VALUES ($c, $i, $m, $d) " +
                                  "ON CONFLICT(Compte) DO UPDATE SET Invisible = $i, MpBloques = $m, Depuis = $d";
                cmd.Parameters.AddWithValue("$c", compte);
                cmd.Parameters.AddWithValue("$i", etat.Invisible ? 1 : 0);
                cmd.Parameters.AddWithValue("$m", etat.MpBloques ? 1 : 0);
                cmd.Parameters.AddWithValue("$d", DateTime.UtcNow.ToString("O"));
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Staff] État du compte {compte} non gardé : {ex.Message}");
            }
        }

        /// <summary>Pour les tests : tout oublier.</summary>
        internal static void Vider()
        {
            Etats.Clear();
            CacheStaff.Clear();
            EcritA.Clear();
            _conexion = null;
        }
    }
}
