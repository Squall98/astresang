using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Network;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Les sorts qu'un PNJ apprend (étape D1a-53) : <c>datos/sorts_apprenables.json</c>.
    /// </summary>
    /// <remarks>
    /// Une réponse d'un PNJ apprend le sort : elle prend le coût et le note pour le personnage. La
    /// conversation elle-même reste dans <c>content/npcs/dialogues.json</c>. Le sort appris se
    /// garde dans <see cref="SpellChoices"/> et <see cref="SpellTable.KnownFor"/> l'ajoute à la
    /// liste, donc aux trois messages qui la portent : le panneau, la barre, le combat.
    /// </remarks>
    public static class SortsApprenables
    {
        public sealed record Cout(int Objet, int Quantite);

        public sealed record Sort(int SpellId, string Nom, int Pnj, long Reponse, int Niveau,
                                  IReadOnlyList<Cout> Couts);

        /// <summary>« Has aprendido el hechizo $spell{0} » (type 0), texte du jeu.</summary>
        internal const int MessageAppris = 1177;

        private static readonly Lazy<List<Sort>> _sorts = new(() => Lire(Fichier()));

        public static IReadOnlyList<Sort> Tous => _sorts.Value;

        private static string Fichier()
            => Path.Combine(Astresang.Launcher.Paths.Root, "datos", "sorts_apprenables.json");

        /// <summary>Le fichier lu. Sans fichier ou illisible : aucun sort, et le serveur le dit.</summary>
        internal static List<Sort> Lire(string fichier)
        {
            var sorts = new List<Sort>();
            if (!File.Exists(fichier))
            {
                Console.WriteLine("[Sorts appris] Pas de sorts_apprenables.json : aucun PNJ n'apprend de sort.");
                return sorts;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
                foreach (var e in doc.RootElement.GetProperty("sorts").EnumerateArray())
                {
                    var couts = new List<Cout>();
                    foreach (var c in e.GetProperty("cout").EnumerateArray())
                    {
                        couts.Add(new Cout(c.GetProperty("objet").GetInt32(), c.GetProperty("quantite").GetInt32()));
                    }

                    sorts.Add(new Sort(e.GetProperty("sort").GetInt32(), e.GetProperty("nom").GetString() ?? "",
                                       e.GetProperty("pnj").GetInt32(), e.GetProperty("reponse").GetInt64(),
                                       e.GetProperty("niveau").GetInt32(), couts));
                }
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IOException)
            {
                Console.WriteLine($"[Sorts appris] sorts_apprenables.json illisible, aucun sort : {ex.Message}");
                sorts.Clear();
            }

            return sorts;
        }

        /// <summary>Le sort que cette réponse de ce PNJ apprend, ou null.</summary>
        public static Sort? De(int pnj, long reponse)
        {
            foreach (var sort in Tous)
            {
                if (sort.Pnj == pnj && sort.Reponse == reponse) return sort;
            }
            return null;
        }

        /// <summary>
        /// Ce sort peut-il s'apprendre maintenant ? Sans effet : l'appelant dit le coût et le niveau.
        /// </summary>
        internal static bool Possible(Sort sort, int niveau, Func<int, int> combien)
        {
            if (niveau < sort.Niveau) return false;
            foreach (var cout in sort.Couts)
            {
                if (combien(cout.Objet) < cout.Quantite) return false;
            }
            return true;
        }

        /// <summary>
        /// Enlève des réponses celles qui demandent ce que le personnage n'a pas, ou qui lui
        /// reprendraient le coût d'un sort déjà connu. Une réponse gratuite reste : la reprendre
        /// ne fait rien, et la conversation garde sa dernière réplique.
        /// </summary>
        public static long[] Filtrer(int pnj, long[] reponses)
        {
            var gardees = new List<long>(reponses.Length);
            foreach (long reponse in reponses)
            {
                var sort = De(pnj, reponse);
                if (sort != null && (sort.Couts.Count > 0 || sort.Niveau > 0)
                    && (SpellChoices.Connait(sort.SpellId)
                        || !Possible(sort, GameState.CharacterLevel, Equipment.HowMany)))
                {
                    continue;
                }
                gardees.Add(reponse);
            }
            return gardees.ToArray();
        }

        /// <summary>
        /// La réponse a été choisie : prend le coût, note le sort, l'envoie au jeu. False si elle
        /// était refusée (conditions changées depuis l'affichage, ou message forgé), sans rien prendre.
        /// </summary>
        public static async Task<bool> ApprendreAsync(NetworkStream stream, Sort sort)
        {
            if (SpellChoices.Connait(sort.SpellId))
            {
                Console.WriteLine($"[Sorts appris] {sort.Nom} ({sort.SpellId}) est déjà connu : rien de pris.");
                return true;
            }

            if (!Possible(sort, GameState.CharacterLevel, Equipment.HowMany))
            {
                Console.WriteLine($"[Sorts appris] {sort.Nom} ({sort.SpellId}) refusé : niveau ou objets manquants.");
                return false;
            }

            var pris = new List<Cout>();
            foreach (var cout in sort.Couts)
            {
                if (await Equipment.TakeAsync(stream, cout.Objet, cout.Quantite))
                {
                    pris.Add(cout);
                    continue;
                }

                // Tout ou rien : ce qui a été pris avant cet objet revient.
                foreach (var rendu in pris) await Equipment.GiveAsync(stream, rendu.Objet, rendu.Quantite);
                Console.WriteLine($"[Sorts appris] {sort.Nom} : l'objet {cout.Objet} n'a pas pu être pris, tout est rendu.");
                return false;
            }

            SpellChoices.Apprendre(sort.SpellId);

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Hms, ConnectionProtocol.BuildSpellList(GameState.Breed,
                    GameState.CharacterLevel, SessionContext.Current.AccountId)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Itg, ConnectionProtocol.BuildSpellBar(GameState.Breed,
                    GameState.CharacterLevel)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildSystemMessage(
                    MessageAppris, sort.SpellId.ToString())));

            Console.WriteLine($"[Sorts appris] {sort.Nom} ({sort.SpellId}) appris par le personnage " +
                              $"{SessionContext.State.CharacterId} auprès du PNJ {sort.Pnj}.");
            return true;
        }
    }
}
