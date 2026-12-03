using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.VentePnj
{
    /// <summary>
    /// Vendre à un PNJ marchand (étape D1b-29) : l'onglet « Vendre » de la fenêtre du marchand.
    ///
    /// Lu dans le client 3.6.10.11 (frame <c>emq</c>, la même que l'achat <c>kea</c>) :
    /// <list type="bullet">
    /// <item><c>kdh { f1: uid, f2: quantité }</c> : un objet, vendu sans fenêtre de confirmation
    /// (<c>NpcStoreUi.OnBuySellItem</c>) ;</item>
    /// <item><c>kem { f1: kej (vide), f2 (répété): kek { f1: quantité, f2: uid } }</c> : plusieurs
    /// objets, après la fenêtre de confirmation ou « Tout vendre »
    /// (<c>ConfirmSellPopupUi.OnSellItem</c>, <c>NpcStoreUi.OnSellAllItem</c>).</item>
    /// </list>
    /// Le prix : <see cref="PrixRachat"/>. Tout passe par la garde des transactions (D1b-02).
    /// </summary>
    public static class VentesPnj
    {
        /// <summary>Vendre un objet.</summary>
        public const string VendreUn = "kdh";

        /// <summary>Vendre plusieurs objets.</summary>
        public const string VendrePlusieurs = "kem";

        /// <summary>Le PNJ marchand ouvert est-il encore là (même carte) ?</summary>
        public static bool MarchandOuvert(GameSession s)
            => s.State.OpenNpcShopId != 0 && Npcs.Find(s.State.MapId, s.State.OpenNpcShopId) != null;

        /// <summary>kdh : un couple (uid, quantité).</summary>
        public static List<(long A, long B)> LireUn(byte[] kdh)
        {
            long a = 0, b = 0;
            foreach (var f in ProtoMessage.Parse(kdh).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) a = f.VarIntValue;
                else if (f.FieldNumber == 2) b = f.VarIntValue;
            }
            return new List<(long, long)> { (a, b) };
        }

        /// <summary>kem : un couple (uid, quantité) par kek.</summary>
        public static List<(long A, long B)> LirePlusieurs(byte[] kem)
        {
            var liste = new List<(long, long)>();
            foreach (var f in ProtoMessage.Parse(kem).Fields)
            {
                if (f.FieldNumber != 2 || f.WireType != 2) continue;
                long quantite = 0, uid = 0;
                foreach (var g in ProtoMessage.Parse(f.BytesValue).Fields)
                {
                    if (g.WireType != 0) continue;
                    if (g.FieldNumber == 1) quantite = g.VarIntValue;
                    else if (g.FieldNumber == 2) uid = g.VarIntValue;
                }
                liste.Add((uid, quantite));
            }
            return liste;
        }

        public static Task VendreUnAsync(ContexteMessage c)
        {
            byte[]? corps = ConnectionProtocol.ReadPayload(c.Payload, VendreUn);
            return corps == null ? Task.CompletedTask : VendreAsync(c, LireUn(corps));
        }

        public static Task VendrePlusieursAsync(ContexteMessage c)
        {
            byte[]? corps = ConnectionProtocol.ReadPayload(c.Payload, VendrePlusieurs);
            return corps == null ? Task.CompletedTask : VendreAsync(c, LirePlusieurs(corps));
        }

        /// <summary>La vente elle-même.</summary>
        public static async Task VendreAsync(ContexteMessage c, IReadOnlyList<(long A, long B)> demandes)
        {
            var s = c.Session;
            if (demandes.Count == 0 || !s.HasCharacter) return;

            if (!MarchandOuvert(s))
            {
                Console.WriteLine($"[VentePnj] Perso {s.CharacterId} : vente sans marchand ouvert sur la carte {s.State.MapId}.");
                return;
            }
            int npc = s.State.OpenNpcShopNpcId;
            if (TokenShops.Of(npc) != null)
            {
                // Un marchand qui vend contre des fiches ne rachète pas contre des kamas : rien n'est fait.
                Console.WriteLine($"[VentePnj] Perso {s.CharacterId} : le marchand {npc} vend contre des fiches, il ne rachète pas.");
                return;
            }

            var magasin = MagasinVente.Actuel;
            var (lignes, rejets) = magasin.Preparer(s.CharacterId, demandes, PrixRachat.De);
            foreach (var r in rejets)
                Console.WriteLine($"[VentePnj] Perso {s.CharacterId} : ({r.A}, {r.B}) refusé, {r.Motif}.");
            if (lignes.Count == 0) return;

            long total = lignes.Sum(l => l.Total);
            var tx = new Transaction(GenreTransaction.VentePnj, new Partie(s.AccountId, s.CharacterId), null,
                lignes.Select(l => new ObjetTransfere(l.Uid, l.Gid, l.Quantite, l.Effets)).ToList(), total);
            var verdict = GardeTransactions.Verifier(tx, s.State.Language);
            if (!verdict.Permis)
            {
                if (c.Stream != null) await GardeTransactions.DireAuJoueurAsync(c.Stream, verdict);
                else if (!string.IsNullOrEmpty(verdict.Texte))
                    await s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(verdict.Texte)));
                return;
            }

            long? apres = magasin.Appliquer(s.CharacterId, s.State.Kamas, lignes);
            if (apres == null)
            {
                Console.WriteLine($"[VentePnj] Perso {s.CharacterId} : un objet a bougé pendant la vente, rien n'est fait.");
                return;
            }
            s.State.Kamas = apres.Value;

            foreach (var l in lignes)
            {
                Equipment.Remove(l.Uid, l.Quantite);
                await c.EnvoyerAsync(l.Reste > 0
                    ? ConnectionProtocol.Push(Op.Ivj, ConnectionProtocol.BuildItemQuantity(l.Uid, l.Reste))
                    : ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(l.Uid)));
            }
            GardeTransactions.Conclure(tx);

            // « Vous avez gagné X kamas. », le nouveau total, les pods, puis le kdg vide que le
            // serveur officiel envoie après un achat (accusé de la boutique).
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildSystemMessage(
                ConnectionProtocol.KamasReceivedMessage, total.ToString())));
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(apres.Value)));
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Iun,
                ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max(s.State))));
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Kdg));

            try
            {
                ActivityJournal.Current.Write("pnj.vente", s.AccountId, s.CharacterId,
                    new { pnj = npc, kamas = total, objets = lignes.Select(l => new { l.Uid, l.Gid, l.Quantite, l.PrixUnitaire }).ToList() });
            }
            catch { }
            Console.WriteLine($"[VentePnj] Perso {s.CharacterId} : vendu au marchand {npc} " +
                              string.Join(", ", lignes.Select(l => $"{l.Gid} x{l.Quantite} à {l.PrixUnitaire}")) +
                              $" = {total} kamas ; il en a {apres.Value}.");
        }
    }

    /// <summary>Les deux messages de vente dans l'aiguillage : seulement marchand ouvert.</summary>
    internal sealed class RoutesVentePnj : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(VentesPnj.VendreUn, "PNJ marchand : vendre un objet", VentesPnj.VendreUnAsync);
            yield return new RouteMessage(VentesPnj.VendrePlusieurs, "PNJ marchand : vendre plusieurs objets", VentesPnj.VendrePlusieursAsync);
        }
    }
}
