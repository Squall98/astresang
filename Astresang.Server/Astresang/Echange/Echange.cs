using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Banque;
using Transfert = Astresang.Server.Ajouts.Banque.Transfert;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Echange
{
    /// <summary>Un échange entre deux joueurs, de la demande à la fin. Partagé par les deux connexions.</summary>
    public sealed class EchangeJoueurs
    {
        public EchangeJoueurs(GameSession demandeur, GameSession cible)
        {
            Demandeur = demandeur;
            Cible = cible;
            Carte = demandeur.MapId;
        }

        /// <summary>La carte de l'échange (étape D1b-67) : l'un des deux en change, l'échange s'annule.</summary>
        public long Carte { get; }

        public GameSession Demandeur { get; }
        public GameSession Cible { get; }

        /// <summary>La cible a accepté : la fenêtre est ouverte chez les deux.</summary>
        public bool Ouvert { get; set; }
        public bool Fini { get; set; }

        /// <summary>Ce que chacun met dans l'échange : uid → combien, dans l'ordre d'arrivée.</summary>
        public Dictionary<long, Dictionary<long, int>> Offres { get; } = new();
        public Dictionary<long, long> Kamas { get; } = new();
        public HashSet<long> Prets { get; } = new();

        /// <summary>Un seul des deux à la fois.</summary>
        public SemaphoreSlim Porte { get; } = new(1, 1);

        public GameSession Autre(GameSession moi) => moi.CharacterId == Demandeur.CharacterId ? Cible : Demandeur;
        public Dictionary<long, int> OffreDe(long perso) => Offres.TryGetValue(perso, out var o) ? o : Offres[perso] = new();
        public long KamasDe(long perso) => Kamas.TryGetValue(perso, out var k) ? k : 0;
    }

    /// <summary>L'échange de cette connexion (s'il y en a un).</summary>
    internal sealed class EtatEchange
    {
        public EchangeJoueurs? Courant { get; set; }
    }

    /// <summary>
    /// L'échange entre deux joueurs (étape D1b-14). Le sens de chaque message vient du client
    /// (lecture de ses gestionnaires avec REA : la fenêtre <c>ExchangeUI</c> et le service des
    /// échanges, notes dans <c>docs/banque-echange.md</c>) ; les messages d'objets, de kamas et de
    /// « prêt » sont ceux de la commission de forgemagie, déjà mesurés sur capture.
    ///
    ///   demander   C kbl { f1: l'autre, f3: 1 }        S kfz { f1: demandeur, f2: cible, f4: 1 } aux deux + hlm
    ///   refuser    C kla (l'un ou l'autre)            S khd { f3: 11 } aux deux
    ///   accepter   C kgi (la cible)                   S kha { f1: 1 } aux deux : la fenêtre s'ouvre
    ///   objet      C kcr { f1: ±n, f2: uid }          S kfb (entre) / kex (change) / kfs (sort), f2 « c'est l'autre » chez l'autre
    ///   kamas      C kee { f1: montant }              S ket { f1: montant, f3: c'est l'autre }
    ///   prêt       C kep { f1: oui/non, f2: étape }   S kgt { f3: oui, f4: qui } aux deux
    ///   fin        les deux prêts : l'échange se fait, S khd { f1: true, f3: 11 } + ivx + hlm à chacun
    ///
    /// Tout changement d'une offre remet les deux « prêts » à non (comme le jeu officiel : on ne valide
    /// jamais une offre qui a bougé). L'échange passe par la garde des transactions dans les deux sens
    /// (restrictions des deux comptes, objets liés) avant d'écrire quoi que ce soit.
    /// </summary>
    public static class Echanges
    {
        /// <summary>Le type « échange entre joueurs » de kbl, kfz et kha (lu dans le client : 1 ouvre la fenêtre d'échange).</summary>
        public const int TypeEchange = 1;

        public static EchangeJoueurs? De(GameSession session) => EtatModules.SiPresent<EtatEchange>(session)?.Courant;

        public static bool EstOuvert(GameSession s) => De(s) is { Ouvert: true, Fini: false };
        public static bool EnCours(GameSession s) => De(s) is { Fini: false };

        /// <summary>Cette connexion attend-elle de répondre à une demande ?</summary>
        public static bool AttendSaReponse(GameSession s)
            => De(s) is { Ouvert: false, Fini: false } e && e.Cible.CharacterId == s.CharacterId;

        private static Task Envoyer(GameSession s, string op, byte[] corps) => s.SendAsync(ConnectionProtocol.Push(op, corps));

        /// <summary>
        /// Le corps de chaque hlm de l'échange : les onglets d'inventaire (boîtes) de ce joueur. Le client
        /// refait tous ses onglets à chaque hlm ; vide, il les effaçait jusqu'à la reconnexion (étape
        /// D1b-88, même aide que l'atelier et la commande d'artisan, D1b-85).
        /// </summary>
        private static byte[] Onglets(GameSession s) => WorkshopHandler.Boxes(s.CharacterId);

        // ─── La demande ─────────────────────────────────────────────────────────────────────────

        /// <summary>kbl de type 1 : le joueur demande un échange (bot testeur, mod).</summary>
        public static async Task DemanderAsync(GameSession moi, byte[] payload)
        {
            byte[]? kbl = ConnectionProtocol.ReadPayload(payload, Op.Kbl);
            if (kbl == null) return;
            await DemanderAAsync(moi, Champs.Var(kbl, 1));
        }

        /// <summary>
        /// keu { f2: la cible } : « Proposer un échange » du menu du joueur dans le vrai client 3.6
        /// (étape D1b-206 ; journal du 24/11 : non géré, rien ne s'ouvrait). Mêmes refus, même suite que kbl.
        /// </summary>
        public static async Task DemanderParMenuAsync(GameSession moi, byte[] payload)
        {
            byte[]? keu = ConnectionProtocol.ReadPayload(payload, Op.Keu);
            if (keu == null) return;
            await DemanderAAsync(moi, Champs.Var(keu, 2));
        }

        /// <summary>La demande elle-même, quel que soit le message qui l'a portée.</summary>
        private static async Task DemanderAAsync(GameSession moi, long cible)
        {
            var autre = SessionRegistry.FindByCharacter(cible);

            string? pourquoi =
                autre == null || !autre.IsInWorld ? "absent"
                : cible == moi.CharacterId ? "soi-même"
                : autre.MapId != moi.MapId ? "pas sur la carte"
                : Occupe(moi) ? "déjà occupé (moi)"
                : Occupe(autre) ? "déjà occupé (l'autre)"
                : null;
            if (pourquoi != null)
            {
                Console.WriteLine($"[Échange] {moi.CharacterId} → {cible} : refusé, {pourquoi}.");
                await Envoyer(moi, Op.Hlm, Onglets(moi));
                return;
            }

            // Les restrictions des deux comptes, avant même d'ouvrir (compte gelé, 24 h…).
            var v = GardeTransactions.Verifier(new Transaction(GenreTransaction.Echange,
                new Partie(moi.AccountId, moi.CharacterId), new Partie(autre!.AccountId, autre.CharacterId),
                Array.Empty<ObjetTransfere>()), moi.State.Language);
            if (!v.Permis)
            {
                await Envoyer(moi, Op.Lqn, ConnectionProtocol.BuildNotice(v.Texte));
                await Envoyer(moi, Op.Hlm, Onglets(moi));
                return;
            }

            var e = new EchangeJoueurs(moi, autre);
            EtatModules.De<EtatEchange>(moi).Courant = e;
            EtatModules.De<EtatEchange>(autre).Courant = e;

            byte[] kfz = ProtocoleEchange.Demande(moi.CharacterId, autre.CharacterId);
            await Envoyer(moi, ProtocoleEchange.DemandeOp, kfz);
            await Envoyer(moi, Op.Hlm, Onglets(moi));
            await Envoyer(autre, ProtocoleEchange.DemandeOp, kfz);
            Console.WriteLine($"[Échange] {moi.CharacterId} demande un échange à {autre.CharacterId}.");
        }

        /// <summary>
        /// Occupé : en combat ou une fenêtre ouverte (échange, commande, banque, HDV, coffres, atelier, zaap…).
        /// Étape D1b-212 : le seul « occupé » du serveur, <see cref="Commun.Occupation"/>.
        /// </summary>
        public static bool Occupe(GameSession s) => Commun.Occupation.Occupe(s);

        /// <summary>kgi : la cible accepte, la fenêtre s'ouvre chez les deux.</summary>
        public static async Task AccepterAsync(GameSession moi)
        {
            var e = De(moi);
            if (e == null || e.Ouvert || e.Fini || e.Cible.CharacterId != moi.CharacterId) return;
            await e.Porte.WaitAsync();
            try
            {
                if (e.Fini) return;
                e.Ouvert = true;
                foreach (var s in new[] { e.Demandeur, e.Cible })
                    await Envoyer(s, ProtocoleEchange.OuvertureOp, ProtocoleEchange.Ouverture());
                // Les pods de chacun, chez lui et chez l'autre.
                foreach (var s in new[] { e.Demandeur, e.Cible })
                {
                    var (porte, max) = Pods(s);
                    await Envoyer(s, ProtocoleEchange.PodsOp, ProtocoleEchange.PodsModifies(porte, max, autre: false));
                    await Envoyer(e.Autre(s), ProtocoleEchange.PodsOp, ProtocoleEchange.PodsModifies(porte, max, autre: true));
                }
                Console.WriteLine($"[Échange] {e.Demandeur.CharacterId} et {e.Cible.CharacterId} : ouvert.");
            }
            finally { e.Porte.Release(); }
        }

        private static (long Porte, long Max) Pods(GameSession s)
        {
            using (SessionContext.Push(s))
                return (Equipment.PodsCargados(), Astresang.Server.Managers.PodsPersonnage.Max(s.State));
        }

        // ─── Objets et kamas ────────────────────────────────────────────────────────────────────

        /// <summary>kcr : un objet du sac entre dans l'offre (f1 &gt; 0) ou en sort (f1 &lt; 0).</summary>
        public static async Task ObjetAsync(GameSession moi, byte[] payload)
        {
            var e = De(moi);
            byte[]? kcr = ConnectionProtocol.ReadPayload(payload, Op.Kcr);
            if (e == null || !e.Ouvert || e.Fini || kcr == null) return;
            long delta = Champs.Var(kcr, 1);
            long uid = Champs.Var(kcr, 2);
            if (uid == 0 || delta == 0) return;

            await e.Porte.WaitAsync();
            try
            {
                if (e.Fini) return;
                if (await PoserAsync(e, moi, uid, delta, absolu: false, direRefus: true))
                    await PlusPretsAsync(e);
            }
            finally { e.Porte.Release(); }
        }

        /// <summary>
        /// Met l'offre de <paramref name="moi"/> pour cet objet à jour (sous la porte) et prévient les
        /// deux. <paramref name="absolu"/> : <paramref name="valeur"/> est la quantité voulue, sinon un
        /// ajout (±). Rend vrai si l'offre a bougé ; les « prêts » sont remis à non par l'appelant.
        /// </summary>
        private static async Task<bool> PoserAsync(EchangeJoueurs e, GameSession moi, long uid, long valeur, bool absolu, bool direRefus)
        {
            var item = Equipment.ByUid(uid);
            if (item == null || item.Position != Equipment.Bag)
            {
                Console.WriteLine($"[Échange] {moi.CharacterId} : {uid} n'est pas dans son sac.");
                return false;
            }
            var offre = e.OffreDe(moi.CharacterId);
            int avant = offre.TryGetValue(uid, out var a) ? a : 0;
            long voulu = Math.Clamp(absolu ? valeur : avant + valeur, 0, item.Quantity);
            int apres = (int)voulu;
            if (apres == avant) return false;

            if (apres > 0 && avant == 0)
            {
                // Un objet lié ne se pose même pas.
                var essai = new ObjetTransfere(uid, item.Template, apres, StockEchange.Actuel.Effets(moi.CharacterId, uid));
                var v = GardeTransactions.Verifier(new Transaction(GenreTransaction.Echange,
                    new Partie(moi.AccountId, moi.CharacterId), new Partie(e.Autre(moi).AccountId, e.Autre(moi).CharacterId),
                    new[] { essai }), moi.State.Language);
                if (!v.Permis)
                {
                    if (direRefus) await Envoyer(moi, Op.Lqn, ConnectionProtocol.BuildNotice(v.Texte));
                    return false;
                }
            }

            var autre = e.Autre(moi);
            if (apres == 0)
            {
                offre.Remove(uid);
                await Envoyer(moi, Op.Kfs, WorkshopProtocol.BuildRemoved(uid));
                await Envoyer(autre, Op.Kfs, WorkshopProtocol.BuildRemoved(uid, remote: true));
            }
            else if (avant == 0)
            {
                offre[uid] = apres;
                await Envoyer(moi, Op.Kfb, WorkshopProtocol.BuildAdded(item.Template, item.Effects, apres, uid, withFloat: false));
                await Envoyer(autre, Op.Kfb, WorkshopProtocol.BuildAdded(item.Template, item.Effects, apres, uid, withFloat: false, remote: true));
            }
            else
            {
                offre[uid] = apres;
                await Envoyer(moi, Op.Kex, WorkshopProtocol.BuildModified(item.Template, item.Effects, apres, uid));
                await Envoyer(autre, Op.Kex, WorkshopProtocol.BuildModified(item.Template, item.Effects, apres, uid, remote: true));
            }
            return true;
        }

        // ─── Tout transférer (étape D1b-67) ─────────────────────────────────────────────────────

        /// <summary>
        /// Les boutons « Transférer » de l'échange (lus dans le client, <c>docs/banque-echange.md</c>) :
        /// tout le sac, ce qui est déjà dans mon offre (même modèle), une liste (affichés ou
        /// sélectionnés), ou tout reprendre (<see cref="Transfert.ToutVersSac"/>). Chaque objet entre
        /// en entier ; un objet lié reste dans le sac (le joueur lit pourquoi une fois). Une seule
        /// remise à « pas prêt » à la fin. Rend le nombre d'objets dont l'offre a bougé.
        /// </summary>
        public static async Task<int> TransfererAsync(GameSession moi, Transfert quoi, IReadOnlyList<long>? liste = null)
        {
            var e = De(moi);
            if (e == null || !e.Ouvert || e.Fini) return 0;
            await e.Porte.WaitAsync();
            try
            {
                if (e.Fini) return 0;
                var offre = e.OffreDe(moi.CharacterId);
                List<(long Uid, long Combien)> cibles;
                if (quoi == Transfert.ToutVersSac)
                    cibles = offre.Keys.Select(u => (u, 0L)).ToList();
                else
                {
                    var sac = Equipment.All.Where(i => i.Position == Equipment.Bag).ToList();
                    var modeles = ModelesDeLOffre(offre);
                    IEnumerable<Equipment.Item> choisis = quoi switch
                    {
                        Transfert.ToutDuSac => sac,
                        Transfert.ExistantsDuSac => sac.Where(i => modeles.Contains(i.Template)),
                        Transfert.ListeDuSac => (liste ?? Array.Empty<long>()).Select(u => sac.FirstOrDefault(i => i.Uid == u)).OfType<Equipment.Item>(),
                        _ => Enumerable.Empty<Equipment.Item>(),
                    };
                    cibles = choisis.GroupBy(i => i.Uid).Select(g => (g.Key, (long)g.First().Quantity)).Take(Banque.Banque.TransfertMax()).ToList();
                }

                int bouges = 0;
                bool dit = false;
                foreach (var (uid, combien) in cibles)
                {
                    if (await PoserAsync(e, moi, uid, combien, absolu: true, direRefus: !dit)) bouges++;
                    else if (combien > 0) dit = true;
                }
                if (bouges > 0) await PlusPretsAsync(e);
                Console.WriteLine($"[Échange] {moi.CharacterId} : transfert {quoi}, {bouges} objet(s).");
                return bouges;
            }
            finally { e.Porte.Release(); }
        }

        /// <summary>Les modèles des objets déjà dans l'offre (sous la porte).</summary>
        private static HashSet<int> ModelesDeLOffre(Dictionary<long, int> offre)
            => offre.Keys.Select(Equipment.ByUid).OfType<Equipment.Item>().Select(i => i.Template).ToHashSet();

        // ─── Changement de carte (étape D1b-67) ─────────────────────────────────────────────────

        /// <summary>
        /// Le joueur arrive sur une carte (accroche <c>CarteAffichee</c>) : si ce n'est pas celle de son
        /// échange (ou de sa demande), l'échange s'annule chez les deux. Rien n'a encore été écrit : les
        /// objets et les kamas restent où ils sont.
        /// </summary>
        public static async Task CarteAfficheeAsync(GameSession s, long carte)
        {
            var e = De(s);
            if (e == null || e.Fini || carte == e.Carte) return;
            Console.WriteLine($"[Échange] {s.CharacterId} change de carte ({e.Carte} → {carte}) : échange avec {e.Autre(s).CharacterId} annulé.");
            await AnnulerAsync(s);
        }

        /// <summary>kee : les kamas que le joueur met dans l'échange (le montant total, pas un ajout).</summary>
        public static async Task KamasAsync(GameSession moi, byte[] payload)
        {
            var e = De(moi);
            byte[]? kee = ConnectionProtocol.ReadPayload(payload, Op.Kee);
            if (e == null || !e.Ouvert || e.Fini || kee == null) return;
            long montant = Math.Clamp(Champs.Var(kee, 1), 0, Math.Max(0, moi.State.Kamas));

            await e.Porte.WaitAsync();
            try
            {
                if (e.Fini || e.KamasDe(moi.CharacterId) == montant) return;
                e.Kamas[moi.CharacterId] = montant;
                await Envoyer(moi, ProtocoleEchange.KamasOp, ProtocoleEchange.KamasModifies(montant, autre: false));
                await Envoyer(e.Autre(moi), ProtocoleEchange.KamasOp, ProtocoleEchange.KamasModifies(montant, autre: true));
                await PlusPretsAsync(e);
            }
            finally { e.Porte.Release(); }
        }

        /// <summary>Une offre a bougé : personne n'est plus prêt.</summary>
        private static async Task PlusPretsAsync(EchangeJoueurs e)
        {
            foreach (long qui in e.Prets.ToList())
            {
                byte[] kgt = WorkshopProtocol.BuildReady(false, qui);
                await Envoyer(e.Demandeur, Op.Kgt, kgt);
                await Envoyer(e.Cible, Op.Kgt, kgt);
            }
            e.Prets.Clear();
        }

        // ─── Prêt, fin ──────────────────────────────────────────────────────────────────────────

        /// <summary>kep : prêt ou plus prêt. Les deux prêts : l'échange se fait.</summary>
        public static async Task PretAsync(GameSession moi, byte[] payload)
        {
            var e = De(moi);
            byte[]? kep = ConnectionProtocol.ReadPayload(payload, Op.Kep);
            if (e == null || !e.Ouvert || e.Fini || kep == null) return;
            bool pret = Champs.Var(kep, 1) != 0;

            bool conclure = false;
            await e.Porte.WaitAsync();
            try
            {
                if (e.Fini) return;
                // D1b-235 : la garde (code PIN, restrictions) se juge au « Valider » de chacun, sur sa propre offre.
                // Avant, des kamas posés n'étaient jugés qu'à la conclusion : le code PIN demandé à ce moment-là
                // annulait tout l'échange, alors qu'un objet posé le demande sans rien annuler.
                if (pret && !await GardeAuPretAsync(e, moi)) return;
                if (pret) e.Prets.Add(moi.CharacterId); else e.Prets.Remove(moi.CharacterId);
                byte[] kgt = WorkshopProtocol.BuildReady(pret, moi.CharacterId);
                await Envoyer(e.Demandeur, Op.Kgt, kgt);
                await Envoyer(e.Cible, Op.Kgt, kgt);
                conclure = e.Prets.Contains(e.Demandeur.CharacterId) && e.Prets.Contains(e.Cible.CharacterId);
                if (conclure) await ConclureAsync(e);
            }
            finally { e.Porte.Release(); }
        }

        /// <summary>
        /// La garde de l'offre d'un joueur qui valide (D1b-235). Refusée : il reçoit le texte (le code PIN à taper) et
        /// reste « pas prêt » ; l'échange reste ouvert. Appelé sous la porte.
        /// </summary>
        private static async Task<bool> GardeAuPretAsync(EchangeJoueurs e, GameSession moi)
        {
            var objets = StockEchange.Actuel.Lire(moi.CharacterId, e.OffreDe(moi.CharacterId));
            if (objets == null) return true;   // un objet parti : la conclusion le dira
            var autre = e.Autre(moi);
            var v = GardeTransactions.Verifier(new Transaction(GenreTransaction.Echange,
                new Partie(moi.AccountId, moi.CharacterId), new Partie(autre.AccountId, autre.CharacterId),
                objets, e.KamasDe(moi.CharacterId)), moi.State.Language);
            if (v.Permis) return true;
            await Envoyer(moi, Op.Lqn, ConnectionProtocol.BuildNotice(v.Texte));
            byte[] kgt = WorkshopProtocol.BuildReady(false, moi.CharacterId);
            await Envoyer(e.Demandeur, Op.Kgt, kgt);
            await Envoyer(e.Cible, Op.Kgt, kgt);
            Console.WriteLine($"[Échange] {moi.CharacterId} : « Valider » refusé, garde ({v.Motif}) ; l'échange reste ouvert.");
            return false;
        }

        /// <summary>Les deux sont prêts : on vérifie, on écrit, on prévient. Appelé sous la porte.</summary>
        private static async Task ConclureAsync(EchangeJoueurs e)
        {
            var a = e.Demandeur; var b = e.Cible;
            var stock = StockEchange.Actuel;
            var lusA = stock.Lire(a.CharacterId, e.OffreDe(a.CharacterId));
            var lusB = stock.Lire(b.CharacterId, e.OffreDe(b.CharacterId));
            IReadOnlyList<ObjetTransfere> objetsA = lusA ?? new List<ObjetTransfere>();
            IReadOnlyList<ObjetTransfere> objetsB = lusB ?? new List<ObjetTransfere>();
            long kamasA = e.KamasDe(a.CharacterId), kamasB = e.KamasDe(b.CharacterId);

            var txA = new Transaction(GenreTransaction.Echange, new Partie(a.AccountId, a.CharacterId), new Partie(b.AccountId, b.CharacterId), objetsA, kamasA);
            var txB = new Transaction(GenreTransaction.Echange, new Partie(b.AccountId, b.CharacterId), new Partie(a.AccountId, a.CharacterId), objetsB, kamasB);

            string? echec =
                a.MapId != e.Carte || b.MapId != e.Carte ? "plus sur la carte de l'échange"
                : a.State.IsInFight || b.State.IsInFight ? "en combat"
                : lusA == null || lusB == null ? "un objet n'est plus là"
                : kamasA > a.State.Kamas || kamasB > b.State.Kamas ? "pas assez de kamas"
                : null;
            if (echec == null)
            {
                var vA = GardeTransactions.Verifier(txA, a.State.Language);
                var vB = GardeTransactions.Verifier(txB, b.State.Language);
                if (!vA.Permis) { await Envoyer(a, Op.Lqn, ConnectionProtocol.BuildNotice(vA.Texte)); echec = "garde (" + vA.Motif + ")"; }
                else if (!vB.Permis) { await Envoyer(b, Op.Lqn, ConnectionProtocol.BuildNotice(vB.Texte)); echec = "garde (" + vB.Motif + ")"; }
            }

            StockEchange.Resultat? fait = null;
            if (echec == null)
            {
                fait = stock.Transferer(a.CharacterId, a.State.Kamas, objetsA, kamasA, b.CharacterId, b.State.Kamas, objetsB, kamasB);
                if (fait == null) echec = "écriture en base refusée";
            }

            if (echec != null)
            {
                Console.WriteLine($"[Échange] {a.CharacterId} et {b.CharacterId} : annulé, {echec}.");
                await FinirAsync(e, reussi: false);
                return;
            }

            // Les caches de chaque session suivent la base.
            a.State.Kamas = fait!.KamasA;
            b.State.Kamas = fait.KamasB;
            Appliquer(a, objetsA, fait.RecusParA);
            Appliquer(b, objetsB, fait.RecusParB);
            GardeTransactions.Conclure(txA with { Objets = objetsA });
            GardeTransactions.Conclure(txB with { Objets = objetsB });
            // Échange fait, pour le score des comptes suspects et les comptes liés (DP-26) : les deux comptes, ce qui a bougé.
            ActivityJournal.Current.Write("echange.fait", a.AccountId, a.CharacterId,
                new { autre = b.AccountId, autrePerso = b.CharacterId, objetsA = objetsA.Count, kamasA, objetsB = objetsB.Count, kamasB });
            Console.WriteLine($"[Échange] {a.CharacterId} donne {objetsA.Count} objet(s) et {kamasA} kamas, " +
                              $"{b.CharacterId} donne {objetsB.Count} objet(s) et {kamasB} kamas : fait.");
            await FinirAsync(e, reussi: true);
        }

        /// <summary>Le sac en mémoire d'une session : ce qu'elle a donné part, ce qu'elle reçoit arrive.</summary>
        private static void Appliquer(GameSession s, IReadOnlyList<ObjetTransfere> donnes, IReadOnlyList<ObjetTransfere> recus)
        {
            using (SessionContext.Push(s))
            {
                foreach (var o in donnes) Equipment.Remove(o.Uid, o.Quantite);
                // Une pile du sac qui a grandi (D1b-99) : Add ajoute la quantité à celle qui est en mémoire.
                foreach (var o in recus) Equipment.Add(o.Uid, o.Gid, o.Quantite, Equipment.Bag, o.Effets);
                try { GameState.SetInventory(DatabaseManager.LoadInventory(s.CharacterId)); } catch { }
            }
        }

        /// <summary>kla de l'un ou l'autre (ou départ) : l'échange s'arrête pour les deux.</summary>
        public static async Task AnnulerAsync(GameSession moi)
        {
            var e = De(moi);
            if (e == null) return;
            await e.Porte.WaitAsync();
            try
            {
                if (e.Fini) { EtatModules.Retirer<EtatEchange>(moi); return; }
                Console.WriteLine($"[Échange] {moi.CharacterId} ferme l'échange avec {e.Autre(moi).CharacterId}.");
                await FinirAsync(e, reussi: false);
            }
            finally { e.Porte.Release(); }
        }

        /// <summary>Ferme chez les deux. Sous la porte.</summary>
        private static async Task FinirAsync(EchangeJoueurs e, bool reussi)
        {
            e.Fini = true;
            foreach (var s in new[] { e.Demandeur, e.Cible })
            {
                if (EtatModules.SiPresent<EtatEchange>(s)?.Courant == e) EtatModules.Retirer<EtatEchange>(s);
                await Envoyer(s, Op.Khd, ProtocoleEchange.Fin(reussi));
                if (e.Ouvert)
                {
                    byte[] ivx;
                    using (SessionContext.Push(s)) ivx = ConnectionProtocol.BuildInventory();
                    await Envoyer(s, Op.Ivx, ivx);
                    if (reussi) await Envoyer(s, Op.Ivf, ConnectionProtocol.BuildKamas(s.State.Kamas));
                }
                await Envoyer(s, Op.Hlm, Onglets(s));
            }
        }

        /// <summary>Un joueur quitte le monde : son échange s'arrête.</summary>
        public static void Quitter(GameSession s)
        {
            if (De(s) == null) return;
            try { AnnulerAsync(s).GetAwaiter().GetResult(); }
            catch (Exception ex) { Console.WriteLine($"[Échange] Départ de {s.CharacterId} : {ex.Message}"); }
        }
    }

    /// <summary>Les messages propres à l'échange (les autres sont ceux de l'atelier : kfb, kex, kfs, kgt).</summary>
    public static class ProtocoleEchange
    {
        /// <summary>« X vous propose un échange » : kfz { f1: demandeur, f2: cible, f4: type }.</summary>
        public const string DemandeOp = "kfz";

        /// <summary>« L'échange commence » : kha { f1: type }.</summary>
        public const string OuvertureOp = "kha";

        /// <summary>Kamas posés : ket { f1: montant, f3: c'est l'autre }.</summary>
        public const string KamasOp = "ket";

        /// <summary>Pods : keq { f1, f2: c'est l'autre, f3 }.</summary>
        public const string PodsOp = "keq";

        public static byte[] Demande(long demandeur, long cible)
            => Pb.New().Var(1, demandeur).Var(2, cible).Var(4, Echanges.TypeEchange).Build();

        public static byte[] Ouverture() => Pb.New().Var(1, Echanges.TypeEchange).Build();

        public static byte[] KamasModifies(long montant, bool autre)
            => Pb.New().VarIfNotZero(1, montant).VarIfNotZero(3, autre ? 1 : 0).Build();

        /// <summary>
        /// keq : le client fait <c>OnExchangePodsModified(f3, f1, f2)</c> ; d'après l'ordre des arguments
        /// de son événement (celui de l'officiel : portés, maximum, c'est l'autre), f3 = portés et f1 = maximum.
        /// </summary>
        public static byte[] PodsModifies(long portes, long max, bool autre)
            => Pb.New().VarIfNotZero(1, max).VarIfNotZero(2, autre ? 1 : 0).VarIfNotZero(3, portes).Build();

        /// <summary>khd { f1: réussi, f3: 11 }.</summary>
        public static byte[] Fin(bool reussi) => Pb.New().VarIfNotZero(1, reussi ? 1 : 0).Var(3, 11).Build();
    }
}
