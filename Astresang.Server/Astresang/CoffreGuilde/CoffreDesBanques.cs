using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Securite.Controles;

namespace Astresang.Server.Ajouts.CoffreGuilde
{
    /// <summary>
    /// Le coffre de guilde des banques (étape D1b-122, INV-091). Sur l'officiel il n'y a pas de réplique de
    /// banquier : le coffre est un objet de la banque, qu'on clique (devblog « coffre de guilde »).
    /// </summary>
    /// <remarks>
    /// Trouvé dans les données du client : le type d'interactif 388 « Coffre de guilde » existe, et le dessin
    /// 70671 n'est posé que sur 24 cartes : les banques et les salles des halls de guilde, ce que dit le texte
    /// 1164108 du client (« dans chaque hall de guilde et chaque banque »). La compétence, elle, n'est dans
    /// aucune capture : celle de l'autel du Temple des guildes (184, « Utiliser ») sert, réglable.
    ///
    /// Rien dans le registre des interactifs : le jss déclare déjà l'élément, sans action ; à l'arrivée sur
    /// la carte il est redéclaré (iwm) avec la sienne, et le clic (iwo) est pris par une route à condition.
    /// </remarks>
    internal sealed class CoffreDesBanques : IDeclareMessages, IDeclareReglages
    {
        public const string DessinReglage = "coffre_guilde.dessin";
        public const string TypeReglage = "coffre_guilde.type_interactif";
        public const string CompetenceReglage = "coffre_guilde.competence";

        private const int DessinParDefaut = 70671, TypeParDefaut = 388, CompetenceParDefaut = 184;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(DessinReglage, ReglagesCoffreGuilde.Module,
                "Le dessin du coffre de guilde posé dans les banques (données du client : 70671) ; 0 : aucun coffre cliquable.",
                DessinParDefaut, 0, int.MaxValue);
            yield return Reglage.Nombre(TypeReglage, ReglagesCoffreGuilde.Module,
                "Le type d'interactif « Coffre de guilde » du client (388).", TypeParDefaut, 1, int.MaxValue);
            yield return Reglage.Nombre(CompetenceReglage, ReglagesCoffreGuilde.Module,
                "La compétence montrée au clic sur le coffre de guilde (184 : « Utiliser », comme l'autel du Temple des guildes).",
                CompetenceParDefaut, 1, int.MaxValue);
        }

        private static int Lire(string cle, int defaut)
        {
            try { return (int)ReglagesServeur.Entier(cle); }
            catch { return defaut; }
        }

        internal static int Dessin() => Lire(DessinReglage, DessinParDefaut);
        internal static int Type() => Lire(TypeReglage, TypeParDefaut);
        internal static int Competence() => Lire(CompetenceReglage, CompetenceParDefaut);

        /// <summary>Les coffres de guilde de cette carte.</summary>
        internal static List<Interactives.Element> Sur(long carte)
        {
            int dessin = Dessin();
            return dessin <= 0
                ? new List<Interactives.Element>()
                : Interactives.ElementsOf(carte).Where(e => e.Gfx == dessin).ToList();
        }

        private static int _branche;

        internal static void Demarrer()
        {
            if (Interlocked.Exchange(ref _branche, 1) != 0) return;
            Accroches.CarteAffichee += DeclarerAsync;
        }

        internal static async Task DeclarerAsync(GameSession session, long carte)
        {
            if (!ReglagesCoffreGuilde.EstActif()) return;
            int competence = Competence(), type = Type();
            foreach (var e in Sur(carte))
            {
                await session.SendAsync(ConnectionProtocol.Push(Op.Iwm, ConnectionProtocol.BuildElementRedeclared(
                    Interactives.SkillInstanceOf(e.Id), competence, e.Id, type, usable: true)));
            }
        }

        /// <summary>L'élément d'un iwo (f2), ou 0.</summary>
        internal static int ElementDe(byte[] payload)
        {
            byte[]? iwo = ConnectionProtocol.ReadPayload(payload, Op.Iwo);
            if (iwo == null) return 0;
            long element = Banque.Champs.Var(iwo, 2);
            return element is > 0 and <= int.MaxValue ? (int)element : 0;
        }

        private static bool EstUnCoffre(GameSession session, byte[] payload)
        {
            int element = ElementDe(payload);
            return element != 0 && Sur(session.MapId).Any(e => e.Id == element);
        }

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(Op.Iwo, "coffre de guilde : cliquer le coffre d'une banque",
                c => OuvrirAsync(c.Session, ElementDe(c.Payload)))
            { Prend = c => EstUnCoffre(c.Session, c.Payload) };
        }

        internal static async Task OuvrirAsync(GameSession session, int element)
        {
            using (SessionContext.Push(session))
            {
                // De loin on n'ouvre rien : le même contrôle que tous les interactifs (D1a-43).
                if (!ControleInteractifs.Accepte(session.MapId, element)) return;
            }
            int competence = Competence();
            await session.SendAsync(ConnectionProtocol.Push(Op.Iwn,
                ConnectionProtocol.BuildElementInUse(element, competence, session.CharacterId)));
            await session.SendAsync(ConnectionProtocol.Push(Op.Iwi,
                ConnectionProtocol.BuildInteractiveUseEnded(element, competence)));
            string texte = await CoffreGuilde.OuvrirAsync(session, 0, auCoffreDeLaBanque: true);
            if (!string.IsNullOrEmpty(texte))
                await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
        }
    }
}
