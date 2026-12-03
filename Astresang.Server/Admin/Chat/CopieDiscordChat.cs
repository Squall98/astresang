using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Astresang.Server.Admin.ChatDuJeu
{
    /// <summary>
    /// La copie des canaux publics sur Discord [S2.9, MA.26] : « [Commerce] Zorko : … », un salon par
    /// destination (staff ou public), messages regroupés toutes les quelques secondes, au plus
    /// <see cref="MessagesParTour"/> envois par salon et par tour (Discord accepte environ 5 messages
    /// en 5 s). Les messages privés n'y entrent jamais : <see cref="Ajouter"/> les refuse.
    /// </summary>
    public sealed class CopieDiscordChat
    {
        /// <summary>Le salon privé du staff : l'adresse rangée par DP-02 (<c>Secrets.DiscordChat</c>).</summary>
        public const string SecretStaff = Securite.Secrets.DiscordChat;

        /// <summary>Le salon ouvert aux joueurs : à créer à l'ouverture du Discord. Sans adresse, rien ne part.</summary>
        public const string SecretPublic = Securite.Secrets.DiscordChatPublic;

        public const int MessagesParTour = 4;
        public const int TailleMessage = 1900;
        public const int FileMax = 2000;

        private readonly Func<string, string, Task<bool>> _envoyer;
        private readonly Func<bool> _permis;
        private readonly Dictionary<DestinationCopie, Queue<string>> _files = new();
        private readonly object _verrou = new();
        private Timer? _minuterie;
        private int _enCours;

        public long Perdues { get; private set; }
        public long Envoyees { get; private set; }

        /// <summary>Ce qui serait parti, quand Discord est coupé ici (copie d'essai) : la preuve sans rien envoyer.</summary>
        public List<string> NonEnvoyees { get; } = new();

        /// <param name="envoyer">Le nom du secret et le texte ; vrai si Discord l'a pris.</param>
        /// <param name="permis">Le serveur a-t-il le droit de contacter Discord ici ?</param>
        public CopieDiscordChat(Func<string, string, Task<bool>> envoyer, Func<bool> permis)
        {
            _envoyer = envoyer;
            _permis = permis;
        }

        /// <summary>Met une ligne en file. Un canal fermé (privé, groupe, guilde…) ne passe jamais.</summary>
        public bool Ajouter(DestinationCopie destination, int canal, string nom, string texte)
        {
            if (destination == DestinationCopie.Aucune || !CanauxChat.Public(canal)) return false;
            string ligne = $"[{CanauxChat.Nom(canal)}] {Nettoyer(nom)} : {Nettoyer(texte)}";
            lock (_verrou)
            {
                if (!_files.TryGetValue(destination, out var file)) _files[destination] = file = new Queue<string>();
                if (file.Count >= FileMax)
                {
                    file.Dequeue();
                    Perdues++;
                }
                file.Enqueue(ligne);
            }
            return true;
        }

        /// <summary>Lance le tour régulier (le serveur démarré seulement).</summary>
        public void Demarrer(TimeSpan intervalle)
            => _minuterie = new Timer(_ => _ = TourAsync(), null, intervalle, intervalle);

        public void Arreter() => _minuterie?.Dispose();

        /// <summary>
        /// Un tour : pour chaque destination, les lignes en attente regroupées en messages d'au plus
        /// <see cref="TailleMessage"/> caractères. Un envoi raté remet ses lignes en tête de file.
        /// </summary>
        public async Task TourAsync()
        {
            if (Interlocked.Exchange(ref _enCours, 1) == 1) return;
            try
            {
                foreach (var destination in new[] { DestinationCopie.Staff, DestinationCopie.Public })
                {
                    for (int envoi = 0; envoi < MessagesParTour; envoi++)
                    {
                        var (texte, lignes) = Prendre(destination);
                        if (lignes.Count == 0) break;

                        string secret = destination == DestinationCopie.Public ? SecretPublic : SecretStaff;
                        if (!_permis())
                        {
                            lock (_verrou)
                            {
                                NonEnvoyees.Add(texte);
                                if (NonEnvoyees.Count > 200) NonEnvoyees.RemoveAt(0);
                            }
                            Console.WriteLine($"[Chat → Discord] Non envoyée (Discord coupé ici), salon « {secret} » :\n{texte}");
                            continue;
                        }

                        bool parti;
                        try { parti = await _envoyer(secret, texte); }
                        catch (Exception) { parti = false; }

                        if (parti)
                        {
                            Envoyees += lignes.Count;
                            continue;
                        }
                        Remettre(destination, lignes);
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Chat → Discord] Tour raté : {ex.GetType().Name}");
            }
            finally
            {
                Interlocked.Exchange(ref _enCours, 0);
            }
        }

        public int EnAttente(DestinationCopie destination)
        {
            lock (_verrou) return _files.TryGetValue(destination, out var f) ? f.Count : 0;
        }

        private (string Texte, List<string> Lignes) Prendre(DestinationCopie destination)
        {
            lock (_verrou)
            {
                var lignes = new List<string>();
                if (!_files.TryGetValue(destination, out var file)) return ("", lignes);
                int taille = 0;
                while (file.Count > 0)
                {
                    string l = file.Peek();
                    if (l.Length > TailleMessage) l = l[..(TailleMessage - 1)] + "…";
                    if (lignes.Count > 0 && taille + l.Length + 1 > TailleMessage) break;
                    file.Dequeue();
                    lignes.Add(l);
                    taille += l.Length + 1;
                }
                return (string.Join("\n", lignes), lignes);
            }
        }

        private void Remettre(DestinationCopie destination, List<string> lignes)
        {
            lock (_verrou)
            {
                var file = _files[destination];
                var tout = lignes.Concat(file).Take(FileMax).ToList();
                file.Clear();
                foreach (var l in tout) file.Enqueue(l);
            }
        }

        /// <summary>
        /// Une ligne du jeu, rendue inoffensive pour Discord : ni retour à la ligne, ni mise en forme
        /// (* _ ~ ` | > #), ni mention (« @ » suivi d'un espace insécable étroit), ni lien cliquable.
        /// Les mentions sont de toute façon coupées par <c>EnvoiDiscord.Corps</c>.
        /// </summary>
        public static string Nettoyer(string? texte)
        {
            var sb = new StringBuilder();
            foreach (char c in texte ?? "")
            {
                if (c == '\r' || c == '\n' || c == '\t') { sb.Append(' '); continue; }
                if ("*_~`|>#[]\\".IndexOf(c) >= 0) sb.Append('\\');
                sb.Append(c);
                if (c == '@') sb.Append('​');
            }
            return sb.ToString().Replace("://", ":​//");
        }
    }
}
