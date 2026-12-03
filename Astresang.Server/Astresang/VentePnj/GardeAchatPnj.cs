using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Securite.Controles;

namespace Astresang.Server.Ajouts.VentePnj
{
    /// <summary>
    /// Les achats impossibles chez un PNJ marchand (étape D1b-129). Rejoué en compte normal le 22/11 : un
    /// <c>kea</c> de 18 446 744 073 709 552 livres à 500 kamas faisait déborder <c>prix × quantité</c> sous zéro,
    /// passait le contrôle des kamas et donnait 1,27 milliard de livres.
    /// </summary>
    /// <remarks>
    /// La route ne prend que l'achat impossible, et le refuse ; un achat normal suit son chemin
    /// (<c>NpcHandler.BuyAsync</c>). L'ancienne chaîne lit ses messages par recherche de texte : une trame
    /// dont le premier code n'est pas <c>kea</c> ne passe pas par ici. Le même contrôle est donc aussi dans
    /// <c>BuyAsync</c>, avec <see cref="Impossible"/> (étape D1b-129b).
    /// </remarks>
    public static class GardeAchatPnj
    {
        /// <summary>
        /// Pourquoi cet achat est impossible, ou null. Le total doit tenir dans les kamas (64 bits) ou, en
        /// fiches, dans une pile (32 bits), et la quantité sous la borne du serveur.
        /// </summary>
        public static string? Impossible(long quantite, long prixUnitaire, bool enFiches, long quantiteMax)
        {
            if (quantite <= 0) return null;     // déjà ignoré par l'achat
            if (quantite > quantiteMax) return $"quantité {quantite} au-dessus de {quantiteMax}";
            long totalMax = enFiches ? int.MaxValue : long.MaxValue;
            if (prixUnitaire > 0 && quantite > totalMax / prixUnitaire) return $"total de {quantite} × {prixUnitaire} trop grand";
            return null;
        }

        /// <summary>Le motif pour ce message, lu comme le lit l'achat (dernier champ gardé) ; null s'il est possible.</summary>
        internal static string? Motif(GameSession s, byte[] trame)
        {
            byte[]? kea = ConnectionProtocol.ReadPayload(trame, Op.Kea);
            if (kea == null) return null;
            int gid = 0;
            long quantite = 1;
            foreach (var f in ProtoMessage.Parse(kea).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) gid = (int)f.VarIntValue;
                else if (f.FieldNumber == 2) quantite = f.VarIntValue;
            }
            if (gid == 0 || quantite <= 0) return null;

            long max = ReglagesAchatPnj.QuantiteMax();
            if (quantite > max) return Impossible(quantite, 0, enFiches: false, max);
            var fiches = TokenShops.Of(s.State.OpenNpcShopNpcId);
            long prix = fiches == null ? NpcShops.PriceOf(gid) : TokenShops.PriceOf(fiches, gid);
            return Impossible(quantite, prix, fiches != null, max);
        }

        internal static Task RefuserAsync(ContexteMessage c)
        {
            Triches.Refuser("Achat chez un PNJ", Motif(c.Session, c.Payload) ?? "achat impossible");
            return Task.CompletedTask;
        }
    }

    /// <summary>Le réglage de la garde des achats.</summary>
    internal sealed class ReglagesAchatPnj : IDeclareReglages
    {
        public const string Cle = "pnj.achat_quantite_max";

        /// <summary>Large exprès : personne n'achète un million d'objets d'un coup, et le total tient encore en 32 bits.</summary>
        public const long Defaut = 1_000_000;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(Cle, "Boutiques des PNJ",
                "Quantité au plus en un achat chez un PNJ ; au-dessus, l'achat est refusé et noté comme une triche (garde contre les nombres qui débordent).",
                Defaut, 1, int.MaxValue);
        }

        internal static long QuantiteMax()
        {
            try { return Math.Clamp(ReglagesServeur.Entier(Cle), 1, int.MaxValue); }
            catch { return Defaut; }
        }
    }

    /// <summary>La garde dans l'aiguillage : elle ne prend que l'achat impossible.</summary>
    internal sealed class RoutesAchatPnj : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(Op.Kea, "PNJ marchand : achat impossible refusé", GardeAchatPnj.RefuserAsync)
            { Prend = c => GardeAchatPnj.Motif(c.Session, c.Payload) != null };
        }
    }
}
