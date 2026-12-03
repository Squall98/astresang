using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using BanqueDuCompte = Astresang.Server.Ajouts.Banque.Banque;
using Transfert = Astresang.Server.Ajouts.Banque.Transfert;

namespace Astresang.Server.Ajouts.Echange
{
    /// <summary>
    /// Les messages de la banque et de l'échange (étape D1b-14), par l'aiguillage. Tous ces codes sont
    /// partagés avec d'autres fenêtres (le même <c>kcr</c> sert au coffre, à l'atelier, à la
    /// commission) : chaque route ne prend le message que si SA fenêtre est ouverte
    /// (<see cref="RouteMessage.Prend"/>). Sinon il suit son chemin d'avant dans <c>GameNodeProxy</c>.
    /// </summary>
    internal sealed class RoutesBanqueEchange : IDeclareMessages
    {
        private static int _abonne;

        public RoutesBanqueEchange()
        {
            // Une seule fois, même si l'aiguillage refait sa découverte (tests).
            if (Interlocked.Exchange(ref _abonne, 1) == 0)
            {
                Accroches.SortieDuMonde += s =>
                {
                    Echanges.Quitter(s);
                };
                // Étape D1b-67 : changer de carte annule l'échange (ou la demande) et ferme la banque.
                Accroches.CarteAffichee += CarteAfficheeAsync;
            }
        }

        internal static async Task CarteAfficheeAsync(GameSession s, long carte)
        {
            await Echanges.CarteAfficheeAsync(s, carte);
            await BanqueDuCompte.CarteAfficheeAsync(s, carte);
        }

        public IEnumerable<RouteMessage> Messages()
        {
            // ─── La banque ──────────────────────────────────────────────────────────────────
            yield return new RouteMessage(Op.Kcr, "banque : déposer ou retirer un objet", c => BanqueDuCompte.DeplacerAsync(c.Session, c.Payload))
            { Prend = c => BanqueDuCompte.EstOuverte(c.Session) };
            yield return new RouteMessage(Op.Kee, "banque : déposer ou retirer des kamas", c => BanqueDuCompte.KamasAsync(c.Session, c.Payload))
            { Prend = c => BanqueDuCompte.EstOuverte(c.Session) };
            yield return new RouteMessage(Op.Kla, "banque : fermer", c => BanqueDuCompte.FermerAsync(c.Session))
            { Prend = c => BanqueDuCompte.EstOuverte(c.Session) };

            // Les boutons « Transférer » (étape D1b-67), lus dans le client : ProtocoleTransfert.
            foreach (var (code, quoi, role) in ProtocoleTransfert.Codes)
            {
                var q = quoi;
                yield return new RouteMessage(code, "banque : transférer " + role,
                    c => BanqueDuCompte.TransfererAsync(c.Session, q, ProtocoleTransfert.ListeBanque(code, c.Payload)))
                { Prend = c => BanqueDuCompte.EstOuverte(c.Session) };
            }

            // ─── L'échange ──────────────────────────────────────────────────────────────────
            yield return new RouteMessage(Op.Kbl, "échange : demander", c => Echanges.DemanderAsync(c.Session, c.Payload))
            { Prend = c => EstDemandeDEchange(c.Payload) };
            // Étape D1b-206 : le menu du joueur du vrai client (clic droit → « Proposer un échange »).
            yield return new RouteMessage(Op.Keu, "échange : demander (menu du joueur)", c => Echanges.DemanderParMenuAsync(c.Session, c.Payload));
            yield return new RouteMessage(Op.Kgi, "échange : accepter", c => Echanges.AccepterAsync(c.Session))
            { Prend = c => Echanges.AttendSaReponse(c.Session) };
            yield return new RouteMessage(Op.Kcr, "échange : poser ou reprendre un objet", c => Echanges.ObjetAsync(c.Session, c.Payload))
            { Prend = c => Echanges.EstOuvert(c.Session) };
            yield return new RouteMessage(Op.Kee, "échange : poser des kamas", c => Echanges.KamasAsync(c.Session, c.Payload))
            { Prend = c => Echanges.EstOuvert(c.Session) };
            yield return new RouteMessage(Op.Kep, "échange : prêt", c => Echanges.PretAsync(c.Session, c.Payload))
            { Prend = c => Echanges.EstOuvert(c.Session) };
            yield return new RouteMessage(Op.Kla, "échange : fermer ou refuser", c => Echanges.AnnulerAsync(c.Session))
            { Prend = c => Echanges.EnCours(c.Session) };

            // Les boutons « Transférer » de l'échange : du sac vers son offre, et « tout reprendre ».
            foreach (var (code, quoi, role) in ProtocoleTransfert.Codes)
            {
                if (!ProtocoleTransfert.ServentALEchange(quoi)) continue;
                var q = quoi;
                yield return new RouteMessage(code, "échange : transférer " + role,
                    c => Echanges.TransfererAsync(c.Session, q, ProtocoleTransfert.ListeBanque(code, c.Payload)?.Select(o => o.Uid).ToList()))
                { Prend = c => Echanges.EstOuvert(c.Session) };
            }
        }

        /// <summary>kbl { f3: 1 } : une demande d'échange ; 10 et 11 sont la commission de forgemagie.</summary>
        internal static bool EstDemandeDEchange(byte[] payload)
        {
            byte[]? kbl = ConnectionProtocol.ReadPayload(payload, Op.Kbl);
            if (kbl == null) return false;
            long type = Banque.Champs.Var(kbl, 3);
            // 1 d'après le client ; tout ce qui n'est pas la commission (10, 11) est pris comme un échange,
            // et le type reçu est écrit au journal pour le vérifier.
            if (type != Echanges.TypeEchange && type != WorkshopProtocol.CrafterRole && type != WorkshopProtocol.CustomerRole) Console.WriteLine($"[Échange] kbl de type {type} (attendu {Echanges.TypeEchange}).");
            return type != WorkshopProtocol.CrafterRole && type != WorkshopProtocol.CustomerRole;
        }
    }
}
