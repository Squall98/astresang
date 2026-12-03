using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Commun
{
    /// <summary>Un objet qui vient d'arriver dans un inventaire (butin, commande, quête, achat…).</summary>
    /// <param name="Personnage">Le personnage qui le reçoit.</param>
    /// <param name="Uid">L'objet (sa ligne) ; une pile qui grossit garde le même.</param>
    /// <param name="Quantite">Ce qui vient d'arriver, pas le total de la pile.</param>
    public sealed record ObjetAjoute(long Personnage, long Uid, int Gid, int Quantite);

    /// <summary>
    /// Les accroches du jeu (étape D1b-02) : les points où un module se branche sans toucher au cœur.
    /// Chaque point a un seul appel dans le code d'origine ; les modules s'y abonnent depuis leur
    /// propre fichier. Un abonné qui plante est noté et sauté : il ne fait jamais tomber le jeu.
    ///
    /// <list type="bullet">
    /// <item><see cref="EntreeDansLeMonde"/> / <see cref="SortieDuMonde"/> : la connexion d'un personnage
    /// (entrée dans le monde, retour à la liste, fermeture du jeu).</item>
    /// <item><see cref="AjouterFiltreVisibilite"/> : les acteurs de la carte, « qui voit qui » (DP-20 : invisibilité du staff).</item>
    /// <item><see cref="ObjetAjoute"/> : un objet qui arrive dans un inventaire.</item>
    /// <item><see cref="EtatModules"/> : l'état propre à chaque module, par connexion.</item>
    /// <item><see cref="AjouterComplementCarte"/> : des champs en plus dans le <c>jss</c> d'une carte (D1b-37 : les maisons).</item>
    /// </list>
    /// </summary>
    public static class Accroches
    {
        /// <summary>Un personnage vient d'entrer dans le monde (connexion, ou retour après la liste).</summary>
        public static event Action<GameSession>? EntreeDansLeMonde;

        /// <summary>Un personnage quitte le monde (retour à la liste, jeu fermé, connexion coupée).</summary>
        public static event Action<GameSession>? SortieDuMonde;

        /// <summary>Un objet vient d'arriver dans un inventaire.</summary>
        public static event Action<ObjetAjoute>? ObjetAjoute;

        // ─── Les appels du code d'origine ───────────────────────────────────

        public static void PublierEntree(GameSession session) => Publier(EntreeDansLeMonde, session, "entrée dans le monde");

        public static void PublierSortie(GameSession session)
        {
            Publier(SortieDuMonde, session, "sortie du monde");
            EtatModules.Oublier(session);
        }

        public static void PublierObjetAjoute(long personnage, long uid, int gid, int quantite)
        {
            if (quantite <= 0) return;
            Publier(ObjetAjoute, new ObjetAjoute(personnage, uid, gid, quantite), "objet ajouté");
        }

        // ─── La carte affichée (étape D1b-18) ───────────────────────────────

        /// <summary>
        /// Le joueur vient de recevoir les acteurs de sa carte (<c>jss</c> puis <c>lva</c>), à chaque
        /// arrivée sur une carte. Pour montrer ce que la liste du <c>jss</c> ne porte pas (un percepteur)
        /// par un message à part, sans toucher à la construction de la carte.
        /// </summary>
        public static event Func<GameSession, long, System.Threading.Tasks.Task>? CarteAffichee;

        /// <summary>L'appel unique : après le <c>lva</c> de la carte (par <c>Quests.OnMapEnteredAsync</c>).</summary>
        public static async System.Threading.Tasks.Task PublierCarteAfficheeAsync(GameSession session, long carte)
        {
            var abonnes = CarteAffichee;
            if (abonnes == null || session == null || carte == 0) return;
            foreach (var abonne in abonnes.GetInvocationList().Cast<Func<GameSession, long, System.Threading.Tasks.Task>>())
            {
                try { await abonne(session, carte); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Accroches] Un abonné de « carte affichée » ({abonne.Method.DeclaringType?.Name}.{abonne.Method.Name}) a planté : {ex.Message}");
                }
            }
        }

        // ─── Un PNJ à qui l'on parle (étape D1b-217) ────────────────────────

        /// <summary>
        /// Le joueur vient d'ouvrir le dialogue d'un PNJ (après la question envoyée) : (session, PNJ, carte).
        /// Le tutoriel s'y branche (Maître Darm, Ganymède au Temple Céleste).
        /// </summary>
        public static event Func<GameSession, int, long, System.Threading.Tasks.Task>? PnjParle;

        /// <summary>L'appel unique : au début de <c>Quests.OnTalkingToAsync</c>.</summary>
        public static async System.Threading.Tasks.Task PublierPnjParleAsync(GameSession session, int pnj, long carte)
        {
            var abonnes = PnjParle;
            if (abonnes == null || session == null || pnj == 0) return;
            foreach (var abonne in abonnes.GetInvocationList().Cast<Func<GameSession, int, long, System.Threading.Tasks.Task>>())
            {
                try { await abonne(session, pnj, carte); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Accroches] Un abonné de « PNJ qui parle » ({abonne.Method.DeclaringType?.Name}.{abonne.Method.Name}) a planté : {ex.Message}");
                }
            }
        }

        // ─── Les acteurs de la carte ────────────────────────────────────────

        private static readonly ConcurrentDictionary<string, Func<long, GameSession, bool>> FiltresVisibilite = new(StringComparer.Ordinal);

        /// <summary>
        /// Ajoute une règle « qui voit qui » : (personnage qui regarde, session regardée) → visible.
        /// Toutes les règles doivent dire oui. Le nom remplace une règle du même nom.
        /// </summary>
        public static void AjouterFiltreVisibilite(string nom, Func<long, GameSession, bool> voit) => FiltresVisibilite[nom] = voit;

        public static bool RetirerFiltreVisibilite(string nom) => FiltresVisibilite.TryRemove(nom, out _);

        /// <summary>Si ce personnage voit cette session sur sa carte. On se voit toujours soi-même.</summary>
        public static bool Voit(long observateur, GameSession acteur)
        {
            if (acteur.CharacterId == observateur || FiltresVisibilite.IsEmpty) return true;
            foreach (var (nom, filtre) in FiltresVisibilite)
            {
                try
                {
                    if (!filtre(observateur, acteur)) return false;
                }
                catch (Exception ex)
                {
                    // Un filtre en panne ne doit pas cacher tout le monde : on montre.
                    Console.WriteLine($"[Accroches] Filtre de visibilité « {nom} » en panne : {ex.Message}");
                }
            }
            return true;
        }

        /// <summary>Les autres joueurs de la carte que ce personnage voit (lui exclu).</summary>
        public static IEnumerable<GameSession> AutresVisibles(long mapId, long observateur)
            => SessionRegistry.OnMap(mapId).Where(s => s.CharacterId > 0 && s.CharacterId != observateur && Voit(observateur, s));

        // ─── Ce que les modules ajoutent au jss (étape D1b-37) ───────────────

        private static readonly ConcurrentDictionary<string, Func<long, long, byte[]?>> ComplementsCarte = new(StringComparer.Ordinal);

        /// <summary>
        /// Ajoute des champs au <c>jss</c> d'une carte : (carte, compte du joueur) → champs entiers déjà
        /// encodés (tag compris), ou null. Un message protobuf accepte des champs mis bout à bout, donc la
        /// construction de la carte n'en sait rien (les maisons de la carte, champ 9). Le nom remplace un
        /// complément du même nom.
        /// </summary>
        public static void AjouterComplementCarte(string nom, Func<long, long, byte[]?> complement) => ComplementsCarte[nom] = complement;

        public static bool RetirerComplementCarte(string nom) => ComplementsCarte.TryRemove(nom, out _);

        /// <summary>L'appel unique : la fin de <c>ConnectionProtocol.BuildMapActors</c>.</summary>
        public static byte[] CompleterCarte(long carte, long compte, byte[] jss)
        {
            if (ComplementsCarte.IsEmpty) return jss;
            var sortie = new List<byte>(jss);
            foreach (var (nom, complement) in ComplementsCarte)
            {
                try
                {
                    var champs = complement(carte, compte);
                    if (champs is { Length: > 0 }) sortie.AddRange(champs);
                }
                catch (Exception ex)
                {
                    // Un complément en panne ne doit pas casser la carte : elle part sans lui.
                    Console.WriteLine($"[Accroches] Complément de carte « {nom} » en panne : {ex.Message}");
                }
            }
            return sortie.ToArray();
        }

        // ─── Outils ─────────────────────────────────────────────────────────

        private static void Publier<T>(Action<T>? abonnes, T valeur, string quoi)
        {
            if (abonnes == null) return;
            foreach (var abonne in abonnes.GetInvocationList().Cast<Action<T>>())
            {
                try { abonne(valeur); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Accroches] Un abonné de « {quoi} » ({abonne.Method.DeclaringType?.Name}.{abonne.Method.Name}) a planté : {ex.Message}");
                }
            }
        }

        /// <summary>Pour les tests : retire tous les abonnés et les filtres.</summary>
        internal static void Vider()
        {
            EntreeDansLeMonde = null;
            SortieDuMonde = null;
            ObjetAjoute = null;
            CarteAffichee = null;
            PnjParle = null;
            FiltresVisibilite.Clear();
            ComplementsCarte.Clear();
        }
    }

    /// <summary>
    /// L'état propre à chaque module, par connexion : un module y range ce qu'il doit retenir pour un
    /// joueur connecté (un échange ouvert, une fenêtre de marchand…) sans ajouter de champ à
    /// <c>GameSession</c> ni à <c>SessionState</c>. Oublié tout seul à la sortie du monde et quand la
    /// connexion disparaît.
    /// </summary>
    public static class EtatModules
    {
        private static readonly ConditionalWeakTable<GameSession, ConcurrentDictionary<Type, object>> Etats = new();

        /// <summary>L'état de type <typeparamref name="T"/> de cette connexion, créé vide au premier appel.</summary>
        public static T De<T>(GameSession session) where T : class, new()
            => (T)Etats.GetOrCreateValue(session).GetOrAdd(typeof(T), _ => new T());

        /// <summary>L'état s'il existe déjà, sinon null (sans le créer).</summary>
        public static T? SiPresent<T>(GameSession session) where T : class
            => Etats.TryGetValue(session, out var d) && d.TryGetValue(typeof(T), out var o) ? (T)o : null;

        /// <summary>Retire l'état d'un module pour cette connexion.</summary>
        public static void Retirer<T>(GameSession session) where T : class
        {
            if (Etats.TryGetValue(session, out var d)) d.TryRemove(typeof(T), out _);
        }

        /// <summary>Oublie tout l'état de cette connexion.</summary>
        public static void Oublier(GameSession session) => Etats.Remove(session);
    }
}
