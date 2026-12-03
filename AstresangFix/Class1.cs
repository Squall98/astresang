using System;
using MelonLoader;
using HarmonyLib;
using Il2CppThrift.Transport;
using Il2CppZaap_CSharp_Client;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using Il2CppCore.DataCenter;
using Il2CppCore.DataCenter.Metadata.World;
using Il2CppCore.DataCenter.Metadata.Item;
using Il2CppCore.UILogic.Admin;
using Il2CppCore.UILogic.Components.Filters;

[assembly: MelonInfo(typeof(AstresangFix.AstresangFixMod), "Astresang", "1.4.0", "Astresang")] // étape D1a-21 : mod renommé
[assembly: MelonGame("Ankama", "Dofus")]

namespace AstresangFix
{
    /// <summary>
    /// Los objetos de Ankama a los que Astresang les cambia el nombre en la pantalla del jugador.
    ///
    /// El cliente NUNCA recibe del servidor el nombre de un objeto: lo saca de su propia tabla de
    /// textos, el fichero Content/I18n/es.bin, buscando por el nameId que trae la plantilla.
    /// Comprobado sobre 179.425 tramas de servidor a cliente de 38 capturas reales: no viaja un
    /// solo nombre de objeto. Por eso renombrar es un problema del CLIENTE y vive aqui.
    ///
    /// Se podria reescribir la cadena dentro del propio es.bin —«Astresang Coin» ocupa menos que
    /// «Moneda onirica minuscula», asi que los desplazamientos no se moverian— pero ese fichero
    /// esta en manifest.json con su SHA1 y una reparacion del lanzador lo devolveria a su sitio.
    /// Con Harmony no hay nada que reparar.
    /// </summary>
    public static class AstresangRenames
    {
        public sealed class Rename
        {
            /// <summary>El nombre nuevo. Uno solo: «Astresang Coin» no se traduce.</summary>
            public string Name;

            /// <summary>La descripcion, por idioma. La clave es «es», «en», «fr», «de» o «pt».</summary>
            public Dictionary<string, string> Description;

            public int NameId;
            public int DescriptionId;

            /// <summary>La descripcion en el idioma del cliente, o en ingles si no se sabe cual es.</summary>
            public string DescriptionFor(string idioma)
            {
                if (Description == null || Description.Count == 0) return null;
                if (idioma != null && Description.TryGetValue(idioma, out string texto)) return texto;
                return Description.TryGetValue(AstresangLanguage.Fallback, out string ingles) ? ingles : null;
            }
        }

        // Astresang (étape D1a-21) : vide au départ ; la monnaie (objet 20440) y est ajoutée par
        // Astresang/Identite/Monnaie.cs, d'après l'identité servie par le serveur, si elle est allumée.
        public static readonly Dictionary<int, Rename> ById = new Dictionary<int, Rename>();

        /// <summary>
        /// El nombre nuevo por clave de texto.
        ///
        /// Empieza con los objetos de la tabla de arriba y luego se le anaden los VENDEDORES, que
        /// se leen de datos/vendedores_astresang.json —el mismo fichero que usa el servidor para
        /// juntarlos—. Asi el nombre que ve el jugador y el catalogo que le llega salen del mismo
        /// sitio y no pueden decir cosas distintas.
        /// </summary>
        public static readonly Dictionary<int, string> NameByTextKey = BuildNameKeys();

        /// <summary>Anade un nombre por clave de texto. Lo usa la carga de los vendedores.</summary>
        public static void AddName(int textKey, string name)
        {
            if (textKey == 0 || string.IsNullOrEmpty(name)) return;
            NameByTextKey[textKey] = name;
        }

        /// <summary>Y que objeto es cada clave de descripcion, para poder elegir el idioma.</summary>
        public static readonly Dictionary<int, Rename> ByDescriptionKey = BuildDescriptionKeys();

        private static Dictionary<int, string> BuildNameKeys()
        {
            var map = new Dictionary<int, string>();
            foreach (var entry in ById.Values)
                if (entry.NameId != 0 && entry.Name != null) map[entry.NameId] = entry.Name;
            return map;
        }

        private static Dictionary<int, Rename> BuildDescriptionKeys()
        {
            var map = new Dictionary<int, Rename>();
            foreach (var entry in ById.Values)
                if (entry.DescriptionId != 0) map[entry.DescriptionId] = entry;
            return map;
        }
    }

    /// <summary>
    /// En que idioma esta jugando el que tiene el cliente delante.
    ///
    /// NO se puede sacar de la cabecera del fichero de textos: los cinco —de.bin, en.bin, es.bin,
    /// fr.bin y pt.bin— llevan escrito «fr» dentro, que es una pifia de la compilacion de Ankama.
    /// Comprobado en los cinco. Detectar por ahi habria dicho «frances» siempre, y el jugador
    /// aleman habria leido frances sin que nadie se enterara.
    ///
    /// Asi que se detecta por el CONTENIDO, y sin preguntarle nada al cliente. La primera vez que
    /// se pide el nombre de un objeto de la tabla, ese nombre ya viene resuelto por el cliente en
    /// su idioma; basta con mirar cual de los cinco es. Es justo la palabra que estamos a punto de
    /// sustituir, asi que no cuesta ni una llamada de mas.
    ///
    /// Si no se reconoce ninguno —porque Ankama cambie el texto en una actualizacion, o porque
    /// aparezca un idioma nuevo— se queda en ingles, que es lo que mas gente entiende.
    /// </summary>
    public static class AstresangLanguage
    {
        /// <summary>El idioma que se usa mientras no se sepa cual es, y si no se reconoce.</summary>
        public const string Fallback = "en";

        private static string _detectado;

        /// <summary>El idioma, o null mientras no se haya visto ningun texto conocido.</summary>
        public static string Current => _detectado;

        /// <summary>
        /// El nombre de la «Moneda onirica minuscula» —clave 777279— en los cinco idiomas que trae
        /// el cliente, sacado de los propios .bin. Es la huella con la que se reconoce el idioma.
        /// Va sin tildes porque se compara sin ellas.
        /// </summary>
        private static readonly Dictionary<string, string> Huella =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Moneda onirica minuscula"] = "es",
            ["Tiny Dream Coin"] = "en",
            ["Minuscule piece onirique"] = "fr",
            ["Winziges Traumstuckchen"] = "de",
            ["Moeda Onirica Minuscula"] = "pt",
        };

        /// <summary>
        /// Mira si ese texto delata el idioma. Se le pasa lo que el cliente acaba de resolver,
        /// ANTES de sustituirlo.
        /// </summary>
        public static void Sniff(string textoDelCliente)
        {
            if (_detectado != null || string.IsNullOrEmpty(textoDelCliente)) return;
            if (!Huella.TryGetValue(SinTildes(textoDelCliente), out string idioma)) return;

            _detectado = idioma;
            MelonLogger.Msg($"El cliente esta en «{_detectado}».");
        }

