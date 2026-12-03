using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Hdv
{
    /// <summary>
    /// Les messages de l'HDV dans l'aiguillage (étape D1b-12). iov est le clic « action d'un PNJ » :
    /// le jeu s'en sert aussi pour les onglets de l'HDV (6 Acheter, 5 Vendre, avec l'id du
    /// descripteur). Ce qui n'est pas pour l'HDV ouvert repart tel quel chez <see cref="NpcHandler"/>,
    /// comme dans l'ancienne chaîne de <c>GameNodeProxy</c>.
    /// </summary>
    internal sealed class RoutesHdv : IDeclareMessages
    {
        private static int _abonne;

        public RoutesHdv()
        {
            // Une seule fois, même si l'aiguillage refait sa découverte (tests). D1b-13 : les invendus
            // d'un compte reviennent dans sa banque quand un de ses personnages entre en jeu.
            if (System.Threading.Interlocked.Exchange(ref _abonne, 1) == 0)
            {
                Accroches.EntreeDansLeMonde += s =>
                {
                    GestesHdv.RendreInvendus(s.AccountId);
                    // D1b-66 : prix moyens (ivi) et ventes faites pendant l'absence.
                    _ = Task.Run(() => GestesHdv.EntreeAsync(s));
                };
                Accroches.SortieDuMonde += s =>
                {
                    try { VentesHdv.NoterPresence(s.AccountId, ServiceHdv.Maintenant()); }
                    catch (System.Exception ex) { System.Console.WriteLine($"[HDV] Présence du compte {s.AccountId} non notée : {ex.Message}"); }
                };
            }
        }

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(Op.Kdk, "HDV : objets d'une catégorie", Categorie);
            yield return new RouteMessage(Op.Keh, "HDV : offres d'un objet", Objet);
            yield return new RouteMessage(Op.Iov, "Action sur un PNJ (et onglets de l'HDV)", ActionPnj);
            // D1b-13 : vendre, acheter, prix, retirer, fermer.
            // kge et kch servent aussi au mode marchand (D1b-15) : seulement HDV ouvert.
            yield return new RouteMessage(ProtocoleHdv.MiseEnVente, "HDV : mettre en vente", GestesHdv.MettreEnVenteAsync)
            { Prend = c => ServiceHdv.EstOuvert(c.Session) };
            yield return new RouteMessage(ProtocoleHdv.Vendre, "HDV : changer un prix", GestesHdv.ModifierAsync)
            { Prend = c => ServiceHdv.EstOuvert(c.Session) };
            yield return new RouteMessage(ProtocoleHdv.Acheter, "HDV : acheter un lot", GestesHdv.AcheterAsync);
            yield return new RouteMessage(ProtocoleHdv.PrixDemande, "HDV : prix avant de vendre", GestesHdv.PrixAsync);
            yield return new RouteMessage(Op.Kcr, "HDV : retirer une offre", GestesHdv.RetirerAsync)
            { Prend = c => ServiceHdv.EstOuvert(c.Session) };
            // D1b-66 : l'historique des ventes (lar, vide ; la fenêtre s'ouvre aussi hors d'un HDV, par un lien du chat).
            yield return new RouteMessage(Op.Lar, "HDV : historique des ventes", GestesHdv.HistoriqueAsync);
            yield return new RouteMessage(Op.Kla, "HDV : fermer", c => c.Stream != null ? ServiceHdv.FermerAsync(c.Stream, c.Session) : Task.CompletedTask)
            { Prend = c => ServiceHdv.EstOuvert(c.Session) };
        }

        private static Task Categorie(ContexteMessage c)
        {
            byte[]? kdk = ConnectionProtocol.ReadPayload(c.Payload, Op.Kdk);
            if (kdk == null) return Task.CompletedTask;
            var (type, _) = ProtocoleHdv.LireCategorie(kdk);
            return ServiceHdv.ListerCategorieAsync(c, type);
        }

        private static Task Objet(ContexteMessage c)
        {
            byte[]? keh = ConnectionProtocol.ReadPayload(c.Payload, Op.Keh);
            if (keh == null) return Task.CompletedTask;
            var (gid, _) = ProtocoleHdv.LireObjet(keh);
            return ServiceHdv.ListerObjetAsync(c, gid);
        }

        private static async Task ActionPnj(ContexteMessage c)
        {
            if (c.Stream == null) return;
            byte[]? iov = ConnectionProtocol.ReadPayload(c.Payload, Op.Iov);
            if (iov != null)
            {
                var (action, _, id) = ProtocoleHdv.LireActionPnj(iov);
                if (await ServiceHdv.ChangerOngletAsync(c.Stream, c.Session, action, id)) return;
            }
            await NpcHandler.InteractAsync(c.Stream, c.Payload);
        }
    }
}
