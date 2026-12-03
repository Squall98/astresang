using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Montures;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Champs = Astresang.Server.Ajouts.Banque.Champs;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// La fenêtre d'élevage du client, côté étable (étape D1b-292) : les messages Ride lus dans le client 3.6.10.11 par
    /// l'étape D1b-271 (<c>docs/opcodes-v1-systemes.md</c>), branchés sur <see cref="ServiceMontures"/>.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><c>hqx</c> (ouverture) → <c>huz { f2: hux { f1: map&lt;id, Ride&gt; } }</c> : les montures de l'étable.</item>
    /// <item><c>hse { f1: uid des objets, f3: hqh destination }</c> → <c>hty { f1: map&lt;uid, htw { Ride, id }&gt;, f2: map&lt;uid, erreur&gt; }</c>.</item>
    /// <item><c>hsn { f1: hqh lieu, f2: id }</c> → <c>hti { f1: map&lt;id, résultat&gt; }</c> : la monture revient en objet dans le sac.</item>
    /// <item><c>huh { f1: id, f2: hqh destination, f3: huf, f4: texte }</c> → <c>hur { f1: hup, f2: map&lt;id, résultat&gt; }</c>.</item>
    /// <item><c>hut { f1: id, f2: hqh, f3: nom }</c> → <c>hqp { f1: résultat }</c>.</item>
    /// </list>
    /// Les réponses partent en racine 3 avec l'id de la demande (<see cref="ConnectionProtocol.Answer"/>).
    /// Relevé avec le vrai jeu (30/11/2026, menus de la fenêtre d'élevage et de l'inventaire) : <c>hqh</c> 1 = étable,
    /// 0 = enclos ; dans <c>huh</c>, f2 est la DESTINATION (étable → enclos : f2 = 0 ; enclos → étable : f2 = 1) et f3
    /// vaut 0 ; l'origine d'une monture se lit donc en base, jamais dans le message. Un résultat 0 = réussi, 1 = refusé
    /// (le client garde alors la monture où elle était). Chaque demande est notée avec ses champs bruts (<c>[Montures] Ride …</c>).
    /// L'identifiant d'une monture est son n° de la table <c>Rides</c>, en texte ; à la lecture, seuls ses chiffres comptent.
    /// </remarks>
    internal sealed class RideHandler : IDeclareMessages
    {
        internal const string OpOuvrir = "hqx", OpEtable = "huz";
        internal const string OpDeposer = "hse", OpDeposee = "hty";
        internal const string OpRetirer = "hsn", OpRetiree = "hti";
        internal const string OpDeplacer = "huh", OpDeplacee = "hur";
        internal const string OpRenommer = "hut", OpRenommee = "hqp";

        internal const int Reussi = 0, Refuse = 1;

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(OpOuvrir, "élevage : ouvrir la fenêtre et lister l'étable", OuvrirAsync);
            yield return new RouteMessage(OpDeposer, "élevage : déposer des montures du sac à l'étable", DeposerAsync);
            yield return new RouteMessage(OpRetirer, "élevage : reprendre des montures de l'étable dans le sac", RetirerAsync);
            yield return new RouteMessage(OpDeplacer, "élevage : déplacer des montures (étable, enclos, sac)", DeplacerAsync);
            yield return new RouteMessage(OpRenommer, "élevage : renommer une monture", RenommerAsync);
        }

        // ── Lieux ─────────────────────────────────────────────────────────────────────────────────

        /// <summary><c>hqh</c> (lieu de l'élevage) : 1 = étable, 0 = enclos (relevé avec le vrai jeu).</summary>
        internal static string LieuDe(long hqh) => hqh == 1 ? LieuMonture.Etable : LieuMonture.Enclos;

        /// <summary>L'identifiant d'une monture pour le client : son n° de la table <c>Rides</c>.</summary>
        internal static string IdDe(Monture m) => m.Id.ToString(CultureInfo.InvariantCulture);

        /// <summary>Le n° d'une monture dans un identifiant reçu (ses chiffres) ; 0 s'il n'y en a pas.</summary>
        internal static long NumeroDe(string? id)
        {
            var chiffres = new string((id ?? "").Where(char.IsAsciiDigit).ToArray());
            return chiffres.Length is > 0 and <= 18 && long.TryParse(chiffres, NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : 0;
        }

        // ── Lire les demandes ─────────────────────────────────────────────────────────────────────

        internal static List<string> Textes(byte[] corps, int champ)
            => ProtoMessage.Parse(corps).Fields.Where(f => f.FieldNumber == champ && f.WireType == 2)
                           .Select(f => Encoding.UTF8.GetString(f.BytesValue)).ToList();

        internal static string? Texte(byte[] corps, int champ) => Textes(corps, champ).FirstOrDefault();

        /// <summary>Les champs bruts d'une demande, pour le journal (n=valeur ; texte entre guillemets).</summary>
        internal static string Brut(byte[] corps)
        {
            try
            {
                return string.Join(" ", ProtoMessage.Parse(corps).Fields.Select(f => f.WireType == 0
                    ? $"f{f.FieldNumber}={f.VarIntValue}"
                    : $"f{f.FieldNumber}=\"{Encoding.UTF8.GetString(f.BytesValue).Replace("\n", " ")}\""));
            }
            catch { return "(illisible)"; }
        }

        private static byte[] Corps(ContexteMessage c) => ConnectionProtocol.ReadPayload(c.Payload, c.Type) ?? Array.Empty<byte>();

        private static Task RepondreAsync(ContexteMessage c, string op, Pb corps)
            => c.EnvoyerAsync(ConnectionProtocol.Answer(op, corps.Build(), ConnectionProtocol.RequestId(c.Payload)));

        /// <summary>
        /// Les pods du sac (<c>iun</c>), après un objet parti par la fenêtre d'élevage : c'est ce message qui rafraîchit le petit
        /// inventaire collé à la fenêtre (relevé en jeu le 30/11/2026, étape D1b-293 : <c>ivj</c> ou <c>ium</c> seuls ne le font pas).
        /// </summary>
        internal static Task PodsAsync(ContexteMessage c)
            => c.EnvoyerAsync(ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(0, PodsPersonnage.Max(c.Session.State))));

        private static async Task DireAsync(ContexteMessage c, string texte)
        {
            if (string.IsNullOrEmpty(texte)) return;
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
        }

        // ── La monture (hqu) ──────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Une monture pour le client (<c>hqu</c>, champs lus par D1b-271 dans <c>mk.md</c>). Sens supposés : f1 XP
        /// (le seul champ long du client), f3 niveau, f4 mâle (le client l'inverse en sexe), f5 nom, f6 jauges
        /// (amour 0, maturité 1, endurance 2 : relevé en jeu), f7 fertile, f8 capacités (3823 → 0 … 3828 → 5), f9 reproductions,
        /// f10 sénile, f11 sérénité (relevé en jeu), f12 modèle.
        /// f2 : les effets de l'objet qu'elle deviendrait (bonus à son niveau).
        /// </summary>
        internal static Pb Ride(Monture m, string? effetsDuModele = null)
        {
            var r = Pb.New().VarIfNotZero(1, m.Xp);
            foreach (var e in ServiceMontures.VersObjet(m, effetsDuModele))
            {
                var entree = Effet(e);
                if (entree != null) r.Msg(2, entree);
            }
            r.VarIfNotZero(3, m.Niveau).VarIfNotZero(4, m.Sexe == 0 ? 1 : 0);
            if (!string.IsNullOrEmpty(m.Nom)) r.Str(5, m.Nom);
            // Jauges (hqg, relevé en jeu le 30/11/2026, D1b-293) : 0 = amour, 1 = maturité, 2 = endurance (n° de RideGauges − 1).
            foreach (var (type, valeur) in new[] { (0, m.Amour), (1, m.Maturite), (2, m.Endurance) })
                r.Msg(6, Pb.New().VarIfNotZero(1, valeur).VarIfNotZero(3, type));
            r.VarIfNotZero(7, m.Fertile ? 1 : 0);
            var capacites = m.Capacites.Select(x => (long)(x - ReglesMontures.EffetsCapacites[0]))
                             .Where(x => x >= 0 && x < ReglesMontures.EffetsCapacites.Length).Distinct().ToList();
            if (capacites.Count > 0) r.Packed(8, capacites);
            if (m.Reproductions != 0) r.Msg(9, Pb.New().VarIfNotZero(1, m.Reproductions));
            r.VarIfNotZero(10, m.Senile ? 1 : 0);
            r.VarIfNotZero(11, m.Serenite);   // la sérénité (relevé en jeu : « Sérénité : 1234 » dans la bulle de l'humeur)
            r.Var(12, m.Modele);
            return r;
        }

        /// <summary>Un effet d'objet comme dans l'inventaire (id en f11, valeur au champ de son type).</summary>
        internal static Pb? Effet(Equipment.ItemEffect e)
        {
            if (e.Effect <= 0) return null;
            if (!string.IsNullOrEmpty(e.Text)) return Pb.New().Str(1, e.Text).Var(11, e.Effect);
            var (champ, v1, v2, v3) = EffectFields.Shape(e.Effect, e.Value, e.DiceNum, e.DiceSide);
            if (champ == EffectFields.Skip) return null;
            var p = Pb.New();
            switch (champ)
            {
                case EffectFields.AsNumber: p.Var(4, v1); break;
                case EffectFields.AsRange: p.Msg(5, Pb.New().VarIfNotZero(1, v1).VarIfNotZero(2, v2)); break;
                case EffectFields.AsDice: p.Msg(6, Pb.New().VarIfNotZero(1, v1).VarIfNotZero(2, v2).VarIfNotZero(3, v3)); break;
            }
            return p.Var(11, e.Effect);
        }

        private static string? EffetsDuModele(int gid)
            => DatabaseManager.TryGetItemTemplateEffects(gid, out string e) ? e : null;

        /// <summary>Une monture pour le client, avec les bonus de son objet (étape D1b-293 : listes de l'enclos).</summary>
        internal static Pb RideComplet(Monture m) => Ride(m, EffetsDuModele(m.Objet));

        /// <summary>Une entrée de map protobuf : f1 clé, f2 valeur.</summary>
        private static Pb Entree(string cle, Pb valeur) => Pb.New().Str(1, cle).Msg(2, valeur);
        private static Pb Entree(string cle, long valeur) => Pb.New().Str(1, cle).Var(2, valeur);
        private static Pb Entree(long cle, Pb valeur) => Pb.New().Var(1, cle).Msg(2, valeur);
        private static Pb Entree(long cle, long valeur) => Pb.New().Var(1, cle).Var(2, valeur);

        /// <summary>La liste de l'étable (<c>hux</c>) : f1 map id → Ride.</summary>
        internal static Pb ListeEtable(IEnumerable<Monture> montures)
        {
            var hux = Pb.New();
            foreach (var m in montures) hux.Msg(1, Entree(IdDe(m), Ride(m, EffetsDuModele(m.Objet))));
            return hux;
        }

        // ── Les gestes ────────────────────────────────────────────────────────────────────────────

        private static async Task OuvrirAsync(ContexteMessage c)
        {
            long perso = c.Session.CharacterId;
            var liste = MagasinMontures.DeLEtable(perso);
            Console.WriteLine($"[Montures] Ride {OpOuvrir} {Brut(Corps(c))} : étable ouverte par le personnage {perso}, {liste.Count} monture(s).");
            await RepondreAsync(c, OpEtable, Pb.New().Msg(2, ListeEtable(liste)));
        }

        private static async Task DeposerAsync(ContexteMessage c)
        {
            byte[] corps = Corps(c);
            var uids = Champs.Liste(corps, 1).Where(u => u > 0).Distinct().ToList();
            string lieu = LieuDe(Champs.Var(corps, 3));
            Console.WriteLine($"[Montures] Ride {OpDeposer} {Brut(corps)} : {uids.Count} objet(s) vers {lieu}.");
            var reponse = Pb.New();
            var partis = new List<long>();
            string dernier = "";
            using (SessionContext.Push(c.Session))
            {
                foreach (long uid in uids)
                {
                    var r = await ServiceMontures.DeposerObjetAsync(c.Session, uid, lieu, prevenirSac: false);
                    if (r.Monture != null)
                    {
                        reponse.Msg(1, Entree(uid, Pb.New().Msg(1, Ride(r.Monture, EffetsDuModele(r.Monture.Objet))).Str(2, IdDe(r.Monture))));
                        partis.Add(uid);
                    }
                    else { reponse.Msg(2, Entree(uid, Refuse)); dernier = r.Message; }
                }
            }
            await RepondreAsync(c, OpDeposee, reponse);
            // L'objet quitte le sac du client après la réponse (avant elle, le jeu le gardait affiché : relevé le 30/11/2026).
            foreach (long uid in partis)
                await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(uid)));
            if (partis.Count > 0) await PodsAsync(c);
            await DireAsync(c, dernier);
        }

        private static async Task RetirerAsync(ContexteMessage c)
        {
            byte[] corps = Corps(c);
            string lieu = LieuDe(Champs.Var(corps, 1));
            var ids = Textes(corps, 2);
            Console.WriteLine($"[Montures] Ride {OpRetirer} {Brut(corps)} : {ids.Count} monture(s) de {lieu} vers le sac.");
            var reponse = Pb.New();
            string dernier = "";
            using (SessionContext.Push(c.Session))
            {
                foreach (string id in ids.Distinct())
                {
                    long n = NumeroDe(id);
                    // Le lieu du message est noté ; la monture est cherchée à l'étable comme à l'enclos.
                    var r = n > 0 ? await ServiceMontures.RetirerMontureAsync(c.Session, n, null)
                                  : new ServiceMontures.ResultatEtable("", Refus: ServiceMontures.RefusEtable.Inconnue);
                    bool ok = r.Refus == ServiceMontures.RefusEtable.Aucun;
                    reponse.Msg(1, Entree(id, ok ? Reussi : Refuse));
                    if (!ok) dernier = r.Message;
                }
            }
            await RepondreAsync(c, OpRetiree, reponse);
            await DireAsync(c, dernier);
        }

        private static async Task DeplacerAsync(ContexteMessage c)
        {
            byte[] corps = Corps(c);
            var ids = Textes(corps, 1);
            string vers = LieuDe(Champs.Var(corps, 2));
            Console.WriteLine($"[Montures] Ride {OpDeplacer} {Brut(corps)} : {ids.Count} monture(s) vers {vers}.");
            var resultats = Pb.New();
            var reponse = Pb.New();
            string dernier = "";
            int faits = 0;
            using (SessionContext.Push(c.Session))
            {
                foreach (string id in ids.Distinct())
                {
                    long n = NumeroDe(id);
                    ServiceMontures.ResultatEtable r;
                    if (n <= 0) r = new("", Refus: ServiceMontures.RefusEtable.Inconnue);
                    else r = ServiceMontures.Deplacer(c.Session.CharacterId, c.Session.State.Language, n, null, vers);
                    bool ok = r.Refus == ServiceMontures.RefusEtable.Aucun;
                    if (ok) faits++; else dernier = r.Message;
                    reponse.Msg(2, Entree(id, ok ? Reussi : Refuse));
                }
            }
            reponse.Msg(1, resultats);
            await RepondreAsync(c, OpDeplacee, reponse);
            await DireAsync(c, faits == 0 ? dernier : "");
        }

        private static async Task RenommerAsync(ContexteMessage c)
        {
            byte[] corps = Corps(c);
            string? id = Texte(corps, 1);
            string? nom = Texte(corps, 3);
            Console.WriteLine($"[Montures] Ride {OpRenommer} {Brut(corps)}.");
            long n = NumeroDe(id);
            var r = n > 0 ? ServiceMontures.Renommer(c.Session.CharacterId, c.Session.State.Language, n, nom)
                          : new ServiceMontures.ResultatEtable("", Refus: ServiceMontures.RefusEtable.Inconnue);
            bool ok = r.Refus == ServiceMontures.RefusEtable.Aucun;
            await RepondreAsync(c, OpRenommee, Pb.New().VarIfNotZero(1, ok ? Reussi : Refuse));
            if (!ok) await DireAsync(c, r.Message);
        }
    }
}