        /// <summary>Quita las tildes, para no depender de como venga escrito el texto.</summary>
        private static string SinTildes(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s.Normalize(System.Text.NormalizationForm.FormD))
            {
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)
                    != System.Globalization.UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(c);
                }
            }
            // La escharfes-S alemana no lleva tilde que quitar, asi que se cambia a mano.
            return sb.ToString().Normalize(System.Text.NormalizationForm.FormC).Replace("\u00df", "ss");
        }
    }

    public class AstresangFixMod : MelonMod
    {
        /// <summary>
        /// Astresang : toujours vrai. Avant, le mod sondait 127.0.0.1:8888 pendant 100 ms au
        /// démarrage et, sans réponse, se coupait entièrement : le jeu allait alors chercher sa
        /// configuration et ses serveurs chez Ankama (« repli de 100 ms », envoi E5 de l'étape D0-01).
        /// Désormais le jeu ne parle qu'à ce serveur ; serveur éteint, il s'arrête sur une erreur de
        /// connexion au lieu d'aller ailleurs.
        /// </summary>
        public static bool UseLocalRedirect { get; private set; } = true;
        /// <summary>
        /// Si el cliente puede ENSEÑAR las cosas de administrador: el id junto al nombre del
        /// objeto y el catálogo sin filtrar.
        ///
        /// NO es una comprobación de permisos y no se puede usar como tal. Sale de una variable
        /// de entorno que pone el lanzador, y cualquiera que arranque el Dofus.exe a mano puede
        /// ponérsela. Quien decide de verdad es el servidor, que mira el rol en la base cada vez
        /// que llega un comando.
        /// </summary>
        public static bool IsAstresangAdministrator { get; private set; } = false;

        /// <summary>
        /// El rol de administrador, el mismo <c>Roles.Administrador</c> del servidor.
        ///
        /// Se repite aquí porque AstresangFix no puede referenciar Astresang.Contract: es un mod del
        /// cliente y se compila contra los ensamblados de Unity. Si la escala vuelve a moverse
        /// —ya pasó una vez, del 4 al 5— hay que tocar este número a mano, y no lo va a avisar el
        /// compilador. Por eso está aquí arriba y con nombre, y no suelto dentro de un if.
        /// </summary>
        private const int RolAdministrador = 5;
        public static Il2CppSystem.Net.Security.RemoteCertificateValidationCallback BypassedCallback { get; private set; }
        public static Il2CppMono.Security.Interface.MonoRemoteCertificateValidationCallback BypassedMonoCallback { get; private set; }
        private static bool hasDumped = false;
        private static bool itemMappingsLoadedFromClient = false;
        public static readonly Dictionary<int, int> ItemNameIdToGid = new Dictionary<int, int>();

        /// <summary>
        /// Emulator data root as seen from INSIDE the game process.
        ///
        /// AppContext.BaseDirectory is useless here: it points at the client folder, not the
        /// emulator's. We derive it by going one level up from the game directory
        /// (...\DofusClient\..\Astresang Unity Emulator) and fall back to the legacy path.
        /// </summary>
        private static string _emulatorRoot;
        public static string EmulatorRoot
        {
            get
            {
                if (_emulatorRoot != null) return _emulatorRoot;
                try
                {
                    string configured = Environment.GetEnvironmentVariable("ASTRESANG_EMULATOR_ROOT");
                    if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured))
                    {
                        _emulatorRoot = Path.GetFullPath(configured);
                        return _emulatorRoot;
                    }

                    string gameDir = AppDomain.CurrentDomain.BaseDirectory;
                    string parent = Path.GetFullPath(Path.Combine(gameDir, ".."));
                    // El nombre de la carpeta del repositorio. Si alguien la tiene con otro
                    // nombre, ASTRESANG_EMULATOR_ROOT ya lo resuelve, que es para lo que está.
                    foreach (string folder in new[] { "Astresang Unity Emulator", "Astresang" })
                    {
                        string candidate = Path.Combine(parent, folder);
                        if (Directory.Exists(candidate))
                        {
                            _emulatorRoot = candidate;
                            return _emulatorRoot;
                        }
                    }
                }
                catch { }
                // Astresang (étape DL-11) : plus de repli vers C:\Astresang. Chez un joueur il n'y a pas
                // d'émulateur à côté : la racine est vide et le mod ne lit ni n'écrit aucun fichier de
                // données (tout est dans le client ou servi par le serveur, D1a-21).
                _emulatorRoot = "";
                return _emulatorRoot;
            }
        }

        /// <summary>Un fichier de données de l'émulateur d'à côté, ou null s'il n'y en a pas (PC d'un joueur).</summary>
        private static string DataFile(string relative)
        {
            return EmulatorRoot.Length == 0 ? null : Path.Combine(EmulatorRoot, relative);
        }

        /// <summary>
        /// Astresang (DL-11) : le relevé des cartes en CSV ne sert qu'au développement ; il ne se fait que
        /// si cette variable vaut 1 ET qu'un émulateur est à côté. Jamais chez un joueur.
        /// </summary>
        private const string VariableReleveCartes = "ASTRESANG_RELEVE_CARTES";

        private static void LoadItemNames()
        {
            try
            {
                string path = DataFile(@"dofus3_data\items.json");
                if (path == null || !File.Exists(path))
                {
                    MelonLogger.Msg("items.json facultatif absent (dofus3_data) : les noms du client sont utilisés.");
                    return;
                }

                string content = File.ReadAllText(path);
                using (var doc = JsonDocument.Parse(content))
                {
                    var root = doc.RootElement;
                    if (root.TryGetProperty("references", out var references))
                    {
                        if (references.TryGetProperty("RefIds", out var refIds))
                        {
                            foreach (var item in refIds.EnumerateArray())
                            {
                                if (item.TryGetProperty("type", out var type))
                                {
                                    if (type.TryGetProperty("class", out var cls))
                                    {
                                        string clsName = cls.GetString();
                                        if (clsName == "ItemData" || clsName == "WeaponData")
                                        {
                                            if (item.TryGetProperty("data", out var data))
                                            {
                                                if (data.TryGetProperty("id", out var idField) && data.TryGetProperty("nameId", out var nameIdField))
                                                {
                                                    int id = idField.GetInt32();
                                                    int nameId = nameIdField.GetInt32();
                                                    ItemNameIdToGid[nameId] = id;
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                MelonLogger.Msg($"Loaded {ItemNameIdToGid.Count} item name mappings successfully.");
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Error loading item names: {ex.Message}");
            }
        }

        /// <summary>
        /// Builds the localization-key to item-id map from the catalogue bundled with the running
        /// client. It therefore covers the exact Dofus version in use, including internal items
        /// that may be absent from an old emulator-side JSON export.
        /// </summary>
        private static void LoadItemNamesFromClientData()
        {
            if (itemMappingsLoadedFromClient) return;

            var root = Il2CppCore.DataCenter.DataCenterModule.itemsDataRoot;
            var items = root?.GetObjects();
            if (items == null || items.Count == 0) return;

            int added = 0;
            int madeSaleable = 0;
            for (int i = 0; i < items.Count; i++)
            {
                ItemData item = items[i];
                if (item == null || item.nameId > int.MaxValue) continue;

                ItemNameIdToGid[(int)item.nameId] = item.id;
                added++;

                // Destapar los objetos que Ankama esconde SÓLO al administrador. Leer el
                // catálogo lo hace todo el mundo, porque de ahí sale la tabla de nombres, pero
                // tocar la marca cambia lo que ve el jugador en su enciclopedia: sin esta
                // condición, cualquiera se encontraría los objetos internos mezclados con los
                // suyos.
                if (!AstresangFixMod.IsAstresangAdministrator) continue;
                try
                {
                    if (!item.isSaleable)
                    {
                        item.isSaleable = true;
                        madeSaleable++;
                    }
                }
                catch { }
            }

            // Las listas que el cliente ya hubiera cacheado antes de tocar las marcas.
            if (AstresangFixMod.IsAstresangAdministrator)
            {
                try { AbstractItemFilter.s_queriedLists?.Clear(); } catch { }
                try { AbstractItemFilter.s_typesToReturn?.Clear(); } catch { }
            }
            itemMappingsLoadedFromClient = true;
            MelonLogger.Msg($"Loaded {added} item mappings; exposed {madeSaleable} hidden items.");
        }

        /// <summary>
        /// Los nombres de los vendedores que Astresang junta, del mismo fichero que lee el servidor.
        ///
        /// El catalogo de Ankama parte cada categoria por tramos de nivel —«Sombreros 1 - 49»,
        /// «Sombreros 50 - 99»...— y el servidor los junta en uno solo. Si el nombre no se cambia,
        /// el jugador ve un NPC llamado «Sombreros 1 - 49» que le vende sombreros de nivel 200.
        ///
        /// Se lee del fichero y no se escribe aqui a proposito: si alguien cambia a quien absorbe
        /// quien, el nombre le sigue sin tocar el mod.
        /// </summary>
        private void LoadVendorNames()
        {
            try
            {
                string path = DataFile(@"datos\vendedores_astresang.json");
                if (path == null || !File.Exists(path))
                {
                    LoggerInstance.Msg($"No hay vendedores_astresang.json; los vendedores " +
                                       "conservan el nombre de Ankama.");
                    return;
                }

                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("vendedores", out var vendedores)) return;

                int puestos = 0;
                foreach (var entrada in vendedores.EnumerateObject())
                {
                    if (!entrada.Value.TryGetProperty("nameId", out var nameId)) continue;
                    if (!entrada.Value.TryGetProperty("nombre", out var nombre)) continue;
                    AstresangRenames.AddName(nameId.GetInt32(), nombre.GetString());
                    puestos++;
                }

                LoggerInstance.Msg($"{puestos} vendedor(es) renombrados.");
            }
            catch (Exception ex)
            {
                LoggerInstance.Warning($"No se pudieron leer los nombres de los " +
                                       $"vendedores: {ex.Message}");
            }
        }

        public override void OnInitializeMelon()
        {
            // Astresang, étape D0-05 : zéro Ankama, chacun dans son fichier (dossier Astresang\).
            Astresang.ZeroAnkama.Charger(LoggerInstance);
            Astresang.Ports.Charger(LoggerInstance); // étape D1a-02 : les ports de la copie
            Astresang.CertificatChat.Charger(LoggerInstance); // étape D1a-28 : la clé du serveur
            Astresang.SentryCoupe.Fermer(LoggerInstance);
            Astresang.SortieImmediate.Brancher(LoggerInstance);

            LoadItemNames();
            Astresang.Identite.Identite.Charger(LoggerInstance); // étape D1a-21 : identité servie par le serveur
            IsAstresangAdministrator = UseLocalRedirect &&
                int.TryParse(Environment.GetEnvironmentVariable("ASTRESANG_ACCOUNT_ROLE"), out int role) &&
                role >= RolAdministrador;
            LoggerInstance.Msg("====================================================");
            LoggerInstance.Msg("  ASTRESANG");
            LoggerInstance.Msg($"  Version: {Astresang.VersionPaquet.Lire(Info.Version)}"); // DL-18 : version du paquet publié
            LoggerInstance.Msg($"  Local Emulator Active? {UseLocalRedirect} (Astresang : siempre)");
            LoggerInstance.Msg($"  Administrator? {IsAstresangAdministrator}");
            LoggerInstance.Msg("  [+] DNS and Socket redirection is ACTIVE");
            LoggerInstance.Msg("====================================================");

            LoggerInstance.Msg($"[Astresang Env] ZAAP_PORT = {Environment.GetEnvironmentVariable("ZAAP_PORT")}");
            LoggerInstance.Msg($"[Astresang Env] ZAAP_HASH {(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ZAAP_HASH")) ? "absent" : "présent (jamais écrit)")}");
            LoggerInstance.Msg($"[Astresang Env] ZAAP_GAME = {Environment.GetEnvironmentVariable("ZAAP_GAME")}");
            LoggerInstance.Msg($"[Astresang Env] ZAAP_RELEASE = {Environment.GetEnvironmentVariable("ZAAP_RELEASE")}");
            LoggerInstance.Msg($"[Astresang Env] ZAAP_INSTANCE_ID = {Environment.GetEnvironmentVariable("ZAAP_INSTANCE_ID")}");
            LoggerInstance.Msg($"[Astresang Env] ZAAP_CAN_AUTH = {Environment.GetEnvironmentVariable("ZAAP_CAN_AUTH")}");
            
            if (UseLocalRedirect)
            {
                try
                {
                    // Initialize IL2CPP SSL/TLS Validation Callbacks
                    try
                    {
                        var myCsharpDelegate = new Func<Il2CppSystem.Object, Il2CppSystem.Security.Cryptography.X509Certificates.X509Certificate, Il2CppSystem.Security.Cryptography.X509Certificates.X509Chain, Il2CppSystem.Net.Security.SslPolicyErrors, bool>(
                            (sender, certificate, chain, sslPolicyErrors) => {
                                return Astresang.CertificatChat.Accepte(certificate);
                            }
                        );
                        BypassedCallback = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Net.Security.RemoteCertificateValidationCallback>(myCsharpDelegate);
                        LoggerInstance.Msg("  [+] IL2CPP SSL/TLS Validation Callback registered successfully!");
                    }
                    catch (Exception ex)
                    {
                        LoggerInstance.Error($"  [-] Failed to register IL2CPP SSL/TLS Validation Callback: {ex.Message}");
                    }

                    try
                    {
                        var myMonoDelegate = new Func<string, Il2CppSystem.Security.Cryptography.X509Certificates.X509Certificate, Il2CppSystem.Security.Cryptography.X509Certificates.X509Chain, Il2CppMono.Security.Interface.MonoSslPolicyErrors, bool>(
                            (targetHost, certificate, chain, sslPolicyErrors) => {
                                return Astresang.CertificatChat.Accepte(certificate);
                            }
                        );
                        BypassedMonoCallback = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppMono.Security.Interface.MonoRemoteCertificateValidationCallback>(myMonoDelegate);
                        LoggerInstance.Msg("  [+] IL2CPP Mono SSL/TLS Validation Callback registered successfully!");
                    }
                    catch (Exception ex)
                    {
                        LoggerInstance.Error($"  [-] Failed to register IL2CPP Mono SSL/TLS Validation Callback: {ex.Message}");
                    }
                }
                catch (Exception ex)
                {
                    LoggerInstance.Error($"Failed to register manual patches for SpinProtocol: {ex.Message}");
                }
            }
            Astresang.MarqueStaff.Pose.Brancher(HarmonyInstance, LoggerInstance); // étape DP-41 : la marque [MJ] en couleur
            Astresang.SignalerBug.Brancher(LoggerInstance); // étape DL-04 : la touche « Signaler un bug »
            Astresang.Signaler.Brancher(HarmonyInstance, LoggerInstance); // étape DL-05 : les boutons « Signaler » (clic droit sur un joueur)
            Astresang.Commun.ClientServi.Brancher(LoggerInstance); Astresang.MessageEnJeu.Brancher(LoggerInstance); // étape DL-21
            Astresang.LienDuLanceurJeu.Brancher(LoggerInstance); // étape D1b-201 : après un redémarrage du serveur, relancer par le launcher
            Astresang.TextesDuClient.Brancher(HarmonyInstance, LoggerInstance); Astresang.EntreeDirecte.Brancher(HarmonyInstance, LoggerInstance); // étape DL-21
            Astresang.VoirProfil.Brancher(HarmonyInstance, LoggerInstance); // étape D4-13 : « Voir le profil » ouvre le profil du site
            Astresang.OngletPercepteurs.Brancher(HarmonyInstance, LoggerInstance); // étape D1b-221 : onglet Percepteurs de la guilde
            Astresang.NiveauBaisse.Brancher(HarmonyInstance, LoggerInstance); // étape D1b-50 : .level vers le bas sans la fenêtre de montée
            Astresang.Commun.RegistrePatchs.Relever(HarmonyInstance, LoggerInstance); Astresang.Commun.CanalServeur.Annoncer(LoggerInstance); // étape D1b-02
        }

        public static void BypassSslStreamInstance(Il2CppSystem.Net.Security.SslStream stream)
        {
            if (stream == null) return;
            try
            {
                // 1. Force the standard validationCallback
                stream.validationCallback = BypassedCallback;
                
                // 2. Force the settings object fields using direct type property setters
                var settings = stream.settings;
                if (settings == null)
                {
                    settings = new Il2CppMono.Security.Interface.MonoTlsSettings();
                    stream.settings = settings;
                }

                if (settings != null)
                {
                    settings.UseServicePointManagerCallback = new Il2CppSystem.Nullable<bool>(true);
                    if (BypassedMonoCallback != null)
                    {
                        settings.RemoteCertificateValidationCallback = BypassedMonoCallback;
                    }
                    MelonLogger.Msg("Set settings.UseServicePointManagerCallback to true and RemoteCertificateValidationCallback successfully!");
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Error in BypassSslStreamInstance: {ex.Message}");
            }
        }

        private static void SslStreamCtorPostfix(Il2CppSystem.Net.Security.SslStream __instance)
        {
            try
            {
                MelonLogger.Msg("SslStream ctor hit via dynamic patch! Injecting bypass.");
                BypassSslStreamInstance(__instance);
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Error in SslStreamCtorPostfix: {ex.Message}");
            }
        }

        /// <summary>
        /// El nombre sin tildes de un objeto, que es por donde busca el mercadillo.
        /// 
        /// Va a mano y no con un atributo porque no esta claro como se llama la propiedad: en los
        /// metadatos del cliente aparecen las dos formas, «unDiacriticalName» y
        /// «undiacriticalName», y un [HarmonyPatch] sobre una que no exista revienta al cargar el
        /// mod ENTERO. Asi se prueban las dos y, si no esta ninguna, se avisa y se sigue: lo unico
        /// que se pierde es que la monnaie no salga al buscarla por su nombre nuevo.
        /// </summary>
        private void PatchUnDiacriticalName()
        {
            try
            {
                var postfix = new HarmonyMethod(typeof(AstresangUnDiacriticalPatch)
                    .GetMethod("Postfix", System.Reflection.BindingFlags.Public
                                        | System.Reflection.BindingFlags.Static));
                var harmony = new HarmonyLib.Harmony("com.astresang.fix.undiacritical");

                foreach (string nombre in new[] { "get_unDiacriticalName", "get_undiacriticalName" })
                {
                    var metodo = AccessTools.Method(typeof(ItemData), nombre);
                    if (metodo == null) continue;
                    harmony.Patch(metodo, postfix: postfix);
                    LoggerInstance.Msg($"{nombre} parcheado: el mercadillo encontrara " +
                                       "los objetos renombrados.");
                    return;
                }

                LoggerInstance.Warning("ItemData no tiene nombre sin tildes con ninguno " +
                                       "de los dos nombres conocidos; buscar la monnaie en el " +
                                       "mercadillo por su nombre nuevo no funcionara.");
            }
            catch (Exception ex)
            {
                LoggerInstance.Warning($"No se pudo parchear el nombre sin tildes: {ex.Message}");
            }
        }

        /// <summary>
        /// El nombre de un NPC, por si no pasa por el accessor de textos.
        ///
        /// Con los objetos ya sabemos que no basta con el accessor: ItemData memoriza el nombre en
        /// MemoizedValues y no vuelve a preguntar. NpcData es una clase del mismo corte, asi que
        /// es razonable que haga lo mismo, pero no esta comprobado. Esto lo tapa por si acaso.
        ///
        /// Va por reflexion, como el parche de CartographyManager de mas abajo: no se sabe en que
        /// espacio de nombres vive NpcData, y un typeof() que no resuelva no compila. Si no se
        /// encuentra, se avisa y se sigue con el accessor, que probablemente ya sea suficiente.
        /// </summary>
        private void PatchNpcName()
        {
            try
            {
                // Astresang (DL-16, L6) : le type par son nom complet (relu dans le client 3.6.10.11), plus le parcours
                // de tous les types de tous les assemblages : 0,6 s sur le fil principal à chaque lancement.
                Type npcData = typeof(Il2CppCore.DataCenter.Metadata.Npc.NpcData);

                if (npcData == null)
                {
                    LoggerInstance.Msg("No se ha encontrado NpcData; los nombres de los " +
                                       "vendedores van solo por el accessor de textos.");
                    return;
                }

                var getter = npcData.GetMethod("get_name",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (getter == null)
                {
                    LoggerInstance.Msg("NpcData no tiene get_name; los nombres van solo " +
                                       "por el accessor de textos.");
                    return;
                }

                var postfix = new HarmonyMethod(typeof(AstresangNpcNamePatch)
                    .GetMethod("Postfix", System.Reflection.BindingFlags.Public
                                        | System.Reflection.BindingFlags.Static));
                new HarmonyLib.Harmony("com.astresang.fix.npcname").Patch(getter, postfix: postfix);
                LoggerInstance.Msg("NpcData.get_name parcheado.");
            }
            catch (Exception ex)
            {
                LoggerInstance.Warning($"No se pudo parchear el nombre de los NPC: {ex.Message}");
            }
        }

        public override void OnLateInitializeMelon()
        {
            if (!UseLocalRedirect) return;

            LoggerInstance.Msg("Late initialization starting...");
            PatchUnDiacriticalName();
            PatchNpcName();
            try
            {
                var harmony = new HarmonyLib.Harmony("com.astresang.fix.late");

                Astresang.Carte.Noter(LoggerInstance); // ex-recherche de CartographyManager, retirée

                // Dynamically patch SslStream constructors to bypass SSL validations
                try
                {
                    LoggerInstance.Msg("Dynamically patching SslStream constructors...");
                    var sslStreamType = typeof(Il2CppSystem.Net.Security.SslStream);
                    var ctors = sslStreamType.GetConstructors(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    int patchedCount = 0;
                    foreach (var ctor in ctors)
                    {
                        var parameters = ctor.GetParameters();
                        // Skip the IntPtr pointer constructor
                        if (parameters.Length == 1 && parameters[0].ParameterType == typeof(IntPtr))
                            continue;

                        var postfixMethod = typeof(AstresangFixMod).GetMethod(nameof(SslStreamCtorPostfix), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                        if (postfixMethod != null)
                        {
                            harmony.Patch(ctor, postfix: new HarmonyMethod(postfixMethod));
                            patchedCount++;
                        }
                    }
                    LoggerInstance.Msg($"Successfully dynamically patched {patchedCount} SslStream constructors!");
                }
                catch (Exception ex)
                {
                    LoggerInstance.Error($"Failed to dynamically patch SslStream constructors: {ex.Message}");
                }

                // Dynamically patch SpinProtocol.CheckAuthentication
                try
                {
                    LoggerInstance.Msg("Dynamically patching SpinProtocol.CheckAuthentication...");
                    var spinProtocolType = typeof(Il2CppAnkama.SpinConnection.SpinProtocol);
                    var checkAuthMethods = spinProtocolType.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static)
                        .Where(m => m.Name == "CheckAuthentication").ToList();
                    
                    int patchedCount = 0;
                    foreach (var method in checkAuthMethods)
                    {
                        var prefixMethod = typeof(SpinProtocolCheckAuthenticationPatch).GetMethod(nameof(SpinProtocolCheckAuthenticationPatch.Prefix), System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                        if (prefixMethod != null)
                        {
                            harmony.Patch(method, prefix: new HarmonyMethod(prefixMethod));
                            patchedCount++;
                        }
                    }
                    LoggerInstance.Msg($"Successfully dynamically patched {patchedCount} CheckAuthentication overloads!");
                }
                catch (Exception ex)
                {
                    LoggerInstance.Error($"Failed to dynamically patch SpinProtocol.CheckAuthentication: {ex.Message}");
                }

            }
            catch (Exception ex)
            {
                LoggerInstance.Error($"Error applying late Harmony patches: {ex}");
            }

            // Global ServicePointManager bypass
            try
            {
                System.Net.ServicePointManager.ServerCertificateValidationCallback = (sender, certificate, chain, sslPolicyErrors) => Astresang.CertificatChat.Accepte(certificate?.GetRawCertData());
                LoggerInstance.Msg("Global managed ServicePointManager callback set to the key check.");
            }
            catch (Exception ex)
            {
                LoggerInstance.Error($"Failed to set global managed ServicePointManager: {ex.Message}");
            }
        }

        public override void OnUpdate()
        {
            if (UseLocalRedirect) Astresang.Identite.Identite.ChaqueImage(); // étape D1a-21
            if (UseLocalRedirect) Astresang.BoutiquesMasquees.ChaqueImage(); // tâche T-acheter : « Acheter » retiré des boutiques masquées
            if (UseLocalRedirect && !itemMappingsLoadedFromClient)
            {
                try
                {
                    LoadItemNamesFromClientData();
                }
                catch (Exception)
                {
                    // Data roots are unavailable during the first loading frames. Retry later.
                }
            }

            if (UseLocalRedirect && !hasDumped)
            {
                try
                {
                    if (Il2CppCore.DataCenter.DataCenterModule.mapsCoordinatesDataRoot != null && 
                        Il2CppCore.DataCenter.DataCenterModule.mapScrollActionsDataRoot != null && 
                        Il2CppCore.DataCenter.DataCenterModule.mapsInformationDataRoot != null)
                    {
                        var coords = Il2CppCore.DataCenter.DataCenterModule.mapsCoordinatesDataRoot.GetObjects();
                        var scrolls = Il2CppCore.DataCenter.DataCenterModule.mapScrollActionsDataRoot.GetObjects();
                        var infos = Il2CppCore.DataCenter.DataCenterModule.mapsInformationDataRoot.GetObjects();

                        if (coords != null && coords.Count > 0 && 
                            scrolls != null && scrolls.Count > 0 && 
                            infos != null && infos.Count > 0)
                        {
                            hasDumped = true;
                            LoggerInstance.Msg("Metadata loaded in memory. Checking if dump is needed...");
                            
                            bool forceDump = false;
                            bool voulu = Environment.GetEnvironmentVariable(VariableReleveCartes) == "1" && DataFile("datos") != null;
                            bool filesExist = !voulu ||
                                              (File.Exists(DataFile("map_dump_coordinates.csv")) &&
                                               File.Exists(DataFile("map_dump_scrolls.csv")) &&
                                               File.Exists(DataFile("map_dump_infos.csv")));

                            if (!filesExist || forceDump)
                            {
                                LoggerInstance.Msg("CSV files not found. Starting metadata dump...");
                                DumpMetadata(coords, scrolls, infos);
                            }
                            else if (!voulu)
                            {
                                LoggerInstance.Msg($"[Astresang] Données embarquées : relevé des cartes non demandé ({VariableReleveCartes}), aucun CSV écrit.");
                            }
                            else
                            {
                                LoggerInstance.Msg("Map metadata files already exist on disk. Skipping dump.");
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    // Ignore exceptions during early initialization frames when roots are not yet ready
                }
            }
        }

        private static void DumpMetadata(
            Il2CppSystem.Collections.Generic.List<Il2CppCore.DataCenter.Metadata.World.MapsCoordinateData> coords,
            Il2CppSystem.Collections.Generic.List<Il2CppCore.DataCenter.Metadata.World.MapScrollActionData> scrolls,
            Il2CppSystem.Collections.Generic.List<Il2CppCore.DataCenter.Metadata.World.MapInformationData> infos)
        {
            try
            {
                MelonLogger.Msg($"Coords count: {coords.Count}");
                MelonLogger.Msg($"Scrolls count: {scrolls.Count}");
                MelonLogger.Msg($"Infos count: {infos.Count}");

                // Astresang (étape D1a-21) : seulement à côté d'un émulateur ; chez un joueur, rien
                // n'est écrit (plus de dossier C:\Astresang créé).
                if (EmulatorRoot.Length == 0 || !Directory.Exists(Path.Combine(EmulatorRoot, "datos")))
                {
                    MelonLogger.Msg("Relevé des cartes : pas d'émulateur à côté, rien d'écrit.");
                    return;
                }

                // 1. Dump Coordinates
                using (var writer = new StreamWriter(DataFile("map_dump_coordinates.csv")))
                {
                    writer.WriteLine("compressedCoords,x,y,mapIds");
                    for (int i = 0; i < coords.Count; i++)
                    {
                        var item = coords[i];
                        var sb = new System.Text.StringBuilder();
                        if (item.mapIds != null)
                        {
                            for (int j = 0; j < item.mapIds.Count; j++)
                            {
                                if (j > 0) sb.Append(";");
                                sb.Append(item.mapIds[j]);
                            }
                        }
                        writer.WriteLine($"{item.compressedCoords},{item.x},{item.y},{sb.ToString()}");
                    }
                }
                MelonLogger.Msg("Wrote map_dump_coordinates.csv successfully.");

                // 2. Dump Scrolls
                using (var writer = new StreamWriter(DataFile("map_dump_scrolls.csv")))
                {
                    writer.WriteLine("mapId,rightMapId,bottomMapId,leftMapId,topMapId");
                    for (int i = 0; i < scrolls.Count; i++)
                    {
                        var item = scrolls[i];
                        writer.WriteLine($"{item.id},{item.rightMapId},{item.bottomMapId},{item.leftMapId},{item.topMapId}");
                    }
                }
                MelonLogger.Msg("Wrote map_dump_scrolls.csv successfully.");

                // 3. Dump Infos
                using (var writer = new StreamWriter(DataFile("map_dump_infos.csv")))
                {
                    writer.WriteLine("mapId,posX,posY,subAreaId,outdoor,name");
                    for (int i = 0; i < infos.Count; i++)
                    {
                        var item = infos[i];
                        string cleanName = item.name != null ? item.name.Replace(",", " ").Replace("\n", " ").Replace("\r", " ") : "";
                        writer.WriteLine($"{item.id},{item.posX},{item.posY},{item.subAreaId},{item.outdoor},{cleanName}");
                    }
                }
                MelonLogger.Msg("Wrote map_dump_infos.csv successfully.");
                MelonLogger.Msg("ALL METADATA DUMPED SUCCESSFULLY!");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"Error during metadata dump: {ex}");
            }
        }

        // Astresang : la sonde IsEmulatorActive (127.0.0.1:8888 en 100 ms) a disparu avec le repli
        // vers Ankama qu'elle décidait ; voir UseLocalRedirect.

        public override void OnApplicationQuit() => Astresang.SortieImmediate.NoterDemande();
    }

    // --- MANAGED HTTP / URI PATCHES ---

    [HarmonyPatch(typeof(System.Uri), MethodType.Constructor, typeof(string))]
    public class UriPatch
    {
        public static void Prefix(ref string uriString)
        {
            if (AstresangFixMod.UseLocalRedirect && uriString != null)
            {
                if (uriString.Contains("haapi.ankama.com") || uriString.Contains("haapi.ankama.corp"))
                {
                    uriString = uriString.Replace("https://haapi.ankama.com", Astresang.Ports.HaapiUrl)
                                         .Replace("https://haapi.ankama.corp", Astresang.Ports.HaapiUrl);
                    MelonLogger.Msg($"Redirected HAAPI URI to: {uriString}");
                }
            }
        }
    }

    [HarmonyPatch(typeof(System.Net.Http.HttpClient), "SendAsync", new[] { typeof(System.Net.Http.HttpRequestMessage), typeof(System.Threading.CancellationToken) })]
    public class HttpClientSendAsyncPatch
    {
        public static void Prefix(System.Net.Http.HttpRequestMessage request)
        {
            if (AstresangFixMod.UseLocalRedirect && request?.RequestUri != null)
            {
                var uri = request.RequestUri;
                if (uri.Host.Contains("haapi.ankama.corp") || uri.Host.Contains("haapi.ankama"))
                {
                    var newUri = new Uri(Astresang.Ports.HaapiUrl + uri.PathAndQuery);
                    MelonLogger.Msg($"[Astresang HAAPI REDIRECT] {uri} -> {newUri}");
                    request.RequestUri = newUri;
                    request.Headers.Remove("Host");
                }
            }
        }
    }

    // --- IL2CPP NATIVE SOCKET PATCHES ---

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.Socket), nameof(Il2CppSystem.Net.Sockets.Socket.Connect), typeof(Il2CppSystem.Net.IPAddress), typeof(int))]
    public class SocketConnectIPPatch
    {
        public static void Prefix(ref Il2CppSystem.Net.IPAddress address, ref int port)
        {
            if (AstresangFixMod.UseLocalRedirect && address != null)
            {
                string ipStr = address.ToString();
                MelonLogger.Msg($"Socket connecting to IP: {ipStr}:{port}");
                if (port == 5555 && Astresang.Ports.Jeu != 5555 && (ipStr == "127.0.0.1" || ipStr == "::1"))
                {
                    // Astresang : ce PC, mais le 5555 de toujours ; le serveur de cette copie est ailleurs.
                    port = Astresang.Ports.Jeu;
                }
                else if (port == 5555 || port == 443)
                {
                    if (ipStr != "127.0.0.1" && ipStr != "::1")
                    {
                        MelonLogger.Msg($"Redirecting IP Game Server to Localhost:{Astresang.Ports.Jeu}!");
                        address = Il2CppSystem.Net.IPAddress.Parse("127.0.0.1");
                        port = Astresang.Ports.Jeu;
                    }
                }
            }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.Socket), nameof(Il2CppSystem.Net.Sockets.Socket.Connect), typeof(Il2CppSystem.Net.EndPoint))]
    public class SocketConnectEPPatch
    {
        public static void Prefix(ref Il2CppSystem.Net.EndPoint remoteEP)
        {
            if (AstresangFixMod.UseLocalRedirect && remoteEP != null)
            {
                string epStr = remoteEP.ToString();
                MelonLogger.Msg($"Socket connecting to EndPoint: {epStr}");
                if (epStr.Contains("ankama") || epStr.Contains("34.247.205") || epStr.Contains("54.75.207") || epStr.Contains(":5555") || epStr.Contains(":443"))
                {
                    MelonLogger.Msg($"Redirecting Socket EndPoint to Localhost:{Astresang.Ports.Jeu}!");
                    remoteEP = new Il2CppSystem.Net.IPEndPoint(Il2CppSystem.Net.IPAddress.Parse("127.0.0.1"), Astresang.Ports.Jeu);
                }
            }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.Socket), nameof(Il2CppSystem.Net.Sockets.Socket.ConnectAsync), typeof(Il2CppSystem.Net.Sockets.SocketAsyncEventArgs))]
    public class SocketConnectAsyncEventArgsPatch
    {
        public static void Prefix(Il2CppSystem.Net.Sockets.SocketAsyncEventArgs e)
        {
            if (AstresangFixMod.UseLocalRedirect && e != null && e.RemoteEndPoint != null)
            {
                string epStr = e.RemoteEndPoint.ToString();
                MelonLogger.Msg($"Socket.ConnectAsync(SocketAsyncEventArgs) to: {epStr}");
                if (epStr.Contains("ankama") || epStr.Contains("34.247.205") || epStr.Contains("54.75.207") || epStr.Contains(":5555") || epStr.Contains(":443"))
                {
                    MelonLogger.Msg($"Redirecting SocketAsyncEventArgs to Localhost:{Astresang.Ports.Jeu}!");
                    e.RemoteEndPoint = new Il2CppSystem.Net.IPEndPoint(Il2CppSystem.Net.IPAddress.Parse("127.0.0.1"), Astresang.Ports.Jeu);
                }
            }
        }
    }

    // --- IL2CPP TCPCLIENT PATCHES (USED BY SPIN NETWORK LAYER) ---

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.TcpClient), nameof(Il2CppSystem.Net.Sockets.TcpClient.Connect), typeof(string), typeof(int))]
    public class TcpClientConnectStringPatch
    {
        public static void Prefix(ref string hostname, ref int port)
        {
            if (AstresangFixMod.UseLocalRedirect)
            {
                MelonLogger.Msg($"TcpClient connecting to: {hostname}:{port}");
                if (hostname != null && (hostname.Contains("ankama") || port == 5555 || port == 443))
                {
                    MelonLogger.Msg($"Redirecting TcpClient to Localhost:{Astresang.Ports.Jeu}!");
                    hostname = "127.0.0.1";
                    port = Astresang.Ports.Jeu;
                }
            }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.TcpClient), nameof(Il2CppSystem.Net.Sockets.TcpClient.Connect), typeof(Il2CppSystem.Net.IPEndPoint))]
    public class TcpClientConnectEPPatch
    {
        public static void Prefix(ref Il2CppSystem.Net.IPEndPoint remoteEP)
        {
            if (AstresangFixMod.UseLocalRedirect && remoteEP != null)
            {
                string epStr = remoteEP.ToString();
                MelonLogger.Msg($"TcpClient connecting to EndPoint: {epStr}");
                if (epStr.Contains("ankama") || epStr.Contains("34.247.205") || epStr.Contains("54.75.207") || remoteEP.Port == 5555 || remoteEP.Port == 443)
                {
                    MelonLogger.Msg($"Redirecting TcpClient EndPoint to Localhost:{Astresang.Ports.Jeu}!");
                    remoteEP = new Il2CppSystem.Net.IPEndPoint(Il2CppSystem.Net.IPAddress.Parse("127.0.0.1"), Astresang.Ports.Jeu);
                }
            }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.TcpClient), nameof(Il2CppSystem.Net.Sockets.TcpClient.ConnectAsync), typeof(string), typeof(int))]
    public class TcpClientConnectAsyncStringPatch
    {
        public static void Prefix(ref string host, ref int port)
        {
            if (AstresangFixMod.UseLocalRedirect)
            {
                MelonLogger.Msg($"TcpClient.ConnectAsync to: {host}:{port}");
                if (host != null && (host.Contains("ankama") || port == 5555 || port == 443))
                {
                    MelonLogger.Msg($"Redirecting TcpClient.ConnectAsync to Localhost:{Astresang.Ports.Jeu}!");
                    host = "127.0.0.1";
                    port = Astresang.Ports.Jeu;
                }
            }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Sockets.TcpClient), nameof(Il2CppSystem.Net.Sockets.TcpClient.BeginConnect), typeof(string), typeof(int), typeof(Il2CppSystem.AsyncCallback), typeof(Il2CppSystem.Object))]
    public class TcpClientBeginConnectPatch
    {
        public static void Prefix(ref string host, ref int port)
        {
            if (AstresangFixMod.UseLocalRedirect)
            {
                MelonLogger.Msg($"TcpClient.BeginConnect to: {host}:{port}");
                if (host != null && (host.Contains("ankama") || port == 5555 || port == 443))
                {
                    MelonLogger.Msg($"Redirecting TcpClient.BeginConnect to Localhost:{Astresang.Ports.Jeu}!");
                    host = "127.0.0.1";
                    port = Astresang.Ports.Jeu;
                }
            }
        }
    }

    // --- OTHER HELPERS ---

    [HarmonyPatch(typeof(UnityEngine.Networking.UnityWebRequest), "Get", typeof(string))]
    public class UnityWebRequestGetPatch
    {
        public static void Prefix(ref string uri)
        {
            if (AstresangFixMod.UseLocalRedirect)
            {
                MelonLogger.Msg($"UnityWebRequest.Get: {uri}");
                if (uri != null && uri.Contains("dofus3.json"))
                {
                    MelonLogger.Msg($"Intercepting config download!");
                    uri = Astresang.Ports.HaapiUrl + "/config/dofus3.json";
                }
            }
        }
    }

    [HarmonyPatch(typeof(UnityEngine.Networking.UnityWebRequest), "Post", typeof(string), typeof(string), typeof(string))]
    public class UnityWebRequestPostPatch
    {
        public static void Prefix(string uri)
        {
            if (AstresangFixMod.UseLocalRedirect)
            {
                MelonLogger.Msg($"UnityWebRequest.Post: {uri}");
            }
        }
    }

    [HarmonyPatch(typeof(UnityEngine.Debug), nameof(UnityEngine.Debug.LogError), typeof(Il2CppSystem.Object))]
    public class LogErrorPatch
    {
        public static void Prefix(Il2CppSystem.Object message)
        {
            if (AstresangFixMod.UseLocalRedirect)
            {
                MelonLogger.Msg($"[DofusError] {message}");
            }
        }
    }

    [HarmonyPatch(typeof(UnityEngine.Debug), nameof(UnityEngine.Debug.LogException), typeof(Il2CppSystem.Exception))]
    public class LogExceptionPatch
    {
        public static void Prefix(Il2CppSystem.Exception exception)
        {
            if (AstresangFixMod.UseLocalRedirect && exception != null)
            {
                MelonLogger.Msg("[DofusException] ----------------------------------------------------");
                MelonLogger.Msg($"[DofusException] Message: {exception.Message}");
                if (!string.IsNullOrEmpty(exception.StackTrace))
                {
                    MelonLogger.Msg($"[DofusException] StackTrace:\n{exception.StackTrace}");
                }
                if (exception.InnerException != null)
                {
                    MelonLogger.Msg($"[DofusException] InnerException Message: {exception.InnerException.Message}");
                }
                MelonLogger.Msg("[DofusException] ----------------------------------------------------");
            }
        }
    }

    [HarmonyPatch(typeof(ZaapClient), nameof(ZaapClient.Connect), new Type[] { typeof(ZaapClient.ParametersSources) })]
    public class ZaapClientConnectSourcePatch
    {
        public static void Prefix(ZaapClient.ParametersSources source)
        {
            if (AstresangFixMod.UseLocalRedirect)
            {
                MelonLogger.Msg($"ZaapClient.Connect(source: {source})");
            }
        }
    }

    [HarmonyPatch(typeof(ZaapClient), nameof(ZaapClient.Connect), new Type[] { typeof(ZaapClientParameters) })]
    public class ZaapClientConnectParamsPatch
    {
        public static void Prefix(ZaapClientParameters parameters)
        {
            if (AstresangFixMod.UseLocalRedirect)
            {
                if (parameters != null)
                {
                    MelonLogger.Msg($"ZaapClient.Connect(parameters: port={parameters.port}, name={parameters.name}, release={parameters.release}, instanceId={parameters.instanceId}, hash=(non écrit))");
                }
                else
                {
                    MelonLogger.Msg("ZaapClient.Connect(parameters: null)");
                }
            }
        }
    }

    [HarmonyPatch(typeof(ZaapClient), nameof(ZaapClient.Connect), new Type[] { typeof(int), typeof(string), typeof(string), typeof(int), typeof(string) })]
    public class ZaapClientConnectExplicitPatch
    {
        public static void Prefix(int port, string name, string release, int instanceId, string hash)
        {
            if (AstresangFixMod.UseLocalRedirect)
            {
                MelonLogger.Msg($"ZaapClient.Connect(explicit: port={port}, name={name}, release={release}, instanceId={instanceId}, hash=(non écrit))");
            }
        }
    }

    [HarmonyPatch(typeof(TNamedPipeClientTransport), MethodType.Constructor, new Type[] { typeof(string) })]
    public class TNamedPipeClientTransportPatch1
    {
        public static void Prefix(ref string pipe)
        {
            if (AstresangFixMod.UseLocalRedirect)
            {
                MelonLogger.Msg($"TNamedPipeClientTransport .ctor(pipe: {pipe})");
            }
        }
    }

    [HarmonyPatch(typeof(TNamedPipeClientTransport), MethodType.Constructor, new Type[] { typeof(string), typeof(string) })]
    public class TNamedPipeClientTransportPatch2
    {
        public static void Prefix(string server, ref string pipe)
        {
            if (AstresangFixMod.UseLocalRedirect)
            {
                MelonLogger.Msg($"TNamedPipeClientTransport .ctor(server: {server}, pipe: {pipe})");
            }
        }
    }

    // --- CARTOGRAPHY PRISM REFERENCE NULL PATCHES ---

    public class EudBcnnPatch
    {
        public static bool Prefix(Il2Cpp.ku a, bool b)
        {
            if (a == null || a.Pointer == IntPtr.Zero)
            {
                MelonLogger.Msg("eud (CartographyManager).bcnn called with null or native-null ku (Quest)! Skipping to prevent NullReferenceException crash.");
                return false; // Return false to skip the original method!
            }
            return true; // Return true to run the original method
        }

        public static Exception Finalizer(Exception __exception)
        {
            if (__exception != null)
            {
                MelonLogger.Msg($"Suppressed exception in eud (CartographyManager).bcnn: {__exception.Message}");
                return null; // Suppress the exception!
            }
            return null;
        }
    }

    public class EudBckuPatch
    {
        public static bool Prefix(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase __instance)
        {
            if (__instance == null || __instance.Pointer == IntPtr.Zero) return true;
            return true;
        }

        public static Exception Finalizer(Exception __exception)
        {
            if (__exception != null)
            {
                MelonLogger.Msg($"Suppressed exception in CartographyManager.bcku: {__exception.Message}");
                return null;
            }
            return null;
        }
    }

    public class EudBckpPatch
    {
        public static bool Prefix(Il2CppSystem.Collections.Generic.List<int> a)
        {
            if (a == null) return true;
            try
            {
                var subAreasRoot = Il2CppCore.DataCenter.DataCenterModule.subAreasDataRoot;
                if (subAreasRoot == null)
                {
                    MelonLogger.Msg("eud (CartographyManager).bckp: subAreasDataRoot is null. Skipping filtering.");
                    return true;
                }

                for (int i = a.Count - 1; i >= 0; i--)
                {
                    int subAreaId = a[i];
                    var subArea = subAreasRoot.GetSubAreaById(subAreaId);
                    if (subArea == null || subArea.Pointer == IntPtr.Zero)
                    {
                        MelonLogger.Msg($"eud (CartographyManager).bckp: Removed invalid/null subarea ID {subAreaId} at index {i} to prevent async crash.");
                        a.RemoveAt(i);
                    }
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"Error filtering list in eud (CartographyManager).bckp: {ex.Message}");
            }
            return true;
        }
    }

    public class SpinProtocolCheckAuthenticationPatch
    {
        public static bool Prefix(out Il2CppAnkama.SpinConnection.SpinProtocol.ConnectionErrors optConnError, ref bool __result)
        {
            MelonLogger.Msg("SpinProtocol.CheckAuthentication Prefix hit! Forcing success.");
            optConnError = Il2CppAnkama.SpinConnection.SpinProtocol.ConnectionErrors.NoneOrOtherOrUnknown;
            __result = true;
            return false; // Skip original validation method
        }
    }


    [HarmonyPatch(typeof(Il2CppSystem.Net.Security.SslStream), "SetAndVerifyValidationCallback")]
    public class SslStreamSetAndVerifyValidationCallbackPatch
    { 
        public static void Prefix(Il2CppSystem.Net.Security.SslStream __instance, ref Il2CppSystem.Net.Security.RemoteCertificateValidationCallback callback)
        {
            try
            {
                MelonLogger.Msg("SslStream.SetAndVerifyValidationCallback Prefix hit! Forcing bypassed callbacks.");
                callback = AstresangFixMod.BypassedCallback;
                AstresangFixMod.BypassSslStreamInstance(__instance);
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Error in SetAndVerifyValidationCallback Prefix: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Security.SslStream), nameof(Il2CppSystem.Net.Security.SslStream.AuthenticateAsClient), new Type[] { typeof(string), typeof(Il2CppSystem.Security.Cryptography.X509Certificates.X509CertificateCollection), typeof(Il2CppSystem.Security.Authentication.SslProtocols), typeof(bool) })]
    public class SslStreamAuthenticateAsClientPatch
    {
        public static void Prefix(Il2CppSystem.Net.Security.SslStream __instance)
        {
            try
            {
                MelonLogger.Msg("SslStream.AuthenticateAsClient Prefix hit! Bypassing stream.");
                AstresangFixMod.BypassSslStreamInstance(__instance);
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Failed in AuthenticateAsClient Prefix: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Security.SslStream), nameof(Il2CppSystem.Net.Security.SslStream.BeginAuthenticateAsClient), new Type[] { typeof(string), typeof(Il2CppSystem.Security.Cryptography.X509Certificates.X509CertificateCollection), typeof(Il2CppSystem.Security.Authentication.SslProtocols), typeof(bool), typeof(Il2CppSystem.AsyncCallback), typeof(Il2CppSystem.Object) })]
    public class SslStreamBeginAuthenticateAsClientPatch
    {
        public static void Prefix(Il2CppSystem.Net.Security.SslStream __instance)
        {
            try
            {
                MelonLogger.Msg("SslStream.BeginAuthenticateAsClient Prefix hit! Bypassing stream.");
                AstresangFixMod.BypassSslStreamInstance(__instance);
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Failed in BeginAuthenticateAsClient Prefix: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystem.Net.Security.SslStream), nameof(Il2CppSystem.Net.Security.SslStream.AuthenticateAsClientAsync), new Type[] { typeof(string), typeof(Il2CppSystem.Security.Cryptography.X509Certificates.X509CertificateCollection), typeof(Il2CppSystem.Security.Authentication.SslProtocols), typeof(bool) })]
    public class SslStreamAuthenticateAsClientAsyncPatch
    {
        public static void Prefix(Il2CppSystem.Net.Security.SslStream __instance)
        {
            try
            {
                MelonLogger.Msg("SslStream.AuthenticateAsClientAsync Prefix hit! Bypassing stream.");
                AstresangFixMod.BypassSslStreamInstance(__instance);
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Failed in AuthenticateAsClientAsync Prefix: {ex.Message}");
            }
        }
    }

    public class EudBcohPatch
    {
        public static bool Prefix(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase __instance, Il2CppSystem.Object a)
        {
            MelonLogger.Msg("CartographyManager.bcoh called. Skipping execution to prevent NullReferenceException crash.");
            return false; // Skip the original method completely!
        }
    }

    // Dynamic constructor patching replaced static SslStreamCtorPatches

    [HarmonyPatch(typeof(Il2CppSystem.Net.ServicePointManager), "get_ServerCertificateValidationCallback")]
    public class ServicePointManagerGetServerCertificateValidationCallbackPatch
    {
        public static bool Prefix(ref Il2CppSystem.Net.Security.RemoteCertificateValidationCallback __result)
        {
            __result = AstresangFixMod.BypassedCallback;
            return false; // Skip original getter
        }
    }

    /// <summary>
    /// El nombre de un objeto, que es lo que leen las filas de la enciclopedia y el inventario.
    ///
    /// Aqui pasan dos cosas, y en este orden: primero se sustituye el nombre si el objeto esta en
    /// la tabla de Astresang —la monnaie—, y despues, solo al administrador, se le pega el id
    /// detras. Asi un administrador ve «Astresang Coin [20440]» y un jugador «Astresang Coin».
    ///
    /// Parchear solo el accessor de localizacion no bastaba, y ya se sabe por que: ItemData
    /// memoriza el nombre, la descripcion y el nombre sin tildes en su clase anidada
    /// MemoizedValues, y despues de la primera vez no vuelve a preguntar. Hay que coger la
    /// propiedad.
    /// </summary>
    [HarmonyPatch(typeof(ItemData), "get_name")]
    public class AdminItemNameIdPatch
    {
        private static bool hasLoggedNamePatch = false;

        public static void Postfix(ItemData __instance, ref string __result)
        {
            try
            {
                if (__instance != null &&
                    AstresangRenames.ById.TryGetValue(__instance.id, out var renamed) &&
                    !string.IsNullOrEmpty(renamed.Name))
                {
                    // El idioma se saca de aqui: lo que hay en __result es el nombre que el
                    // cliente acaba de resolver de SU fichero de textos, y es lo unico que
                    // distingue un es.bin de un fr.bin. Hay que mirarlo antes de pisarlo.
                    AstresangLanguage.Sniff(__result);
                    __result = renamed.Name;
                }

                if (AstresangFixMod.IsAstresangAdministrator && __instance != null && !string.IsNullOrEmpty(__result))
                {
                    string suffix = $" [{__instance.id}]";
                    if (!__result.EndsWith(suffix, StringComparison.Ordinal))
                    {
                        __result += suffix;
                        if (!hasLoggedNamePatch)
                        {
                            hasLoggedNamePatch = true;
                            MelonLogger.Msg($"Admin item id display active: {__result}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Error in ItemData.name Postfix: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// El nombre de un NPC. Se engancha a mano desde AstresangFixMod.PatchNpcName; ver alli por que.
    ///
    /// Busca por el nameId del NPC y no por su id, porque es la misma tabla de claves de texto que
    /// usa todo lo demas y asi no hace falta una segunda.
    /// </summary>
    public static class AstresangNpcNamePatch
    {
        public static void Postfix(object __instance, ref string __result)
        {
            try
            {
                if (__instance == null) return;

                var campo = __instance.GetType().GetProperty("nameId")
                         ?? __instance.GetType().GetProperty("nameld");
                if (campo == null) return;

                object valor = campo.GetValue(__instance);
                if (valor == null) return;

                int clave = Convert.ToInt32(valor);
                if (AstresangRenames.NameByTextKey.TryGetValue(clave, out string nombre) &&
                    !string.IsNullOrEmpty(nombre))
                {
                    __result = nombre;
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Error in NpcData.name Postfix: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// El nombre sin tildes que usa la busqueda del mercadillo. Se engancha a mano desde
    /// AstresangFixMod.PatchUnDiacriticalName; ver alli por que no lleva atributo.
    /// </summary>
    public static class AstresangUnDiacriticalPatch
    {
        public static void Postfix(ItemData __instance, ref string __result)
        {
            try
            {
                if (__instance != null &&
                    AstresangRenames.ById.TryGetValue(__instance.id, out var renamed) &&
                    !string.IsNullOrEmpty(renamed.Name))
                {
                    // «Astresang Coin» no lleva ninguna tilde, asi que la forma sin tildes es la misma
                    // palabra. Si algun dia se renombra algo con acentos, aqui hay que quitarlos.
                    __result = renamed.Name;
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Error in unDiacriticalName Postfix: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Y la descripcion, por el mismo camino y por el mismo motivo que el nombre.
    /// </summary>
    [HarmonyPatch(typeof(ItemData), "get_description")]
    public class AstresangItemDescriptionPatch
    {
        public static void Postfix(ItemData __instance, ref string __result)
        {
            try
            {
                if (__instance == null ||
                    !AstresangRenames.ById.TryGetValue(__instance.id, out var renamed)) return;

                string texto = renamed.DescriptionFor(AstresangLanguage.Current);
                if (!string.IsNullOrEmpty(texto)) __result = texto;
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Error in ItemData.description Postfix: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// La red de reserva: el accessor de textos, filtrado por las claves concretas de la tabla.
    ///
    /// ItemData cubre el inventario y la enciclopedia, pero no todos los caminos pasan por ahi:
    /// el registro de combate tiene su propia cache, los enlaces de objeto del chat y la
    /// interpolacion de «$item{n}» de los mensajes de informacion van al accessor directamente.
    /// Esto los tapa. Solo toca las claves que estan en la tabla, asi que no puede afectar a
    /// ningun otro texto del juego.
    /// </summary>
    [HarmonyPatch(typeof(Il2CppCore.Localization.Utils.LocalizationAccessor), "TryGetLocalization", new Type[] { typeof(int), typeof(string) }, new ArgumentType[] { ArgumentType.Normal, ArgumentType.Out })]
    public class AstresangLocalizationPatch
    {
        public static void Postfix(int key, ref string localization, bool __result)
        {
            try
            {
                if (!__result) return;

                if (AstresangRenames.NameByTextKey.TryGetValue(key, out string nombre))
                {
                    AstresangLanguage.Sniff(localization);
                    localization = nombre;
                    return;
                }

                if (AstresangRenames.ByDescriptionKey.TryGetValue(key, out var renamed))
                {
                    string texto = renamed.DescriptionFor(AstresangLanguage.Current);
                    if (!string.IsNullOrEmpty(texto)) localization = texto;
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Error in TryGetLocalization Postfix: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// The official administration selector deliberately drops internal/hidden entries. On the
    /// local emulator administrators need the complete client catalogue (combat pets included),
    /// because its selected id is precisely what commands such as .item consume.
    /// </summary>
    [HarmonyPatch(typeof(AdminSelectItemUI), nameof(AdminSelectItemUI.ShouldSkipItem))]
    public class AdminSelectItemShowEverythingPatch
    {
        public static bool Prefix(ref bool __result)
        {
            if (!AstresangFixMod.IsAstresangAdministrator) return true;

            __result = false;
            return false;
        }
    }
}

