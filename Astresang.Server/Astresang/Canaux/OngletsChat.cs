using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Canaux
{
    /// <summary>
    /// Le message <c>ktn</c> : les canaux du chat que le joueur a cochés ou décochés dans ses options
    /// (étape D1b-30, sens établi par l'étape D1b-72). Avant, il tombait dans les « paquets non gérés ».
    /// </summary>
    /// <remarks>
    /// Forme (protocole 3.6.10.10) : <c>ktn { repeated ksz f1; repeated ksz f2; repeated ksz f3 }</c>,
    /// trois listes de numéros de canal (<c>ksz</c>, 0 à 19), en « packed ».
    ///
    /// Le sens, lu dans le client 3.6.10.11 (fonctions <c>hav.bngo</c> et <c>hbc.bnjc</c>, décompilées par
    /// REA : <c>developpement\D1b-72-…\essais\rea\ktn.c</c>) : le client parcourt ses canaux ; un canal du
    /// masque des canaux ACTIFS du joueur va en <b>f2</b>, un canal coupé va en <b>f1</b> ; f3 n'est jamais
    /// rempli. Contre-épreuve : l'officiel envoie à l'entrée en jeu onze <c>ktq { f2 actif, f3 canal }</c>
    /// (0, 1, 2, 3, 4, 8, 10, 12, 16, 17 actifs, 11 coupé), et le <c>ktn</c> mesuré (f1 = 5, 6, 9, 11, 15 ;
    /// f2 = 0, 1, 2, 3, 4, 8, 10, 12, 13, 16…19) colle. Commerce (5) et recrutement (6) sont coupés par
    /// défaut dans le client, qui masque déjà à l'écran les canaux coupés.
    ///
    /// Ce que le serveur en fait (réglage <see cref="ReglageRespecter"/>) : une ligne d'un canal du serveur
    /// entier (commerce, recrutement) ne part plus vers un joueur qui l'a coupé (<see cref="Entend"/>).
    /// Les canaux de la carte, de l'équipe, de la guilde et du groupe ne sont pas filtrés (le client les
    /// masque lui-même s'ils sont coupés).
    /// </remarks>
    public sealed class OngletsChat : IDeclareMessages, Astresang.Server.Reglages.IDeclareReglages
    {
        public const string Type = "ktn";

        /// <summary>Le réglage : respecter les canaux coupés par le joueur pour les canaux du serveur entier.</summary>
        public const string ReglageRespecter = "chat.respecter_canaux_coupes";

        public IEnumerable<Astresang.Server.Reglages.Reglage> Declarer()
        {
            yield return Astresang.Server.Reglages.Reglage.OuiNon(ReglageRespecter, "Chat",
                "Une ligne de commerce ou de recrutement ne part pas vers un joueur qui a décoché ce canal dans ses options (comme l'officiel). Non : tout le monde la reçoit (le jeu la masque quand même).",
                true);
        }

        /// <summary>
        /// Ce joueur entend-il le canal <paramref name="canal"/> ? Oui s'il n'a rien envoyé, si le réglage
        /// est coupé ou si le canal n'est pas dans sa liste des canaux coupés (f1).
        /// </summary>
        public static bool Entend(GameSession session, int canal)
        {
            var r = De(session);
            if (r == null) return true;
            bool respecter;
            try { respecter = Astresang.Server.Reglages.ReglagesServeur.Booleen(ReglageRespecter); }
            catch (Exception) { respecter = true; }
            return !respecter || r.Entend(canal);
        }

        /// <summary>Les trois listes, telles que le client les a envoyées.</summary>
        public sealed record Reglage(IReadOnlyList<int> Liste1, IReadOnlyList<int> Liste2, IReadOnlyList<int> Liste3)
        {
            /// <summary>Les canaux coupés par le joueur (f1).</summary>
            public IReadOnlyList<int> Coupes => Liste1;

            /// <summary>Les canaux actifs (f2).</summary>
            public IReadOnlyList<int> Actifs => Liste2;

            /// <summary>Faux seulement si le canal est dans les coupés.</summary>
            public bool Entend(int canal) => !Liste1.Contains(canal);

            public override string ToString()
                => $"f1=[{string.Join(",", Liste1)}] f2=[{string.Join(",", Liste2)}] f3=[{string.Join(",", Liste3)}]";
        }

        private static readonly ConditionalWeakTable<GameSession, Reglage> ParSession = new();

        /// <summary>Le dernier <c>ktn</c> reçu de cette session, ou null.</summary>
        public static Reglage? De(GameSession session)
            => session != null && ParSession.TryGetValue(session, out var r) ? r : null;

        public IEnumerable<RouteMessage> Messages()
        {
            // Envoyé pendant l'entrée en jeu : la session peut ne pas être encore « dans le monde ».
            yield return new RouteMessage(Type, "Canaux du chat cochés ou décochés par le joueur (f1 coupés, f2 actifs)", TraiterAsync)
            {
                DansLeMonde = false,
            };
        }

        private static Task TraiterAsync(ContexteMessage ctx)
        {
            byte[]? corps = ConnectionProtocol.ReadPayload(ctx.Payload, Type);
            var reglage = Lire(corps);
            Retenir(ctx.Session, reglage);
            Console.WriteLine($"[Chat] Canaux du client (ktn) : coupés [{string.Join(",", reglage.Coupes)}], actifs [{string.Join(",", reglage.Actifs)}]");
            return Task.CompletedTask;
        }

        /// <summary>Garde le dernier réglage reçu de cette session (le client le renvoie quand le joueur coche ou décoche).</summary>
        internal static void Retenir(GameSession session, Reglage reglage) => ParSession.AddOrUpdate(session, reglage);

        /// <summary>Lit les trois listes ; un corps absent ou abîmé donne des listes vides (jamais d'exception).</summary>
        public static Reglage Lire(byte[]? corps)
        {
            var listes = new[] { new List<int>(), new List<int>(), new List<int>() };
            if (corps != null)
            {
                try
                {
                    foreach (var f in ProtoMessage.Parse(corps).Fields)
                    {
                        if (f.FieldNumber < 1 || f.FieldNumber > 3) continue;
                        var liste = listes[f.FieldNumber - 1];
                        if (f.WireType == 0) liste.Add((int)f.VarIntValue);
                        else if (f.WireType == 2) liste.AddRange(Varints(f.BytesValue));
                    }
                }
                catch (Exception)
                {
                    // Un corps illisible n'arrête rien : ce message ne décide de rien.
                }
            }
            return new Reglage(listes[0], listes[1], listes[2]);
        }

        private static IEnumerable<int> Varints(byte[] octets)
        {
            int pos = 0;
            while (pos < octets.Length)
            {
                ulong valeur = 0;
                int decalage = 0;
                while (pos < octets.Length)
                {
                    byte b = octets[pos++];
                    valeur |= (ulong)(b & 0x7F) << decalage;
                    if ((b & 0x80) == 0) break;
                    decalage += 7;
                    if (decalage > 63) yield break;
                }
                yield return (int)valeur;
            }
        }
    }
}
