using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.Combat
{
    /// <summary>
    /// « Tu reprends ce combat » (jxu), pour qui vient de rouvrir son jeu (étape D1b-128).
    /// </summary>
    /// <remarks>
    /// Le kvd de la liste des personnages met le jeu en « reconnexion » : il charge la carte du combat mais
    /// n'affiche aucune interface (ni sorts, ni vie, ni boutons, ni chat) avant ce message. À sa réception,
    /// <c>RoleplayIntroductionService.bacq</c> affiche l'interface, puis <c>fke.HandleFightResume</c> rend
    /// les commandes du combat et lève la reconnexion. Il part donc aussi pendant le placement.
    /// Lu dans le client 3.6.10.11 (developpement\D1b-128-…\essais\rea) :
    ///
    ///   f2 (répété) : une marque au sol, le même corps que dans le jwe 401
    ///   f4 : la ronde (absente pendant le placement)     f5 : le début du combat, en secondes Unix
    ///   f6 : { f4 (répété) : { f2 : un combattant que l'on joue, f3 : ses bombes, f4 : ses invocations,
    ///                          f7 (répété) : { f1 : le sort, f2 : les tours de recharge } } }
    ///
    /// Le f6 est obligatoire, même vide : le jeu le lit sans le vérifier. Les effets en cours (f3) voyagent
    /// déjà dans le jwq qui suit. Un spectateur ne le reçoit pas : il n'est pas en reconnexion.
    /// </remarks>
    internal static class RepriseDuCombat
    {
        // Hors de FightInstance : une date ne décide de rien et n'a pas à entrer dans la photo du rejeu.
        private static readonly ConditionalWeakTable<FightInstance, StrongBox<DateTime>> FinsDePlacement = new();

        /// <summary>Le compte à rebours du placement vient d'être armé.</summary>
        internal static void NoterLePlacement(FightInstance fight, int millisecondes, DateTime maintenant)
            => FinsDePlacement.AddOrUpdate(fight, new StrongBox<DateTime>(maintenant.AddMilliseconds(millisecondes)));

        /// <summary>
        /// Ce qu'il reste du placement, en dixièmes, pour qui revient : le compte à rebours repartait entier
        /// (39 s à l'écran, 4 s en vrai). Au moins 1 : à zéro, le jeu n'affiche plus de compte à rebours.
        /// </summary>
        internal static int DixiemesDePlacement(FightInstance fight, int entier, DateTime maintenant)
            => FinsDePlacement.TryGetValue(fight, out var fin)
                ? (int)Math.Clamp((fin.Value - maintenant).TotalMilliseconds / 100, 1, Math.Max(1, entier))
                : entier;

        internal static byte[] Construire(FightInstance fight, long personnage)
        {
            var reprise = Pb.New();

            // Les marques qui sont parties à tout le monde quand elles ont été posées, et rien de plus.
            foreach (var marque in fight.Glifos.Where(g => !g.Gastado)) reprise.Bytes(2, Marque(marque));
            foreach (var equipe in fight.Portails.GroupBy(p => p.Equipe))
            {
                int numero = 0;
                foreach (var portail in equipe)
                    reprise.Msg(2, FightProtocol.BuildPortalBody(portail, ++numero));
            }

            if (fight.State == FightState.Ongoing) reprise.Var(4, fight.RoundNumber);
            reprise.Var(5, new DateTimeOffset(fight.StartedAt).ToUnixTimeSeconds());

            var siens = Pb.New();
            foreach (var joue in fight.Todos.Where(f => f != null && f.IsAlive && f.ControlledBy(personnage)))
            {
                var etat = Pb.New()
                    .Var(2, joue.Id)
                    .VarIfNotZero(3, FightHandler.ActiveBombCount(fight, joue))
                    .VarIfNotZero(4, FightHandler.UsedSummonCapacity(fight, joue));
                foreach (var recharge in joue.Recarga)
                    etat.Msg(7, Pb.New().Var(1, recharge.Key).VarIfNotZero(2, recharge.Value));
                siens.Msg(4, etat);
            }

            return reprise.Msg(6, siens).Build();
        }

        private static byte[] Marque(Glifo g)
        {
            if (Managers.BombWalls.WallSpell.Values.Contains(g.Hechizo))
            {
                return FightProtocol.BuildWallBody(g.Dueno, g.Id, g.Casillas.First(), g.Hechizo, g.Grado,
                                                   FightHandler.MuroTamano, g.Color).Build();
            }

            int visee = g.Centro >= 0 ? g.Centro : g.Casillas.FirstOrDefault();
            int posePar = g.HechizoQueLoPuso != 0 ? g.HechizoQueLoPuso : g.Hechizo;
            return FightProtocol.BuildSpellGlyphBody(g.Dueno, g.Id, g.Casillas, visee, g.Hechizo, posePar,
                                                     g.Grado, g.Color).Build();
        }
    }
}
