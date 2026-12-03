using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Emotes
{
    /// <summary>
    /// Les attitudes qu'un joueur TIENT (étape D1b-72) : assis, allongé, qui jongle, une aura… Avant, celui qui
    /// arrivait sur la carte après coup voyait le joueur debout (D1b-32, « Ce qui reste »).
    /// </summary>
    /// <remarks>
    /// Une attitude se tient si elle a une pose fixe (<c>persistantAnimName</c> de la table EmoticonData du client, 63 attitudes, ex.
    /// <c>AnimEmoteSit_Statique</c>), si elle dure jusqu'au prochain pas (<c>persistancy</c>, 48) ou si c'est une
    /// aura (28). Le serveur la retient avec la carte et la case du joueur ; elle tombe dès qu'il n'y est plus
    /// (il a marché : la case change dès la demande de marche), qu'il est en combat, qu'il joue une autre
    /// attitude ou qu'il quitte le jeu. À l'arrivée d'un joueur sur la carte (<c>CarteAffichee</c>), il reçoit
    /// un <c>khh</c> par joueur qui tient encore son attitude, avec la pose fixe quand elle existe (sinon
    /// l'animation, ou rien pour une aura : le jeu la prend dans sa table).
    /// </remarks>
    public static class AttitudesTenues
    {
        /// <summary>Ce qu'un joueur tient : l'attitude, où il était quand il l'a lancée, et quand.</summary>
        public sealed record Tenue(int Attitude, long Carte, int Case, long DebutMs);

        private static readonly ConcurrentDictionary<long, Tenue> ParPerso = new();

        /// <summary>L'attitude se tient-elle (pose fixe, durable ou aura) ?</summary>
        public static bool SeTient(Attitude a)
            => a != null && (a.AnimationFixe.Length > 0 || a.Persistante || a.Aura);

        /// <summary>Le nom d'animation à montrer à qui arrive : la pose fixe, sinon l'animation (vide pour une aura).</summary>
        public static string AnimationPourArrivant(Attitude a)
            => a.AnimationFixe.Length > 0 ? a.AnimationFixe : a.Animation ?? "";

        /// <summary>Le joueur vient de jouer une attitude : retenue si elle se tient, sinon l'ancienne tombe.</summary>
        public static void Noter(long perso, Attitude a, long carte, int caseJoueur, long debutMs)
        {
            if (perso == 0) return;
            if (SeTient(a)) ParPerso[perso] = new Tenue(a.Id, carte, caseJoueur, debutMs);
            else ParPerso.TryRemove(perso, out _);
        }

        public static void Oublier(long perso) => ParPerso.TryRemove(perso, out _);

        public static Tenue? De(long perso) => ParPerso.TryGetValue(perso, out var t) ? t : null;

        /// <summary>La tenue vaut-elle encore pour un joueur à cette carte et cette case, hors combat ?</summary>
        public static bool TientEncore(Tenue t, long carte, int caseJoueur, bool enCombat)
            => t != null && !enCombat && t.Carte == carte && t.Case == caseJoueur;

        /// <summary>
        /// À l'arrivée de <paramref name="arrivant"/> sur <paramref name="carte"/> : sa propre tenue tombe (il a
        /// bougé), et il reçoit l'attitude de chaque autre joueur de la carte qui la tient encore. Rend le nombre
        /// d'attitudes montrées.
        /// </summary>
        public static async Task<int> MontrerAArrivantAsync(GameSession arrivant, long carte)
        {
            Oublier(arrivant.CharacterId);
            int n = 0;
            foreach (var autre in SessionRegistry.OnMap(carte))
            {
                if (autre.Id == arrivant.Id || autre.CharacterId == 0) continue;
                if (De(autre.CharacterId) is not { } t) continue;
                var e = autre.State;
                if (!TientEncore(t, e.MapId, e.CellId, e.IsInFight || e.FightId != 0))
                {
                    Oublier(autre.CharacterId);
                    continue;
                }
                if (Attitudes.Fiche(t.Attitude) is not { } fiche) continue;
                await arrivant.SendAsync(ConnectionProtocol.Push(ProtocoleEmotes.Joue,
                    ProtocoleEmotes.ConstruireJoue(t.Attitude, AnimationPourArrivant(fiche), autre.CharacterId, t.DebutMs)));
                n++;
            }
            if (n > 0) Console.WriteLine($"[Attitudes] {arrivant.State.CharacterName} arrive sur {carte} : {n} attitude(s) tenue(s) montrée(s).");
            return n;
        }
    }
}
