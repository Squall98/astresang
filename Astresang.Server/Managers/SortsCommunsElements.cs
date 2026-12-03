using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Network;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Les éléments cliquables qui donnent le parchemin d'un sort commun (étape D1b-244, comme
    /// l'officiel) : le crâne de la sortie du Cimetière des Mastodontes, l'urne de la sortie du
    /// Village Kanniboul, la table du laboratoire secret de l'Akadémie des Gobs. Lus dans
    /// <c>datos/sorts_communs_elements.json</c> ; le parchemin (effet 604) apprend ensuite la paire.
    /// </summary>
    /// <remarks>
    /// Le parchemin n'est donné qu'à qui ne connaît pas encore le sort et ne l'a pas déjà dans son
    /// sac : un clic de plus ne remplit pas le sac. Le niveau se vérifie à l'usage du parchemin
    /// (« Vous n'avez pas le niveau requis »), comme le dit le guide de l'officiel.
    /// </remarks>
    public static class SortsCommunsElements
    {
        public sealed record Element(long Carte, int Id, int Case, int Gfx, int Parchemin, int Sort, string Nom);

        private static readonly Lazy<List<Element>> _tous = new(() => Lire(Fichier()));

        public static IReadOnlyList<Element> Tous => _tous.Value;

        private static string Fichier()
            => Path.Combine(Astresang.Launcher.Paths.Root, "datos", "sorts_communs_elements.json");

        /// <summary>Le fichier lu ; absent ou illisible : aucun élément, et le serveur le dit.</summary>
        internal static List<Element> Lire(string fichier)
        {
            var liste = new List<Element>();
            if (!File.Exists(fichier)) return liste;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
                foreach (var e in doc.RootElement.GetProperty("elements").EnumerateArray())
                {
                    liste.Add(new Element(e.GetProperty("carte").GetInt64(), e.GetProperty("element").GetInt32(),
                        e.GetProperty("case").GetInt32(), e.GetProperty("gfx").GetInt32(),
                        e.GetProperty("parchemin").GetInt32(), e.GetProperty("sort").GetInt32(),
                        e.GetProperty("nom").GetString() ?? ""));
                }
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IOException)
            {
                Console.WriteLine($"[Sorts communs] sorts_communs_elements.json illisible, aucun élément : {ex.Message}");
                liste.Clear();
            }
            return liste;
        }

        public static Element? De(long carte, int element)
        {
            foreach (var e in Tous) if (e.Carte == carte && e.Id == element) return e;
            return null;
        }

        /// <summary>Ce que donne le clic : le parchemin, ou rien (sort déjà su, parchemin déjà là).</summary>
        internal static bool DonneLeParchemin(bool sortConnu, int parcheminsDansLeSac) => !sortConnu && parcheminsDansLeSac == 0;

        /// <summary>Le personnage connaît-il ce sort commun (sa base ou sa variante apprise) ?</summary>
        internal static bool Connu(int sort)
        {
            var paire = SpellTable.PairOf(sort);
            if (paire == null) return SpellChoices.Connait(sort);
            return SpellTable.EstOuverte(paire, SpellChoices.Chosen);
        }

        public static async Task UtiliserAsync(NetworkStream stream, long carte, int element)
        {
            var e = De(carte, element);
            if (e == null) return;
            long perso = SessionContext.State.CharacterId;

            if (!DonneLeParchemin(Connu(e.Sort), Equipment.HowMany(e.Parchemin)))
            {
                Console.WriteLine($"[Sorts communs] {e.Nom} : le personnage {perso} a déjà le sort ou son parchemin, rien de donné.");
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildInfoMessage(1, 1, Array.Empty<string>())));
                return;
            }

            if (!await Equipment.GiveAsync(stream, e.Parchemin, 1))
            {
                Console.WriteLine($"[Sorts communs] {e.Nom} : le parchemin {e.Parchemin} n'a pas pu être donné.");
                return;
            }
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildInfoMessage(0, 21,
                    new[] { "1", e.Parchemin.ToString(CultureInfo.InvariantCulture) })));
            Console.WriteLine($"[Sorts communs] {e.Nom} : parchemin {e.Parchemin} donné au personnage {perso} (élément {element}, carte {carte}).");
        }
    }
}
