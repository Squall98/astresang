using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Astresang.Launcher
{
    /// <summary>
    /// Los ajustes de ESTA copia del emulador: sus puertos, el nombre de su candado y su carpeta
    /// de bases. Se leen de <c>instancia.json</c>, en la raíz de la copia (la carpeta de
    /// <c>.astresang-root</c>).
    ///
    /// Sin el fichero todo vale lo de siempre (8888, 15881, 5555, 5556, 6337, 7443, candado sin
    /// apellido, <c>bases\</c>): la instalación normal no cambia en nada. El fichero existe para
    /// poder tener varias copias en marcha a la vez en el mismo PC —el servidor principal y el
    /// taller de una etapa, o dos talleres— sin que se peleen por los puertos, por el candado
    /// «uno de cada» ni por las bases.
    ///
    /// <code>
    /// {
    ///   "nombre": "D1a-02",            // apellido del candado y de los ficheros del perfil
    ///   "desfase": 100,                // se suma a todos los puertos de siempre
    ///   "puertos": { "chat": 6500 },   // o un puerto concreto, que manda sobre el desfase
    ///   "desfase_interno": 1000,       // los servicios en claro escuchan más lejos (ver Interno)
    ///   "bases": "bases",              // relativa a la raíz de la copia, o absoluta
    ///   "auth": "bases",               // la carpeta del auth.db compartido (étape D1b-04)
    ///   "monde": "test"                // el monde que sirve esta copia: «officiel» o «test» (D1b-04)
    /// }
    /// </code>
    ///
    /// Astresang (étape D1b-04, deux mondes): el monde de test es un segundo proceso del mismo
    /// servidor, desde la misma carpeta, con su propio fichero de instancia (variable de entorno
    /// <see cref="VariableDeEntorno"/>, p. ej. <c>instancia-monde-test.json</c>): sus puertos, sus
    /// bases (<c>bases\monde-test</c>), el auth.db del oficial («auth») y sus registros aparte.
    ///
    /// Un fichero que está pero no se entiende NO vuelve a los valores de siempre: lanza un error.
    /// Volver callando a 8888 sería justo pelearse con el servidor principal y, peor, con
    /// <c>bases</c> por defecto escribir en las bases de otro.
    /// </summary>
    public sealed class Instancia
    {
        /// <summary>El nombre del fichero, en la raíz de la copia.</summary>
        public const string Fichero = "instancia.json";

        public const int HaapiDeSiempre = 8888;
        public const int ZaapDeSiempre = 15881;
        public const int JuegoDeSiempre = 5555;
        public const int NodoDeSiempre = 5556;
        public const int ChatDeSiempre = 6337;
        public const int TlsDeSiempre = 7443;
        public const int AdminDeSiempre = 8889;
        public const string BasesDeSiempre = "bases";

        /// <summary>El desfase más grande: el que deja el puerto más alto (Zaap) dentro de los 65535.</summary>
        public const int DesfaseMaximo = 65535 - ZaapDeSiempre;

        /// <summary>Apellido de la copia; vacío en la instalación normal.</summary>
        public string Nombre { get; private set; } = "";

        /// <summary>HAAPI y canal de mando del lanzador.</summary>
        public int PuertoHaapi { get; private set; } = HaapiDeSiempre;

        /// <summary>Zaap (TCP) y nombre de su tubería.</summary>
        public int PuertoZaap { get; private set; } = ZaapDeSiempre;

        /// <summary>El del juego: el cliente se conecta aquí.</summary>
        public int PuertoJuego { get; private set; } = JuegoDeSiempre;

        public int PuertoNodo { get; private set; } = NodoDeSiempre;

        public int PuertoChat { get; private set; } = ChatDeSiempre;

        /// <summary>El terminal TLS: la única puerta abierta a la red (D1a-28).</summary>
        public int PuertoTls { get; private set; } = TlsDeSiempre;

        /// <summary>L'API d'administration (DP-06) : 127.0.0.1 seulement, jamais par le terminal TLS.</summary>
        public int PuertoAdmin { get; private set; } = AdminDeSiempre;

        /// <summary>Lo que se suma a los puertos en los que escuchan de verdad los servicios en claro.</summary>
        public int DesfaseInterno { get; private set; }

        /// <summary>
        /// El puerto en el que escucha de verdad un servicio en claro. Es el anunciado salvo con
        /// «desfase_interno», que sirve para probar en un solo PC un lanzador en modo remoto y su
        /// servidor: el relé del lanzador se queda con los puertos anunciados, los mismos que en
        /// producción, y el juego no tiene forma de saltarse el terminal.
        /// </summary>
        public int Interno(int puerto) => puerto + DesfaseInterno;

        /// <summary>La carpeta de las bases tal como viene escrita (relativa o absoluta).</summary>
        public string Bases { get; private set; } = BasesDeSiempre;

        /// <summary>Verdadero cuando el fichero dice algo distinto de «bases».</summary>
        public bool BasesPropias => !string.Equals(Bases, BasesDeSiempre, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// La carpeta del auth.db tal como viene escrita, o vacío: el auth.db va entonces con las
        /// demás bases. El monde de test la apunta al del oficial: las cuentas y los tickets de
        /// entrada son los mismos en los dos mondes (étape D1b-04).
        /// </summary>
        public string Auth { get; private set; } = "";

        /// <summary>El monde que sirve esta copia: «officiel», «test», o vacío (el de siempre, oficial).</summary>
        public string Monde { get; private set; } = "";

        /// <summary>Verdadero en el proceso del monde de test.</summary>
        public bool EsMondeTest => string.Equals(Monde, "test", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Variable de entorno que elige OTRO fichero de instancia (relativo a la raíz, o absoluto):
        /// así corre el monde de test desde la misma carpeta que el oficial. El fichero tiene que
        /// existir: sin él, error, nunca los valores de siempre (serían los puertos del oficial).
        /// </summary>
        public const string VariableDeEntorno = "ASTRESANG_INSTANCIA";

        /// <summary>De dónde salió: la ruta del fichero, o vacío si son los valores de siempre.</summary>
        public string Origen { get; private set; } = "";

        /// <summary>Los seis puertos, en el orden en que se cuentan en el registro.</summary>
        public IReadOnlyList<int> Puertos => new[] { PuertoHaapi, PuertoZaap, PuertoJuego, PuertoNodo, PuertoChat, PuertoTls };

        /// <summary>Los de siempre.</summary>
        public static Instancia DeSiempre() => new Instancia();

        private static readonly Lazy<Instancia> _actual = new Lazy<Instancia>(
            () => Cargar(Paths.Root));

        /// <summary>
        /// La de esta copia, leída una vez. Si el fichero está mal, cada acceso relanza el mismo
        /// error: el servidor y el lanzador lo tocan al empezar, dentro de su try, para decirlo.
        /// </summary>
        public static Instancia Actual => _actual.Value;

        /// <summary>Lee <c>instancia.json</c> de esa raíz, o los valores de siempre si no está.</summary>
        public static Instancia Cargar(string raiz)
        {
            string ruta = Path.Combine(raiz ?? "", Fichero);
            string? elegido = Environment.GetEnvironmentVariable(VariableDeEntorno);
            if (!string.IsNullOrWhiteSpace(elegido))
            {
                ruta = Path.Combine(raiz ?? "", elegido.Trim());
                if (!File.Exists(ruta)) throw Error(ruta, $"n'existe pas (demandé par la variable {VariableDeEntorno})");
            }
            if (!File.Exists(ruta)) return DeSiempre();
            Instancia leida = Leer(File.ReadAllText(ruta), ruta);
            leida.Origen = ruta;
            return leida;
        }

        /// <summary>Lee el texto de un instancia.json. <paramref name="donde"/> sólo sirve para el mensaje de error.</summary>
        public static Instancia Leer(string json, string donde = Fichero)
        {
            var i = new Instancia();
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json ?? "", new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });
            }
            catch (JsonException ex)
            {
                throw Error(donde, $"n'est pas un JSON valide ({ex.Message})");
            }

            using (doc)
            {
                JsonElement raiz = doc.RootElement;
                if (raiz.ValueKind != JsonValueKind.Object) throw Error(donde, "doit être un objet { … }");

                foreach (JsonProperty p in raiz.EnumerateObject())
                {
                    switch (p.Name)
                    {
                        case "nombre":
                            if (p.Value.ValueKind != JsonValueKind.String) throw Error(donde, "« nombre » doit être un texte");
                            i.Nombre = p.Value.GetString()!.Trim();
                            // Va en el nombre de un mutex y de ficheros del perfil: sólo lo seguro.
                            if (!Regex.IsMatch(i.Nombre, "^[A-Za-z0-9_-]{0,40}$"))
                                throw Error(donde, "« nombre » n'accepte que des lettres sans accent, des chiffres, « - » et « _ » (40 au plus)");
                            break;
                        case "desfase":
                            if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out int desfase) || desfase < 0 || desfase > DesfaseMaximo)
                                throw Error(donde, $"« desfase » doit être un entier entre 0 et {DesfaseMaximo}");
                            i.PuertoHaapi += desfase;
                            i.PuertoZaap += desfase;
                            i.PuertoJuego += desfase;
                            i.PuertoNodo += desfase;
                            i.PuertoChat += desfase;
                            i.PuertoTls += desfase;
                            i.PuertoAdmin += desfase;
                            break;
                        case "desfase_interno":
                            if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out int interno) || interno < 0 || interno > 10000)
                                throw Error(donde, "« desfase_interno » doit être un entier entre 0 et 10000");
                            i.DesfaseInterno = interno;
                            break;
                        case "puertos":
                        case "bases":
                            break; // después del desfase, que ya está sumado: ver abajo
                        case "auth":
                            if (p.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.Value.GetString()))
                                throw Error(donde, "« auth » doit être un dossier");
                            i.Auth = p.Value.GetString()!.Trim();
                            break;
                        case "monde":
                            string monde = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()!.Trim().ToLowerInvariant() : "";
                            if (monde != "officiel" && monde != "test")
                                throw Error(donde, "« monde » vaut « officiel » ou « test »");
                            i.Monde = monde;
                            break;
                        default:
                            throw Error(donde, $"« {p.Name} » inconnu (valeurs possibles : nombre, desfase, desfase_interno, puertos, bases, auth, monde)");
                    }
                }

                // Los puertos escritos uno a uno mandan sobre el desfase, se escriban antes o después.
                if (raiz.TryGetProperty("puertos", out JsonElement puertos))
                {
                    if (puertos.ValueKind != JsonValueKind.Object) throw Error(donde, "« puertos » doit être un objet { … }");
                    foreach (JsonProperty p in puertos.EnumerateObject())
                    {
                        if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out int n) || n < 1 || n > 65535)
                            throw Error(donde, $"le port « {p.Name} » doit être un entier entre 1 et 65535");
                        switch (p.Name)
                        {
                            case "haapi": i.PuertoHaapi = n; break;
                            case "zaap": i.PuertoZaap = n; break;
                            case "juego": i.PuertoJuego = n; break;
                            case "nodo": i.PuertoNodo = n; break;
                            case "chat": i.PuertoChat = n; break;
                            case "tls": i.PuertoTls = n; break;
                            case "admin": i.PuertoAdmin = n; break;
                            default: throw Error(donde, $"port « {p.Name} » inconnu (valeurs possibles : haapi, zaap, juego, nodo, chat, tls, admin)");
                        }
                    }
                }

                if (raiz.TryGetProperty("bases", out JsonElement bases))
                {
                    if (bases.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(bases.GetString()))
                        throw Error(donde, "« bases » doit être un dossier");
                    i.Bases = bases.GetString()!.Trim();
                }
            }

            var todos = i.Puertos.Append(i.PuertoAdmin).ToList();
            if (todos.Any(p => p > 65535)) throw Error(donde, "avec ce décalage, un port dépasse 65535");
            if (todos.Distinct().Count() != todos.Count)
                throw Error(donde, $"deux services sur le même port ({string.Join(", ", todos)})");
            return i;
        }

        /// <summary>
        /// El nombre del candado «uno de cada» de un programa. Sin apellido es el de siempre, así
        /// que una copia con nombre no choca con la instalación normal ni con otra copia.
        /// </summary>
        public string Candado(string programa) => Nombre.Length == 0 ? programa : programa + "-" + Nombre;

        /// <summary>«fichero.ext» o «fichero-nombre.ext»: lo que esta copia guarda en el perfil.</summary>
        public string FicheroDelPerfil(string fichero)
            => Nombre.Length == 0 ? fichero
               : Path.GetFileNameWithoutExtension(fichero) + "-" + Nombre + Path.GetExtension(fichero);

        /// <summary>La carpeta de las bases, ya resuelta contra la raíz de la copia.</summary>
        public string CarpetaDeBases(string raiz) => Path.GetFullPath(Path.Combine(raiz, Bases));

        /// <summary>La carpeta del auth.db compartido, ya resuelta, o null si va con las demás bases.</summary>
        public string? CarpetaDeAuth(string raiz) => Auth.Length == 0 ? null : Path.GetFullPath(Path.Combine(raiz, Auth));

        /// <summary>Una línea para el registro.</summary>
        public string Describir()
            => (Origen.Length == 0 ? "valeurs par défaut" : Origen) +
               $" · nom « {Nombre} » · HAAPI {PuertoHaapi}, Zaap {PuertoZaap}, jeu {PuertoJuego}, " +
               $"nœud {PuertoNodo}, chat {PuertoChat}, TLS {PuertoTls} · bases « {Bases} »" +
               (Auth.Length > 0 ? $" · auth « {Auth} »" : "") + (Monde.Length > 0 ? $" · monde « {Monde} »" : "");

        private static InvalidOperationException Error(string donde, string que)
            => new InvalidOperationException($"{donde} : {que}.");
    }
}
