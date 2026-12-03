using Astresang.Launcher;
using Astresang.Server.Reglages;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Astresang.Server.Managers
{
    /// <summary>Les réglages des défis (étape D1a-27 ; S4.16, S10.54, S10.55, MA.15, cahier 6.5).</summary>
    internal sealed class ReglagesDefis : IDeclareReglages
    {
        internal const string Bonus = "defis.bonus";
        internal const string HorsDonjon = "defis.nombre_hors_donjon";
        internal const string EnDonjon = "defis.nombre_en_donjon";
        internal const string DureeChoix = "defis.duree_choix";
        internal const string Imposes = "defis.imposes";
        internal const string ImposesHorsDonjon = "defis.imposes_hors_donjon";
        internal const int BonusMax = 1000;

        /// <summary>
        /// Défis à succès imposés dans la salle du boss : allumés, comme l'officiel (décision DV.129 du 21/11 :
        /// seuls les défis surveillés par le serveur, les réussir donne le succès du donjon, sans bonus).
        /// Valeur de départ ; le panel la change (non = comme avant).
        /// </summary>
        internal const bool ImposesDeDepart = true;

        /// <summary>
        /// Le tableau du cahier, dans son ordre : Statue, Pusillanime, Anachorète, Collant, Versatile,
        /// Zombie, Nomade, Survivant, Premier, Dernier, Élitiste, Focus, Hardi, Barbare, Intouchable.
        /// </summary>
        internal const string BonusDeDepart =
            "2:40/15;40:25/10;39:25/10;37:25/10;6:25/25;1:15/10;8:15/10;33:25/25;" +
            "3:15/15;4:15/15;32:20/20;31:30/30;36:25/10;9:5/5;17:60/60";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Texte(Bonus, "Défis",
                "Les défis proposés et ce qu'ils donnent, défi:XP/butin en %. Un défi absent n'est plus proposé.",
                BonusDeDepart) with
            {
                Verifier = v => Challenges.LeerBonus(v) != null ? v.Trim() : null,
                Attendu = "des défis séparés par des points-virgules : 2:40/15;40:25/10",
            };
            yield return Reglage.Nombre(HorsDonjon, "Défis", "Défis à choisir dans un combat hors donjon.", 1, 0, 5);
            yield return Reglage.Nombre(EnDonjon, "Défis", "Défis à choisir dans un combat en donjon.", 2, 0, 5);
            yield return Reglage.Nombre(DureeChoix, "Défis",
                "Secondes pour choisir un défi ; ensuite le serveur choisit.", 15, 1, 120);
            yield return Reglage.OuiNon(Imposes, "Défis",
                "Ajouter sans bonus les défis à succès que le serveur sait surveiller, en salle de boss et selon le réglage dédié hors donjon.",
                ImposesDeDepart);
            yield return Reglage.OuiNon(ImposesHorsDonjon, "Défis",
                "Imposer aussi hors donjon les défis à succès de Pandala et des anomalies dont les conditions sont remplies.",
                true);
        }
    }

    /// <summary>
    /// Los retos del combate: lo que se elige en la preparación y da un extra al ganar.
    ///
    /// ─── De dónde salen ─────────────────────────────────────────────────────────────────────
    ///
    /// De la tabla del cliente, 842 entradas, con sus nombres y descripciones ya traducidos
    /// —lo hace tools/extraer_retos.py—. Cada reto trae dos criterios en un idioma propio muy
    /// corto: <c>activacion</c> dice cuándo se puede ofrecer y <c>cumplimiento</c> qué hay que
    /// hacer para lograrlo.
    ///
    /// ─── El bonus NO está en el cliente ─────────────────────────────────────────────────────
    ///
    /// La tabla no lleva ninguna bonificación: la pone el servidor y viaja por el cable dentro
    /// del ldd, una de experiencia y otra de botín. Las de Astresang son el ajuste
    /// <c>defis.bonus</c> (S10.54, S10.55, cahier 6.5), y lo que no está en él no se ofrece.
    ///
    /// ─── Cuándo se puede ofrecer un reto ────────────────────────────────────────────────────
    ///
    /// El criterio de activación explica por qué los poutchs no dan retos: casi todos exigen
    /// <c>GL&gt;4,0</c>, o sea nivel de grupo por encima de cuatro, y contra un poutch de nivel 1
    /// no se llega. Los hay que exigen un monstruo concreto (<c>GM&gt;0,1185,1</c>); ésos no se
    /// ofrecen aquí, porque el servidor real los IMPONE, no los propone, y eso es otra historia.
    /// </summary>
    public static class Challenges
    {
        /// <summary>Un reto de la tabla del cliente.</summary>
        public sealed class Challenge
        {
            public int Id { get; init; }
            public string Name { get; init; } = "";

            /// <summary>Clé du nom dans les textes du jeu (nombre_id), 0 si inconnue (étape D1a-48).</summary>
            public long NameId { get; init; }

            /// <summary>
            /// Le nom écrit dans la console : celui du jeu dans la langue du réglage journal.langue_noms
            /// (français par défaut), sinon le nom espagnol du catalogue (étape D1a-48).
            /// </summary>
            public string NomJournal
            {
                get
                {
                    if (NameId <= 0) return Name;
                    try
                    {
                        string nom = TextesClient.Nom(NameId, Reglages.ReglagesJournal.LangueNoms());
                        return string.IsNullOrWhiteSpace(nom) ? Name : nom;
                    }
                    catch
                    {
                        return Name;
                    }
                }
            }
            public string Description { get; init; } = "";
            public int Category { get; init; }

            /// <summary>Con cuáles no puede convivir. Manda entre los ya fijados, no entre los ofrecidos.</summary>
            public IReadOnlyList<int> Incompatible { get; init; } = Array.Empty<int>();

            /// <summary>Cuándo se puede ofrecer, en el idioma corto de la tabla.</summary>
            public string Activation { get; init; } = "";

            /// <summary>Qué hay que hacer para cumplirlo.</summary>
            public string Completion { get; init; } = "";

            /// <summary>Nivel de grupo por encima del cual se puede ofrecer. Cero si no hace falta.</summary>
            public int MinGroupLevel { get; init; }

            /// <summary>Sólo vale dentro de una mazmorra.</summary>
            public bool DungeonOnly { get; init; }

            /// <summary>Exige que en el grupo haya un monstruo concreto.</summary>
            public bool NeedsMonster => Monsters.Count > 0;

            /// <summary>DV.162 : un défi à monstre dont l'activation ne demande pas de donjon (Gm=d) ; le catalogue en a 89 (56 de Pandala, 33 d'anomalies).</summary>
            internal bool ImponibleFueraDeMazmorra
                => NeedsMonster && !Activation.Contains("Gm=d", StringComparison.Ordinal);

            /// <summary>Qué monstruos tienen que estar delante para que este reto exista.</summary>
            public IReadOnlyList<int> Monsters { get; init; } = Array.Empty<int>();

            /// <summary>
            /// Más de cuántos luchadores tiene que haber en cada bando: el <c>GN&gt;1,0</c> y el
            /// <c>GN&gt;1,1</c> del criterio. Sin esto, a uno que pelea solo se le ofrecía «acaba
            /// pegado a un aliado», que no se puede, y «ningún aliado muere», que se regala; y
            /// contra un único monstruo, «el señalado cae el primero».
            /// </summary>
            public int MoreAlliesThan => CuantosPide(Activation, 0);
            public int MoreEnemiesThan => CuantosPide(Activation, 1);

            /// <summary>Menos de cuántos personajes pide: el <c>GN&lt;k,0</c> (Solo, Dúo…). Cero si no lo pide.</summary>
            public int FewerAlliesThan
            {
                get
                {
                    var hallado = Regex.Match(Activation, @"GN<(\d+),0(?!\d)");
                    return hallado.Success ? int.Parse(hallado.Groups[1].Value) : 0;
                }
            }

            /// <summary>¿Se puede proponer con este grupo delante?</summary>
            public bool Fits(int groupLevel, int aliados, int enemigos)
                => !DungeonOnly && !NeedsMonster && MinGroupLevel > 0 && groupLevel > MinGroupLevel
                   && aliados > MoreAlliesThan && enemigos > MoreEnemiesThan;

            private static int CuantosPide(string criterio, int bando)
            {
                var hallado = Regex.Match(criterio, $@"GN>(\d+),{bando}(?!\d)");
                return hallado.Success ? int.Parse(hallado.Groups[1].Value) : 0;
            }
        }

        /// <summary>Lo que da un reto cumplido, en tanto por ciento.</summary>
        public readonly record struct Bonus(int Xp, int Butin);

        // Se cambian enteras al leer (D1a-63): quien lee a la vez ve la tabla vieja o la nueva, nunca una a medias.
        private static Dictionary<int, Challenge> _byId = new();
        private static HashSet<int> _vigilados = new();

        /// <summary>Los retos que trae cada monstruo puestos: monstruo → los suyos.</summary>
        private static Dictionary<int, List<Challenge>> _byMonster = new();

        public static int Count => _byId.Count;
        public static int WithMonsterCount => _byMonster.Count;

        /// <summary>
        /// Deja en la oferta SÓLO lo que se sabe vigilar. Un reto que nadie comprueba no se rompe
        /// nunca, así que al ganar saldría cumplido y pagaría el extra: ofrecerlo sería regalar
        /// experiencia y botín en cada combate.
        /// </summary>
        public static void OnlyOffer(IEnumerable<int> vigilados)
        {
            _vigilados = new HashSet<int>(vigilados);
            int cuantos = 0;
            foreach (int id in BonusDeLaTabla().Keys)
            {
                if (_vigilados.Contains(id) && _byId.ContainsKey(id)) cuantos++;
            }
            Console.WriteLine($"[Défis] {cuantos} seront proposés avec leur bonus d'Astresang.");
        }

        public static Challenge? Get(int id) => _byId.TryGetValue(id, out var reto) ? reto : null;

        /// <summary>El bonus que vale ahora un reto; cero si no está en la tabla, como los impuestos.</summary>
        public static Bonus BonusOf(int id)
            => BonusDeLaTabla().TryGetValue(id, out var bonus) ? bonus : default;

        private static Dictionary<int, Bonus> BonusDeLaTabla()
            => LeerBonus(ReglagesServeur.Valeur(ReglagesDefis.Bonus)) ?? new Dictionary<int, Bonus>();

        /// <summary>
        /// Lee el ajuste <c>defis.bonus</c>: «reto:experiencia/botín» separados por punto y coma.
        /// Null si algo no se entiende, que es lo que hace que el panel lo rechace.
        /// </summary>
        internal static Dictionary<int, Bonus>? LeerBonus(string texto)
        {
            var tabla = new Dictionary<int, Bonus>();
            foreach (string uno in (texto ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var hallado = Regex.Match(uno, @"^(\d+)\s*:\s*(\d+)\s*/\s*(\d+)$");
                if (!hallado.Success
                    || !int.TryParse(hallado.Groups[1].Value, out int id) || id <= 0
                    || !int.TryParse(hallado.Groups[2].Value, out int xp) || xp > ReglagesDefis.BonusMax
                    || !int.TryParse(hallado.Groups[3].Value, out int butin) || butin > ReglagesDefis.BonusMax
                    || !tabla.TryAdd(id, new Bonus(xp, butin)))
                {
                    return null;
                }
            }
            return tabla;
        }

        public static void Initialize()
        {
            var byId = new Dictionary<int, Challenge>();
            var byMonster = new Dictionary<int, List<Challenge>>();

            string path = Paths.Resolve("retos_3.6.10.10.json");
            if (!File.Exists(path))
            {
                Console.WriteLine($"[Défis] {Path.GetFileName(path)} manquant ; aucun ne sera proposé. " +
                                  "Le générer avec tools/extraer_retos.py.");
                (_byId, _byMonster) = (byId, byMonster);
                return;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("retos", out var retos)) return;

                foreach (var entry in retos.EnumerateObject())
                {
                    if (!int.TryParse(entry.Name, out int id)) continue;
                    var d = entry.Value;

                    var incompatible = new List<int>();
                    if (d.TryGetProperty("incompatibles", out var lista))
                    {
                        foreach (var uno in lista.EnumerateArray()) incompatible.Add(uno.GetInt32());
                    }

                    var reto = new Challenge
                    {
                        Id = id,
                        Name = Text(d, "nombre"),
                        NameId = d.TryGetProperty("nombre_id", out var ni) && ni.ValueKind == JsonValueKind.Number ? ni.GetInt64() : 0,
                        Description = Text(d, "descripcion"),
                        Category = d.TryGetProperty("categoria", out var c) ? c.GetInt32() : 0,
                        Incompatible = incompatible,
                        Activation = Text(d, "activacion"),
                        Completion = Text(d, "cumplimiento"),
                        MinGroupLevel = d.TryGetProperty("nivel_umbral", out var u)
                                        && u.ValueKind == JsonValueKind.Number ? u.GetInt32() : 0,
                        DungeonOnly = d.TryGetProperty("solo_mazmorra", out var m)
                                      && m.ValueKind == JsonValueKind.True,
                        Monsters = Monsters(d),
                    };

                    byId[id] = reto;
                    if (reto.NeedsMonster)
                    {
                        foreach (int bicho in reto.Monsters)
                        {
                            if (!byMonster.TryGetValue(bicho, out var suyos))
                            {
                                suyos = new List<Challenge>();
                                byMonster[bicho] = suyos;
                            }
                            suyos.Add(reto);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Défis] Lecture impossible : {ex.Message}");
                (_byId, _byMonster) = (byId, byMonster);
                return;
            }

            (_byId, _byMonster) = (byId, byMonster);
            Console.WriteLine($"[Défis] {_byId.Count} défis dans la table du client.");
        }

        /// <summary>
        /// Los retos que IMPONE el contenido: los que exigen un monstruo que está delante.
        ///
        /// Éstos no se proponen, se ponen, y llegan con el extra a cero. Está medido en la
        /// anomalía: el jugador eligió uno de los dos normales, el servidor rellenó el que
        /// faltaba, y detrás mandó tres kww más —772 Duelo, 773 Prudente y 774 Superviviente—
        /// que no se habían ofrecido nunca y que van sin porcentaje. Los tres exigen el monstruo
        /// 5781, que era justo el de esa anomalía.
        ///
        /// Son los que llevan logro detrás, así que se le quitan al personaje que ya los tenga
        /// hecho: un logro se hace una vez.
        /// </summary>
        /// <param name="personajes">
        /// Cuántos personajes pelean (D1a-63). Mayor que cero, se quitan los que piden menos
        /// (<c>GN&lt;k,0</c> de la activación: Solo, Dúo, Trío…), que no se pueden cumplir; cero, no se mira.
        /// </param>
        public static IReadOnlyList<Challenge> Imposed(IEnumerable<int> monsters,
                                                       IReadOnlyCollection<int> alreadyDone, int personajes = 0)
            => Imposed(monsters, alreadyDone, personajes, null);

        internal static IReadOnlyList<Challenge> ImposedOutsideDungeon(IEnumerable<int> monsters,
            IReadOnlyCollection<int> alreadyDone, int personajes, Func<int, int> aliadosConHechizo)
            => Imposed(monsters, alreadyDone, personajes, aliadosConHechizo);

        private static IReadOnlyList<Challenge> Imposed(IEnumerable<int> monsters,
            IReadOnlyCollection<int> alreadyDone, int personajes, Func<int, int>? aliadosConHechizo)
        {
            bool fueraDeMazmorra = aliadosConHechizo != null;
            var salida = new List<Challenge>();
            var puestos = new HashSet<int>();
            var presentes = new List<int>(monsters);

            foreach (int bicho in presentes)
            {
                if (!_byMonster.TryGetValue(bicho, out var suyos)) continue;
                foreach (var reto in suyos)
                {
                    if (fueraDeMazmorra && !reto.ImponibleFueraDeMazmorra) continue;
                    if (alreadyDone.Contains(reto.Id)) continue;
                    // Lo que nadie vigila no se impone: saldría siempre cumplido (D1a-60).
                    if (!Handlers.ChallengeWatcher.SabeVigilar(reto.Id)) continue;
                    if (personajes > 0 && reto.FewerAlliesThan > 0 && personajes >= reto.FewerAlliesThan) continue;
                    if (fueraDeMazmorra)
                    {
                        if (personajes <= 0 || ActivacionDe(reto.Activation, presentes, personajes, aliadosConHechizo) != true)
                            continue;
                    }
                    else if (personajes > 0 && ActivacionDe(reto.Activation, presentes, personajes) == false) continue;
                    if (!puestos.Add(reto.Id)) continue;
                    salida.Add(reto);
                }
            }
            return salida;
        }

        /// <summary>
        /// True, false, or null when the group's activation cannot be determined (D1b-124).
        /// Reads <c>GM</c>, <c>GN</c>, and <c>Gm=d</c>, plus <c>GS</c> when the caller provides
        /// the number of allies who know a spell. Outside a dungeon DV.162 requires a true result.
        /// </summary>
        internal static bool? ActivacionDe(string criterio, IReadOnlyCollection<int> enemigos, int personajes,
            Func<int, int>? aliadosConHechizo = null)
        {
            string texto = (criterio ?? "").Trim();
            if (texto.Length == 0) return null;
            int en = 0;
            bool? dice = Oes(texto, ref en, enemigos, personajes, aliadosConHechizo);
            return en == texto.Length ? dice : null;
        }

        private static bool? Oes(string texto, ref int en, IReadOnlyCollection<int> enemigos, int personajes,
            Func<int, int>? aliadosConHechizo)
        {
            bool? dice = Ys(texto, ref en, enemigos, personajes, aliadosConHechizo);
            while (en < texto.Length && texto[en] == '|')
            {
                en++;
                bool? otro = Ys(texto, ref en, enemigos, personajes, aliadosConHechizo);
                dice = dice == true || otro == true ? true : dice == null || otro == null ? null : false;
            }
            return dice;
        }

        private static bool? Ys(string texto, ref int en, IReadOnlyCollection<int> enemigos, int personajes,
            Func<int, int>? aliadosConHechizo)
        {
            bool? dice = Termino(texto, ref en, enemigos, personajes, aliadosConHechizo);
            while (en < texto.Length && texto[en] == '&')
            {
                en++;
                bool? otro = Termino(texto, ref en, enemigos, personajes, aliadosConHechizo);
                dice = dice == false || otro == false ? false : dice == null || otro == null ? null : true;
            }
            return dice;
        }

        private static bool? Termino(string texto, ref int en, IReadOnlyCollection<int> enemigos, int personajes,
            Func<int, int>? aliadosConHechizo)
        {
            if (en < texto.Length && texto[en] == '(')
            {
                en++;
                bool? dentro = Oes(texto, ref en, enemigos, personajes, aliadosConHechizo);
                if (en >= texto.Length || texto[en] != ')') return null;
                en++;
                return dentro;
            }
            int desde = en;
            while (en < texto.Length && texto[en] != '&' && texto[en] != '|' && texto[en] != ')') en++;
            string codigo = texto.Substring(desde, en - desde);
            if (codigo == "Gm=d") return true;

            var monstruo = Regex.Match(codigo, @"^GM([<>=!])(\d+),(\d+),1$");
            if (monstruo.Success)
            {
                if (!int.TryParse(monstruo.Groups[2].Value, out int cuantos) || !int.TryParse(monstruo.Groups[3].Value, out int cual)) return null;
                int hay = 0;
                foreach (int uno in enemigos) if (uno == cual) hay++;
                return Compara(hay, monstruo.Groups[1].Value, cuantos);
            }
            var bando = Regex.Match(codigo, @"^GN([<>=!])(\d+),([01])$");
            if (bando.Success)
            {
                if (!int.TryParse(bando.Groups[2].Value, out int cuantos)) return null;
                int hay = bando.Groups[3].Value == "0" ? personajes : enemigos.Count;
                return Compara(hay, bando.Groups[1].Value, cuantos);
            }
            // En Pandala, GS cita los identificadores de los hechizos aprendidos (Révérence,
            // Lanterne des Spiritueurs). La sala del jefe conserva su lectura anterior.
            if (aliadosConHechizo != null)
            {
                var hechizo = Regex.Match(codigo, @"^GS([<>=!])(\d+),(\d+),0$");
                if (hechizo.Success && int.TryParse(hechizo.Groups[2].Value, out int cuantos)
                    && int.TryParse(hechizo.Groups[3].Value, out int cual))
                    return Compara(aliadosConHechizo(cual), hechizo.Groups[1].Value, cuantos);
            }
            return null;
        }

        private static bool Compara(int hay, string signo, int cuantos) => signo switch
        {
            "<" => hay < cuantos,
            ">" => hay > cuantos,
            "=" => hay == cuantos,
            _ => hay != cuantos,
        };

        private static List<int> Monsters(JsonElement d)
        {
            var salida = new List<int>();
            if (d.TryGetProperty("monstruos_requeridos", out var lista)
                && lista.ValueKind == JsonValueKind.Array)
            {
                foreach (var uno in lista.EnumerateArray())
                {
                    if (uno.ValueKind == JsonValueKind.Number) salida.Add(uno.GetInt32());
                }
            }
            return salida;
        }

        private static string Text(JsonElement d, string campo)
            => d.TryGetProperty(campo, out var v) && v.ValueKind == JsonValueKind.String
               ? (v.GetString() ?? "") : "";

        /// <summary>
        /// Dos candidatos para proponer, o ninguno si no hay de dónde sacarlos.
        ///
        /// Son ALTERNATIVAS entre sí, así que no hace falta que sean compatibles el uno con el
        /// otro —en las capturas se ofrecieron juntos dos que la tabla marca como incompatibles—.
        /// Lo que sí se respeta es lo que ya está FIJADO: contra eso sí manda la lista.
        /// </summary>
        public static IReadOnlyList<Challenge> Pair(int groupLevel, int aliados, int enemigos,
                                                    IReadOnlyCollection<int> alreadyFixed, Random dado)
        {
            var pool = new List<Challenge>();
            foreach (int id in BonusDeLaTabla().Keys)
            {
                var reto = Get(id);
                if (reto == null || !_vigilados.Contains(id)) continue;
                if (!reto.Fits(groupLevel, aliados, enemigos)) continue;
                if (alreadyFixed.Contains(reto.Id)) continue;
                if (ClashesWithFixed(reto, alreadyFixed)) continue;
                pool.Add(reto);
            }

            if (pool.Count == 0) return Array.Empty<Challenge>();
            if (pool.Count == 1) return new[] { pool[0] };

            int uno = dado.Next(pool.Count);
            int otro = dado.Next(pool.Count - 1);
            if (otro >= uno) otro++;
            return new[] { pool[uno], pool[otro] };
        }

        /// <summary>¿Choca con alguno de los ya fijados? La incompatibilidad va en los dos sentidos.</summary>
        private static bool ClashesWithFixed(Challenge reto, IReadOnlyCollection<int> alreadyFixed)
        {
            foreach (int fijado in alreadyFixed)
            {
                if (reto.Incompatible.Contains(fijado)) return true;
                var otro = Get(fijado);
                if (otro != null && otro.Incompatible.Contains(reto.Id)) return true;
            }
            return false;
        }
    }
}
