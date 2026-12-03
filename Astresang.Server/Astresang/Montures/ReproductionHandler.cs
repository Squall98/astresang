using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>
    /// La fenêtre d'accouplement du client (étape D1b-294) : messages lus dans le client 3.6.10.11 par l'étape D1b-271
    /// (<c>docs/opcodes-v1-systemes.md</c>), branchés sur <see cref="ServiceReproduction"/>.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><c>hsa</c> (BreedRideSimulationRequest : f1, f2 ids, f3 entier) → <c>hrz { f1: hrq { f2: hrt… }, f3: erreur }</c>.</item>
    /// <item><c>htu</c> (BreedRideRequest : ids en texte, f2 entier) → <c>hsu { f3: hss { f1: nombre, f2: petits, f3: date,
    /// f5: parents } | f1: erreur }</c>.</item>
    /// </list>
    /// Les deux relevés REA ne s'accordent pas sur la place du 2e id (f3 ou f4 de <c>htu</c>) : les ids sont les deux premiers
    /// champs texte qui portent des chiffres. L'entier (f2 de <c>htu</c>, f3 de <c>hsa</c>) est lu comme la génération visée
    /// (supposé). Le contenu de <c>hrt</c> (f1: hrr { f1: modèles, f2: génération }, f2: chance) est supposé : à relever avec le
    /// vrai jeu. Chaque demande est notée avec ses champs bruts (<c>[Montures] Breed …</c>).
    /// </remarks>
    internal sealed class ReproductionHandler : IDeclareMessages
    {
        internal const string OpSimuler = "hsa", OpSimulee = "hrz";
        internal const string OpAccoupler = "htu", OpAccouplee = "hsu";

        /// <summary>Code d'erreur générique des réponses (hsp / hrn), supposé.</summary>
        internal const int Erreur = 1;

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(OpSimuler, "élevage : simuler un accouplement (ce que peuvent donner deux montures)", SimulerAsync);
            yield return new RouteMessage(OpAccoupler, "élevage : accoupler deux montures (naissance)", AccouplerAsync);
        }

        // ── Lire ─────────────────────────────────────────────────────────────────────────────────

        /// <summary>Les deux premiers ids de monture (champs texte avec des chiffres, dans l'ordre des champs).</summary>
        internal static (long, long) Ids(byte[] corps)
        {
            var ids = ProtoMessage.Parse(corps).Fields.Where(f => f.WireType == 2).OrderBy(f => f.FieldNumber)
                                  .Select(f => RideHandler.NumeroDe(Encoding.UTF8.GetString(f.BytesValue))).Where(n => n > 0).Take(2).ToList();
            return (ids.ElementAtOrDefault(0), ids.ElementAtOrDefault(1));
        }

        /// <summary>L'entier d'un champ (la génération visée), ou null s'il est absent ou nul.</summary>
        internal static int? Entier(byte[] corps, int champ)
        {
            var f = ProtoMessage.Parse(corps).Fields.FirstOrDefault(x => x.FieldNumber == champ && x.WireType == 0);
            return f != null && f.VarIntValue is > 0 and < 1000 ? (int)f.VarIntValue : null;
        }

        // ── Construire ───────────────────────────────────────────────────────────────────────────

        private static Pb Entree(Monture m) => Pb.New().Str(1, RideHandler.IdDe(m)).Msg(2, RideHandler.RideComplet(m));

        /// <summary><c>hrz</c> : l'aperçu (une ligne <c>hrt</c> par monture possible) ou une erreur.</summary>
        internal static Pb Apercu(ResultatAccouplement r)
        {
            if (!r.Reussi) return Pb.New().Var(3, Erreur);
            var hrq = Pb.New();
            foreach (var p in r.Possibles)
            {
                var hrr = Pb.New().Packed(1, new long[] { p.Modele.Id }).VarIfNotZero(2, p.Modele.Generation);
                hrq.Msg(2, Pb.New().Msg(1, hrr).Fixed32(2, BitConverter.GetBytes((float)p.Chance)));
            }
            hrq.VarIfNotZero(4, r.Parents.Count == 2 ? ReglesReproduction.Petits(r.Parents[0], r.Parents[1]) : 1);
            return Pb.New().Msg(1, hrq);
        }

        /// <summary><c>hsu</c> : les petits et les parents à jour, ou une erreur.</summary>
        internal static Pb Resultat(ResultatAccouplement r, long maintenant)
        {
            if (!r.Reussi) return Pb.New().Var(1, Erreur);
            var hss = Pb.New().VarIfNotZero(1, r.Petits.Count);
            foreach (var p in r.Petits) hss.Msg(2, Entree(p));
            hss.VarIfNotZero(3, maintenant);
            foreach (var p in r.Parents) hss.Msg(5, Entree(p));
            return Pb.New().Msg(3, hss);
        }

        // ── Recevoir ─────────────────────────────────────────────────────────────────────────────

        private static byte[] Corps(ContexteMessage c) => ConnectionProtocol.ReadPayload(c.Payload, c.Type) ?? Array.Empty<byte>();

        private static Task RepondreAsync(ContexteMessage c, string op, Pb corps)
            => c.EnvoyerAsync(ConnectionProtocol.Answer(op, corps.Build(), ConnectionProtocol.RequestId(c.Payload)));

        private static async Task DireAsync(ContexteMessage c, string texte)
        {
            if (string.IsNullOrEmpty(texte)) return;
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
        }

        private static async Task SimulerAsync(ContexteMessage c)
        {
            byte[] corps = Corps(c);
            Console.WriteLine($"[Montures] Breed {OpSimuler} {RideHandler.Brut(corps)}.");
            var (a, b) = Ids(corps);
            var cible = Entier(corps, 3) is int g ? new Cible(Generation: g) : null;
            var r = ServiceReproduction.Simuler(c.Session.CharacterId, c.Session.State.Language, a, b, cible);
            await RepondreAsync(c, OpSimulee, Apercu(r));
        }

        private static async Task AccouplerAsync(ContexteMessage c)
        {
            byte[] corps = Corps(c);
            Console.WriteLine($"[Montures] Breed {OpAccoupler} {RideHandler.Brut(corps)}.");
            if (c.Session.State.FightId != 0)
            {
                await RepondreAsync(c, OpAccouplee, Pb.New().Var(1, Erreur));
                await DireAsync(c, TextesMontures.Get(c.Session.State.Language, "combat"));
                return;
            }
            var (a, b) = Ids(corps);
            var cible = Entier(corps, 2) is int g ? new Cible(Generation: g) : null;
            var r = ServiceReproduction.Accoupler(c.Session.CharacterId, c.Session.State.Language, a, b, cible);
            await RepondreAsync(c, OpAccouplee, Resultat(r, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            await DireAsync(c, r.Message);
        }
    }
}
