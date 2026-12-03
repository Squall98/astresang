using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Champs = Astresang.Server.Ajouts.Banque.Champs;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>
    /// La fenêtre d'élevage du client, côté enclos (étape D1b-293) : messages Paddock lus dans le client 3.6.10.11 par l'étape
    /// D1b-271 (<c>docs/opcodes-v1-systemes.md</c>), branchés sur <see cref="ServiceEnclos"/>.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><c>hue</c> (onglet des enclos) → <c>hus { f1: map&lt;n°, ouvert&gt; }</c>.</item>
    /// <item><c>hrl { f1: courant | f2: n° }</c> → <c>hrc { f2: hra { f1: état, f2: hta }, f3: n° }</c> ; <c>hqq</c> ferme.</item>
    /// <item><c>hun</c> / <c>hqw { f1: jauge }</c> → <c>htr { f2: htp { f1: actives } }</c> / <c>hsh { f1: résultat }</c>.</item>
    /// <item><c>htl { f1: map&lt;uid, quantité&gt; }</c> → <c>hum { f3: huk { f1: map&lt;jauge, valeur&gt;, f2: htz… } }</c> (simulation).</item>
    /// <item><c>hub { f1: map&lt;uid, quantité&gt; }</c> → <c>htf { f2: htd { f1: htz…, f2: map&lt;uid, quantité prise&gt; } }</c>.</item>
    /// <item>Le serveur pousse <c>hua { f1: hta, f2: date }</c> à chaque tick qui change l'enclos ouvert.</item>
    /// </list>
    /// <c>hta</c> = { f1: htz { f1: jauge, f2: valeur }…, f2: jauges actives, f3: map&lt;id, Ride&gt; }. Les jauges du client
    /// (énuméré <c>hqf</c>) sont lues « n° de PaddockGaugesDataRoot − 1 » (baffeur 0 … mangeoire 5) : voir <see cref="JaugeDe"/>.
    /// Chaque demande est notée avec ses champs bruts (<c>[Montures] Paddock …</c>).
    /// </remarks>
    internal sealed class EnclosHandler : IDeclareMessages
    {
        internal const string OpAcces = "hue", OpAccesRep = "hus";
        internal const string OpOuvrir = "hrl", OpOuvert = "hrc", OpFermer = "hqq";
        internal const string OpActiver = "hun", OpActivee = "htr";
        internal const string OpDesactiver = "hqw", OpDesactivee = "hsh";
        internal const string OpSimuler = "htl", OpSimulee = "hum";
        internal const string OpAppliquer = "hub", OpAppliquee = "htf";
        internal const string OpInfo = "hua";

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(OpAcces, "élevage : les enclos ouverts au personnage", AccesAsync);
            yield return new RouteMessage(OpOuvrir, "élevage : ouvrir un enclos (jauges et montures)", OuvrirAsync);
            yield return new RouteMessage(OpFermer, "élevage : fermer la fenêtre des enclos", FermerAsync);
            yield return new RouteMessage(OpActiver, "élevage : activer une jauge d'enclos", c => ActiverAsync(c, true));
            yield return new RouteMessage(OpDesactiver, "élevage : désactiver une jauge d'enclos", c => ActiverAsync(c, false));
            yield return new RouteMessage(OpSimuler, "élevage : simuler des objets d'élevage sur les jauges", c => RemplirAsync(c, true));
            yield return new RouteMessage(OpAppliquer, "élevage : verser des objets d'élevage dans les jauges", c => RemplirAsync(c, false));
        }

        // ── Correspondances avec le client ───────────────────────────────────────────────────────

        /// <summary>La jauge (1 à 6) d'un <c>hqf</c> du client (supposé : n° − 1, relevé en jeu dans le bilan).</summary>
        internal static int JaugeDe(long hqf) => (int)hqf + 1;

        /// <summary>Le <c>hqf</c> du client d'une jauge (1 à 6).</summary>
        internal static long HqfDe(int jauge) => jauge - 1;

        // ── Construire ───────────────────────────────────────────────────────────────────────────

        private static Pb Entree(long cle, long valeur) => Pb.New().VarIfNotZero(1, cle).VarIfNotZero(2, valeur);

        /// <summary><c>htz</c> de chaque jauge (jauge, valeur).</summary>
        internal static IEnumerable<Pb> JaugesPb(EtatEnclos e)
            => DonneesEnclos.Toutes.Select(j => Pb.New().VarIfNotZero(1, HqfDe(j)).VarIfNotZero(2, e.Valeur(j)));

        /// <summary><c>hta</c> : jauges, jauges actives, montures (id texte → Ride).</summary>
        internal static Pb Contenu(EtatEnclos e, IEnumerable<Monture> montures)
        {
            var hta = Pb.New();
            foreach (var j in JaugesPb(e)) hta.Msg(1, j);
            if (e.Actives.Count > 0) hta.Packed(2, e.Actives.Select(HqfDe));
            foreach (var m in montures) hta.Msg(3, Pb.New().Str(1, RideHandler.IdDe(m)).Msg(2, RideHandler.RideComplet(m)));
            return hta;
        }

        /// <summary><c>hua</c> : l'enclos ouvert rafraîchi.</summary>
        internal static Pb Info(EtatEnclos e, IEnumerable<Monture> montures)
            => Pb.New().Msg(1, Contenu(e, montures)).Var(2, ServiceEnclos.Maintenant());

        /// <summary><c>hus</c> : n° d'enclos → ouvert.</summary>
        internal static Pb Acces(IReadOnlyDictionary<int, bool> acces)
        {
            var hus = Pb.New();
            foreach (var (n, ok) in acces) hus.Msg(1, Pb.New().Var(1, n).VarIfNotZero(2, ok ? 1 : 0));
            return hus;
        }

        /// <summary>Une map protobuf d'entiers lue (f1 clé, f2 valeur), dans l'ordre.</summary>
        internal static Dictionary<long, int> Map(byte[] corps, int champ)
        {
            var d = new Dictionary<long, int>();
            foreach (var e in Champs.Messages(corps, champ))
            {
                long k = Champs.Var(e, 1);
                long v = Champs.Var(e, 2);
                if (k > 0 && v > 0) d[k] = (int)Math.Min(v, int.MaxValue);
            }
            return d;
        }

        // ── Les gestes ───────────────────────────────────────────────────────────────────────────

        private static byte[] Corps(ContexteMessage c) => ConnectionProtocol.ReadPayload(c.Payload, c.Type) ?? Array.Empty<byte>();

        private static Task RepondreAsync(ContexteMessage c, string op, Pb corps)
            => c.EnvoyerAsync(ConnectionProtocol.Answer(op, corps.Build(), ConnectionProtocol.RequestId(c.Payload)));

        private static async Task DireAsync(ContexteMessage c, string texte)
        {
            if (string.IsNullOrEmpty(texte)) return;
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
        }

        private static string Refus(ContexteMessage c, RefusEnclos r, int numero = 0)
            => r == RefusEnclos.Aucun ? "" : TextesMontures.Get(c.Session.State.Language, "enclos.refus." + r, numero, ReglagesEnclos.Actuelles().Places);

        private static async Task AccesAsync(ContexteMessage c)
        {
            long perso = c.Session.CharacterId;
            var acces = ServiceEnclos.Accessibles(perso);
            Console.WriteLine($"[Montures] Paddock {OpAcces} {RideHandler.Brut(Corps(c))} : enclos du personnage {perso} : " +
                              string.Join(" ", acces.Select(kv => $"{kv.Key}={(kv.Value ? "ouvert" : "fermé")}")) + ".");
            await RepondreAsync(c, OpAccesRep, Acces(acces));
        }

        private static async Task OuvrirAsync(ContexteMessage c)
        {
            byte[] corps = Corps(c);
            long perso = c.Session.CharacterId;
            // f2 : l'enclos choisi ; f1 (repère vide) : l'enclos courant.
            int numero = Champs.Existe(corps, 2) ? (int)Champs.Var(corps, 2) : ServiceEnclos.Ouvert(perso);
            if (numero <= 0) numero = 1;
            var (etat, montures, refus) = ServiceEnclos.Ouvrir(perso, numero);
            Console.WriteLine($"[Montures] Paddock {OpOuvrir} {RideHandler.Brut(corps)} : enclos {numero}{(refus == RefusEnclos.Aucun ? "" : $" refusé ({refus})")}.");
            if (etat == null)
            {
                await RepondreAsync(c, OpOuvert, Pb.New().Var(1, 1));
                await DireAsync(c, Refus(c, refus, numero));
                return;
            }
            await RepondreAsync(c, OpOuvert, Pb.New().Msg(2, Pb.New().Msg(2, Contenu(etat, montures))).Var(3, numero));
        }

        private static Task FermerAsync(ContexteMessage c)
        {
            Console.WriteLine($"[Montures] Paddock {OpFermer} : fenêtre des enclos fermée par le personnage {c.Session.CharacterId}.");
            ServiceEnclos.Fermer(c.Session.CharacterId);
            return Task.CompletedTask;
        }

        private static async Task ActiverAsync(ContexteMessage c, bool activer)
        {
            byte[] corps = Corps(c);
            long perso = c.Session.CharacterId;
            int numero = ServiceEnclos.Ouvert(perso);
            int jauge = JaugeDe(Champs.Var(corps, 1));
            var (etat, refus) = ServiceEnclos.Activer(perso, numero, jauge, activer);
            Console.WriteLine($"[Montures] Paddock {(activer ? OpActiver : OpDesactiver)} {RideHandler.Brut(corps)} : enclos {numero}, jauge {jauge}" +
                              $"{(refus == RefusEnclos.Aucun ? "" : $" refusée ({refus})")}.");
            bool ok = refus == RefusEnclos.Aucun;
            if (activer)
                await RepondreAsync(c, OpActivee, ok ? Pb.New().Msg(2, Pb.New().Packed(1, etat.Actives.Select(HqfDe)))
                                                     : Pb.New().Var(3, 1));
            else
                await RepondreAsync(c, OpDesactivee, Pb.New().VarIfNotZero(1, ok ? 0 : 1));
            if (!ok) await DireAsync(c, Refus(c, refus, numero));
            else await ServiceEnclos.PousserAsync(perso, etat, MagasinMontures.DeLEnclos(perso, numero));
        }

        private static async Task RemplirAsync(ContexteMessage c, bool simuler)
        {
            byte[] corps = Corps(c);
            long perso = c.Session.CharacterId;
            int numero = ServiceEnclos.Ouvert(perso);
            var demande = Map(corps, 1);
            ServiceEnclos.ResultatRemplir r;
            using (SessionContext.Push(c.Session))
                r = await ServiceEnclos.RemplirAsync(c.Session, numero, demande, simuler);
            Console.WriteLine($"[Montures] Paddock {(simuler ? OpSimuler : OpAppliquer)} {RideHandler.Brut(corps)} : enclos {numero}, " +
                              $"{r.Utilises.Values.Sum()} objet(s) pris{(r.Refus == RefusEnclos.Aucun ? "" : $" ({r.Refus})")} → jauges {ServiceEnclos.Jauges(r.Etat)}.");
            bool ok = r.Refus == RefusEnclos.Aucun && r.Utilises.Count > 0;
            if (simuler)
            {
                var huk = Pb.New();
                foreach (int j in DonneesEnclos.Toutes) huk.Msg(1, Entree(HqfDe(j), r.Etat.Valeur(j)));
                foreach (var j in JaugesPb(r.Etat)) huk.Msg(2, j);
                await RepondreAsync(c, OpSimulee, Pb.New().Msg(3, huk));
                return;
            }
            if (!ok)
            {
                await RepondreAsync(c, OpAppliquee, Pb.New().Var(1, 1));
                await DireAsync(c, Refus(c, r.Refus == RefusEnclos.Aucun ? RefusEnclos.PasAssez : r.Refus, numero));
                return;
            }
            var htd = Pb.New();
            foreach (var j in JaugesPb(r.Etat)) htd.Msg(1, j);
            foreach (var (uid, n) in r.Utilises) htd.Msg(2, Entree(uid, n));
            await RepondreAsync(c, OpAppliquee, Pb.New().Msg(2, htd));
            // Les piles du sac APRÈS la réponse (avant elle, l'inventaire collé à la fenêtre d'élevage garde son ancien compte).
            foreach (var (uid, _) in r.Utilises)
            {
                int reste;
                using (SessionContext.Push(c.Session)) reste = Astresang.Server.Managers.Equipment.ByUid(uid)?.Quantity ?? 0;
                await c.EnvoyerAsync(Astresang.Server.Ajouts.Objets.PilesAffichees.Total(uid, reste));
            }
            await RideHandler.PodsAsync(c);
            await ServiceEnclos.PousserAsync(perso, r.Etat, r.Montures);
        }
    }
}
