using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Handlers;

namespace Astresang.Server.Ajouts.Commun
{
    /// <summary>Ce que reçoit une commande inscrite au registre.</summary>
    /// <param name="Arguments">Ce qui suit la commande, tel quel.</param>
    /// <param name="Compte">Le compte qui l'a tapée (celui de la connexion, jamais ce que dit le client).</param>
    /// <param name="Langue">La langue du joueur (« fr », « en », « es »).</param>
    /// <param name="Repondre">Envoie une ligne d'information au joueur (ou à la console du panel).</param>
    public sealed record ContexteCommande(NetworkStream Stream, string Commande, string Arguments, long Compte, long Personnage,
                                         string Langue, Func<string, Task> Repondre);

    /// <summary>
    /// Une commande déclarée par son module : sa fiche du catalogue (noms, catégorie, syntaxe, texte),
    /// le <b>droit</b> qu'elle demande (null : ouverte à tous), et ce qu'elle fait.
    /// </summary>
    public sealed record CommandeDeclaree(CommandeCatalogue Fiche, string? Droit, Func<ContexteCommande, Task> Traiter);

    /// <summary>
    /// Ce qui déclare des commandes : une classe dans son propre fichier, avec un constructeur sans
    /// paramètre ; le registre la trouve tout seul.
    /// </summary>
    public interface IDeclareCommandes
    {
        IEnumerable<CommandeDeclaree> Commandes();
    }

    /// <summary>
    /// Le registre des commandes du jeu (étape D1b-02). Une nouvelle commande se déclare ici, avec son
    /// droit, depuis le fichier de son module : <c>CommandHandler</c> l'aiguille en un seul appel, le
    /// registre des droits (<c>Admin\Droits\RegistreCommandes</c>) et le catalogue (panel, console,
    /// documentation) la lisent tout seuls. Les commandes d'avant gardent leur place.
    /// </summary>
    public static class RegistreCommandesJeu
    {
        private static readonly ConcurrentDictionary<string, CommandeDeclaree> ParNom = new(StringComparer.OrdinalIgnoreCase);
        private static readonly List<CommandeDeclaree> Ordre = new();
        private static readonly object Verrou = new();
        private static int _decouvert;

        /// <summary>Inscrit une commande. Un nom déjà pris (par une autre inscrite) est refusé.</summary>
        public static void Inscrire(CommandeDeclaree commande)
        {
            ArgumentNullException.ThrowIfNull(commande);
            var noms = Noms(commande.Fiche).ToList();
            lock (Verrou)
            {
                foreach (string nom in noms)
                {
                    if (ParNom.TryGetValue(nom, out var autre) && !ReferenceEquals(autre, commande))
                        throw new InvalidOperationException($"La commande « {nom} » est déjà inscrite ({autre.Fiche.Nom}).");
                }
                foreach (string nom in noms) ParNom[nom] = commande;
                Ordre.Add(commande);
            }
        }

        /// <summary>La commande inscrite sous ce nom (affiché, interne ou alias), ou null.</summary>
        public static CommandeDeclaree? Trouver(string nom)
        {
            Decouvrir();
            return nom != null && ParNom.TryGetValue(nom, out var c) ? c : null;
        }

        /// <summary>Les commandes inscrites, dans l'ordre d'inscription.</summary>
        public static IReadOnlyList<CommandeDeclaree> Toutes()
        {
            Decouvrir();
            lock (Verrou) return Ordre.ToList();
        }

        /// <summary>Si ce nom est une commande inscrite (le registre des droits le demande).</summary>
        public static bool Connait(string nom) => Trouver(nom) != null;

        /// <summary>Le droit d'une commande inscrite. <paramref name="inscrite"/> : faux si elle n'est pas au registre.</summary>
        public static string? Droit(string nom, out bool inscrite)
        {
            var c = Trouver(nom);
            inscrite = c != null;
            return c?.Droit;
        }

        public static void Decouvrir() => Decouvrir(typeof(RegistreCommandesJeu).Assembly);

        internal static void Decouvrir(Assembly assemblage)
        {
            if (Volatile.Read(ref _decouvert) == 1) return;
            // Sous verrou, et le drapeau levé seulement à la fin (DP-32) : avant, un second appelant voyait le
            // drapeau levé et lisait une liste encore à moitié remplie (tests en parallèle : « .monstre » introuvable).
            lock (VerrouDecouverte)
            {
                if (_decouvert == 1 || _enDecouverte) return;   // un module qui lit le registre pendant la découverte
                _enDecouverte = true;
                try
                {
                foreach (var type in Reglages.ReglagesServeur.TypesDe(assemblage)
                             .Where(t => typeof(IDeclareCommandes).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface)
                             .Where(t => t.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes) != null)
                             .OrderBy(t => t.FullName, StringComparer.Ordinal))
                {
                    foreach (var c in ((IDeclareCommandes)Activator.CreateInstance(type, nonPublic: true)!).Commandes())
                        Inscrire(c);
                }
                }
                finally
                {
                    _enDecouverte = false;
                    Volatile.Write(ref _decouvert, 1);   // une seule découverte, même ratée (comme avant)
                }
            }
        }

        private static readonly object VerrouDecouverte = new();
        private static bool _enDecouverte;

        private static IEnumerable<string> Noms(CommandeCatalogue f)
            => f.Alias.Append(f.Nom).Append(f.Interne).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase);

        /// <summary>Pour les tests : retire une commande inscrite.</summary>
        internal static void Retirer(CommandeDeclaree commande)
        {
            lock (Verrou)
            {
                Ordre.Remove(commande);
                foreach (var nom in ParNom.Where(p => ReferenceEquals(p.Value, commande)).Select(p => p.Key).ToList())
                    ParNom.TryRemove(nom, out _);
            }
        }
    }
}
