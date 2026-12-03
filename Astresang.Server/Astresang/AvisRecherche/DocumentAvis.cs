using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Securite.Controles;

namespace Astresang.Server.Ajouts.AvisRecherche
{
    /// <summary>
    /// Le document de l'avis avant l'avis (étape D1b-135b, G147) : comme l'officiel, cliquer l'affiche
    /// d'un recherché montre son document « On recherche X ! » ; c'est son bouton « Se mettre en quête »
    /// qui donne l'avis. Réglage <c>avis.document_d_abord</c> ; non : le clic donne l'avis tout de suite,
    /// comme avant (liaison « Starts » de D1b-104).
    /// </summary>
    /// <remarks>
    /// Relevé avec le vrai jeu le 23/11/2026 (bureau séparé) : le document s'ouvre par <c>kkt { f2: document }</c>
    /// (le même que les pancartes, <c>Readables</c>) et son bouton envoie <c>ido { f1: quête }</c>, que rien ne
    /// traitait. Le bouton ne donne l'avis que si ce joueur vient d'ouvrir ce document-là, sur la carte de
    /// l'affiche : un <c>ido</c> forgé ailleurs ne prend rien. La condition de la quête (niveau, alignement)
    /// reste celle du moteur des quêtes ; refusée, le joueur le lit (avant : rien du tout).
    /// </remarks>
    internal sealed class DocumentAvis : IDeclareMessages
    {
        internal const string CleDocument = "avis.document_d_abord";

        /// <summary>Le bouton « Se mettre en quête » d'un document (relevé en jeu, voir plus haut).</summary>
        internal const string OpSeMettreEnQuete = "ido";

        /// <summary>Le dernier document d'avis ouvert par ce joueur.</summary>
        internal sealed class DernierDocument
        {
            public int Quete;
            public long Carte;
        }

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(Op.Iwo, "avis de recherche : cliquer une affiche montre le document de l'avis",
                c => MontrerAsync(c, ElementDe(c.Payload)))
            { Prend = c => Actif() && Affiche(c.Session.MapId, ElementDe(c.Payload)) != null };

            yield return new RouteMessage(OpSeMettreEnQuete, "avis de recherche : « Se mettre en quête » sur le document de l'avis",
                c => SeMettreEnQueteAsync(c, QueteDe(c.Payload)))
            { Prend = c => Actif() && DonneeParUneAffiche(QueteDe(c.Payload)) };
        }

        /// <summary>
        /// Une quête qu'un document d'affiche peut donner : un avis de recherche, ou une autre quête prise au lien
        /// d'un panneau (D1b-235 lot 17 : 862, panneau devant l'étable de Redolphe, document 291).
        /// </summary>
        internal static bool DonneeParUneAffiche(int quete)
        {
            if (quete <= 0) return false;
            var catalogue = ServiceAvis.Catalogue;
            return catalogue.Tous.Any(a => a.Quete == quete) || catalogue.Affiches.Any(f => f.Quete == quete && f.Document > 0);
        }

        internal static bool Actif()
        {
            try
            {
                var r = ReglagesServeur.Actuel;
                return r.Booleen(CleDocument) && r.Booleen(ServiceAvis.CleAffiches) && ServiceAvis.Actif;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>L'affiche de cet élément sur cette carte, avec un document connu ; null sinon.</summary>
        internal static AfficheAvis? Affiche(long carte, int element)
            => element == 0 ? null : ServiceAvis.Catalogue.Affiches.FirstOrDefault(f => f.Carte == carte && f.Element == element && f.Document > 0);

        internal static int ElementDe(byte[] payload)
        {
            byte[]? iwo = ConnectionProtocol.ReadPayload(payload, Op.Iwo);
            if (iwo == null) return 0;
            long element = Banque.Champs.Var(iwo, 2);
            return element is > 0 and <= int.MaxValue ? (int)element : 0;
        }

        internal static int QueteDe(byte[] payload)
        {
            byte[]? ido = ConnectionProtocol.ReadPayload(payload, OpSeMettreEnQuete);
            if (ido == null) return 0;
            long quete = Banque.Champs.Var(ido, 1);
            return quete is > 0 and <= int.MaxValue ? (int)quete : 0;
        }

        /// <summary>Si le bouton peut donner l'avis : ce document-là vient d'être ouvert, sur cette carte.</summary>
        internal static bool BoutonPermis(DernierDocument? dernier, int quete, long carte)
            => dernier != null && quete > 0 && dernier.Quete == quete && dernier.Carte == carte;

        private static async Task MontrerAsync(ContexteMessage c, int element)
        {
            var affiche = Affiche(c.Session.MapId, element);
            if (affiche == null) return;
            using (SessionContext.Push(c.Session))
            {
                // De loin on ne lit rien : le même contrôle que tous les interactifs (D1a-43).
                if (!ControleInteractifs.Accepte(c.Session.MapId, element)) return;
            }
            var dernier = EtatModules.De<DernierDocument>(c.Session);
            dernier.Quete = affiche.Quete;
            dernier.Carte = affiche.Carte;
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Kkt, Pb.New().Var(2, affiche.Document).Build()));
            Console.WriteLine($"[AvisRecherche] Perso {c.Session.CharacterId} lit l'affiche de l'avis {affiche.Quete} " +
                              $"(document {affiche.Document}, élément {element}).");
        }

        private static async Task SeMettreEnQueteAsync(ContexteMessage c, int quete)
        {
            var dernier = EtatModules.SiPresent<DernierDocument>(c.Session);
            if (!BoutonPermis(dernier, quete, c.Session.MapId))
            {
                Console.WriteLine($"[AvisRecherche] Perso {c.Session.CharacterId} : « Se mettre en quête » {quete} refusé " +
                                  "(document de cet avis pas ouvert sur cette carte).");
                return;
            }
            EtatModules.Retirer<DernierDocument>(c.Session);
            if (c.Stream == null) return;

            bool donne;
            using (SessionContext.Push(c.Session))
            {
                if (Quests.Log?.Run(quete) != null) return;   // déjà pris : rien de plus
                donne = await Quests.StartAsync(c.Stream, quete);
            }
            if (donne)
            {
                Console.WriteLine($"[AvisRecherche] Perso {c.Session.CharacterId} prend l'avis {quete} par son document.");
                return;
            }
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn,
                ConnectionProtocol.BuildNotice(TextesAvis.Get(c.Session.State.Language, "pas_pris"))));
        }
    }
}
