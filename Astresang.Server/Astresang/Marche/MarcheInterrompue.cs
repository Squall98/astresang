using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Securite.Controles;
using Astresang.World.Maps;

namespace Astresang.Server.Ajouts.Marche
{
    /// <summary>
    /// Changer de route en marchant (étape D1b-132, lot J08, INV-300).
    /// </summary>
    /// <remarks>
    /// <para>Mesuré avec le vrai jeu (clics de souris, 22/11) : un clic pendant une marche fait partir
    /// <c>jqe { f1: la case où il s'arrête }</c>, puis le <c>jrw</c> du nouveau chemin, qui part de cette case. Sans
    /// route pour le jqe, le serveur gardait la case finale du chemin d'avant, refusait le nouveau et rechargeait la
    /// carte : à chaque changement de direction.</para>
    /// <para>Le contrôle de marche ne se relâche pas : on ne s'arrête que sur une case du dernier chemin accepté,
    /// que le personnage a eu le temps d'atteindre (même vitesse au plus que le contrôle, une case d'avance pour
    /// celle où il est en train d'entrer), et plus du tout quand ce chemin est fini (<c>jqi</c>) ou qu'il a servi à
    /// cliquer un élément (<c>iwo</c>).</para>
    /// </remarks>
    public static class MarcheInterrompue
    {
        /// <summary>Le message du jeu : « je m'arrête sur cette case ».</summary>
        public const string Message = "jqe";

        /// <summary>Le dernier chemin accepté de cette connexion, tant qu'il peut encore être interrompu.</summary>
        internal sealed class Chemin
        {
            public long Carte { get; set; }
            public List<int> Cases { get; set; } = new();
            /// <summary>
            /// La case d'avance accordée à un arrêt, prêtée et non donnée (relecture croisée du 23/11) : elle
            /// s'ajoute au temps que doit prendre le chemin suivant, pour qu'une suite d'arrêts ne marche pas
            /// plus vite que le contrôle de vitesse.
            /// </summary>
            public int Dette { get; set; }
            /// <summary>La dette déjà comptée dans le chemin en cours (elle compte aussi pour un arrêt).</summary>
            public int DetteAuDepart { get; set; }
        }

        /// <summary>Un chemin vient d'être accepté.</summary>
        internal static void Noter(GameSession session, long carte, IReadOnlyList<long> points)
        {
            var chemin = EtatModules.De<Chemin>(session);
            chemin.Carte = carte;
            chemin.Cases = Deplier(points);
            chemin.DetteAuDepart = chemin.Dette;
            if (chemin.Dette > 0) SessionContext.State.DernierCheminCases += chemin.Dette;
            chemin.Dette = 0;
        }

        /// <summary>Le chemin est fini ou il a servi : il ne s'interrompt plus.</summary>
        internal static void Finir(GameSession? session)
        {
            if (session == null) return;
            var chemin = EtatModules.SiPresent<Chemin>(session);
            if (chemin == null) return;
            chemin.Carte = 0;
            chemin.Cases = new List<int>();
        }

        /// <summary>Les points clés d'un chemin, case par case (lignes droites, huit sens).</summary>
        internal static List<int> Deplier(IReadOnlyList<long> points)
        {
            var cases = new List<int>();
            if (points.Count == 0 || !MapGeometry.IsValid((int)points[0])) return cases;
            cases.Add((int)points[0]);

            for (int i = 1; i < points.Count; i++)
            {
                if (!MapGeometry.IsValid((int)points[i])) break;
                var (x, y) = MapGeometry.CellToPoint(cases[^1]);
                var (u, v) = MapGeometry.CellToPoint((int)points[i]);
                while (x != u || y != v)
                {
                    x += Math.Sign(u - x);
                    y += Math.Sign(v - y);
                    int ici = MapGeometry.PointToCell(x, y);
                    if (!MapGeometry.IsValid(ici)) return cases;
                    cases.Add(ici);
                }
            }
            return cases;
        }

        /// <summary>
        /// À quel pas du chemin ce personnage a pu s'arrêter sur cette case ; -1 si ce n'est pas possible.
        /// </summary>
        internal static int PasDeLArret(IReadOnlyList<int> chemin, int arret, double ecouleMs, long msParCase)
        {
            for (int pas = 0; pas < chemin.Count; pas++)
            {
                if (chemin[pas] != arret) continue;
                // Une case d'avance : le jeu s'arrête sur celle où il est en train d'entrer.
                return msParCase <= 0 || ecouleMs >= Math.Max(0, pas - 1) * (double)msParCase ? pas : -1;
            }
            return -1;
        }

