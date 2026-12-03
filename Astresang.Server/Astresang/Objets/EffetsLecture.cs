using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.World.Quests;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Effets d'usage ajoutés par l'étape D1b-162 (G4, objets qui restaient dans le sac « sans effet connu ») :
    ///   620  « Consulter #3 » (texte du client) : lettres, pages, livres. Le document est DiceNum ; il s'ouvre
    ///        par le même message que les documents des quêtes (kkt { f2: document }, D1b-127, avis de
    ///        recherche) et l'objet reste dans le sac : il se relit (règle de D1b-127).
    ///   34   « Débute une quête » : la quête est Value (ex. Vieille peluche Féca 11268 → quête 599, critère
    ///        Qc=599). La quête démarre par le chemin habituel (Quests.StartAsync : condition, journal, marques).
    ///        Le client ne dit pas si l'objet part : des quêtes le redemandent ensuite (quête 600 : apporter
    ///        la peluche 11269 au PNJ 1279). Valeur prudente supposée : l'objet reste (réglage
    ///        objets.quete_garde_objet, QUESTIONS.md de l'étape).
    ///        Relecture D1b-184 : même réglage coupé, l'objet qu'un objectif de sa quête demande de montrer ou de
    ///        rapporter (types 2 et 3) reste toujours (quêtes 555, 600 et 1516) ; et la quête ne s'ouvre par l'objet
    ///        que si toute sa condition est lue (un terme ignoré par le moteur, Sc=702 des peluches d'événement, la
    ///        garde fermée), sauf les termes acceptés de datos/quetes_par_objet.json.
    /// </summary>
    internal sealed class EffetsLecture : IDeclareEffetsUsage
    {
        public const int ConsulterDocument = 620;
        public const int DebuteQuete = 34;

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(ConsulterDocument, "ouvre un document (se relit)",
                (e, etat, t) => PrevoirDocument((int)e.DiceNum),
                (c, e, n) => OuvrirDocumentAsync(c, (int)n));

            yield return new EffetUsage(DebuteQuete, "débute une quête",
                (e, etat, t) => PrevoirQuete((int)e.Value, PeutCommencer,
                    GarderObjet(ReglagesLecture.QueteGardeObjet(), Quests.Book?.Of((int)e.Value), etat.Modele)),
                (c, e, n) => CommencerAsync(c, (int)n));
        }

        // ─── Documents ───────────────────────────────────────────────────────────────────────

        /// <summary>Un document positif s'ouvre et l'objet reste ; sinon rien.</summary>
        internal static Prevision PrevoirDocument(int document)
            => document > 0 ? new Prevision(document, Garde: true) : Prevision.Rien(MessageJeu.PasLesConditions);

        /// <summary>
        /// Ouvre le document chez le joueur, une seule fois par usage (l'effet 30 d'un objet de la liste des
        /// objectifs ouvre le même : <see cref="ContexteUsage.DocumentsOuverts"/>).
        /// </summary>
        internal static async Task OuvrirDocumentAsync(ContexteUsage c, int document)
        {
            if (c.Stream == null || document <= 0 || !c.DocumentsOuverts.Add(document)) return;
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(c.Stream,
                ConnectionProtocol.Push(Op.Kkt, Pb.New().Var(2, document).Build()));
            Console.WriteLine($"[Objets] Document {document} ouvert (objet {c.Objet.Template}).");
        }

        // ─── Quêtes ──────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// La quête peut-elle commencer ? Sinon (déjà en cours, faite et pas répétable, condition) : rien,
        /// l'objet reste avec « Vous ne remplissez pas les conditions ».
        /// </summary>
        internal static Prevision PrevoirQuete(int quete, Func<int, bool> peutCommencer, bool garde)
            => quete > 0 && peutCommencer(quete)
                ? new Prevision(quete, Garde: garde) : Prevision.Rien(MessageJeu.PasLesConditions);

        /// <summary>
        /// L'objet reste-t-il ? Le réglage, ou toujours si un objectif de sa quête demande de le montrer ou de le
        /// rapporter (relecture D1b-184, point 2 : la peluche 11269 ouvre la quête 600, dont l'objectif 3798 la
        /// demande au PNJ 1279 ; la consommer bloquait la quête).
        /// </summary>
        internal static bool GarderObjet(bool reglageGarde, Quest? quete, int modele)
            => reglageGarde || QueteRedemandeObjet(quete, modele);

        /// <summary>Un objectif de la quête (n'importe quelle étape) demande-t-il de montrer ou rapporter ce modèle ?</summary>
        internal static bool QueteRedemandeObjet(Quest? quete, int modele)
        {
            if (quete == null || modele <= 0) return false;
            foreach (var etape in quete.Steps)
                foreach (var o in etape.Objectives)
                    if ((o.TypeId == QuestCatalogue.ShowItems || o.TypeId == QuestCatalogue.BringItems) && o.ItemId == modele)
                        return true;
            return false;
        }

        private static bool PeutCommencer(int quete)
        {
            if (Quests.Log is not { } log || !log.CanStart(quete, out var verdict)) return false;
            if (ConditionComplete(verdict, TermesAcceptes.Value)) return true;
            Console.WriteLine($"[Objets] La quête {quete} ne s'ouvre pas par l'objet : condition lue en partie " +
                              $"({string.Join(", ", verdict.Skipped)} ; termes acceptés : {FichierTermesAcceptes}).");
            return false;
        }

        /// <summary>
        /// Relecture D1b-184, point 5 : la condition passe et tout ce qu'elle dit est lu. Le moteur des quêtes laisse
        /// passer ce qu'il ne lit pas (<see cref="CriterionVerdict.Skipped"/>) ; ici, un terme non lu garde la
        /// quête fermée, sauf s'il est dans <paramref name="acceptes"/> (une lecture écrite, avec sa raison).
        /// </summary>
        internal static bool ConditionComplete(CriterionVerdict verdict, IReadOnlySet<string> acceptes)
            => verdict.Met && !verdict.Broke && verdict.Skipped.All(acceptes.Contains);

        /// <summary>Les termes non lus par le moteur et acceptés quand même, dans <c>datos/</c>.</summary>
        internal const string FichierTermesAcceptes = "quetes_par_objet.json";

        private static readonly Lazy<IReadOnlySet<string>> TermesAcceptes =
            new(() => LireTermesAcceptes(Astresang.Launcher.Paths.Resolve(FichierTermesAcceptes)));

        /// <summary>Lit <c>{ "termes_acceptes": { "PZ=1": "raison" } }</c> ; vide si le fichier manque ou se lit mal.</summary>
        internal static IReadOnlySet<string> LireTermesAcceptes(string chemin)
        {
            var lus = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                if (!System.IO.File.Exists(chemin)) return lus;
                using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                if (doc.RootElement.TryGetProperty("termes_acceptes", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.Object)
                    foreach (var terme in t.EnumerateObject()) lus.Add(terme.Name.Trim());
            }
            catch (Exception ex) { Console.WriteLine($"[Objets] {FichierTermesAcceptes} illisible : {ex.Message}"); }
            return lus;
        }

        private static async Task CommencerAsync(ContexteUsage c, int quete)
        {
            if (c.Stream == null) return;
            if (!await Quests.StartAsync(c.Stream, quete))
                Console.WriteLine($"[Objets] La quête {quete} de l'objet {c.Objet.Template} n'a pas démarré.");
        }
    }

    /// <summary>Le réglage de l'étape D1b-162 (panel, module « Objets »).</summary>
    internal sealed class ReglagesLecture : IDeclareReglages
    {
        public const string Module = "Objets";
        public const string QueteGarde = "objets.quete_garde_objet";

        /// <summary>Valeur de repli : l'objet reste (supposé, QUESTIONS.md D1b-162).</summary>
        public const bool QueteGardeParDefaut = true;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(QueteGarde, Module,
                "Un objet qui débute une quête (effet 34) reste dans le sac après usage (supposé : certaines quêtes le redemandent ensuite) ; non : il part.",
                QueteGardeParDefaut);
        }

        public static bool QueteGardeObjet()
        {
            try { return ReglagesServeur.Booleen(QueteGarde); }
            catch { return QueteGardeParDefaut; }
        }
    }
}
