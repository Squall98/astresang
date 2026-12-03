using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.Tutoriel
{
    /// <summary>
    /// Étape D1b-217 (DV.170, revient sur S4.7) : le tutoriel au choix, comme l'officiel 3.6.
    /// </summary>
    /// <remarks>
    /// <para><b>Ce que fait l'officiel</b> (lu dans le client 3.6.10.11) : un personnage neuf naît dans le
    /// « Tutoriel guidé » (sous-zone 536, cartes 241437185 à 241441797 ; la Voix mystérieuse puis Ganymède,
    /// Maître Curro, Maître Darm), et le panneau du tutoriel porte un bouton « Quitter le tutoriel »
    /// (TutorialUI.btn_leaveTutorial) qui demande confirmation : texte 1090340, « Vous êtes sur le point de
    /// passer la phase d'apprentissage […] Vous obtiendrez immédiatement la panoplie de l'intrépide ». Le
    /// choix est donc : rester dans le tutoriel, ou le quitter pour Incarnam avec le kit.</para>
    /// <para><b>Ici</b> : réglage <c>tutoriel.mode</c>. « choix » (défaut) : naissance au début du tutoriel,
    /// la question posée à la première entrée (dialogue Oui / Non du serveur, textes dans
    /// <c>datos/textes_tutoriel.json</c>), et la sortie possible à tout moment (bouton du jeu, <c>.tutoriel
    /// passer</c>). « jamais » : Incarnam directement, comme avant (S4.7). « toujours » : le tutoriel sans
    /// question (on peut toujours le quitter).</para>
    /// <para><b>Le kit</b> (<c>depart.kit</c>) est donné une seule fois : à la création si le personnage va
    /// directement à Incarnam, à la sortie du tutoriel sinon (fini ou quitté). La table
    /// <c>TutorielPersonnage</c> le retient ; un personnage sans ligne (créé avant) a déjà eu le sien.</para>
    /// Journal : « [Tutoriel] … ».
    /// </remarks>
    public static class Tutoriel
    {
        public const string CleMode = "tutoriel.mode";
        public const string CleCarte = "tutoriel.carte";
        public const string CleCase = "tutoriel.case";
        public const string CleQuetes = "tutoriel.quetes";
        public const string CleCartes = "tutoriel.cartes";
        public const string CleTemple = "tutoriel.carte_temple";
        public const string CleCaseTemple = "tutoriel.case_temple";

        /// <summary>Le début du tutoriel : la statue du dieu de la classe et la Voix mystérieuse (PNJ 8002).</summary>
        public const long CarteDebut = 241437185L;
        /// <summary>
        /// La case d'arrivée, au milieu de la dalle. Essai en jeu du 26/11/2026 : né sur la case 466 (posé
        /// en 470, au bord), le jeu ne lance pas la Voix mystérieuse, cache tout et refuse de marcher ; sur la
        /// case 329, la Voix parle seule, le bouton « Quitter le tutoriel » et la flèche « Se déplacer » viennent.
        /// </summary>
        public const int CaseDebut = 329;
        /// <summary>Le Temple Céleste, où Ganymède conclut (PNJ 7581, case 206 dans la capture).</summary>
        public const long CarteTemple = 241443329L;
        public const int CaseTemple = 248;
        /// <summary>La carte de Maître Darm (PNJ 2896), dernière salle de la sous-zone 536.</summary>
        public const long CarteDarm = 241441793L;

        public const int Ganymede = 7581;
        public const int MaitreDarm = 2896;

        /// <summary>« Premiers pas » et « Bien commencer » (le tutoriel guidé) : sans donneur, données à l'arrivée.</summary>
        public const string QuetesDeDepart = "2545,2502";
        /// <summary>« Bien commencer » et son étape « Gagner un combat avec un allié » (avant « Conclure l'apprentissage »).</summary>
        public const int QueteGuidee = 2502;
        public const int EtapeAllie = 3191;
        public const int EtapeConclure = 3192;

        /// <summary>Les cartes du tutoriel : la sous-zone 536 et le Temple Céleste (446).</summary>
        public const string CartesDuTutoriel =
            "241437185,241438721,241438725,241439745,241439749,241440769,241440773,241441793,241441797,241443329,241444353,241445377";

        public enum Mode { Choix, Jamais, Toujours }

        public static Mode ModeActuel
        {
            get
            {
                string v;
                try { v = ReglagesServeur.Valeur(CleMode); } catch (Exception) { v = "choix"; }
                return LireMode(v);
            }
        }

        public static Mode LireMode(string? v) => (v ?? "").Trim().ToLowerInvariant() switch
        {
            "jamais" => Mode.Jamais,
            "toujours" => Mode.Toujours,
            _ => Mode.Choix,
        };

        public static long CarteDuTutoriel => Lire(CleCarte, CarteDebut);
        public static int CaseDuTutoriel => (int)Lire(CleCase, CaseDebut);
        public static long Temple => Lire(CleTemple, CarteTemple);
        public static int CaseDuTemple => (int)Lire(CleCaseTemple, CaseTemple);

        public static IReadOnlyList<int> QuetesAuDepart => Nombres(Texte(CleQuetes, QuetesDeDepart)).Select(n => (int)n).ToList();
        public static IReadOnlySet<long> Cartes => Nombres(Texte(CleCartes, CartesDuTutoriel)).ToHashSet();

        public static bool EstDansLeTutoriel(long carte) => Cartes.Contains(carte);

        /// <summary>Le magasin de l'état (la base du monde ; les tests en mettent un en mémoire).</summary>
        public static IMagasinTutoriel Magasin
        {
            get => _magasin;
            set => _magasin = value ?? new MagasinTutoriel();
        }
        private static IMagasinTutoriel _magasin = new MagasinTutoriel();

        // ── La création ─────────────────────────────────────────────────────────────────────────

        /// <summary>Où naît un personnage neuf, et s'il reçoit le kit tout de suite.</summary>
        public sealed record Depart(bool EnTutoriel, long Carte, int Case, bool KitTout);

        /// <summary>
        /// Le départ d'un personnage neuf. <paramref name="incarnam"/> : la carte de <c>depart.carte</c> (déjà
        /// vérifiée) ; <paramref name="existe"/> : si une carte est dans les données du monde (sinon Incarnam).
        /// </summary>
        public static Depart DepartPour(Mode mode, long incarnam, long carteTutoriel, int caseTutoriel, Func<long, bool> existe)
        {
            if (mode == Mode.Jamais || !existe(carteTutoriel))
                return new Depart(false, incarnam, -1, true);
            return new Depart(true, carteTutoriel, caseTutoriel, false);
        }

        public static Depart DepartActuel(long incarnam)
            => DepartPour(ModeActuel, incarnam, CarteDuTutoriel, CaseDuTutoriel, c => MapManager.GetMapInfo(c) != null);

        /// <summary>Après la création : retient l'état (le kit est-il déjà donné ?).</summary>
        public static void Cree(long personnage, Depart depart)
        {
            if (personnage <= 0) return;
            Magasin.Ecrire(personnage, depart.EnTutoriel ? EtatTutoriel.EnCours : EtatTutoriel.Direct, depart.KitTout,
                           questionPosee: !depart.EnTutoriel || ModeActuel == Mode.Toujours);
            if (depart.EnTutoriel && depart.Case >= 0) Magasin.PoserCase(personnage, depart.Carte, depart.Case);
            Console.WriteLine($"[Tutoriel] Personnage {personnage} : " +
                              (depart.EnTutoriel ? $"naît dans le tutoriel (carte {depart.Carte}), le kit viendra à la sortie."
                                                 : $"va directement à Incarnam (carte {depart.Carte}), avec son kit."));
        }

        // ── La sortie ───────────────────────────────────────────────────────────────────────────

        /// <summary>Le kit (s'il n'est pas déjà donné), et la ligne marquée. Rend les objets à donner.</summary>
        public static IReadOnlyList<int> KitADonner(long personnage, IReadOnlyList<int> kit)
        {
            var ligne = Magasin.Lire(personnage);
            if (ligne == null || ligne.KitDonne) return Array.Empty<int>();
            return kit;
        }

        /// <summary>
        /// Sort du tutoriel vers Incarnam : téléporte, donne le kit une fois, marque l'état. Rend la phrase
        /// pour le joueur (vide si rien à dire).
        /// </summary>
        public static async Task<string> SortirAsync(GameSession s, EtatTutoriel etat, string pourquoi)
        {
            if (s?.Stream == null || s.CharacterId <= 0) return "";
            var ligne = Magasin.Lire(s.CharacterId);
            if (ligne == null || ligne.Etat != EtatTutoriel.EnCours)
                return Textes(s, "pas_dans_le_tutoriel");
            if (s.State.IsInFight || s.State.FightId != 0) return Textes(s, "en_combat");

            long incarnam = CharacterCreationHandler.CarteIncarnamDuDepart();
            int arrivee;
            using (SessionContext.Push(s))
            {
                arrivee = await TeleportHandler.ToMapAsync(s.Stream, incarnam);
                if (arrivee < 0) return Textes(s, "echec");

                var kit = KitADonner(s.CharacterId, CharacterCreationHandler.StarterItems.Select(k => k.Gid).ToList());
                int donnes = 0;
                foreach (int gid in kit)
                    if (await Equipment.GiveAsync(s.Stream, gid, 1)) donnes++;
                Magasin.Ecrire(s.CharacterId, etat, true, questionPosee: true, choixFait: true);
                Console.WriteLine($"[Tutoriel] {s.State.CharacterName} sort du tutoriel ({pourquoi}) : Incarnam carte {incarnam}, " +
                                  $"{donnes} objet(s) du kit donnés{(kit.Count == 0 ? " (déjà reçu)" : "")}.");
                ActivityJournal.Current.Write("tutoriel.sortie", s.AccountId,
                    details: new { personnage = s.CharacterId, etat = etat.ToString(), pourquoi, kit = donnes });

                // Les quêtes du tutoriel encore ouvertes ne mènent plus nulle part hors du tutoriel : effacées
                // du journal (une quête finie reste). Vu au 26/11 : 2545 et 2502 restaient ouvertes.
                var log = Quests.Log;
                if (log != null)
                {
                    var effacer = QuetesAEffacer(log.Runs.Select(r => (r.Key, r.Value.Finished)), QuetesAuDepart);
                    foreach (int q in effacer) CommandesQuetes.Effacer(s.CharacterId, q);
                    if (effacer.Count > 0)
                    {
                        log.Oublier(effacer);
                        await Quests.SendJournalAsync(s.Stream);
                        Console.WriteLine($"[Tutoriel] Quêtes du tutoriel effacées du journal : {string.Join(", ", effacer)}.");
                    }
                }
            }
            // La phrase partait pendant le chargement d'Incarnam et le jeu la perdait (vu au 26/11) : elle attend
            // que la nouvelle carte soit affichée (accroche CarteAffichee).
            EtatModules.De<APhrase>(s).Texte = Textes(s, etat == EtatTutoriel.Fini ? "fini" : "quitte");
            return "";
        }

        /// <summary>Les quêtes du tutoriel encore ouvertes (pas finies) dans ce journal, à effacer à la sortie.</summary>
        public static IReadOnlyList<int> QuetesAEffacer(IEnumerable<(int Quete, bool Finie)> journal, IReadOnlyList<int> quetes)
        {
            var ouvertes = journal.Where(j => !j.Finie).Select(j => j.Quete).ToHashSet();
            return quetes.Where(ouvertes.Contains).Distinct().ToList();
        }

        /// <summary>Rend la phrase en attente (une seule fois) et la retire.</summary>
        internal static string? PrendrePhrase(GameSession s)
        {
            var p = EtatModules.SiPresent<APhrase>(s);
            return p == null ? null : Interlocked.Exchange(ref p.Texte, null);
        }

        /// <summary>Après Maître Darm : vers Ganymède, au Temple Céleste.</summary>
        public static async Task<bool> VersLeTempleAsync(GameSession s)
        {
            if (s?.Stream == null) return false;
            using (SessionContext.Push(s))
            {
                int arrivee = await TeleportHandler.ToMapAsync(s.Stream, Temple, CaseDuTemple);
                if (arrivee < 0) return false;
            }
            Console.WriteLine($"[Tutoriel] {s.State.CharacterName} a fini avec Maître Darm : vers Ganymède au Temple Céleste.");
            return true;
        }

        /// <summary>
        /// Maître Darm laisse passer au Temple quand « Bien commencer » est à sa dernière étape (ou finie,
        /// ou pas commencée : rien ne doit bloquer le joueur au bout du tutoriel).
        /// </summary>
        public static bool DarmLaissePasser(bool active, bool finie, int etape, IReadOnlyList<int> etapes)
        {
            if (finie || !active) return true;
            int ici = etapes.ToList().IndexOf(etape), allie = etapes.ToList().IndexOf(EtapeAllie);
            return ici < 0 || allie < 0 || ici >= allie;
        }

        // ── Les accroches ───────────────────────────────────────────────────────────────────────

        private sealed class AEntrer { public int Oui; }
        internal sealed class APhrase { public string? Texte; }
        private static int _branche;

        internal static void Brancher()
        {
            if (Interlocked.Exchange(ref _branche, 1) == 1) return;
            Accroches.EntreeDansLeMonde += s => Interlocked.Exchange(ref EtatModules.De<AEntrer>(s).Oui, 1);
            Accroches.CarteAffichee += CarteAfficheeAsync;
            Accroches.PnjParle += PnjParleAsync;
        }

        private static async Task CarteAfficheeAsync(GameSession s, long carte)
        {
            if (s == null || s.CharacterId <= 0 || !s.TieneCliente) return;
            string? phrase = PrendrePhrase(s);
            if (!string.IsNullOrEmpty(phrase)) await DireAsync(s, phrase);
            var ligne = Magasin.Lire(s.CharacterId);
            if (ligne == null || ligne.Etat != EtatTutoriel.EnCours) return;
            if (!EstDansLeTutoriel(carte)) return;

            // Les quêtes sans donneur du tutoriel, données à l'arrivée (comme la capture officielle : 2545 et 2502).
            using (SessionContext.Push(s))
            {
                var log = Quests.Log;
                if (log != null && s.Stream != null)
                    foreach (int q in QuetesAuDepart)
                        if (log.Run(q) == null) await Quests.StartAsync(s.Stream, q);
            }

            // La salle de Ganymède : la question « tutoriel ou Incarnam » s'ouvre seule (une fois répondue, plus jamais).
            if (carte == ChoixTutoriel.Salle && !ligne.ChoixFait && ModeActuel == Mode.Choix && !s.State.IsInFight)
                await ChoixTutoriel.OuvrirALArriveeAsync(s, carte);

            var entree = EtatModules.SiPresent<AEntrer>(s);
            bool premiere = entree != null && Interlocked.Exchange(ref entree.Oui, 0) == 1;
            if (!premiere || s.State.IsInFight) return;

            if (!ligne.QuestionPosee && ModeActuel == Mode.Choix)
            {
                Magasin.Ecrire(s.CharacterId, ligne.Etat, ligne.KitDonne, questionPosee: true);
                await ChoixTutoriel.ProposerAsync(s);
            }
            else
            {
                await DireAsync(s, Textes(s, "rappel"));
            }
        }

        private static async Task PnjParleAsync(GameSession s, int pnj, long carte)
        {
            if (s == null || s.CharacterId <= 0) return;
            if (pnj != MaitreDarm && pnj != Ganymede) return;
            var ligne = Magasin.Lire(s.CharacterId);
            if (ligne == null || ligne.Etat != EtatTutoriel.EnCours) return;

            if (pnj == MaitreDarm && carte == CarteDarm)
            {
                var run = Quests.Log?.Run(QueteGuidee);
                IReadOnlyList<int> etapes = Quests.Book?.Of(QueteGuidee)?.Steps.Select(e => e.Id).ToList() ?? new List<int>();
                if (!DarmLaissePasser(run != null && !run.Finished, run?.Finished ?? false, run?.StepId ?? 0, etapes)) return;
                await DireAsync(s, Textes(s, "vers_le_temple"));
                await VersLeTempleAsync(s);
            }
            else if (pnj == Ganymede && carte == Temple)
            {
                string texte = await SortirAsync(s, EtatTutoriel.Fini, "Ganymède au Temple Céleste");
                if (texte.Length > 0) await DireAsync(s, texte);
            }
        }

        // ── Petits outils ───────────────────────────────────────────────────────────────────────

        internal static string Textes(GameSession s, string cle, params object[] args)
            => TextesTutoriel.Get(s?.State.Language, cle, args);

        internal static Task DireAsync(GameSession s, string texte)
            => string.IsNullOrEmpty(texte) ? Task.CompletedTask
               : s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));

        private static long Lire(string cle, long repli)
        {
            try { return ReglagesServeur.Entier(cle); } catch (Exception) { return repli; }
        }

        private static string Texte(string cle, string repli)
        {
            try { return ReglagesServeur.Valeur(cle); } catch (Exception) { return repli; }
        }

        internal static IEnumerable<long> Nombres(string texte)
        {
            foreach (string t in (texte ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (long.TryParse(t, out long n) && n > 0) yield return n;
        }
    }

    /// <summary>Où en est un personnage avec le tutoriel.</summary>
    public enum EtatTutoriel { Direct, EnCours, Fini, Quitte }

    public sealed record LigneTutoriel(long Personnage, EtatTutoriel Etat, bool KitDonne, bool QuestionPosee, bool ChoixFait = false);

    public interface IMagasinTutoriel
    {
        LigneTutoriel? Lire(long personnage);
        void Ecrire(long personnage, EtatTutoriel etat, bool kitDonne, bool questionPosee, bool choixFait = false);
        void PoserCase(long personnage, long carte, int cellule);
    }

    /// <summary>La table <c>TutorielPersonnage</c> de la base du monde.</summary>
    internal sealed class MagasinTutoriel : IMagasinTutoriel
    {
        private static int _creee;

        private static Microsoft.Data.Sqlite.SqliteConnection Ouvrir()
        {
            var c = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            if (Volatile.Read(ref _creee) == 0)
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = @"CREATE TABLE IF NOT EXISTS TutorielPersonnage (
                    CharacterId INTEGER PRIMARY KEY,
                    Etat        TEXT    NOT NULL,
                    KitDonne    INTEGER NOT NULL DEFAULT 0,
                    Question    INTEGER NOT NULL DEFAULT 0,
                    Choix       INTEGER NOT NULL DEFAULT 0,
                    Quand       TEXT)";
                cmd.ExecuteNonQuery();
                Volatile.Write(ref _creee, 1);
            }
            return c;
        }

        public LigneTutoriel? Lire(long personnage)
        {
            try
            {
                using var c = Ouvrir();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT Etat, KitDonne, Question, Choix FROM TutorielPersonnage WHERE CharacterId=$p";
                cmd.Parameters.AddWithValue("$p", personnage);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) return null;
                return new LigneTutoriel(personnage, Enum.TryParse<EtatTutoriel>(r.GetString(0), out var e) ? e : EtatTutoriel.Direct,
                                         r.GetInt64(1) != 0, r.GetInt64(2) != 0, r.GetInt64(3) != 0);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Tutoriel] Lecture de l'état de {personnage} impossible : {ex.Message}");
                return null;
            }
        }

        public void Ecrire(long personnage, EtatTutoriel etat, bool kitDonne, bool questionPosee, bool choixFait = false)
        {
            try
            {
                using var c = Ouvrir();
                using var cmd = c.CreateCommand();
                cmd.CommandText = @"INSERT INTO TutorielPersonnage (CharacterId, Etat, KitDonne, Question, Choix, Quand) VALUES ($p,$e,$k,$q,$c,$t)
                                    ON CONFLICT(CharacterId) DO UPDATE SET Etat=$e, KitDonne=MAX(KitDonne,$k), Question=MAX(Question,$q), Choix=MAX(Choix,$c), Quand=$t";
                cmd.Parameters.AddWithValue("$p", personnage);
                cmd.Parameters.AddWithValue("$e", etat.ToString());
                cmd.Parameters.AddWithValue("$k", kitDonne ? 1 : 0);
                cmd.Parameters.AddWithValue("$q", questionPosee ? 1 : 0);
                cmd.Parameters.AddWithValue("$c", choixFait ? 1 : 0);
                cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("o"));
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Tutoriel] Écriture de l'état de {personnage} impossible : {ex.Message}");
            }
        }

        public void PoserCase(long personnage, long carte, int cellule)
        {
            try
            {
                int ici = MapManager.GetNearestWalkableCell(carte, cellule);
                using var c = Ouvrir();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "UPDATE Characters SET CellId=$c WHERE Id=$p AND MapId=$m";
                cmd.Parameters.AddWithValue("$c", ici >= 0 ? ici : cellule);
                cmd.Parameters.AddWithValue("$p", personnage);
                cmd.Parameters.AddWithValue("$m", carte);
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Tutoriel] Case d'arrivée de {personnage} non posée : {ex.Message}");
            }
        }
    }

    /// <summary>Le module au démarrage : branche les accroches.</summary>
    internal sealed class ModuleTutoriel : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Tutoriel",
                "le tutoriel au choix au départ : naissance dans le tutoriel guidé, sortie vers Incarnam avec le kit",
                Tutoriel.Brancher) { Apres = new[] { "Database" } };
        }
    }

    /// <summary>Les réglages du tutoriel (module « Départ », avec <c>depart.carte</c> et <c>depart.kit</c>).</summary>
    internal sealed class ReglagesTutoriel : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.UnParmi(Tutoriel.CleMode, "Départ",
                "Le tutoriel d'un personnage neuf : « choix » (il naît dans le tutoriel et on lui demande s'il veut le faire ou aller directement à Incarnam), « jamais » (Incarnam directement, sans question), « toujours » (le tutoriel sans question ; on peut le quitter à tout moment).",
                "choix", "choix", "jamais", "toujours");
            yield return Reglage.Nombre(Tutoriel.CleCarte, "Départ",
                "Carte où commence le tutoriel (la statue du dieu de la classe et la Voix mystérieuse).", Tutoriel.CarteDebut, 1, long.MaxValue);
            yield return Reglage.Nombre(Tutoriel.CleCase, "Départ",
                "Case d'arrivée sur la carte du début du tutoriel.", Tutoriel.CaseDebut, 0, 559);
            yield return Reglage.Texte(Tutoriel.CleQuetes, "Départ",
                "Quêtes du tutoriel données à l'arrivée (sans donneur) : leurs numéros, séparés par des virgules.", Tutoriel.QuetesDeDepart);
            yield return Reglage.Texte(Tutoriel.CleCartes, "Départ",
                "Cartes du tutoriel (sous-zone « Tutoriel guidé » et Temple Céleste), séparées par des virgules.", Tutoriel.CartesDuTutoriel);
            yield return Reglage.Nombre(Tutoriel.CleTemple, "Départ",
                "Carte du Temple Céleste où Ganymède conclut le tutoriel.", Tutoriel.CarteTemple, 1, long.MaxValue);
            yield return Reglage.Nombre(Tutoriel.CleCaseTemple, "Départ",
                "Case d'arrivée au Temple Céleste.", Tutoriel.CaseTemple, 0, 559);
        }
    }

    /// <summary><c>.tutoriel</c> : où en est le joueur ; <c>.tutoriel passer</c> : le quitter pour Incarnam.</summary>
    internal sealed class CommandesTutoriel : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".tutoriel", ".tutoriel", new[] { ".tuto" }, CommandHandler.CategorieJoueurs,
                    ".tutoriel [passer | faire]",
                    "Le tutoriel du départ : « passer » le quitte pour Incarnam (avec le kit de départ : le trousseau et la Panoplie de l'intrépide), « faire » le continue.", false, ""),
                null, TraiterAsync);
        }

        private static async Task TraiterAsync(ContexteCommande c)
        {
            var s = SessionContext.Actual;
            if (s == null || s.CharacterId != c.Personnage || c.Personnage == 0) return;
            string mot = (c.Arguments ?? "").Trim().ToLowerInvariant();
            string texte = mot switch
            {
                "passer" or "quitter" or "sortir" or "non" => await Tutoriel.SortirAsync(s, EtatTutoriel.Quitte, "commande .tutoriel passer"),
                "faire" or "oui" or "rester" => Tutoriel.Textes(s, "reste"),
                _ => Tutoriel.Magasin.Lire(s.CharacterId)?.Etat == EtatTutoriel.EnCours
                    ? Tutoriel.Textes(s, "rappel") : Tutoriel.Textes(s, "pas_dans_le_tutoriel"),
            };
            if (!string.IsNullOrEmpty(texte)) await c.Repondre(texte);
        }
    }
}
