using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Boites
{
    /// <summary>
    /// Les boîtes de rangement : les onglets d'inventaire que chaque joueur crée, nomme et remplit
    /// (onglets Box1 à Box8 du client, bouton « + » des onglets de l'inventaire ; étape D1b-27, décision IV.18).
    /// Gardées par personnage dans <c>world.db</c> (<see cref="MagasinBoites"/>), renvoyées à chaque entrée en jeu.
    ///
    /// Lu dans le client 3.6.10.11 par REA (service de l'inventaire <c>eqs</c>, gestionnaires <c>eqq</c> ;
    /// preuves dans le dossier de l'étape, <c>essais\rea\</c>) :
    ///   C→S hlx { f1 nom, f2 icône }                    créer (eqs.bbna)         → S→C hlp { f3 uuid } (vide = refusé)
    ///   C→S hme { f1 hls { f1 uuid, f2 nom, f3 icône } } nom ou icône (eqs.bbnd) → S→C hmd { f1 uuid }
    ///   C→S hlq { f1 uuid }                             supprimer (eqs.bbng)     → S→C hlr { f1 uuid } (vide = refusé)
    ///   C→S hmb { f1 [hmc { f1 uid, f2 uuid }] }        ranger des objets        → S→C hly { f3 [uid rangés] }
    ///   C→S hlz { f2 [hmc { f1 uid, f2 uuid }] }        sortir des objets        → S→C hlv { f1 [uid sortis] }
    ///   S→C hlm { f2 [hma { f1 hlw { f1 [uid] }, f2 hls }] }  toutes les boîtes (eqq RefreshTagsWhenContentReceived)
    /// Le client n'envoie qu'une demande à la fois et attend la réponse : on répond toujours (même refusé),
    /// sauf à une boîte qui n'est pas au personnage (seul un client trafiqué l'envoie).
    /// </summary>
    public static class ServiceBoites
    {
        public const string Creer = "hlx";
        public const string Modifier = "hme";
        public const string Supprimer = "hlq";
        public const string Ranger = "hmb";
        public const string Sortir = "hlz";

        public const string Liste = "hlm";
        public const string Creee = "hlp";
        public const string Modifiee = "hmd";
        public const string Supprimee = "hlr";
        public const string Rangees = "hly";
        public const string Sorties = "hlv";

        internal static readonly (string Op, string Quoi)[] Routes =
        {
            (Creer, "boîtes de rangement : créer une boîte"),
            (Modifier, "boîtes de rangement : nom ou icône d'une boîte"),
            (Supprimer, "boîtes de rangement : supprimer une boîte"),
            (Ranger, "boîtes de rangement : ranger des objets"),
            (Sortir, "boîtes de rangement : sortir des objets"),
        };

        // ── Lecture des demandes ──

        private static IEnumerable<ProtoField> Champs(byte[]? corps)
            => corps == null || corps.Length == 0 ? Enumerable.Empty<ProtoField>() : ProtoMessage.Parse(corps).Fields;

        internal static string Texte(byte[]? corps, int champ)
        {
            foreach (var f in Champs(corps))
                if (f.FieldNumber == champ && f.WireType == 2) return Encoding.UTF8.GetString(f.BytesValue);
            return "";
        }

        internal static long Nombre(byte[]? corps, int champ)
        {
            foreach (var f in Champs(corps))
                if (f.FieldNumber == champ && f.WireType == 0) return (long)f.VarIntValue;
            return 0;
        }

        internal static byte[]? SousMessage(byte[]? corps, int champ)
        {
            foreach (var f in Champs(corps))
                if (f.FieldNumber == champ && f.WireType == 2) return f.BytesValue;
            return null;
        }

        /// <summary>Les couples (uid, uuid) d'une liste de hmc, au champ donné.</summary>
        internal static List<(long Uid, string Uuid)> Couples(byte[]? corps, int champ)
        {
            var l = new List<(long, string)>();
            foreach (var f in Champs(corps))
                if (f.FieldNumber == champ && f.WireType == 2)
                    l.Add((Nombre(f.BytesValue, 1), Texte(f.BytesValue, 2)));
            return l;
        }

        /// <summary>Le nom tel qu'il sera gardé : sans espaces autour, coupé à la longueur permise ; "" = refusé.</summary>
        internal static string NomPropre(string nom)
        {
            string n = (nom ?? "").Trim();
            int max = ReglagesBoites.LongueurNomActuelle();
            return n.Length > max ? n.Substring(0, max) : n;
        }

        // ── Écriture des réponses ──

        internal static byte[] Boite_(Boite b)
            => Pb.New().Str(1, b.Uuid).Str(2, b.Nom).Var(3, b.Icone).Build();

        /// <summary>hlm : toutes les boîtes, avec les objets encore dans le sac.</summary>
        internal static byte[] ListeComplete(IEnumerable<Boite> boites, ISet<long>? sac = null)
        {
            var pb = Pb.New();
            foreach (var b in boites)
            {
                var hlw = Pb.New();
                foreach (long uid in b.Objets)
                    if (sac == null || sac.Contains(uid)) hlw.Var(1, uid);
                pb.Bytes(2, Pb.New().Bytes(1, hlw.Build()).Bytes(2, Boite_(b)).Build());
            }
            return pb.Build();
        }

        private static byte[] Uids(int champ, IEnumerable<long> uids)
        {
            var pb = Pb.New();
            foreach (long u in uids) pb.Var(champ, u);
            return pb.Build();
        }

        /// <summary>
        /// Traite une demande du client pour ce personnage ; rend la réponse (code, corps), ou null s'il ne
        /// faut rien répondre. <paramref name="sac"/> = les uids de son sac (un objet d'ailleurs ne se range pas).
        /// </summary>
        public static (string Op, byte[] Corps)? Traiter(long perso, string op, byte[]? corps, ISet<long> sac)
        {
            switch (op)
            {
                case Creer:
                {
                    string nom = NomPropre(Texte(corps, 1));
                    int icone = (int)Nombre(corps, 2);
                    if (icone <= 0) icone = ReglagesBoites.IconeDepart;
                    if (nom.Length == 0 || MagasinBoites.De(perso).Count >= ReglagesBoites.MaximumActuel())
                    {
                        Console.WriteLine($"[Boîtes] Perso {perso} : création refusée (nom vide ou {ReglagesBoites.MaximumActuel()} boîtes déjà).");
                        return (Creee, Array.Empty<byte>());
                    }
                    var b = MagasinBoites.Creer(perso, Guid.NewGuid().ToString(), nom, icone);
                    Console.WriteLine($"[Boîtes] Perso {perso} : boîte « {b.Nom} » créée ({b.Uuid}, icône {b.Icone}, onglet {b.Rang + 1}).");
                    return (Creee, Pb.New().Str(3, b.Uuid).Build());
                }
                case Modifier:
                {
                    var hls = SousMessage(corps, 1);
                    string uuid = Texte(hls, 1);
                    var b = uuid.Length > 0 ? MagasinBoites.Une(perso, uuid) : null;
                    if (b == null)
                    {
                        Console.WriteLine($"[Boîtes] Perso {perso} : modifier {uuid} : pas une de ses boîtes, ignoré.");
                        return null;
                    }
                    string nom = NomPropre(Texte(hls, 2));
                    if (nom.Length == 0) nom = b.Nom;
                    int icone = (int)Nombre(hls, 3);
                    if (icone <= 0) icone = b.Icone;
                    MagasinBoites.Modifier(perso, uuid, nom, icone);
                    Console.WriteLine($"[Boîtes] Perso {perso} : boîte {uuid} = « {nom} », icône {icone}.");
                    return (Modifiee, Pb.New().Str(1, uuid).Build());
                }
                case Supprimer:
                {
                    string uuid = Texte(corps, 1);
                    bool fait = uuid.Length > 0 && MagasinBoites.Retirer(perso, uuid);
                    Console.WriteLine(fait
                        ? $"[Boîtes] Perso {perso} : boîte {uuid} supprimée."
                        : $"[Boîtes] Perso {perso} : suppression refusée ({uuid}).");
                    return (Supprimee, fait ? Pb.New().Str(1, uuid).Build() : Array.Empty<byte>());
                }
                case Ranger:
                {
                    var faits = new List<long>();
                    var siennes = MagasinBoites.De(perso).Select(x => x.Uuid).ToHashSet();
                    foreach (var g in Couples(corps, 1).GroupBy(c => c.Uuid))
                    {
                        if (!siennes.Contains(g.Key)) continue;
                        faits.AddRange(MagasinBoites.Ranger(g.Key, g.Select(c => c.Uid).Where(sac.Contains)));
                    }
                    Console.WriteLine($"[Boîtes] Perso {perso} : {faits.Count} objet(s) rangé(s).");
                    return (Rangees, Uids(3, faits));
                }
                case Sortir:
                {
                    var faits = new List<long>();
                    var siennes = MagasinBoites.De(perso).Select(x => x.Uuid).ToHashSet();
                    foreach (var g in Couples(corps, 2).GroupBy(c => c.Uuid))
                    {
                        if (!siennes.Contains(g.Key)) continue;
                        faits.AddRange(MagasinBoites.Sortir(g.Key, g.Select(c => c.Uid)));
                    }
                    Console.WriteLine($"[Boîtes] Perso {perso} : {faits.Count} objet(s) sorti(s) de leur boîte.");
                    return (Sorties, Uids(1, faits));
                }
                default:
                    return null;
            }
        }

        /// <summary>Le contenu de hlm pour ce personnage (boîtes + objets encore dans son sac).</summary>
        public static byte[] ContenuPour(long perso)
        {
            var sac = MagasinBoites.Sac(perso);
            MagasinBoites.Nettoyer(perso, sac);
            return ListeComplete(MagasinBoites.De(perso), sac);
        }

        // ── Réseau ──

        public static async Task RecevoirAsync(ContexteMessage m, string op)
        {
            if (!m.Session.HasCharacter) return;
            if (!ReglagesBoites.EstActif())
            {
                Console.WriteLine($"[Boîtes] Coupées par le réglage {ReglagesBoites.Actives} : {op} ignoré.");
                return;
            }
            var corps = ConnectionProtocol.ReadPayload(m.Payload, op);
            long id = ConnectionProtocol.RequestId(m.Payload);
            long perso = m.Session.CharacterId;
            var reponse = Traiter(perso, op, corps, MagasinBoites.Sac(perso));
            if (reponse is { } r) await m.EnvoyerAsync(ConnectionProtocol.Answer(r.Op, r.Corps, id));
        }

        /// <summary>À l'entrée en jeu : les boîtes du personnage (après le hlm vide de l'entrée, qu'il remplace).</summary>
        public static async Task EntreeAsync(GameSession s)
        {
            if (!s.HasCharacter || !ReglagesBoites.EstActif()) return;
            var corps = ContenuPour(s.CharacterId);
            await s.SendAsync(ConnectionProtocol.Push(Liste, corps));
            Console.WriteLine($"[Boîtes] Perso {s.CharacterId} : {MagasinBoites.De(s.CharacterId).Count} boîte(s) envoyée(s) (hlm).");
        }
    }
}
