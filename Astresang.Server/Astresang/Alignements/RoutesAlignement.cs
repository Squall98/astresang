using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Alignements
{
    /// <summary>
    /// L'interrupteur « JcJ » de la fiche d'alignement du jeu (étape D1b-245) : la fenêtre officielle à la
    /// place de <c>.ailes montrer|cacher</c>, qui reste en secours.
    /// </summary>
    /// <remarks>
    /// Lu dans le client 3.6.10.11 (carte du client + REA, <c>developpement\D1b-245-fenetres\essais\rea\</c>) :
    /// <c>AlignmentUi.OnPvPChange</c> (l'interrupteur <c>switch_jcj</c>) publie l'action <c>zn { bool }</c> ;
    /// <c>fhb.beyk</c> la traduit en <c>hnu { f1: bool }</c> envoyé au serveur (vrai = ailes déployées).
    /// Le serveur fait comme la commande (même perte d'honneur au repli, réglage <c>alignement.perte_ailes</c>),
    /// puis renvoie la fiche : l'interrupteur suit toujours l'état du serveur, même refusé (neutre, en combat).
    /// Vu en jeu le 28/11/2026 (Caractéristiques › Résumé › Alignement › Affrontements) : déployé puis replié, honneur
    /// 1 000 → 950 (perte réglée). Le client grise lui-même l'interrupteur allumé sur une carte où l'agression est
    /// permise (<c>MapInformationData.allowAggression</c>, <c>AlignmentUi.OnEnable</c>) : on ne replie ses ailes que
    /// sur une carte sans agression (havre-sac, maison…), comme l'officiel.
    /// </remarks>
    internal sealed class RoutesAlignement : IDeclareMessages
    {
        internal const string OpInterrupteurJcj = "hnu";

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(OpInterrupteurJcj,
                "alignement : l'interrupteur JcJ de la fiche d'alignement déploie ou replie les ailes", TraiterAsync);
        }

        /// <summary>Ce que demande l'interrupteur : vrai = déployer les ailes (champ absent = faux, protobuf).</summary>
        internal static bool Montrer(byte[] payload)
        {
            byte[]? hnu = ConnectionProtocol.ReadPayload(payload, OpInterrupteurJcj);
            return hnu != null && Banque.Champs.Var(hnu, 1) != 0;
        }

        private static async Task TraiterAsync(ContexteMessage c)
        {
            if (c.Stream == null) return;
            bool montrer = Montrer(c.Payload);
            var etat = c.Session.State;
            if (await HonneurEtAiles.BasculerAsync(c.Stream, etat, montrer))
            {
                System.Console.WriteLine($"[Alignement] Perso {etat.CharacterId} : ailes {(montrer ? "déployées" : "repliées")} par la fiche d'alignement.");
                return;
            }
            // Refusé : la fiche remet l'interrupteur à l'état du serveur, et le joueur lit pourquoi.
            await ServiceAlignement.FicheAsync(c.Stream);
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn,
                ConnectionProtocol.BuildNotice(HonneurEtAiles.Texte(etat.Language, "indisponible"))));
        }
    }
}
