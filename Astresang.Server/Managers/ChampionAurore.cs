using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.World.Fights;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Le Champion de l'Aurore Pourpre (5662), gardien de l'anomalie de l'Aurore Pourpre (étape D1b-274b).
    /// </summary>
    /// <remarks>
    /// Mesuré (client 3.6.10.11) : son sort de départ 11957 met l'Invulnérable (56) à tout son camp et la
    /// passive 11959 ; c'est un ALLIÉ qui perd son 56 qui le lui ôte (11959 « EOFF56 » → 11960 → 11961, et
    /// 11961 ne l'ôte que si aucun allié n'a gardé le sien). Posé seul, personne ne perd jamais son 56 : il
    /// restait invulnérable pour toujours (lot 298c, cas vulkania-0003 et gardiens-0003).
    ///
    /// Règle sûre ajoutée ici (supposée, web : « il devient vulnérable quand tous ses Chronomorphes le
    /// sont, ou quand il est seul ») : à la fin de chaque tour, un Champion qui a son 56 et dont aucun
    /// allié vivant ne l'a (ou qui n'a plus d'allié vivant) le perd. Le reste de la mécanique (ses alliés
    /// frappés, le retour du 56) reste celle des sorts du client.
    /// </remarks>
    public static class ChampionAurore
    {
        public const int Champion = 5662;
        public const int Invulnerable = 56;

        private static int _branche;

        /// <summary>Vrai quand ce Champion doit perdre son Invulnérable maintenant.</summary>
        public static bool DoitPerdreSonInvulnerable(Fighter champion, IEnumerable<Fighter> sonCamp)
        {
            if (champion == null || !champion.IsAlive || !champion.IsMonster || champion.MonsterId != Champion) return false;
            if (!champion.Buffs.TieneEstado(Invulnerable)) return false;
            return sonCamp.Where(f => f.Id != champion.Id && f.IsAlive).All(f => !f.Buffs.TieneEstado(Invulnerable));
        }

        /// <summary>Ôte le 56 aux Champions de ce combat qui doivent le perdre ; rend les rangées ôtées.</summary>
        public static List<(Fighter Champion, List<Buff> Otes)> Appliquer(FightInstance fight)
        {
            var faits = new List<(Fighter, List<Buff>)>();
            foreach (var f in fight.Todos.ToList())
            {
                if (!DoitPerdreSonInvulnerable(f, fight.Aliados(f.Id))) continue;
                var otes = f.Buffs.QuitarEstadoConEmbrujos(Invulnerable);
                faits.Add((f, otes));
            }
            return faits;
        }

        /// <summary>Une fois au démarrage du serveur : écoute les fins de tour.</summary>
        internal static void Brancher()
        {
            if (System.Threading.Interlocked.Exchange(ref _branche, 1) == 1) return;
            FightEvents.AcabaTurno += (fight, _) => AlAcabarTurno(fight);
        }

        private static void AlAcabarTurno(FightInstance fight)
        {
            if (!fight.Todos.Any(f => f.IsMonster && f.MonsterId == Champion)) return;
            foreach (var (champion, otes) in Appliquer(fight))
            {
                Console.WriteLine($"[Anomalies] Combat #{fight.FightId} : le Champion de l'Aurore Pourpre ({champion.Id}) " +
                                  "perd son Invulnérable (seul, ou plus aucun allié invulnérable).");
                // Le bus avertit depuis le fil du combat, dans l'ordre : on attend l'envoi pour rester dans l'ordre.
                foreach (var b in otes)
                {
                    FightHandler.RetosATodosAsync(fight, ConnectionProtocol.Push(Op.Jya,
                        FightProtocol.BuildBuffGone(champion.Id, b.Numero))).GetAwaiter().GetResult();
                    FightHandler.RetosATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                        FightProtocol.BuildBuffExpired(champion.Id, b.Numero))).GetAwaiter().GetResult();
                }
            }
        }
    }
}
