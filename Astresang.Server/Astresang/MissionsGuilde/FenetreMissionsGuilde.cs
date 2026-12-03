using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>
    /// Les messages du serveur qui remplissent l'onglet Missions de la fenêtre de guilde (étape D1b-281). Champs lus par REA
    /// dans le client 3.6.10.11 (Ghidra, une fonction à la fois ; sorties dans
    /// <c>developpement/D1b-281-…/essais/rea/</c>, détail dans <c>docs/missions-guilde.md</c>) :
    /// <list type="bullet">
    /// <item><c>jdx</c> (une mission, <c>jk..ctor</c>) : 1 = id de la mission (texte, renvoyé par <c>jeq</c>), 2 = inscrits
    /// (<c>jdv</c>), 3 = n° de la mission (<c>GuildMissionData</c>), 4 = <c>jdu</c> (l'objectif), 5 = texte (non lu à la création).</item>
    /// <item><c>jdu</c> (<c>jk.npe</c>, <c>iz..ctor</c>, <c>jk.npd</c>) : 4 = n° de l'objectif (<c>GuildMissionObjectiveData</c>) ;
    /// oneof 1 <c>jds</c> / 2 <c>jdp</c> / 3 <c>jdm { 1: long }</c>. Le cas 3 met le compte de l'objectif (<c>jp.nnp</c>) et
    /// l'état « en cours » ; sans oneof, l'état est 0.</item>
    /// <item><c>jei</c> (<c>fft.behy</c>) : 1 = <c>jef { 1: jdf }</c> ; <c>jdf</c> : 2 = missions de la réserve, 4 = missions
    /// spéciales (événements) ; l'écran les reçoit par <c>OnGuildMissionPoolUpdated</c>.</item>
    /// <item><c>jff</c> (<c>fft.behu</c>, <c>jn..ctor</c>) : 2 = <c>jfb { 1: jfl }</c>, 3 = pas d'activité ; <c>jfl</c> : 1 = palier
    /// (<c>GuildMissionActivities</c>), 2 = points d'activité de la guilde (jauge, <c>SetGaugeStep</c>), 3 = plafond personnel,
    /// 4 = activité personnelle (<c>UpdateWeeklyInfo</c> : min(4, 3) / 3), 5 = non établi.</item>
    /// <item><c>jgl</c> : 2 = <c>jgi { 1: jgs { 1: rangs, 2: catégories } }</c> (ordre des deux listes supposé, comme <c>jgg</c>).</item>
    /// </list>
    /// </summary>
    public static class FenetreMissionsGuilde
    {
        public const string Mission = "jdx", Reserve = "jei", Semaine = "jff", Configuration = "jgl", ConfigurationEnregistree = "jgq";

        /// <summary>Plafond personnel montré dans la jauge du joueur (guildatons de la semaine, officiel : 250 ; réglable, D1b-282).</summary>
        public const int PlafondPersonnel = 250;

        /// <summary>Le nom d'un personnage (inscrits) ; les tests le remplacent.</summary>
        internal static Func<long, string> NomDe { get; set; } = id =>
        {
            string? n = SessionRegistry.FindByCharacter(id)?.State.CharacterName;
            if (!string.IsNullOrEmpty(n)) return n;
            try { return DatabaseManager.GetCharacterById(id)?.Name ?? ""; } catch { return ""; }
        };

        // ─── Les messages ────────────────────────────────────────────────────────

        /// <summary>L'objectif montré sur la carte d'une mission : le premier pas encore fait (le dernier si tout est fait).</summary>
        internal static (DonneesMissionsGuilde.Objectif? Objectif, int Compte) ObjectifMontre(DonneesMissionsGuilde d,
            DonneesMissionsGuilde.Mission m, IReadOnlyDictionary<int, int> progres)
        {
            var liste = m.Objectifs.Where(d.Objectifs.ContainsKey).Select(o => d.Objectifs[o]).OrderBy(o => o.Ordre).ToList();
            if (liste.Count == 0) return (null, 0);
            foreach (var o in liste)
            {
                int n = progres.TryGetValue(o.Id, out int k) ? k : 0;
                if (n < ObjectifsMissionsGuilde.Cible(o)) return (o, n);
            }
            var der = liste[^1];
            return (der, progres.TryGetValue(der.Id, out int f) ? f : ObjectifsMissionsGuilde.Cible(der));
        }

        /// <summary><c>jdx</c> d'une mission de la réserve.</summary>
        public static byte[] CorpsMission(DonneesMissionsGuilde d, DonneesMissionsGuilde.Mission m, IReadOnlyDictionary<int, int> progres,
                                          bool faite = false, IReadOnlyList<long>? inscrits = null)
            => PbMission(d, m, progres, faite, inscrits).Build();

        /// <summary>
        /// <c>jdx</c> : 1 id, 2 inscrits (<c>jdv { 8: id du personnage, 2: nom }</c>, D1b-282), 3 n°, 4 l'objectif montré. Une
        /// mission faite montre son dernier objectif dans l'état 2 (oneof <c>jdp</c> de <c>jdu</c> : <c>iz..ctor</c> met l'état 2
        /// pour le cas 2, 1 « en cours » pour le cas 3 <c>jdm</c> ; état 2 = fait, supposé), sinon le compte de l'objectif.
        /// </summary>
        private static Pb PbMission(DonneesMissionsGuilde d, DonneesMissionsGuilde.Mission m, IReadOnlyDictionary<int, int> progres,
                                    bool faite = false, IReadOnlyList<long>? inscrits = null)
        {
            var (o, compte) = ObjectifMontre(d, m, progres);
            var pb = Pb.New().Str(1, IdDe(m));
            foreach (long p in inscrits ?? Array.Empty<long>())
                pb.Msg(2, Pb.New().Str(2, NomDe(p)).Var(8, p));
            pb.Var(3, m.Id);
            if (o != null)
                pb.Msg(4, faite
                    ? Pb.New().Msg(2, Pb.New()).Var(4, o.Id)
                    : Pb.New().Msg(3, Pb.New().VarIfNotZero(1, compte)).Var(4, o.Id));
            return pb;
        }

        /// <summary>L'id d'une mission dans la fenêtre : son n° (ce que <c>jeq</c> renvoie pour la relancer).</summary>
        public static string IdDe(DonneesMissionsGuilde.Mission m) => m.Id.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// <c>jei { 1: jef { 1: jdf { 2: réserve } } }</c> ; les missions d'événement ouvertes suivent la réserve dans la même
        /// liste (D1b-282 : le champ 4 « missions spéciales » du client n'est pas lu à l'écran).
        /// </summary>
        public static byte[] CorpsReserve(DonneesMissionsGuilde d, ServiceMissionsGuilde.Etat e, IReadOnlyDictionary<int, int> progres,
                                          IReadOnlyDictionary<int, List<long>>? inscrits = null)
        {
            var jdf = Pb.New();
            IReadOnlyList<long>? De(int m) => inscrits != null && inscrits.TryGetValue(m, out var l) ? l : null;
            foreach (var p in e.Reserve) jdf.Msg(2, PbMission(d, p.Mission, progres, p.Faite, De(p.Mission.Id)));
            foreach (var s in e.Speciales) jdf.Msg(2, PbMission(d, s.Mission, progres, s.Faite, De(s.Mission.Id)));
            return Pb.New().Msg(1, Pb.New().Msg(1, jdf)).Build();
        }

        /// <summary><c>jff { 2: jfb { 1: jfl { palier, points, plafond personnel, activité personnelle } } }</c>.</summary>
        public static byte[] CorpsSemaine(ServiceMissionsGuilde.Etat e, int personnel = 0, int plafond = PlafondPersonnel)
            => Pb.New().Msg(2, Pb.New().Msg(1, Pb.New()
                    .Var(1, e.Palier)
                    .Var(2, e.Points)
                    .Var(3, plafond)
                    .Var(4, personnel))).Build();

        private static Pb Jgs(ServiceMissionsGuilde.Etat e)
            => Pb.New().Packed(1, e.Rangs.Select(x => (long)x)).Packed(2, e.Categories.Select(x => (long)x));

        /// <summary><c>jgl { 2: jgi { 1: jgs } }</c>.</summary>
        public static byte[] CorpsConfiguration(ServiceMissionsGuilde.Etat e) => Pb.New().Msg(2, Pb.New().Msg(1, Jgs(e))).Build();

        /// <summary><c>jgq { 3: jgn { 1: jgs } }</c>.</summary>
        public static byte[] CorpsConfigurationEnregistree(ServiceMissionsGuilde.Etat e) => Pb.New().Msg(3, Pb.New().Msg(1, Jgs(e))).Build();

        // ─── Qui regarde l'onglet ────────────────────────────────────────────────

        /// <summary>Les personnages qui ont l'onglet Missions ouvert (après <c>jfv</c>, jusqu'à <c>jfw</c>) → leur guilde.</summary>
        private static readonly ConcurrentDictionary<long, long> _regardent = new();

        internal static void Regarde(long perso, long guilde) => _regardent[perso] = guilde;

        internal static void NeRegardePlus(long perso) => _regardent.TryRemove(perso, out _);

        internal static IReadOnlyList<long> QuiRegarde(long guilde) => _regardent.Where(p => p.Value == guilde).Select(p => p.Key).ToList();

        private static int _abonne;

        internal static void Abonner()
        {
            if (System.Threading.Interlocked.Exchange(ref _abonne, 1) != 0) return;
            ObjectifsMissionsGuilde.ReserveChangee += g => _ = RafraichirAsync(g);
            AccrochesMissionsGuilde.EvenementsChanges += () =>
            {
                foreach (long g in _regardent.Values.Distinct().ToList()) _ = RafraichirAsync(g);
            };
        }

        /// <summary>Renvoie la réserve et la jauge à chaque membre connecté qui regarde l'onglet.</summary>
        internal static async Task RafraichirAsync(long guilde)
        {
            try
            {
                var qui = QuiRegarde(guilde);
                if (qui.Count == 0) return;
                foreach (long perso in qui)
                {
                    var s = SessionRegistry.FindByCharacter(perso);
                    if (s == null || GuildStore.MemberOf(perso)?.GuildId != guilde) { NeRegardePlus(perso); continue; }
                    foreach (var t in Trames(guilde, push: true, requete: -1, perso)) await s.SendAsync(t);
                }
                Console.WriteLine($"[Missions] Guilde {guilde} : onglet Missions rafraîchi chez {qui.Count} membre(s).");
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Missions] Onglet Missions non rafraîchi (guilde {guilde}) : {e.Message}");
            }
        }

        /// <summary>
        /// La jauge (<c>jff</c>, poussée ; l'activité personnelle = les guildatons de la semaine de <paramref name="perso"/>) et la
        /// réserve (<c>jei</c>, en réponse à <c>jeu</c> ou poussée).
        /// </summary>
        internal static List<byte[]> Trames(long guilde, bool push, long requete, long perso = 0)
        {
            var d = ServiceMissionsGuilde.Donnees();
            var regles = ServiceMissionsGuilde.Regles();
            var e = ServiceMissionsGuilde.SemaineDe(guilde);
            var progres = ObjectifsMissionsGuilde.ProgresDe(guilde, e.Semaine);
            Dictionary<int, List<long>> inscrits;
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                inscrits = MagasinMissionsGuilde.Inscrits(c, guilde, e.Semaine);
            }
            var reserve = CorpsReserve(d, e, progres, inscrits);
            int personnel = perso == 0 ? 0 : RecompensesMissionsGuilde.JetonsDeLaSemaine(guilde, e.Semaine, perso);
            return new List<byte[]>
            {
                ConnectionProtocol.Push(Semaine, CorpsSemaine(e, personnel, Math.Max(1, regles.PlafondGuildatons))),
                push ? ConnectionProtocol.Push(Reserve, reserve) : ConnectionProtocol.Answer(Reserve, reserve, requete),
            };
        }
    }
}
