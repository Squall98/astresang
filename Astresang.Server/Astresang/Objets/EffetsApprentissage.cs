using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Decouvertes;
using Astresang.Server.Ajouts.Emotes;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Les objets qui APPRENNENT quelque chose (étape D1b-61, reprise de D1b-11 et D1b-49) :
    ///   604   Parchemin de sort : le sort est celui du niveau de sort Value (SpellLevels) ; quand les
    ///         données du jeu sont faussées (DiceSide 1 : 4 parchemins), le premier sort de la condition
    ///         « PT! ». Un sort commun retiré d'Astresang (D1a-38) ou déjà connu : le parchemin reste.
    ///   2823  Potion d'attitude : l'attitude Value (45 potions ; l'effet 10, DiceNum, est à D1b-32).
    ///   724   Diplôme, titre : le titre DiceNum.
    ///   726   Ornement : l'ornement Value.
    /// Ce qui est déjà acquis (attitude, titre, ornement, sort) n'est pas redonné : l'objet reste
    /// dans le sac avec « Vous ne remplissez pas les conditions » (critères PE!, Ot!, PT! du jeu).
    /// </summary>
    internal sealed class EffetsApprentissage : IDeclareEffetsUsage
    {
        public const int ParcheminSort = 604;
        public const int AttitudeObjet = 10;
        public const int PotionAttitude = 2823;
        public const int DonneTitre = 724;
        public const int DonneOrnement = 726;

        /// <summary>« Has aprendido el hechizo $spell{0} » (message système du jeu, comme D1a-53).</summary>
        public const int MessageSortAppris = 1177;

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(ParcheminSort, "parchemin de sort : apprend un sort", PrevoirSort, AppliquerSortAsync);

            yield return new EffetUsage(PotionAttitude, "potion d'attitude : apprend une attitude",
                (e, etat, t) => Attitudes.Fiche((int)e.Value) is null ? Prevision.Rien(MessageJeu.PasLesConditions) : new Prevision(e.Value),
                async (c, e, n) =>
                {
                    if (c.Session == null) return;
                    await GainsAttitudes.DonnerAsync(c.Session, new[] { (int)n }, $"objet {c.Objet.Template}");
                });

            yield return new EffetUsage(DonneTitre, "diplôme : donne un titre",
                (e, etat, t) => PrevoirCatalogue(e.DiceNum, Titles.Catalogue),
                (c, e, n) => DonnerTitreAsync(c, new[] { (int)n }, Array.Empty<int>()));

            yield return new EffetUsage(DonneOrnement, "donne un ornement",
                (e, etat, t) => PrevoirCatalogue(e.Value, Titles.CatalogueOrnements),
                (c, e, n) => DonnerTitreAsync(c, Array.Empty<int>(), new[] { (int)n }));
        }

        // ─── Titres et ornements ─────────────────────────────────────────────────────────────

        /// <summary>Un id du catalogue du client (catalogue absent : tout id positif).</summary>
        internal static Prevision PrevoirCatalogue(long id, IReadOnlyList<long> catalogue)
            => id > 0 && (catalogue.Count == 0 || catalogue.Contains(id))
                ? new Prevision(id) : Prevision.Rien(MessageJeu.PasLesConditions);

        private static async Task DonnerTitreAsync(ContexteUsage c, int[] titres, int[] ornements)
        {
            long perso = SessionContext.State.CharacterId;
            await GainsTitres.DonnerAsync(c.Stream, perso, titres, ornements, $"objet {c.Objet.Template}");
        }

        // ─── Parchemins de sort ──────────────────────────────────────────────────────────────

        /// <summary>Le sort à apprendre, puis s'il s'apprend : sinon le parchemin reste.</summary>
        internal static Prevision PrevoirSort(Equipment.ItemEffect e, EtatUsage etat, Func<long, long, long> tirage)
        {
            int sort = etat.Savoirs?.SortDuParchemin?.Invoke(e) ?? 0;
            if (sort <= 0 || etat.Savoirs?.Sort == null) return Prevision.Rien(MessageJeu.PasLesConditions);
            return etat.Savoirs.Sort(sort) switch
            {
                EtatSort.Apprenable => new Prevision(sort),
                EtatSort.TropBas => Prevision.Rien(MessageJeu.PasLeNiveau),
                _ => Prevision.Rien(MessageJeu.PasLesConditions),
            };
        }

        /// <summary>
        /// Le sort d'un parchemin. DiceSide 0 : Value est un niveau de sort (SpellLevels.Id), son sort
        /// fait foi. Sinon (ou niveau inconnu) : le premier « PT!x » de la condition (« ne connaît pas
        /// le sort x » : c'est le sort que le parchemin apprend). Rien : 0.
        /// </summary>
        internal static int SortDuParchemin(Equipment.ItemEffect e, string? criteres, Func<long, int?> sortDuNiveau)
        {
            if (e.DiceSide == 0 && e.Value > 0 && sortDuNiveau(e.Value) is int s && s > 0) return s;
            if (string.IsNullOrEmpty(criteres)) return 0;
            int i = criteres.IndexOf("PT!", StringComparison.Ordinal);
            if (i < 0) return 0;
            int j = i + 3;
            while (j < criteres.Length && char.IsDigit(criteres[j])) j++;
            return int.TryParse(criteres.AsSpan(i + 3, j - i - 3), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) ? id : 0;
        }

        /// <summary>
        /// Où en est un sort : retiré (le sort ou sa paire, D1a-38), déjà connu (appris, ou d'une
        /// paire donnée à tous), connu du jeu (il a des niveaux), sinon inconnu. Une paire commune
        /// à gagner (D1b-244, <paramref name="seGagne"/>) est connue une fois sa base ou sa variante
        /// apprise ; sinon elle s'apprend, si le niveau du sort de base est atteint.
        /// </summary>
        internal static EtatSort EtatDuSort(int sort, ISet<int> retires, Func<int, (int Base, int Variante)?> paire,
                                            Func<int, bool> appris, Func<int, bool> existe,
                                            Func<int, bool>? seGagne = null, Func<int, bool>? niveauAtteint = null)
        {
            if (retires.Contains(sort)) return EtatSort.Retire;
            if (paire(sort) is (int b, int v))
            {
                if (retires.Contains(b) || retires.Contains(v)) return EtatSort.Retire;
                if (seGagne?.Invoke(b) != true) return EtatSort.Connu;
                if (appris(b) || appris(v)) return EtatSort.Connu;
                return niveauAtteint?.Invoke(b) == false ? EtatSort.TropBas : EtatSort.Apprenable;
            }
            if (appris(sort)) return EtatSort.Connu;
            return existe(sort) ? EtatSort.Apprenable : EtatSort.Inconnu;
        }

        /// <summary>Les paires retirées : base et variante (la base seule est dans le fichier).</summary>
        private static readonly Lazy<HashSet<int>> Retires = new(() =>
        {
            var r = SpellTable.LireLesRetires();
            foreach (int b in r.ToList())
                if (PaireDuFichier(b) is int v) r.Add(v);
            return r;
        });

        /// <summary>La variante d'un sort de base, lue dans spell_variants (les paires retirées n'y sont plus chargées).</summary>
        private static int? PaireDuFichier(int baseSort) => VariantesDuJeu.Value.TryGetValue(baseSort, out int v) ? v : null;

        private static readonly Lazy<Dictionary<int, int>> VariantesDuJeu = new(() =>
        {
            var d = new Dictionary<int, int>();
            try
            {
                string f = System.IO.Path.Combine(Astresang.Launcher.Paths.Root, "datos", "spell_variants.json");
                if (!System.IO.File.Exists(f)) return d;
                using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(f));
                foreach (var entree in doc.RootElement.GetProperty("references").GetProperty("RefIds").EnumerateArray())
                {
                    if (!entree.TryGetProperty("data", out var data) || data.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                    if (!data.TryGetProperty("spellIds", out var ids) || !ids.TryGetProperty("Array", out var a)) continue;
                    var l = a.EnumerateArray().Where(x => x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToList();
                    if (l.Count == 2) d.TryAdd(l[0], l[1]);
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Objets] spell_variants.json illisible : {ex.Message}"); }
            return d;
        });

        /// <summary>L'état d'un sort pour le personnage de la session.</summary>
        internal static EtatSort EtatPourMoi(int sort) => EtatDuSort(sort, Retires.Value,
            s => SpellTable.PairOf(s) is { } p ? (p.Base, p.Variant) : null,
            SpellChoices.Connait,
            s => SpellTable.GradeFor(s, int.MaxValue) > 0,
            s => SpellTable.PairOf(s) is { } p && SpellTable.SeGagne(p),
            s => SpellTable.GradeFor(s, GameState.CharacterLevel) > 0);

        private static readonly ConcurrentDictionary<long, int?> SortsDesNiveaux = new();

        /// <summary>Le sort d'un niveau de sort (SpellLevels), lu une fois.</summary>
        internal static int? SortDuNiveau(long niveau) => SortsDesNiveaux.GetOrAdd(niveau, n =>
        {
            try
            {
                using var cx = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                cx.Open();
                using var q = cx.CreateCommand();
                q.CommandText = "SELECT SpellId FROM SpellLevels WHERE Id = $id;";
                q.Parameters.AddWithValue("$id", n);
                return q.ExecuteScalar() is long s ? (int)s : null;
            }
            catch (Exception ex) { Console.WriteLine($"[Objets] Niveau de sort {n} illisible : {ex.Message}"); return null; }
        });

        private static async Task AppliquerSortAsync(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            int sort = (int)n;
            SpellChoices.Apprendre(sort);
            Console.WriteLine($"[Objets] Parchemin {c.Objet.Template} : sort {sort} appris par le personnage {SessionContext.State.CharacterId}.");
            if (c.Stream == null) return;
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(c.Stream,
                ConnectionProtocol.Push(Op.Hms, ConnectionProtocol.BuildSpellList(GameState.Breed,
                    GameState.CharacterLevel, SessionContext.Current.AccountId)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(c.Stream,
                ConnectionProtocol.Push(Op.Itg, ConnectionProtocol.BuildSpellBar(GameState.Breed, GameState.CharacterLevel)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(c.Stream,
                ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildSystemMessage(MessageSortAppris,
                    sort.ToString(CultureInfo.InvariantCulture))));
        }
    }
}
