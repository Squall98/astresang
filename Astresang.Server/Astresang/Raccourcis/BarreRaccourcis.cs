using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Raccourcis
{
    /// <summary>
    /// La barre de raccourcis : retirer une case, échanger deux cases, vider la barre (étape D1b-213, défaut n° 14).
    /// </summary>
    /// <remarks>
    /// Lu dans le client 3.6.10.11 (carte du client et REA) :
    /// <list type="bullet">
    /// <item><c>iul { f1: barre, f2: case }</c> retire une case ; <c>iuv { f1: de, f2: vers, f3: barre }</c> échange deux
    /// cases ; <c>iuz { f1, f2 : barre }</c> est « Vider la barre » (<c>UIActionBar.ClearBarAction</c> remplit f2).</item>
    /// <item><c>ivr { f1: barre, f2: case }</c> : la case est vide (<c>eqq.bbhq</c> retire la case f2 de la barre 0) ;
    /// <c>ivk { f2: raccourci, f3: barre }</c> : la case est remplie (<c>eqq.bbhp</c> lit f3 puis le f2 du raccourci).</item>
    /// </list>
    /// Barre 0 : les objets (<see cref="BarraDeObjetos"/>, raccourcis gardés tels quels) ; barre 1 : les sorts
    /// (<see cref="SpellChoices"/>). Un sort retiré reste appris et ne revient plus tout seul sur la barre.
    /// <c>iur</c> n'est pas un message de barre (il porte un objet : genre, uid, quantité) : il n'est pas routé ici.
    /// </remarks>
    public static class BarreRaccourcis
    {
        public const int BarreObjets = 0;

        public static int BarreSorts => ConnectionProtocol.SpellBar;

        /// <summary>Ce que le serveur répond : code du message et corps, dans l'ordre.</summary>
        public sealed record Envoi(string Op, byte[] Corps);

        // ─── Lecture des demandes ─────────────────────────────────────────────────────────────

        public static (int Barre, int Case) LireRetrait(byte[]? iul)
        {
            int barre = 0, cas = 0;
            foreach (var f in ProtoMessage.Parse(iul ?? Array.Empty<byte>()).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) barre = (int)f.VarIntValue;
                else if (f.FieldNumber == 2) cas = (int)f.VarIntValue;
            }
            return (barre, cas);
        }

        public static (int De, int Vers, int Barre) LireEchange(byte[]? iuv)
        {
            int de = 0, vers = 0, barre = 0;
            foreach (var f in ProtoMessage.Parse(iuv ?? Array.Empty<byte>()).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) de = (int)f.VarIntValue;
                else if (f.FieldNumber == 2) vers = (int)f.VarIntValue;
                else if (f.FieldNumber == 3) barre = (int)f.VarIntValue;
            }
            return (de, vers, barre);
        }

        /// <summary>La barre à vider : f2 (celui que remplit le client), sinon f1.</summary>
        public static int LireVidage(byte[]? iuz)
        {
            int f1 = 0, f2 = 0;
            foreach (var f in ProtoMessage.Parse(iuz ?? Array.Empty<byte>()).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) f1 = (int)f.VarIntValue;
                else if (f.FieldNumber == 2) f2 = (int)f.VarIntValue;
            }
            return f2 != 0 ? f2 : f1;
        }

        // ─── Les réponses ─────────────────────────────────────────────────────────────────────

        public static byte[] CaseVidee(int barre, int cas) => Pb.New().VarIfNotZero(1, barre).VarIfNotZero(2, cas).Build();

        public static byte[] CaseRemplie(int barre, byte[] raccourci) => Pb.New().Bytes(2, raccourci).VarIfNotZero(3, barre).Build();

        /// <summary>Le raccourci d'un sort, comme dans l'itg : { f2: case, f6 { f2: sort } } (le poing : f6 vide).</summary>
        public static byte[] RaccourciDeSort(int cas, int sort)
        {
            var r = Pb.New().VarIfNotZero(2, cas);
            if (sort == FightProtocol.HechizoCuerpoACuerpo) r.EmptyMsg(6);
            else r.Msg(6, Pb.New().Var(2, sort));
            return r.Build();
        }

        // ─── La règle, sans réseau ni base ────────────────────────────────────────────────────

        /// <summary>Retire une case : toujours un ivr, même si elle était déjà vide (le client se cale dessus).</summary>
        public static List<Envoi> Retirer<T>(IDictionary<int, T> barre, int type, int cas)
        {
            barre.Remove(cas);
            return new List<Envoi> { new(Op.Ivr, CaseVidee(type, cas)) };
        }

        /// <summary>Échange deux cases : un ivk par case remplie, un ivr par case vide.</summary>
        public static List<Envoi> Echanger<T>(IDictionary<int, T> barre, int type, int de, int vers, Func<int, T, byte[]> raccourci)
        {
            bool aDe = barre.TryGetValue(de, out var contenuDe);
            bool aVers = barre.TryGetValue(vers, out var contenuVers);
            barre.Remove(de);
            barre.Remove(vers);
            if (aDe) barre[vers] = contenuDe!;
            if (aVers) barre[de] = contenuVers!;

            var envois = new List<Envoi>();
            foreach (int cas in de == vers ? new[] { de } : new[] { de, vers })
            {
                envois.Add(barre.TryGetValue(cas, out var c)
                    ? new Envoi(Op.Ivk, CaseRemplie(type, raccourci(cas, c)))
                    : new Envoi(Op.Ivr, CaseVidee(type, cas)));
            }
            return envois;
        }

        /// <summary>Vide la barre : un ivr par case remplie ; une barre déjà vide reçoit un itg vide.</summary>
        public static List<Envoi> Vider<T>(IDictionary<int, T> barre, int type)
        {
            var envois = barre.Keys.OrderBy(k => k).Select(k => new Envoi(Op.Ivr, CaseVidee(type, k))).ToList();
            barre.Clear();
            if (envois.Count == 0) envois.Add(new Envoi(Op.Itg, Pb.New().VarIfNotZero(2, type).Build()));
            return envois;
        }

        // ─── Les barres du personnage ─────────────────────────────────────────────────────────

        /// <summary>La barre de sorts telle que le jeu la voit (poing et sorts placés tout seuls compris).</summary>
        internal static Dictionary<int, int> BarreDeSorts(long compte)
        {
            var d = new Dictionary<int, int>();
            foreach (var (cas, sort) in FightSpellLayout.Current(GameState.Breed, GameState.CharacterLevel, compte).Bar) d[cas] = sort;
            return d;
        }

        /// <summary>
        /// Enregistre la barre de sorts après le geste : chaque case, et chaque sort appris qui n'y est plus devient
        /// « retiré ». Le poing n'est jamais gardé : il revient de lui-même dans la première case libre.
        /// </summary>
        internal static void EnregistrerSorts(IReadOnlyDictionary<int, int> avant, IReadOnlyDictionary<int, int> apres, long compte)
        {
            foreach (int cas in avant.Keys.Union(apres.Keys).Union(SpellChoices.Bar.Keys).ToList())
            {
                if (apres.TryGetValue(cas, out int sort) && sort != FightProtocol.HechizoCuerpoACuerpo) SpellChoices.PutInBar(cas, sort);
                else if (SpellChoices.Bar.ContainsKey(cas)) SpellChoices.PutInBar(cas, 0);
            }
            var poses = new HashSet<int>(apres.Values);
            foreach (var (sort, _) in FightSpellLayout.Current(GameState.Breed, GameState.CharacterLevel, compte).Spells)
                if (!poses.Contains(sort) && avant.Values.Contains(sort)) SpellChoices.Cacher(sort);
        }

        private static void EnregistrerObjets(long perso, IReadOnlyDictionary<int, byte[]> avant, IReadOnlyDictionary<int, byte[]> apres)
        {
            foreach (int cas in avant.Keys.Union(apres.Keys))
            {
                if (apres.TryGetValue(cas, out var r)) BarraDeObjetos.Guardar(perso, BarraDeObjetos.EnHueco(r, cas));
                else BarraDeObjetos.Quitar(perso, cas);
            }
        }

        /// <summary>Applique un geste à la bonne barre, l'enregistre et rend les réponses.</summary>
        internal static List<Envoi> Appliquer(GameSession s, int type,
            Func<Dictionary<int, int>, List<Envoi>> surSorts,
            Func<Dictionary<int, byte[]>, List<Envoi>> surObjets)
        {
            if (type == BarreSorts)
            {
                var avant = BarreDeSorts(s.AccountId);
                var apres = new Dictionary<int, int>(avant);
                var envois = surSorts(apres);
                EnregistrerSorts(avant, apres, s.AccountId);
                return envois;
            }
            if (type == BarreObjets)
            {
                long perso = s.State.CharacterId;
                var avant = BarraDeObjetos.PorHueco(perso);
                var apres = new Dictionary<int, byte[]>(avant);
                var envois = surObjets(apres);
                EnregistrerObjets(perso, avant, apres);
                return envois;
            }
            Console.WriteLine($"[Barre] Barre inconnue {type} : rien fait.");
            return new List<Envoi>();
        }

        // ─── Les routes ───────────────────────────────────────────────────────────────────────

        internal static async Task EnvoyerAsync(ContexteMessage c, IEnumerable<Envoi> envois)
        {
            foreach (var e in envois) await c.EnvoyerAsync(ConnectionProtocol.Push(e.Op, e.Corps));
        }

        public static Task RetirerAsync(ContexteMessage c)
        {
            var (type, cas) = LireRetrait(ConnectionProtocol.ReadPayload(c.Payload, Op.Iul));
            var envois = Appliquer(c.Session, type, b => Retirer(b, type, cas), b => Retirer(b, type, cas));
            Console.WriteLine($"[Barre] {c.Session.State.CharacterName} retire la case {cas} de la barre {type}.");
            return EnvoyerAsync(c, envois);
        }

        public static Task EchangerAsync(ContexteMessage c)
        {
            var (de, vers, type) = LireEchange(ConnectionProtocol.ReadPayload(c.Payload, Op.Iuv));
            var envois = Appliquer(c.Session, type,
                b => Echanger(b, type, de, vers, RaccourciDeSort),
                b => Echanger(b, type, de, vers, (cas, raccourci) => BarraDeObjetos.EnHueco(raccourci, cas)));
            Console.WriteLine($"[Barre] {c.Session.State.CharacterName} échange les cases {de} et {vers} de la barre {type}.");
            return EnvoyerAsync(c, envois);
        }

        public static Task ViderAsync(ContexteMessage c)
        {
            int type = LireVidage(ConnectionProtocol.ReadPayload(c.Payload, Op.Iuz));
            var envois = Appliquer(c.Session, type, b => Vider(b, type), b => Vider(b, type));
            Console.WriteLine($"[Barre] {c.Session.State.CharacterName} vide la barre {type} ({envois.Count} envoi(s)).");
            return EnvoyerAsync(c, envois);
        }
    }

    /// <summary>Les trois gestes de la barre, par l'aiguillage (étape D1b-213).</summary>
    internal sealed class RoutesBarreRaccourcis : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(Op.Iul, "barre de raccourcis : retirer une case", BarreRaccourcis.RetirerAsync);
            yield return new RouteMessage(Op.Iuv, "barre de raccourcis : échanger deux cases", BarreRaccourcis.EchangerAsync);
            yield return new RouteMessage(Op.Iuz, "barre de raccourcis : vider la barre", BarreRaccourcis.ViderAsync);
        }
    }
}
