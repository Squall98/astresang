using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Commun
{
    /// <summary>Ce qu'un module reçoit quand l'aiguillage lui passe un message du jeu.</summary>
    /// <param name="Type">Le code du message (« kzz »), sans <c>type.ankama.com/</c>.</param>
    public sealed record ContexteMessage(GameSession Session, NetworkStream? Stream, byte[] Payload, string PayloadStr, string Type)
    {
        /// <summary>Répondre au joueur qui a envoyé le message.</summary>
        public Task EnvoyerAsync(byte[] trame)
            => Stream != null ? Astresang.Protocol.NetworkMessage.WriteFrameAsync(Stream, trame) : Session.SendAsync(trame);
    }

    /// <summary>
    /// Une route : un code de message, ce qui le traite, et quand il est permis.
    /// </summary>
    /// <param name="Type">Le code du message envoyé par le client (« kzz »).</param>
    /// <param name="Role">Ce qu'il fait, en mots simples (journal du serveur, liste des routes).</param>
    /// <param name="Traiter">Ce qui le traite. Une erreur est attrapée et notée : elle ne coupe pas la connexion.</param>
    public sealed record RouteMessage(string Type, string Role, Func<ContexteMessage, Task> Traiter)
    {
        /// <summary>
        /// Vrai seulement pour un message qui arrive avant le ticket (écran de connexion). Par défaut
        /// faux : un message de jeu avant le ticket est refusé et noté comme une triche.
        /// </summary>
        public bool AvantTicket { get; init; }

        /// <summary>Vrai si le message n'a de sens qu'avec un personnage dans le monde (le plus courant).</summary>
        public bool DansLeMonde { get; init; } = true;

        /// <summary>
        /// Pour un code que plusieurs fonctions du jeu se partagent (étape D1b-14 : le même <c>kcr</c>
        /// déplace un objet dans un échange, à la banque, dans un coffre ou à l'atelier) : la route ne
        /// prend le message que si ceci dit oui (« un échange est ouvert »). Non : le message va à la
        /// route partagée suivante, puis à la route sans condition, puis à l'ancienne chaîne de
        /// <c>GameNodeProxy</c>. Null : la route prend tout (une seule par code). Doit être rapide et
        /// ne rien changer ; s'il plante, la route ne prend pas.
        /// </summary>
        public Func<ContexteMessage, bool>? Prend { get; init; }

        /// <summary>
        /// Vrai pour un message que traite encore l'ancienne chaîne de <c>GameNodeProxy</c> (étape
        /// D1b-123). La route ne le traite pas : elle lui donne un rôle, pour qu'on le coupe à chaud comme
        /// les autres (INV-172). Elle passe après toutes les routes du même code ; non coupé, il suit
        /// son chemin d'avant.
        /// </summary>
        public bool AncienneChaine { get; init; }
    }

    /// <summary>
    /// Ce qui déclare des routes. Une classe qui l'implémente, dans son propre fichier, avec un
    /// constructeur sans paramètre : l'aiguillage la trouve tout seul. Personne ne retouche
    /// <c>GameNodeProxy</c> pour un nouveau message.
    /// </summary>
    public interface IDeclareMessages
    {
        IEnumerable<RouteMessage> Messages();
    }

    /// <summary>
    /// L'aiguillage des messages du jeu (étape D1b-02) : un seul appel dans la boucle de
    /// <c>GameNodeProxy</c>, après le contrôle des ordres sans personnage. Un message déclaré par une
    /// route est traité ici ; tout le reste continue dans l'ancienne chaîne, sans rien changer.
    ///
    /// Règles : un message avant le ticket est refusé, sauf route <see cref="RouteMessage.AvantTicket"/> ;
    /// un message « dans le monde » sans personnage aussi ; un code inconnu n'est pas à nous
    /// (<see cref="Issue.PasAMoi"/>) et suit son chemin d'avant (les paquets non gérés le notent).
    /// </summary>
    public static class Aiguillage
    {
        public enum Issue
        {
            /// <summary>Aucune route : l'ancienne chaîne de <c>GameNodeProxy</c> s'en occupe.</summary>
            PasAMoi,
            Traite,
            RefuseAvantTicket,
            RefuseSansPersonnage,
            /// <summary>La fonction de la route est coupée à chaud (DP-39, panel) : le joueur est prévenu, rien n'est traité.</summary>
            FonctionCoupee,
            /// <summary>La route a planté : noté, la connexion continue.</summary>
            Erreur,
        }

        /// <summary>
        /// Les routes du serveur. Étape D1b-71 : la découverte se fait sous verrou et son drapeau n'est
        /// levé qu'une fois toutes les routes inscrites ; avant, deux premiers messages simultanés au
        /// démarrage pouvaient trouver le drapeau levé et une table encore à moitié vide (message routé
        /// « inconnu »). Le chemin de chaque message ne lit qu'un booléen.
        /// </summary>
        internal static readonly RegistreRoutes Registre = new(() => RoutesDeclarees(typeof(Aiguillage).Assembly));

        /// <summary>
        /// Ajoute une route. Deux routes sans condition pour le même code : refusé, c'est une erreur de
        /// code. Les routes à condition (<see cref="RouteMessage.Prend"/>) se partagent un code.
        /// </summary>
        public static void Inscrire(RouteMessage route) => Registre.Inscrire(route);

        /// <summary>Retire les routes d'un code (tests, module coupé). Vrai si elle existait.</summary>
        public static bool Retirer(string type) => Registre.Retirer(type);

        /// <summary>Si une route porte ce code, sans lancer la découverte (étape D1b-123 : journal du trafic).</summary>
        internal static bool Connait(string type) => Registre.Connait(type);

        /// <summary>Les routes connues, pour le journal du serveur et le panel.</summary>
        public static IReadOnlyList<RouteMessage> Toutes() => Registre.Toutes();

        /// <summary>
        /// Lit une fois les classes <see cref="IDeclareMessages"/> du serveur. Appelé tout seul au
        /// premier message ; une route en double est une erreur bruyante (rien n'est gardé de cette
        /// lecture, elle est refaite et refuse de nouveau au message suivant).
        /// </summary>
        public static void Decouvrir() => Registre.Decouvrir();

        /// <summary>Les routes déclarées par les classes <see cref="IDeclareMessages"/> d'un assemblage.</summary>
        internal static IEnumerable<RouteMessage> RoutesDeclarees(Assembly assemblage)
        {
            foreach (var type in Reglages.ReglagesServeur.TypesDe(assemblage)
                         .Where(t => typeof(IDeclareMessages).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface)
                         .Where(t => t.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes) != null)
                         .OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                foreach (var route in ((IDeclareMessages)Activator.CreateInstance(type, nonPublic: true)!).Messages())
                    yield return route;
            }
        }

        /// <summary>
        /// Le code du message d'une trame : le premier <c>type.ankama.com/xxx</c> (celui de l'enveloppe ;
        /// un message emboîté vient toujours après). Null si la trame n'en porte pas.
        /// </summary>
        public static string? TypeDe(string payloadStr)
        {
            if (string.IsNullOrEmpty(payloadStr)) return null;
            int i = payloadStr.IndexOf(Op.Prefix, StringComparison.Ordinal);
            if (i < 0) return null;
            int debut = i + Op.Prefix.Length, fin = debut;
            while (fin < payloadStr.Length && char.IsAsciiLetterOrDigit(payloadStr[fin])) fin++;
            return fin > debut ? payloadStr.Substring(debut, fin - debut) : null;
        }

        /// <summary>
        /// L'appel unique de <c>GameNodeProxy</c>. <see cref="Issue.PasAMoi"/> : rien n'a été fait, la
        /// trame continue dans l'ancienne chaîne.
        /// </summary>
        public static Task<Issue> TraiterAsync(GameSession session, NetworkStream? stream, byte[] payload, string payloadStr)
            => TraiterAsync(Registre, session, stream, payload, payloadStr);

        /// <summary>Le même aiguillage sur un registre donné (tests de la découverte).</summary>
        internal static async Task<Issue> TraiterAsync(RegistreRoutes registre, GameSession session, NetworkStream? stream, byte[] payload, string payloadStr)
        {
            registre.Decouvrir();
            if (registre.EstVide) return Issue.PasAMoi;

            string? type = TypeDe(payloadStr);
            if (type == null) return Issue.PasAMoi;

            var route = registre.Choisir(new ContexteMessage(session, stream, payload, payloadStr, type));
            if (route == null) return Issue.PasAMoi;

            if (route.AncienneChaine)
            {
                // Étape D1b-123 : l'ancienne chaîne se coupe aussi ; sinon elle garde ses propres contrôles.
                string? fermee = Admin.OuvertureDuServeur.Fonctions.MessageSiCoupee(route.Role);
                if (fermee == null) return Issue.PasAMoi;
                Console.WriteLine($"[Aiguillage] {type} ({route.Role}, ancienne chaîne) refusé : fonction coupée.");
                await DireAsync(session, stream, fermee);
                return Issue.FonctionCoupee;
            }

            if (!route.AvantTicket && !session.IsAuthenticated)
            {
                Securite.Controles.Triches.Refuser("Aiguillage", $"{type} avant le ticket");
                return Issue.RefuseAvantTicket;
            }
            if (route.DansLeMonde && !session.IsInWorld)
            {
                Securite.Controles.Triches.Refuser("Aiguillage", $"{type} sans personnage dans le monde");
                return Issue.RefuseSansPersonnage;
            }

            // DP-39 : une fonction coupée dans le panel (« fonction.<id>.active ») ne traite plus rien, sans redémarrage.
            string? coupee = Admin.OuvertureDuServeur.Fonctions.MessageSiCoupee(route.Role);
            if (coupee != null)
            {
                Console.WriteLine($"[Aiguillage] {type} ({route.Role}) refusé : fonction coupée.");
                await DireAsync(session, stream, coupee);
                return Issue.FonctionCoupee;
            }

            try
            {
                await route.Traiter(new ContexteMessage(session, stream, payload, payloadStr, type));
                return Issue.Traite;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Aiguillage] {type} ({route.Role}) a planté : {ex.Message}");
                try
                {
                    ActivityJournal.Current.Write("aiguillage.erreur", session.AccountId, session.CharacterId,
                                                  new { type, role = route.Role, erreur = ex.GetType().Name, message = ex.Message });
                }
                catch { }
                return Issue.Erreur;
            }
        }

        private static async Task DireAsync(GameSession session, NetworkStream? stream, string texte)
        {
            byte[] trame = ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte));
            try { await new ContexteMessage(session, stream, trame, "", Op.Lqn).EnvoyerAsync(trame); }
            catch (Exception ex) { Console.WriteLine($"[Aiguillage] Le joueur n'a pas pu être prévenu de la coupure : {ex.Message}"); }
        }

        internal static string Nettoyer(string type)
        {
            string t = type.Trim();
            return t.StartsWith(Op.Prefix, StringComparison.Ordinal) ? t.Substring(Op.Prefix.Length) : t;
        }

        /// <summary>Pour les tests : oublie toutes les routes et la découverte.</summary>
        internal static void Vider() => Registre.Vider();

        /// <summary>Pour les tests : refaire la découverte au prochain message.</summary>
        internal static void Reinitialiser() => Registre.Reinitialiser();
    }

    /// <summary>
    /// La table des routes et sa découverte (étape D1b-71, même modèle que <c>RegistreEffetsUsage</c>
    /// de D1b-68) : tout est lu d'abord, puis inscrit, puis le drapeau est levé, le tout sous un verrou
    /// pris seulement tant que la découverte n'est pas faite. Qui arrive pendant la lecture attend sa
    /// fin au lieu de lire une table à moitié vide ; une lecture ratée ne garde rien et se refait au
    /// message suivant ; une route qui lit la table pendant sa propre découverte ne boucle pas.
    /// </summary>
    internal sealed class RegistreRoutes
    {
        private readonly Func<IEnumerable<RouteMessage>> _source;
        private readonly ConcurrentDictionary<string, RouteMessage> _routes = new(StringComparer.Ordinal);

        /// <summary>Les routes à condition (<see cref="RouteMessage.Prend"/>), plusieurs par code, dans l'ordre d'inscription.</summary>
        private readonly ConcurrentDictionary<string, RouteMessage[]> _partagees = new(StringComparer.Ordinal);
        private readonly object _verrouPartagees = new();

        /// <summary>Les messages de l'ancienne chaîne qui ont un rôle (<see cref="RouteMessage.AncienneChaine"/>).</summary>
        private readonly ConcurrentDictionary<string, RouteMessage> _anciennes = new(StringComparer.Ordinal);
        private readonly object _verrouDecouverte = new();
        private volatile bool _decouvert;
        private Thread? _lecteur;

        internal RegistreRoutes(Func<IEnumerable<RouteMessage>> source) => _source = source;

        internal bool EstDecouvert => _decouvert;

        internal bool EstVide => _routes.IsEmpty && _partagees.IsEmpty && _anciennes.IsEmpty;

        internal RouteMessage Inscrire(RouteMessage route)
        {
            if (string.IsNullOrWhiteSpace(route.Type)) throw new ArgumentException("Une route sans code de message.");
            var propre = route with { Type = Aiguillage.Nettoyer(route.Type) };
            string type = propre.Type;
            if (propre.AncienneChaine)
            {
                if (!_anciennes.TryAdd(type, propre))
                    throw new InvalidOperationException($"Le message « {type} » a déjà un rôle dans l'ancienne chaîne ({_anciennes[type].Role}).");
                return propre;
            }
            if (propre.Prend != null)
            {
                lock (_verrouPartagees)
                {
                    var avant = _partagees.TryGetValue(type, out var l) ? l : Array.Empty<RouteMessage>();
                    if (avant.Any(r => r.Role == propre.Role))
                        throw new InvalidOperationException($"Le message « {type} » a déjà la route « {propre.Role} ».");
                    _partagees[type] = avant.Append(propre).ToArray();
                }
                return propre;
            }
            if (!_routes.TryAdd(type, propre))
                throw new InvalidOperationException($"Le message « {type} » a déjà une route ({_routes[type].Role}).");
            return propre;
        }

        internal bool Retirer(string type)
        {
            string t = Aiguillage.Nettoyer(type);
            bool a = _routes.TryRemove(t, out _);
            bool b;
            lock (_verrouPartagees) b = _partagees.TryRemove(t, out _);
            bool c = _anciennes.TryRemove(t, out _);
            return a || b || c;
        }

        /// <summary>Retire exactement cette route (et rien d'autre du même code).</summary>
        private void RetirerUne(RouteMessage route)
        {
            if (route.AncienneChaine)
            {
                _anciennes.TryRemove(new KeyValuePair<string, RouteMessage>(route.Type, route));
                return;
            }
            if (route.Prend == null)
            {
                _routes.TryRemove(new KeyValuePair<string, RouteMessage>(route.Type, route));
                return;
            }
            lock (_verrouPartagees)
            {
                if (!_partagees.TryGetValue(route.Type, out var l)) return;
                var reste = l.Where(r => !ReferenceEquals(r, route)).ToArray();
                if (reste.Length == 0) _partagees.TryRemove(route.Type, out _);
                else _partagees[route.Type] = reste;
            }
        }

        internal IReadOnlyList<RouteMessage> Toutes()
        {
            Decouvrir();
            return Inscrites();
        }

        internal bool Connait(string type)
            => _routes.ContainsKey(type) || _partagees.ContainsKey(type) || _anciennes.ContainsKey(type);

        /// <summary>Les routes inscrites à cet instant, sans lancer la découverte.</summary>
        internal IReadOnlyList<RouteMessage> Inscrites()
        {
            return _routes.Values.Concat(_partagees.Values.SelectMany(l => l)).Concat(_anciennes.Values)
                          .OrderBy(r => r.Type, StringComparer.Ordinal).ToList();
        }

        /// <summary>Une route à condition d'abord (la première qui prend), puis la route sans condition, puis le rôle dans l'ancienne chaîne ; null : pas à nous.</summary>
        internal RouteMessage? Choisir(ContexteMessage essai)
        {
            string type = essai.Type;
            if (_partagees.TryGetValue(type, out var partagees))
            {
                foreach (var r in partagees)
                {
                    bool prend;
                    try { prend = r.Prend!(essai); }
                    catch (Exception ex) { Console.WriteLine($"[Aiguillage] {type} ({r.Role}) : la condition a planté : {ex.Message}"); prend = false; }
                    if (prend) return r;
                }
            }
            return _routes.TryGetValue(type, out var route) ? route
                 : _anciennes.TryGetValue(type, out var ancienne) ? ancienne : null;
        }

        internal void Decouvrir()
        {
            if (_decouvert) return;                                               // chemin de chaque message : un booléen
            if (ReferenceEquals(Volatile.Read(ref _lecteur), Thread.CurrentThread)) return;   // question pendant la lecture
            lock (_verrouDecouverte)
            {
                if (_decouvert) return;
                Volatile.Write(ref _lecteur, Thread.CurrentThread);
                var posees = new List<RouteMessage>();
                try
                {
                    // Tout lire d'abord (une classe qui plante ne laisse rien à moitié), inscrire ensuite.
                    var lues = _source().ToList();
                    foreach (var r in lues) posees.Add(Inscrire(r));
                    _decouvert = true;                                            // levé seulement une fois tout inscrit
                    var codes = _routes.Keys.Concat(_partagees.Keys).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();
                    if (codes.Count > 0)
                        Console.WriteLine($"[Aiguillage] {codes.Count} message(s) aiguillé(s) : {string.Join(", ", codes)}.");
                }
                catch (Exception ex)
                {
                    // Rien n'est gardé de cette lecture : elle est refaite au message suivant (et une route en
                    // double y refuse de nouveau, bruyamment).
                    foreach (var r in posees) RetirerUne(r);
                    Console.WriteLine($"[Aiguillage] Lecture des routes ratée, refaite au prochain message : {ex.Message}");
                    throw;
                }
                finally
                {
                    Volatile.Write(ref _lecteur, null);
                }
            }
        }

        internal void Vider()
        {
            lock (_verrouDecouverte)
            {
                _routes.Clear();
                _anciennes.Clear();
                lock (_verrouPartagees) _partagees.Clear();
                _decouvert = true;
            }
        }

        internal void Reinitialiser()
        {
            lock (_verrouDecouverte)
            {
                _routes.Clear();
                _anciennes.Clear();
                lock (_verrouPartagees) _partagees.Clear();
                _decouvert = false;
            }
        }
    }
}