        /// <summary>
        /// Les cases du chemin déplié jusqu'à l'arrêt sont toutes marchables (relecture croisée du 23/11) : le
        /// dépliage en lignes droites ne voit pas les murs entre deux points clés.
        /// </summary>
        internal static bool CasesMarchables(IReadOnlyList<int> chemin, int pas, Func<int, bool> marchable,
                                             Func<int, bool>? traversable = null)
        {
            for (int i = 0; i <= pas && i < chemin.Count; i++)
            {
                bool arret = i == pas;
                if (!(marchable(chemin[i]) || (!arret && traversable != null && traversable(chemin[i])))) return false;
            }
            return true;
        }

        internal static async Task TraiterAsync(ContexteMessage message)
        {
            var etat = SessionContext.State;
            if (etat.IsInFight) return;

            byte[]? corps = ConnectionProtocol.ReadPayload(message.Payload, Message);
            if (corps == null) return;
            long demandee = 0;      // proto3 : la case 0 ne s'écrit pas
            foreach (var champ in ProtoMessage.Parse(corps).Fields)
            {
                if (champ.FieldNumber == 1 && champ.WireType == 0) demandee = champ.VarIntValue;
            }
            // La case 0 reste refusée : les contrôles de marche et de récolte y lisent « case inconnue ».
            if (demandee <= 0 || demandee >= MapGeometry.MaxCells) return;
            int arret = (int)demandee;

            var chemin = EtatModules.SiPresent<Chemin>(message.Session);
            if (chemin == null || chemin.Cases.Count == 0 || chemin.Carte != etat.MapId || etat.CellId != chemin.Cases[^1] ||
                etat.DernierCheminUtc is not { } depart)
                return;

            long msParCase = ReglagesServeur.Entier(ReglagesControles.VitesseMarche);
            int pas = PasDeLArret(chemin.Cases, arret,
                                  (DateTime.UtcNow - depart).TotalMilliseconds - chemin.DetteAuDepart * (double)Math.Max(0, msParCase),
                                  msParCase);
            if (pas >= 0 && !CasesMarchables(chemin.Cases, pas, c => ControleMarche.Marchable(etat.MapId, c),
                                             c => Managers.CasesTraversables.Contient(etat.MapId, c))) pas = -1;
            if (pas < 0)
            {
                Console.WriteLine($"[Déplacement] Arrêt demandé sur la case {arret} : pas sur le chemin, ou trop tôt. Ignoré.");
                return;
            }

            etat.CellId = arret;
            if (pas > 0) etat.Orientation = Sens(chemin.Cases[pas - 1], arret, etat.Orientation);
            etat.DernierCheminCases = chemin.DetteAuDepart + Math.Max(0, pas - 1);
            chemin.Dette = pas > 0 ? 1 : 0;
            // Sa marche ne finit pas où elle devait : la case de passage qui l'y attendait ne se déclenche pas.
            etat.PendingMovementMapId = 0;
            etat.PendingMovementCellId = -1;
            Finir(message.Session);
            DatabaseManager.SaveCurrentCharacter();

            Console.WriteLine($"[Déplacement] Marche interrompue sur la case {arret} (pas {pas}).");

            // Il ne va plus où le guet l'attendait : on regarde depuis la case où il s'arrête.
            await Agression.Guetteur.ApresMarcheAsync(new List<long> { arret });
        }

        private static int Sens(int de, int vers, int sinon)
        {
            var (x, y) = MapGeometry.CellToPoint(de);
            var (u, v) = MapGeometry.CellToPoint(vers);
            return (Math.Sign(u - x), Math.Sign(v - y)) switch
            {
                (1, 1) => 0,
                (1, 0) => 1,
                (1, -1) => 2,
                (0, -1) => 3,
                (-1, -1) => 4,
                (-1, 0) => 5,
                (-1, 1) => 6,
                (0, 1) => 7,
                _ => sinon,
            };
        }
    }

    /// <summary>La route du message d'arrêt.</summary>
    internal sealed class RoutesMarche : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(MarcheInterrompue.Message, "marche interrompue : le jeu s'arrête sur une case du chemin",
                                          MarcheInterrompue.TraiterAsync);
        }
    }
}
