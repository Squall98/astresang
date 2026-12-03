using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Echange;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Champs = Astresang.Server.Ajouts.Banque.Champs;
using Transfert = Astresang.Server.Ajouts.Banque.Transfert;

namespace Astresang.Server.Ajouts.Poubelles
{
    /// <summary>La poubelle qu'une connexion regarde.</summary>
    internal sealed class EtatPoubelle
    {
        public int Element { get; set; }
        public long Carte { get; set; }
    }

    /// <summary>
    /// Jeter dans une poubelle publique et y reprendre (étape D1b-129, INV-053). Mêmes messages que la banque
    /// et les coffres : <c>kcr</c> dans un sens ou dans l'autre selon l'endroit où est l'objet, les boutons
    /// « Transférer », <c>itd</c> / <c>itc</c> pour la poubelle, <c>iua</c> / <c>ivj</c> / <c>ium</c> pour le sac.
    /// </summary>
    /// <remarks>
    /// Une poubelle fait passer un objet d'un compte à un autre : tout passe par la garde des transactions
    /// (genre Coffre : restrictions, objets liés, code PIN), et jeter garde aussi la restriction « jeter ».
    /// Pas de kamas. Rien ne se vide tout seul : la durée officielle n'est pas connue.
    /// </remarks>
    public static class ServicePoubelles
    {
        internal static Func<IEnumerable<GameSession>> SessionsEnJeu { get; set; } = () => SessionRegistry.InWorld();

        /// <summary>La poubelle s'ouvre sur cet élément ; rend ce qu'elle contient.</summary>
        internal static List<HavenBagStore.StoredItem> Ouvrir(GameSession s, int element)
        {
            var etat = EtatModules.De<EtatPoubelle>(s);
            etat.Element = element;
            etat.Carte = s.State.MapId;
            try { return StockPoubelles.Actuel.Contenu(element); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Poubelles] Contenu de la poubelle {element} illisible : {ex.Message}");
                return new List<HavenBagStore.StoredItem>();
            }
        }

        internal static void Fermer(GameSession s) => EtatModules.Retirer<EtatPoubelle>(s);

        /// <summary>La poubelle ouverte de cette connexion, si elle est encore sur sa carte ; null sinon.</summary>
        internal static EtatPoubelle? Ouverte(GameSession s)
            => s.State.IsBinOpen && EtatModules.SiPresent<EtatPoubelle>(s) is { } e && e.Element != 0 && e.Carte == s.State.MapId
                ? e
                : null;

        public static async Task DeplacerAsync(ContexteMessage c)
        {
            byte[]? kcr = ConnectionProtocol.ReadPayload(c.Payload, Op.Kcr);
            var etat = Ouverte(c.Session);
            if (kcr == null || etat == null) return;
            long brut = Champs.Var(kcr, 1);
            long uid = Champs.Var(kcr, 2);
            if (uid == 0) return;
            // -1 voyage comme le plus grand varint : toute la pile.
            int quantite = brut < 0 || brut > int.MaxValue ? 0 : (int)brut;
            var (fait, refus) = await BougerAsync(c.Session, etat, uid, quantite, sens: null);
            await FinirAsync(c.Session, fait, refus);
        }

        public static async Task TransfererAsync(ContexteMessage c, string code, Transfert quoi)
        {
            var s = c.Session;
            var etat = Ouverte(s);
            if (etat == null) return;
            bool versPoubelle = quoi is Transfert.ToutDuSac or Transfert.ExistantsDuSac or Transfert.ListeDuSac;

            IEnumerable<(long Uid, int Quantite)> objets;
            if (ProtocoleTransfert.ListeBanque(code, c.Payload) is { } liste)
            {
                objets = liste;
            }
            else
            {
                var stock = StockPoubelles.Actuel;
                var sac = stock.Sac(s.CharacterId);
                var dedans = stock.Contenu(etat.Element);
                var enFace = (versPoubelle ? dedans : sac).Select(o => o.Gid).ToHashSet();
                bool seulementExistants = quoi is Transfert.ExistantsDuSac or Transfert.ExistantsVersSac;
                objets = (versPoubelle ? sac : dedans).Where(o => !seulementExistants || enFace.Contains(o.Gid)).Select(o => (o.Uid, 0));
            }

            bool fait = false;
            string? premierRefus = null;
            foreach (var (uid, quantite) in objets.GroupBy(o => o.Uid).Select(g => g.First())
                                                  .Take(Banque.Banque.TransfertMax()).ToList())
            {
                var (bouge, refus) = await BougerAsync(s, etat, uid, quantite, sens: versPoubelle);
                fait |= bouge;
                premierRefus ??= refus;
            }
            await FinirAsync(s, fait, premierRefus);
        }

