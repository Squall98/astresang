using System;
using System.Collections.Concurrent;
using Astresang.Launcher;
using Astresang.World.Client;

namespace Astresang.Server
{
    /// <summary>
    /// Les noms du jeu dans la langue du joueur, lus dans <c>Content/I18n/&lt;langue&gt;.bin</c> du
    /// client (<see cref="ClientText"/>). La table <c>Translations</c> de world.db ne garde qu'une
    /// langue, et le serveur y cherche des phrases espagnoles (DungeonDoor) : elle reste telle quelle.
    /// Une table s'ouvre au premier nom demandé dans sa langue (environ 28 Mo gardés en mémoire).
    /// </summary>
    public static class TextesClient
    {
        private static readonly ConcurrentDictionary<GameLanguage, ClientText?> Tables = new();

        public static GameLanguage LangueDe(string? code) => code?.Trim().ToLowerInvariant() switch
        {
            "en" => GameLanguage.English,
            "es" => GameLanguage.Spanish,
            "de" => GameLanguage.German,
            "pt" => GameLanguage.Portuguese,
            _ => GameLanguage.French,
        };

        /// <summary>Le texte de cette clé dans cette langue ; vide si la table ou la clé manque.</summary>
        public static string Nom(long cle, string? codeLangue)
        {
            var table = Tables.GetOrAdd(LangueDe(codeLangue), Ouvrir);
            return table?.Of(cle) ?? "";
        }

        private static ClientText? Ouvrir(GameLanguage langue)
            => ClientText.Open(Paths.ClientTextFile(ClientText.TagOf(langue)), langue,
                               motif => Console.WriteLine($"[TextesClient] {motif}"));
    }
}
