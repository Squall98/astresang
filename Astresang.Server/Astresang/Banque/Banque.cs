using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Banque
{
    /// <summary>La banque ouverte de cette connexion (rien = fermée).</summary>
    internal sealed class EtatBanque
    {
        public bool Ouverte { get; set; }

        /// <summary>La carte où la banque a été ouverte (étape D1b-67 : changer de carte la ferme).</summary>
        public long Carte { get; set; }
    }

    /// <summary>La dernière carte où ce personnage a ouvert sa banque (étape D1b-73 : coffre de guilde chez le banquier).</summary>
    internal sealed class PassageBanque
    {
        public long Carte { get; set; }
    }

    /// <summary>
    /// La banque (étape D1b-14) : un coffre par COMPTE, ouvert chez un banquier, partagé par tous les
    /// personnages du compte. Le protocole est celui du coffre (mesuré sur le coffre d'une maison,
    /// <c>docs/world.md</c> § 3.4), avec les nombres mesurés pour la banque :
    ///
    ///   banquier   C ioy { « Je voudrais consulter mon coffre » }   S kld { 1 }
    ///   ouvrir     S kci { f1: 2147483647, f3: 16 }   S iwb { f1 (rep): les objets, f2: kamas de la banque }
    ///   objet      C kcr { f1: combien (-1 : la pile), f2: uid }
    ///              déposer : S ium (ou ivj : la quantité qui reste, D1b-73) + itd (ce qui arrive) + iun
    ///              retirer : S itc (ou itd : ce qui reste) + iua (ce qui arrive) + iun
    ///   kamas      C kee { f1: montant, positif = déposer, négatif = retirer }   S ivf (sac) + ivo (banque)
    ///   fermer     C kla   S khd { f3: 11 }
    ///
    /// <c>ivo</c> est le message que la fenêtre de la banque écoute pour ses kamas
    /// (<c>BankStorageUI.OnKamasUpdate</c>, lu dans le client) ; <c>iwb</c> f2 le même montant à
    /// l'ouverture (le client le passe avec la liste à l'inventaire de la banque).
    ///
    /// Tout passe par la garde des transactions (<see cref="GenreTransaction.Banque"/>) : un objet lié
    /// au personnage ne va pas à la banque ; lié au compte, si. Seuls les objets du sac bougent (pas
    /// ceux qu'on porte).
    /// </summary>
    public static class Banque
    {
        /// <summary>Le type de stockage de la banque dans kci (mesuré : 16 ; coffre de maison 4).</summary>
        public const int GenreStockage = 16;

        /// <summary>Le nombre de cases de la banque dans kci (mesuré : la plus grande valeur d'un int).</summary>
        public const int Cases = int.MaxValue;

        /// <summary>
        /// Les réponses « Je voudrais consulter mon coffre » des banquiers, relevées dans leurs
        /// modèles (NpcTemplates : réponses dont le texte est celui-là). Le banquier n'a qu'une
        /// action, parler (3) : c'est cette réponse qui ouvre la banque.
        /// </summary>
        public static readonly IReadOnlyDictionary<int, long[]> Banquiers = new Dictionary<int, long[]>
        {
            [100] = new long[] { 5422, 259, 2556, 64366, 64367 },        // Banquier
            [520] = new long[] { 5422, 259, 2556, 64360, 64361 },        // Orroha Neuw
            [522] = new long[] { 5422, 259, 2556, 15923, 15924, 64346, 64347 }, // Al Etsop
            [3516] = new long[] { 31177, 31176 },                         // Moneo
            [3597] = new long[] { 31688, 31686 },                         // Droopica
            [5653] = new long[] { 53419, 53420 },                         // Yendong
            [6374] = new long[] { 62360, 62362, 62361 },                  // Banquier brâkmarien
            [6394] = new long[] { 63534, 63535 },                         // Banquier bontarien
        };

        /// <summary>Ce PNJ est-il un banquier ?</summary>
        public static bool EstBanquier(int npcId) => Banquiers.ContainsKey(npcId);

        /// <summary>La réponse à mettre en tête de la conversation d'un banquier (une seule, la dernière de sa liste : celle de son propre dialogue).</summary>
        public static long[] RepliquesDuBanquier(int npcId)
            => Banquiers.TryGetValue(npcId, out var r) && r.Length > 0 ? new[] { r[^1] } : Array.Empty<long>();

        /// <summary>Cette réponse, chez ce PNJ, ouvre-t-elle la banque ?</summary>
        public static bool EstConsultation(int npcId, long reponse)
            => Banquiers.TryGetValue(npcId, out var r) && r.Contains(reponse);

        public static bool EstOuverte(GameSession session)
            => EtatModules.SiPresent<EtatBanque>(session)?.Ouverte == true;

        /// <summary>
        /// Le personnage a-t-il ouvert sa banque sur la carte où il est (le coffre de guilde s'ouvre
        /// chez un banquier, étape D1b-73) ? Gardé après la fermeture de la banque, oublié en changeant
        /// de carte.
        /// </summary>
        public static bool VientDeLaBanque(GameSession session)
            => EtatModules.SiPresent<PassageBanque>(session) is { Carte: > 0 } p && p.Carte == session.MapId;

        private static Transaction Tx(GameSession s, StockBanque.ObjetBanque? o, long kamas = 0)
            => new(GenreTransaction.Banque, new Partie(s.AccountId, s.CharacterId), new Partie(s.AccountId, 0),
                   o == null ? Array.Empty<ObjetTransfere>() : new[] { new ObjetTransfere(o.Uid, o.Gid, o.Quantite, o.Effets) },
                   kamas);

        // ─── Ouvrir, fermer ─────────────────────────────────────────────────────────────────────

        /// <summary>Ouvre la banque du compte (la conversation du banquier est déjà fermée).</summary>
        public static async Task OuvrirAsync(GameSession session)
        {
            if (session.AccountId <= 0 || !session.HasCharacter) return;
            if (Echange.Echanges.EnCours(session)) return;
            var stock = StockBanque.Actuel;
            var contenu = stock.Contenu(session.AccountId);

            // Le prix d'ouverture de l'officiel : 1 kama par objet différent du coffre, pris dans le
            // sac puis dans la banque (réglage banque.prix_par_objet).
            long prix = contenu.Count * PrixParObjet();
            var apres = stock.Payer(session.AccountId, session.CharacterId, session.State.Kamas, prix);
            if (apres == null)
            {
                await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(TextePasAssez(prix, session.State.Language))));
                Console.WriteLine($"[Banque] Compte {session.AccountId} : {prix} kamas pour ouvrir, pas assez.");
                return;
            }
            long kamas = apres.Value.Banque;
            if (prix > 0)
            {
                session.State.Kamas = apres.Value.Personnage;
                await session.SendAsync(ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(apres.Value.Personnage)));
            }
            var etat = EtatModules.De<EtatBanque>(session);
            etat.Ouverte = true;
            etat.Carte = session.MapId;
            EtatModules.De<PassageBanque>(session).Carte = session.MapId;

            await session.SendAsync(ConnectionProtocol.Push(Op.Kci, ProtocoleBanque.Ouverte()));
            await session.SendAsync(ConnectionProtocol.Push(Op.Iwb, ProtocoleBanque.Contenu(contenu, kamas)));
            Console.WriteLine($"[Banque] Compte {session.AccountId} (perso {session.CharacterId}) : ouverte, {contenu.Count} objet(s), {kamas} kamas, {prix} kamas payés.");
        }

        /// <summary>
        /// Le prix d'ouverture du coffre de ce compte, sans rien payer (1 kama par objet différent par défaut) : le
        /// « #1 » de la phrase du banquier (étape D1b-165). 0 pour un compte inconnu.
        /// </summary>
        public static long PrixOuverture(long compte)
            => compte <= 0 ? 0 : StockBanque.Actuel.Contenu(compte).Count * PrixParObjet();

        /// <summary>Le réglage du prix par objet (1 si les réglages ne sont pas chargés : tests).</summary>
        internal static long PrixParObjet()
        {
            try { return Math.Max(0, Reglages.ReglagesServeur.Entier(ReglagesBanque.PrixParObjet)); }
            catch { return 1; }
        }

        /// <summary>Le refus d'ouverture faute de kamas (phrase de <c>datos	extes_banque.json</c>, étape D1b-71).</summary>
        internal static string TextePasAssez(long prix, string? langue)
            => TextesBanque.Get(langue, "ouverture.pas_assez", prix);

        /// <summary>kla : la banque se ferme.</summary>
        public static async Task FermerAsync(GameSession session)
        {
            EtatModules.Retirer<EtatBanque>(session);
            await session.SendAsync(ConnectionProtocol.Push(Op.Khd, ConnectionProtocol.BuildShopClosed()));
        }

        // ─── Objets ─────────────────────────────────────────────────────────────────────────────

        /// <summary>kcr pendant que la banque est ouverte : le sens se lit à l'endroit où est l'objet.</summary>
        public static async Task DeplacerAsync(GameSession session, byte[] payload)
        {
            byte[]? kcr = ConnectionProtocol.ReadPayload(payload, Op.Kcr);
            if (kcr == null || !EstOuverte(session)) return;
            long brut = Champs.Var(kcr, 1);
            long uid = Champs.Var(kcr, 2);
            // -1 voyage comme le plus grand varint : toute la pile.
            int quantite = brut < 0 || brut > int.MaxValue ? 0 : (int)brut;
            if (uid == 0) return;
            if (await BougerAsync(session, uid, quantite, sens: null, refus: v => DireAsync(session, v)))
                await EnvoyerPodsAsync(session);
        }

        /// <summary>
        /// Un objet entre le sac et la banque. <paramref name="sens"/> : true = seulement s'il est dans
        /// le sac (vers la banque), false = seulement s'il est dans la banque (vers le sac), null = selon
        /// l'endroit où il est. Rend vrai si quelque chose a bougé. Les pods ne sont pas renvoyés ici.
        /// </summary>
        private static async Task<bool> BougerAsync(GameSession session, long uid, int quantite, bool? sens, Func<VerdictGarde, Task> refus)
        {
            var stock = StockBanque.Actuel;
            long compte = session.AccountId, perso = session.CharacterId;
            var dansLaBanque = sens == true ? null : stock.Objet(compte, uid);

            if (dansLaBanque != null)
            {
                // D1b-99 : la part retirée rejoint la pile identique du sac (réglage objets.regrouper_piles).
                var a = stock.Retirer(compte, perso, uid, quantite, regrouper: true);
                if (a == null) return false;
                long arrive = a.Uid;
                int part = quantite <= 0 || quantite >= dansLaBanque.Quantite ? dansLaBanque.Quantite : quantite;
                await session.SendAsync(Objets.RegroupementPiles.Suivre(a, dansLaBanque.Gid, part, dansLaBanque.Effets));
                var reste = stock.Objet(compte, uid);
                await session.SendAsync(reste != null
                    ? ConnectionProtocol.Push(Op.Itd, ConnectionProtocol.BuildItemArrived(1, Stocke(reste)))
                    : ConnectionProtocol.Push(Op.Itc, ConnectionProtocol.BuildItemGone(uid)));
                Console.WriteLine($"[Banque] Compte {compte} : retiré {uid} → sac {arrive}{(a.Regroupe ? $" (pile de {a.Total})" : "")}.");
                return true;
            }
            if (sens == false) return false;

            var dansLeSac = stock.DansLeSac(perso, uid);
            if (dansLeSac == null)
            {
                Console.WriteLine($"[Banque] Compte {compte} : {uid} n'est ni dans la banque ni dans le sac (porté ?).");
                return false;
            }
            int bouge = quantite <= 0 || quantite > dansLeSac.Quantite ? dansLeSac.Quantite : quantite;
            var v = GardeTransactions.Verifier(Tx(session, dansLeSac with { Quantite = bouge }), session.State.Language);
            if (!v.Permis) { await refus(v); return false; }

            long depose = stock.Deposer(compte, perso, uid, quantite, RegrouperPiles());
            if (depose == 0) return false;
            Equipment.Remove(uid, bouge);
            var arrivee = stock.Objet(compte, depose)!;
            await session.SendAsync(ConnectionProtocol.Push(Op.Itd, ConnectionProtocol.BuildItemArrived(1, Stocke(arrivee))));
            var resteSac = depose == uid ? null : stock.DansLeSac(perso, uid);
            // Le reste de la pile du sac : ivj (la quantité totale). iua l'ajoutait à ce que le jeu
            // affiche déjà (vu par D1b-17 : 37 blés, 10 déposés, le sac en montrait 64) ; corrigé D1b-73.
            await session.SendAsync(ResteDuSac(uid, resteSac));
            GardeTransactions.Conclure(Tx(session, arrivee with { Quantite = bouge }));
            Console.WriteLine($"[Banque] Compte {compte} : déposé {uid} ({bouge}) → banque {depose} (pile de {arrivee.Quantite}).");
            return true;
        }

        /// <summary>Ce que le sac montre après un dépôt : la quantité qui reste (ivj), ou l'objet parti (ium).</summary>
        internal static byte[] ResteDuSac(long uid, StockBanque.ObjetBanque? reste)
            => reste != null
                ? ConnectionProtocol.Push(Op.Ivj, ConnectionProtocol.BuildItemQuantity(uid, reste.Quantite))
                : ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(uid));

        internal static Task EnvoyerPodsAsync(GameSession session)
            => session.SendAsync(ConnectionProtocol.Push(Op.Iun,
                ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max(session.State))));

        // ─── Tout transférer (étape D1b-67) ─────────────────────────────────────────────────────

        /// <summary>
        /// Les boutons « Transférer » de la banque (lus dans le client, <c>docs/banque-echange.md</c>) :
        /// tout, ce qui existe déjà de l'autre côté, ou une liste (les objets affichés ou sélectionnés).
        /// Chaque objet passe par le même chemin qu'un double-clic (garde, uid, pile partagée) ; un
        /// objet refusé (lié) reste où il est, le joueur lit pourquoi une seule fois.
        /// </summary>
        public static async Task<int> TransfererAsync(GameSession session, Transfert quoi, IReadOnlyList<(long Uid, int Quantite)>? liste = null)
        {
            if (!EstOuverte(session)) return 0;
            var stock = StockBanque.Actuel;
            long compte = session.AccountId, perso = session.CharacterId;
            bool versBanque = quoi is Transfert.ToutDuSac or Transfert.ExistantsDuSac or Transfert.ListeDuSac;

            IEnumerable<(long Uid, int Quantite)> objets = quoi switch
            {
                Transfert.ToutDuSac => stock.Sac(perso).Select(o => (o.Uid, 0)),
                Transfert.ToutVersSac => stock.Contenu(compte).Select(o => (o.Uid, 0)),
                Transfert.ExistantsDuSac => Existants(stock.Sac(perso), stock.Contenu(compte)),
                Transfert.ExistantsVersSac => Existants(stock.Contenu(compte), stock.Sac(perso)),
                _ => liste ?? Array.Empty<(long, int)>(),
            };
            var choisis = objets.Where(o => o.Uid > 0).GroupBy(o => o.Uid).Select(g => g.First()).Take(TransfertMax()).ToList();

            bool dit = false;
            int bouges = 0;
            foreach (var (uid, quantite) in choisis)
            {
                bool fait = await BougerAsync(session, uid, Math.Max(0, quantite), sens: versBanque, refus: async v =>
                {
                    if (dit) return;
                    dit = true;
                    await DireAsync(session, v);
                });
                if (fait) bouges++;
            }
            if (bouges > 0) await EnvoyerPodsAsync(session);
            Console.WriteLine($"[Banque] Compte {compte} (perso {perso}) : transfert {quoi}, {bouges} / {choisis.Count} objet(s).");
            return bouges;
        }

        /// <summary>Les objets de <paramref name="depuis"/> dont le modèle est déjà de l'autre côté.</summary>
        private static IEnumerable<(long Uid, int Quantite)> Existants(IEnumerable<StockBanque.ObjetBanque> depuis, IEnumerable<StockBanque.ObjetBanque> vers)
        {
            var modeles = vers.Select(o => o.Gid).ToHashSet();
            return depuis.Where(o => modeles.Contains(o.Gid)).Select(o => (o.Uid, 0));
        }

        /// <summary>Le réglage « piles identiques regroupées » (oui si les réglages ne sont pas chargés : tests).</summary>
        internal static bool RegrouperPiles()
        {
            try { return Reglages.ReglagesServeur.Booleen(ReglagesBanque.RegrouperPiles); }
            catch { return true; }
        }

        /// <summary>Le réglage du nombre d'objets d'un transfert (800 si les réglages ne sont pas chargés : tests).</summary>
        internal static int TransfertMax()
        {
            try { return (int)Math.Clamp(Reglages.ReglagesServeur.Entier(ReglagesBanque.TransfertMax), 1, 100_000); }
            catch { return ReglagesBanque.TransfertMaxDefaut; }
        }

        /// <summary>Changer de carte ferme la banque (étape D1b-67).</summary>
        public static async Task CarteAfficheeAsync(GameSession session, long carte)
        {
            var etat = EtatModules.SiPresent<EtatBanque>(session);
            if (etat is not { Ouverte: true } || etat.Carte == carte) return;
            Console.WriteLine($"[Banque] Compte {session.AccountId} (perso {session.CharacterId}) : changement de carte ({etat.Carte} → {carte}), banque fermée.");
            await FermerAsync(session);
        }

        // ─── Kamas ──────────────────────────────────────────────────────────────────────────────

        /// <summary>kee pendant que la banque est ouverte : positif = déposer, négatif = retirer.</summary>
        public static async Task KamasAsync(GameSession session, byte[] payload)
        {
            byte[]? kee = ConnectionProtocol.ReadPayload(payload, Op.Kee);
            if (kee == null || !EstOuverte(session)) return;
            long montant = Champs.Var(kee, 1);
            if (montant == 0) return;

            var stock = StockBanque.Actuel;
            var apres = stock.BougerKamas(session.AccountId, session.CharacterId, session.State.Kamas, montant);
            if (apres == null)
            {
                Console.WriteLine($"[Banque] Compte {session.AccountId} : {montant} kamas refusés (pas assez).");
                return;
            }
            session.State.Kamas = apres.Value.Personnage;
            await session.SendAsync(ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(apres.Value.Personnage)));
            await session.SendAsync(ConnectionProtocol.Push(ProtocoleBanque.KamasBanque, ProtocoleBanque.Kamas(apres.Value.Banque)));
            GardeTransactions.Conclure(Tx(session, null, montant));
            Console.WriteLine($"[Banque] Compte {session.AccountId} : {(montant > 0 ? "déposé" : "retiré")} {Math.Abs(montant)} kamas ; sac {apres.Value.Personnage}, banque {apres.Value.Banque}.");
        }

        private static HavenBagStore.StoredItem Stocke(StockBanque.ObjetBanque o)
            => new() { Uid = o.Uid, Gid = o.Gid, Quantity = o.Quantite, Effects = o.Effets };

        private static Task DireAsync(GameSession session, VerdictGarde v)
            => string.IsNullOrEmpty(v.Texte) ? Task.CompletedTask
               : session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(v.Texte)));
    }

    /// <summary>
    /// Ce que demande un bouton « Transférer » (étape D1b-67). « DuSac » : du sac vers la banque (ou
    /// vers son offre d'échange) ; « VersSac » : l'inverse.
    /// </summary>
    public enum Transfert
    {
        ToutDuSac,
        ExistantsDuSac,
        ListeDuSac,
        ToutVersSac,
        ExistantsVersSac,
        ListeVersSac,
    }

    /// <summary>Les réglages de la banque (étape D1b-14).</summary>
    internal sealed class ReglagesBanque : Reglages.IDeclareReglages
    {
        public const string PrixParObjet = "banque.prix_par_objet";
        public const string TransfertMax = "banque.transfert_max";
        public const string RegrouperPiles = "banque.regrouper_piles";

        /// <summary>Le plafond du client : il n'envoie jamais plus de 800 objets d'un coup (lu dans le client).</summary>
        public const int TransfertMaxDefaut = 800;

        public IEnumerable<Reglages.Reglage> Declarer()
        {
            yield return Reglages.Reglage.Nombre(PrixParObjet, "Banque",
                "Prix d'ouverture du coffre en banque, en kamas par objet différent qu'il contient (officiel : 1 ; 0 = gratuit). Pris dans le sac, puis dans la banque.", 1, 0, 1_000_000);
            yield return Reglages.Reglage.Nombre(TransfertMax, "Banque",
                "Nombre d'objets au plus pour un bouton « Transférer » de la banque ou de l'échange (le client en envoie 800 au plus).", TransfertMaxDefaut, 1, 100_000);
            yield return Reglages.Reglage.OuiNon(RegrouperPiles, "Banque",
                "Un objet déposé s'ajoute à la pile identique déjà en banque (même objet, mêmes effets), comme l'officiel ; non = une pile de plus à chaque dépôt.", true);
        }
    }

    /// <summary>Les messages de la banque.</summary>
    public static class ProtocoleBanque
    {
        /// <summary>Les kamas de la banque (écoutés par la fenêtre de la banque).</summary>
        public const string KamasBanque = "ivo";

        /// <summary>kci { f1: cases, f3: 16 }.</summary>
        public static byte[] Ouverte() => Pb.New().Var(1, Banque.Cases).Var(3, Banque.GenreStockage).Build();

        /// <summary>iwb { f1 (rep) { f1: 63, f5: objet }, f2: kamas } : comme le coffre, avec les kamas.</summary>
        public static byte[] Contenu(IEnumerable<StockBanque.ObjetBanque> objets, long kamas)
        {
            // Le même corps d'objet que le coffre du havre-sac (BuildStorageContent), puis les kamas.
            var corps = ConnectionProtocol.BuildStorageContent(objets.Select(o => new HavenBagStore.StoredItem
            {
                Uid = o.Uid, Gid = o.Gid, Quantity = o.Quantite, Effects = o.Effets,
            }));
            var kamasPb = Pb.New().VarIfNotZero(2, kamas).Build();
            var tout = new byte[corps.Length + kamasPb.Length];
            Buffer.BlockCopy(corps, 0, tout, 0, corps.Length);
            Buffer.BlockCopy(kamasPb, 0, tout, corps.Length, kamasPb.Length);
            return tout;
        }

        /// <summary>ivo { f1: kamas de la banque }.</summary>
        public static byte[] Kamas(long kamas) => Pb.New().Var(1, kamas).Build();
    }

    /// <summary>Lecture d'un champ entier d'un message.</summary>
    internal static class Champs
    {
        public static long Var(byte[] corps, int champ)
        {
            foreach (var f in ProtoMessage.Parse(corps).Fields)
                if (f.FieldNumber == champ && f.WireType == 0) return f.VarIntValue;
            return 0;
        }

        /// <summary>
        /// Un champ répété d'entiers : rangé (« packed », le défaut de proto3) ou un par un. Les deux
        /// formes sont lues, dans l'ordre.
        /// </summary>
        public static List<long> Liste(byte[] corps, int champ)
        {
            var sortie = new List<long>();
            foreach (var f in ProtoMessage.Parse(corps).Fields)
            {
                if (f.FieldNumber != champ) continue;
                if (f.WireType == 0) { sortie.Add(f.VarIntValue); continue; }
                if (f.WireType != 2) continue;
                int p = 0;
                var b = f.BytesValue;
                while (p < b.Length)
                {
                    ulong v = 0;
                    int decalage = 0;
                    while (p < b.Length)
                    {
                        byte o = b[p++];
                        if (decalage < 64) v |= (ulong)(o & 0x7F) << decalage;
                        if ((o & 0x80) == 0) break;
                        decalage += 7;
                    }
                    sortie.Add((long)v);
                }
            }
            return sortie;
        }

        /// <summary>Les sous-messages d'un champ répété.</summary>
        public static List<byte[]> Messages(byte[] corps, int champ)
            => ProtoMessage.Parse(corps).Fields.Where(f => f.FieldNumber == champ && f.WireType == 2).Select(f => f.BytesValue).ToList();

        public static bool Existe(byte[] corps, int champ)
            => ProtoMessage.Parse(corps).Fields.Any(f => f.FieldNumber == champ);
    }
}