        /// <param name="sens">Vrai : jeter. Faux : reprendre. Null : selon l'endroit où est l'objet.</param>
        internal static async Task<(bool Fait, string? Refus)> BougerAsync(GameSession s, EtatPoubelle etat, long uid, int quantite, bool? sens)
        {
            if (!ReglagesPoubelles.EstActif()) return (false, null);
            var stock = StockPoubelles.Actuel;
            string? langue = s.State.Language;

            var dedans = sens == true ? null : stock.Objet(etat.Element, uid);
            if (dedans != null)
            {
                var verdict = GardeTransactions.Verifier(TxReprise(s, dedans), langue);
                if (!verdict.Permis) return (false, verdict.Texte);

                var pris = stock.Reprendre(etat.Element, s.CharacterId, uid, quantite);
                if (!pris.Fait) return (false, TextesPoubelles.Get(langue, TextesPoubelles.DejaPris));

                var part = pris.Part!;
                await s.SendAsync(Objets.RegroupementPiles.Suivre(pris.Sac!, part.Gid, part.Quantity, part.Effects));
                await MontrerAsync(s, etat.Element, pris.Reste > 0 ? ArriveDedans(pris.DansLaPoubelle!) : PartDeLa(uid));
                GardeTransactions.Conclure(TxReprise(s, part));
                Console.WriteLine($"[Poubelles] {s.CharacterId} reprend {part.Quantity} × {part.Gid} (uid {uid}) " +
                                  $"de la poubelle {etat.Element} → sac {part.Uid} (pile de {pris.Sac!.Total}).");
                return (true, null);
            }

            var dansLeSac = sens == false ? null : stock.DansLeSac(s.CharacterId, uid);
            if (dansLeSac == null)
            {
                Console.WriteLine($"[Poubelles] {s.CharacterId} : {uid} n'est ni dans la poubelle {etat.Element} ni dans le sac (porté, ou déjà pris).");
                return (false, sens == true ? null : TextesPoubelles.Get(langue, TextesPoubelles.DejaPris));
            }

            if (Comptes.RestrictionsEnJeu.Refus(s.AccountId, ActionControlee.JeterDetruire, langue) is { } restreint)
                return (false, restreint);
            int n = quantite <= 0 || quantite > dansLeSac.Quantity ? dansLeSac.Quantity : quantite;
            var v = GardeTransactions.Verifier(TxJet(s, dansLeSac, n), langue);
            if (!v.Permis) return (false, v.Texte);

            var jete = stock.Jeter(etat.Element, s.CharacterId, uid, quantite, ReglagesPoubelles.NombreDePlaces());
            if (jete.Refus == StockPoubelles.Refus.Pleine) return (false, TextesPoubelles.Get(langue, TextesPoubelles.Pleine));
            if (!jete.Fait) return (false, null);

            var jetee = jete.Part!;
            Equipment.Remove(uid, jetee.Quantity);
            await s.SendAsync(Objets.PilesAffichees.Total(uid, jete.Reste));
            await MontrerAsync(s, etat.Element, ArriveDedans(jete.DansLaPoubelle!));
            GardeTransactions.Conclure(TxJet(s, jetee, jetee.Quantity));
            Console.WriteLine($"[Poubelles] {s.CharacterId} jette {jetee.Quantity} × {jetee.Gid} (uid {uid}) " +
                              $"dans la poubelle {etat.Element} → {jetee.Uid} (pile de {jete.DansLaPoubelle!.Quantity}).");
            return (true, null);
        }

        private static Transaction TxJet(GameSession s, HavenBagStore.StoredItem o, int quantite)
            => new(GenreTransaction.Coffre, new Partie(s.AccountId, s.CharacterId), null,
                   new[] { new ObjetTransfere(o.Uid, o.Gid, quantite, o.Effects) });

        private static Transaction TxReprise(GameSession s, HavenBagStore.StoredItem o)
            => new(GenreTransaction.Coffre, new Partie(0, 0), new Partie(s.AccountId, s.CharacterId),
                   new[] { new ObjetTransfere(o.Uid, o.Gid, o.Quantity, o.Effects) });

        private static byte[] ArriveDedans(HavenBagStore.StoredItem o)
            => ConnectionProtocol.Push(Op.Itd, ConnectionProtocol.BuildItemArrived(1, o));

        private static byte[] PartDeLa(long uid)
            => ConnectionProtocol.Push(Op.Itc, ConnectionProtocol.BuildItemGone(uid));

        /// <summary>Le changement, à celui qui agit et à tous ceux qui regardent la même poubelle.</summary>
        private static async Task MontrerAsync(GameSession moi, int element, byte[] trame)
        {
            await moi.SendAsync(trame);
            foreach (var autre in SessionsEnJeu().Where(x => !ReferenceEquals(x, moi) && Ouverte(x)?.Element == element).ToList())
            {
                try { await autre.SendAsync(trame); }
                catch (Exception ex) { Console.WriteLine($"[Poubelles] Mise à jour en direct ratée : {ex.Message}"); }
            }
        }

        private static async Task FinirAsync(GameSession s, bool fait, string? refus)
        {
            if (!string.IsNullOrEmpty(refus))
                await s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(refus)));
            if (fait)
                await s.SendAsync(ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(0, PodsPersonnage.Max(s.State))));
        }
    }

    /// <summary>Les messages de la poubelle dans l'aiguillage : seulement quand une poubelle est ouverte.</summary>
    internal sealed class RoutesPoubelles : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(Op.Kcr, "poubelle : jeter ou reprendre un objet", ServicePoubelles.DeplacerAsync)
            { Prend = c => ServicePoubelles.Ouverte(c.Session) != null };

            foreach (var (code, quoi, role) in ProtocoleTransfert.Codes)
            {
                var (k, q) = (code, quoi);
                yield return new RouteMessage(code, "poubelle : transférer " + role, c => ServicePoubelles.TransfererAsync(c, k, q))
                { Prend = c => ServicePoubelles.Ouverte(c.Session) != null };
            }
        }
    }
}
