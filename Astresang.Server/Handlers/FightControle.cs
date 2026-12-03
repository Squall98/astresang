using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Astresang.World.Maps;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Un monstre invoqué qu'un joueur prend en main (effet 2027, « prend le contrôle de l'entité »,
    /// étape D1a-38) : le Pantin de Dramak, une fois tombé à son seuil de vie.
    /// </summary>
    /// <remarks>
    /// L'état posé par le sort du monstre (<c>controle_par_etat</c> de parcours.json) dit qu'il est
    /// sous contrôle. À son tour, le joueur vivant le plus proche devient son invocateur : le serveur
    /// lui envoie sa barre de sorts (jxc et jyy, comme pour le Tymobot ou un animal d'Osamodas), puis
    /// le « à toi » et le chrono suivent le chemin d'une invocation de joueur. Si aucun joueur n'est
    /// connecté, le serveur joue le monstre : le combat ne reste jamais bloqué.
    /// </remarks>
    public static partial class FightHandler
    {
        /// <summary>« Toma el control de la entidad » : la ligne que le sort pose sur le monstre contrôlé.</summary>
        internal const int PrendLeControle = 2027;

        /// <summary>Le Pantin de Dramak : son texte d'aide à lui.</summary>
        private const int Pantin = 3483;

        /// <summary>
        /// Ce combattant est-il un monstre sous contrôle ? Il n'est alors pas taclé. Deux façons de
        /// le dire : l'état de <c>controle_par_etat</c> (le Pantin, D1a-38), ou la ligne 2027 elle-même
        /// sur le monstre (les Bras de Kabahal, étape D1b-44 : « Unión Peligrosa » la pose sur tous
        /// les Bras de la carte, lancée par le joueur resté sur la rune).
        /// </summary>
        internal static bool EstSousControle(Fighter quien)
        {
            int etat = Parcours.EtatDeControle(quien.MonsterId);
            if (etat != 0 && quien.Buffs.TieneEstado(etat)) return true;
            return LigneDeControle(quien) != null;
        }

        /// <summary>La ligne 2027 posée sur ce combattant, ou null.</summary>
        internal static Buff? LigneDeControle(Fighter quien)
            => quien.Buffs.Puestos.FirstOrDefault(b => b.EffectId == PrendLeControle && !b.Pendiente);

        /// <summary>Le banc de rejeu n'a personne pour piloter le monstre : le serveur le joue.</summary>
        internal static bool SansControleDuJoueur { get; set; }

        /// <summary>
        /// L'invocateur d'avant le contrôle, pour le lui rendre quand la ligne tombe (étape D1b-44).
        /// Avant, le Pantin restait au joueur jusqu'à la fin du combat ; les Bras de Kabahal ne sont
        /// contrôlés que le temps de l'« Unión Peligrosa ».
        /// </summary>
        private static readonly ConditionalWeakTable<Fighter, StrongBox<long>> _invocateurDOrigine = new();

        /// <summary>
        /// Qui prend la main : celui qui a lancé la ligne 2027 s'il est un joueur vivant et connecté
        /// (Kabahal : le joueur resté sur la rune), sinon le joueur vivant et connecté le plus proche
        /// (le Pantin : son 2027 est lancé par le monstre lui-même). Null s'il n'y a personne.
        /// </summary>
        internal static Fighter? Controleur(FightInstance fight, Fighter monstre, Func<long, bool> connecte)
        {
            bool Jouable(Fighter? f) => f != null && !f.IsMonster && !f.EsInvocado && f.IsAlive && connecte(f.Id);

            var ligne = LigneDeControle(monstre);
            if (ligne != null)
            {
                var lanceur = fight.Buscar(ligne.Quien);
                if (Jouable(lanceur)) return lanceur;
            }

            return fight.Todos
                .Where(f => Jouable(f))
                .OrderBy(f => MapGeometry.Distance(f.CellId, monstre.CellId))
                .FirstOrDefault();
        }

        /// <summary>L'invocateur d'avant le contrôle, 0 pour qui n'a jamais été pris : il tombe avec lui (D1b-120).</summary>
        internal static long InvocateurDAvantLeControle(Fighter monstre)
            => _invocateurDOrigine.TryGetValue(monstre, out var origine) ? origine.Value : 0;

        /// <summary>
        /// Le contrôle est fini : le monstre retourne à son invocateur d'avant. Rien quand il n'a
        /// jamais été pris.
        /// </summary>
        internal static bool RendreLeControle(Fighter monstre)
        {
            if (!_invocateurDOrigine.TryGetValue(monstre, out var origine)) return false;
            _invocateurDOrigine.Remove(monstre);
            if (monstre.Invocador == origine.Value) return false;

            Console.WriteLine($"[Parcours] {monstre.Id} (monstre {monstre.MonsterId}) n'est plus sous contrôle : " +
                              $"il retourne à {origine.Value}.");
            monstre.Invocador = origine.Value;
            return true;
        }

        /// <summary>
        /// Donne le monstre à son contrôleur, à qui il ne revient pas déjà. Rend l'invocateur noté
        /// quand c'est le cas. La partie sans réseau de <see cref="PrendreLeControleAsync"/>.
        /// </summary>
        internal static Fighter? DonnerLeControle(FightInstance fight, Fighter monstre, Func<long, bool> connecte)
        {
            if (!monstre.IsMonster || !monstre.EsInvocado) return null;
            if (!EstSousControle(monstre))
            {
                RendreLeControle(monstre);
                return null;
            }

            bool dejaPris = _invocateurDOrigine.TryGetValue(monstre, out _);
            if (!dejaPris && fight.Buscar(monstre.Invocador) is not { IsMonster: true }) return null;

            var joueur = Controleur(fight, monstre, connecte);
            if (joueur == null || monstre.Invocador == joueur.Id) return null;

            if (!dejaPris) _invocateurDOrigine.Add(monstre, new StrongBox<long>(monstre.Invocador));
            monstre.Invocador = joueur.Id;
            Console.WriteLine($"[Parcours] {joueur.Id} prend le contrôle de {monstre.Id} (monstre {monstre.MonsterId}).");
            return joueur;
        }

        private static async Task PrendreLeControleAsync(FightInstance fight, Fighter monstre)
        {
            if (SansControleDuJoueur) return;

            var joueur = DonnerLeControle(fight, monstre, id => SessionRegistry.FindByCharacter(id) != null);
            if (joueur == null) return;

            var session = SessionRegistry.FindByCharacter(joueur.Id);
            if (session == null) return;

            await session.SendAsync(ConnectionProtocol.Push(Op.Jxc,
                FightProtocol.BuildCooldowns(monstre.Id, RecargasDe(monstre))));
            await session.SendAsync(ConnectionProtocol.Push(Op.Jyy,
                FightProtocol.BuildSummonSpellBar(monstre.Id, joueur.Id, monstre.HechizosDeInvocado)));
            await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(
                monstre.MonsterId == Pantin
                    ? "Tu prends le contrôle du Pantin : lance Dénouement sur Dramak, à 2 cases ou moins."
                    : $"Tu prends le contrôle de {monstre.Name} : ses sorts sont à toi pendant son tour.")));
        }
    }
}
