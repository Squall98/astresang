using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Emotes
{
    /// <summary>
    /// Les émoticônes (bulles au-dessus de la tête) : le joueur en choisit une, toute la carte la voit (étape D1b-72).
    /// Avant, le <c>hov</c> du client tombait dans les « paquets non gérés » et rien ne s'affichait.
    /// </summary>
    /// <remarks>
    /// <c>hov { f2 émoticône }</c> → <c>hoc { f2 acteur, f3 compte, f4 émoticône }</c> à tous les joueurs de la carte,
    /// lui compris (c'est le retour du serveur qui pose la bulle). En combat : à ceux du même combat. Une demande
    /// trop rapprochée de la précédente (réglage <see cref="ReglageDelai"/>) ou hors bornes est ignorée.
    /// </remarks>
    internal sealed class Emoticones : IDeclareMessages, IDeclareReglages
    {
        public const string ReglageActif = "emoticones.actives";
        public const string ReglageDelai = "emoticones.delai_ms";

        /// <summary>Le client lit l'émoticône sur 16 bits (<c>ern.bbtd</c> : <c>&amp; 0xffff</c>).</summary>
        public const int Plus = 0xFFFF;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(ReglageActif, ModuleAttitudes.Module,
                "Les émoticônes (bulles au-dessus de la tête) se voient de toute la carte. Non : rien ne s'affiche, comme avant.", true);
            yield return Reglage.Nombre(ReglageDelai, ModuleAttitudes.Module,
                "Délai minimum entre deux émoticônes d'un même joueur, en millisecondes (anti-spam).", 500, 0, 60000);
        }

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(ProtocoleEmotes.EmoticoneDemande, "émoticône (bulle) vue par toute la carte",
                m => MontrerAsync(m.Session, ProtocoleEmotes.LireEmoticone(ConnectionProtocol.ReadPayload(m.Payload, m.Type))));
        }

        private static readonly ConcurrentDictionary<long, DateTime> Derniere = new();

        /// <summary>Pourquoi une émoticône n'est pas montrée (null : elle l'est).</summary>
        internal static string? Refus(int emoticone, DateTime maintenant, DateTime? precedente, long delaiMs)
        {
            if (emoticone <= 0 || emoticone > Plus) return "hors bornes";
            if (precedente is { } p && (maintenant - p).TotalMilliseconds < delaiMs) return "trop vite";
            return null;
        }

        internal static async Task MontrerAsync(GameSession s, int emoticone)
        {
            bool actif;
            long delai;
            try { actif = ReglagesServeur.Booleen(ReglageActif); } catch { actif = true; }
            try { delai = ReglagesServeur.Entier(ReglageDelai); } catch { delai = 500; }
            if (!actif) return;
            long perso = s.CharacterId;
            var maintenant = DateTime.UtcNow;
            string? refus = Refus(emoticone, maintenant, Derniere.TryGetValue(perso, out var p) ? p : null, delai);
            if (refus != null)
            {
                Console.WriteLine($"[Émoticônes] {s.State.CharacterName} : émoticône {emoticone} refusée ({refus}).");
                return;
            }
            Derniere[perso] = maintenant;
            byte[] trame = ConnectionProtocol.Push(ProtocoleEmotes.Emoticone,
                ProtocoleEmotes.ConstruireEmoticone(emoticone, perso, s.AccountId));
            long combat = s.State.FightId;
            int n = await SessionRegistry.BroadcastToMapAsync(s.MapId, trame, null, combat, pourTous: false);
            Console.WriteLine($"[Émoticônes] {s.State.CharacterName} montre l'émoticône {emoticone}, vue par {n} joueur(s).");
        }
    }
}
