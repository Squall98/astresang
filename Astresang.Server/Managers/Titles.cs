using Astresang.Launcher;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Los títulos y los ornamentos que existen en el juego.
    ///
    /// El título es el texto que sale bajo el nombre; el ornamento, el marco que lo rodea. El
    /// cliente ya tiene el catálogo entero en sus datos —539 títulos y 167 ornamentos— y lo que
    /// espera del servidor es solo la lista de los que uno TIENE, que manda una vez al entrar:
    ///
    ///   hhy { f1: [títulos], f2: [ornamentos] }     los dos empaquetados
    ///
    /// Lo que no está en esa lista lo pinta en gris. Lo que uno tiene son los que ha ganado
    /// (étape D1b-39), o todos si los réglages « d'office » están encendidos.
    ///
    /// Los ids salen de titles_ornaments.json, que genera tools/extract_titulos.py leyendo las
    /// tablas `titles` y `ornaments` del cliente.
    /// </summary>
    public static class Titles
    {
        private static readonly List<long> _titles = new List<long>();
        private static readonly List<long> _ornaments = new List<long>();

        /// <summary>
        /// Whether the lists are read in and safe to use. Volatile because the fast path in
        /// <see cref="Ensure"/> reads it outside the lock, and raised LAST.
        /// </summary>
        private static volatile bool _loaded;
        private static readonly object _lock = new object();

        /// <summary>Todo el catálogo de títulos del cliente (539), lo tenga uno o no.</summary>
        public static IReadOnlyList<long> Catalogue
        {
            get { Ensure(); return _titles; }
        }

        /// <summary>Todo el catálogo de ornamentos del cliente (167).</summary>
        public static IReadOnlyList<long> CatalogueOrnements
        {
            get { Ensure(); return _ornaments; }
        }

        /// <summary>
        /// Los títulos que TIENE el personaje de la sesión: todos, mientras el réglage
        /// titres.tous_d_office esté encendido; apagado, los que ha ganado y quedan apuntados en
        /// CharacterDiscoveries (étape D1b-39), como un personaje oficial.
        /// </summary>
        public static IReadOnlyList<long> All => Of(Network.SessionContext.State.CharacterId);

        /// <summary>Lo mismo con los ornamentos y su réglage, ornements.tous_d_office.</summary>
        public static IReadOnlyList<long> AllOrnaments => OrnamentsOf(Network.SessionContext.State.CharacterId);

        /// <summary>Los títulos que tiene un personaje (ver <see cref="All"/>).</summary>
        public static IReadOnlyList<long> Of(long characterId)
        {
            Ensure();
            return Reglages.ReglagesServeur.Booleen(Ajouts.Decouvertes.Decouvertes.ReglageTitres)
                ? _titles
                : Ajouts.Decouvertes.Decouvertes.De(characterId, Ajouts.Decouvertes.Genre.Titre);
        }

        /// <summary>Los ornamentos que tiene un personaje.</summary>
        public static IReadOnlyList<long> OrnamentsOf(long characterId)
        {
            Ensure();
            return Reglages.ReglagesServeur.Booleen(Ajouts.Decouvertes.Decouvertes.ReglageOrnements)
                ? _ornaments
                : Ajouts.Decouvertes.Decouvertes.De(characterId, Ajouts.Decouvertes.Genre.Ornement);
        }

        /// <summary>
        /// Reads the file, once per run. Kept as a separate call so the server pays for it at
        /// boot, with its log line, rather than on the first title somebody puts on.
        /// </summary>
        /// <remarks>
        /// Calling it again does nothing, on purpose: titles_ornaments.json comes out of the
        /// client and does not change while the server is up.
        /// </remarks>
        public static void Initialize() => Ensure();

        private static void Ensure()
        {
            if (_loaded) return;
            lock (_lock)
            {
                if (_loaded) return;
                try
                {
                    Load();
                }
                finally
                {
                    _loaded = true;   // in a finally so a missing file counts as tried
                }
            }
        }

        private static void Load()
        {
            string path = Paths.TitlesOrnamentsJson;
            if (!File.Exists(path))
            {
                Console.WriteLine($"[Titres] {Path.GetFileName(path)} absent ; il n'y aura ni titres ni " +
                                  "ornements. Le générer avec tools/extract_titulos.py.");
                return;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                Read(doc.RootElement, "titles", _titles);
                Read(doc.RootElement, "ornaments", _ornaments);

                Console.WriteLine($"[Titres] {_titles.Count} titres et {_ornaments.Count} ornements.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Titres] Lecture de {Path.GetFileName(path)} impossible : {ex.Message}");
            }
        }

        private static void Read(JsonElement root, string name, List<long> into)
        {
            if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) return;
            foreach (var entry in array.EnumerateArray())
            {
                if (entry.TryGetInt64(out long id)) into.Add(id);
            }
        }

        public static bool HasTitle(int id)
        {
            if (id == Wardrobe.None) return true;
            return All.Contains(id);
        }

        public static bool HasOrnament(int id)
        {
            if (id == Wardrobe.None) return true;
            return AllOrnaments.Contains(id);
        }
    }
}
