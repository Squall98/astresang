using Astresang.Launcher;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Astresang.Protocol;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Handlers;

namespace Astresang.Server.Network
{
    /// <summary>
    /// Por dónde le habla el lanzador al servidor.
    ///
    /// Esto existió y se borró. Lo dice el comentario que quedó en <see cref="HaapiServer"/>: las
    /// rutas /api/login, /api/register, /api/launch, /api/status y /api/logs vivían ahí y se
    /// quitaron al pasar de la interfaz web a la ventana nativa, porque la ventana llamaba a
    /// LauncherService directamente y aquello era peso muerto. En cuanto el lanzador y el servidor
    /// son dos procesos vuelve a hacer falta, así que vuelve.
    ///
    /// Va colgada del HAAPI, en el 8888, y no en un puerto nuevo, por tres razones:
    ///
    ///   * es el puerto que el mod del cliente sondea para decidir si redirige al emulador
    ///     (AstresangFix/Class1.cs:471), así que «el 8888 contesta» es exactamente la señal de vida que
    ///     el lanzador necesita antes de arrancar un cliente;
    ///   * el HAAPI ya es un HttpListener atado a localhost y a 127.0.0.1, y a nada más;
    ///   * es donde estaba.
    ///
    /// LO QUE AQUÍ SE DECIDE ES DEL SERVIDOR. Este fichero no sabe nada de ventanas: recibe texto,
    /// llama a la base y al registro de lanzamientos, y devuelve texto. Los mensajes para el
    /// usuario NO se traducen aquí —viajan como código— porque el idioma es del lanzador.
    /// </summary>
    public static class ControlApi
    {
        /// <summary>Las rutas y la cabecera salen del contrato, que es lo que comparten los dos.</summary>
        public const string Prefijo = Astresang.Launcher.Contract.Prefijo;

        // ─── El secreto ─────────────────────────────────────────────────────────────────────
        //
        // Uno por arranque: así un lanzador de una sesión anterior no se queda con llave de la de
        // ahora. Lo guarda el contrato, que es quien sabe dónde se escribe y quién lo lee.

        private static string _secreto = "";

        /// <summary>Reparte un secreto nuevo y lo deja escrito. Lo llama el servidor al arrancar.</summary>
        public static void NuevoSecreto() => _secreto = Contract.NuevoSecreto();

        /// <summary>
        /// Whether the request carries the secret this startup handed out.
        /// </summary>
        /// <remarks>
        /// <b>Nothing calls this today</b>, and it is worth saying here because three places claimed
        /// otherwise: HaapiServer said "without the secret this answers 403", Contract described it
        /// as what protects these routes, and Program prints its file on every startup. None of them
        /// reached this method, so the header the launcher sends was decoration.
        ///
        /// It stays unwired because enforcing it would close the remote-launcher mode, which is
        /// supported: the launcher only sends the header if it can READ the file, and on another
        /// machine it cannot. And it is not what matters — the admin routes go through ConRol, which
        /// wants a token the database recognises plus the administrator role, checked server-side on
        /// every request.
        ///
        /// Kept for the day this channel stops being local-only. If that day does not come, the
        /// honest move is to delete this, _secreto, NuevoSecreto and the line in Program.
        /// </remarks>
        private static bool Autorizada(string? traido) => Contract.MismoSecreto(traido, _secreto);

        // ─── Las respuestas ─────────────────────────────────────────────────────────────────

        /// <summary>Lo que sale por el cable: un código de estado y un cuerpo JSON.</summary>
        public readonly struct Respuesta
        {
            public Respuesta(int codigo, string json) { Codigo = codigo; Json = json; }
            public int Codigo { get; }
            public string Json { get; }
        }

        private static Respuesta Bien(object cuerpo)
            => new Respuesta(200, JsonSerializer.Serialize(cuerpo));

        private static Respuesta Mal(int codigo, string motivo)
            => new Respuesta(codigo, JsonSerializer.Serialize(new { error = motivo }));

        /// <summary>
        /// Contesta una petición de mando. Devuelve null si la ruta no es de aquí, para que el
        /// HAAPI siga con lo suyo.
        /// </summary>
        public static Respuesta? Responder(string ruta, string metodo, string cuerpo, string? secreto,
                                           string ip = "")
        {
            if (!ruta.StartsWith(Prefijo, StringComparison.Ordinal)) return null;

            try
            {
                // Le lien du launcher sur les comptes du site (DP-15) : renvoi par préfixe.
                if (ruta.StartsWith(LauncherApi.Prefixe, StringComparison.Ordinal))
                    return LauncherApi.Responder(ruta, metodo, cuerpo, ip);

                // L'ancien lien (entrar, lanzamiento, estado…) : rangé dans Network\LauncherApi\AncienLien.cs (DL-02).
                return AncienLien.Responder(ruta, metodo, cuerpo, ip);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Contrôle] {ruta} a planté : {ex.Message}");
                return Mal(500, ex.Message);
            }
        }

        // ─── Quién llama ────────────────────────────────────────────────────────────────────
        //
        // Antes esto lo guardaba un secreto que el servidor escribía en %APPDATA% y el lanzador
        // leía de ahí. Servía mientras los dos estaban en la misma máquina, y deja de servir en
        // cuanto el lanzador se reparte: en el ordenador de otro jugador ese fichero no existe.
        //
        // Ahora manda la CUENTA. El token que el lanzador ya tiene de haber entrado dice quién es,
        // y la base dice qué puede hacer. Funciona igual en local que por Hamachi que contra una
        // VPS, y no hay ningún secreto que repartir.

        /// <summary>El perfil de esta copia: en producción, el lanzador no administra nada.</summary>
        internal static Func<bool> EnProduccion = () => Reglages.ReglagesServeur.Actuel.Profil == Reglages.Profil.Production;

        /// <summary>El motivo cuando el camino antiguo está cerrado (comptes.launcher_ancien_chemin).</summary>
        public const string MotivoAncienChemin = Contract.MotivoAncienChemin;

        /// <summary>Lo que se apunta de una orden sobre un personaje: los campos pedidos, nunca el cuerpo, que lleva el token.</summary>
        internal static object? DetallesDePersonaje(string cuerpo)
        {
            if (!LiveCharacterUpdate.TryParse(cuerpo, out var u, out _) || u == null) return null;
            return new
            {
                u.Vitality, u.Wisdom, u.Strength, u.Intelligence, u.Chance, u.Agility,
                u.Kamas, u.Level, u.MapId, u.Cell, u.ItemGid, u.Quantity, u.MountGid,
            };
        }

        /// <summary>Sube o baja el rol de una cuenta. Sólo un administrador llega aquí.</summary>
        internal static Respuesta CambiarRol(string cuerpo, long administrador)
        {
            string quien = Texto(cuerpo, "cuenta");
            int rol = (int)Numero(cuerpo, "rol");

            // El staff sobre el staff: sólo por debajo de uno, y sobre el fundador nadie [S2.23].
            long objetivo = DatabaseManager.GetAccountIdByLogin(quien);
            // El fundador es sólo la cuenta de journal_staff.compte_fondateur: el bot de test no salta el rango (D1b-224, P2).
            bool fundador = Admin.Droits.Autorisations.EstFondateur(administrador);
            if (objetivo > 0 && !fundador
                && (!Admin.Droits.Autorisations.PeutAgirSur(administrador, objetivo)
                    || Admin.Droits.Autorisations.Rang(administrador) <= (Admin.Droits.MatriceDepart.DuNiveau(rol)?.Rang ?? 0)))
                return Mal(403, "rango");

            bool bien = DatabaseManager.SetAccountRole(quien, rol, out int cuantas);
            if (bien) Console.WriteLine($"[Contrôle] {quien} devient {Roles.Nombre(rol)}.");
            ActivityJournal.Current.Write("admin.role.changed", administrador,
                details: new { account = quien, requestedRole = rol, changed = bien, rows = cuantas });
            return Bien(new { bien, cuantas });
        }

        /// <summary>
        /// Cambia las caracteristicas base y los kamas de un personaje conectado, los guarda y
        /// refresca la ficha sin obligarle a salir ni a reiniciar el servidor.
        ///
        /// La ruta pasa por <see cref="ConRol"/> y solo admite administradores. El turno de la
        /// sesion evita que una orden HTTP pise un movimiento, un combate o cualquier otro paquete
        /// que el cliente este atendiendo a la vez.
        /// </summary>
        internal static Respuesta AdministrarPersonaje(string cuerpo, long administrador, string origen)
        {
            if (!LiveCharacterUpdate.TryParse(cuerpo, out var update, out string error)
                || update == null)
                return Mal(400, error);
            if (!update.HasChanges) return Mal(400, "sin-cambios");

            var sesion = SessionRegistry.FindByName(update.Character);
            if (sesion == null || !sesion.HasCharacter || !sesion.IsInWorld)
                return Mal(404, "personaje-desconectado");
            if (sesion.Stream == null) return Mal(404, "personaje-desconectado");

            // Su propio personaje sí [D3]: lo ve el journal, y la alerta si es un regalo. El de otro miembro
            // del staff, sólo si está por debajo [S2.23].
            if (sesion.AccountId != administrador && !Admin.Droits.Autorisations.PeutAgirSur(administrador, sesion.AccountId))
                return Mal(403, "rango");

            // Validate every operation before touching the character. A bad mount or destination
            // must not leave the earlier fields of the same request half-applied.
            if (update.MapId.HasValue && MapManager.GetMapInfo(update.MapId.Value) == null)
                return Mal(400, "mapa-desconocido");
            if (update.ItemGid.HasValue
                && !DatabaseManager.TryGetItemTemplateEffects((int)update.ItemGid.Value, out _))
                return Mal(400, "objeto-desconocido");
            if (update.MountGid.HasValue
                && (!Managers.Mounts.IsRideable((int)update.MountGid.Value)
                    || !DatabaseManager.TryGetItemTemplateEffects((int)update.MountGid.Value, out _)))
                return Mal(400, "montura-invalida");

            // With a deadline, and not Wait() forever. This runs on the HttpListener's thread and
            // the lock is held across three socket writes: a client that has stopped reading -alt
            // F4 with the socket still open is the usual way- would otherwise park this thread for
            // good, and the control API has a small pool of them. Better a 409 than a listener
            // that stops answering.
            if (!sesion.UnoCadaVez.Wait(PlazoDelTurno)) return Mal(409, "personaje-ocupado");
            try
            {
                using (SessionContext.Push(sesion))
                {
                    var estado = sesion.State;
                    if (estado.IsInFight) return Mal(409, "personaje-en-combate");

                    bool sheetChanged = false;
                    sheetChanged |= Assign(update.Vitality, value => estado.StatVitality = value);
                    sheetChanged |= Assign(update.Wisdom, value => estado.StatWisdom = value);
                    sheetChanged |= Assign(update.Strength, value => estado.StatStrength = value);
                    sheetChanged |= Assign(update.Intelligence, value => estado.StatIntelligence = value);
                    sheetChanged |= Assign(update.Chance, value => estado.StatChance = value);
                    sheetChanged |= Assign(update.Agility, value => estado.StatAgility = value);
                    long kamasAntes = estado.Kamas;
                    bool kamasChanged = AssignKamas(update.Kamas, value => estado.Kamas = value);

                    CommandHandler.LevelChange? levelChange = null;
                    if (update.Level.HasValue)
                    {
                        int requested = (int)Math.Clamp(update.Level.Value, int.MinValue, int.MaxValue);
                        levelChange = CommandHandler.SetLevelAsync(sesion.Stream, requested)
                            .GetAwaiter().GetResult();
                    }

                    if (sheetChanged || kamasChanged)
                    {
                        DatabaseManager.SaveCurrentCharacter();
                        sesion.SendAsync(ConnectionProtocol.Push(Op.Kub,
                            ConnectionProtocol.BuildCharacteristics())).GetAwaiter().GetResult();
                        sesion.SendAsync(ConnectionProtocol.Push(Op.Ivf,
                            ConnectionProtocol.BuildKamas(estado.Kamas))).GetAwaiter().GetResult();
                        sesion.SendAsync(ConnectionProtocol.Push(Op.Iun,
                            ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max(estado))))
                            .GetAwaiter().GetResult();
                    }

                    // Un fallo de entrega tiene que decirse. GrantItemAsync devuelve null cuando
                    // la plantilla no existe o el INSERT falla, y ese null no se miraba: la
                    // respuesta salia con HTTP 200 y bien=true, sólo que con objetoUid a null, y
                    // quien llamaba se quedaba creyendo que habia entregado algo.
                    Managers.HavenBagStore.StoredItem? granted = null;
                    if (update.ItemGid.HasValue)
                    {
                        granted = CommandHandler.GrantItemAsync(sesion.Stream,
                            (int)update.ItemGid.Value, (int)(update.Quantity ?? 1))
                            .GetAwaiter().GetResult();
                        if (granted == null) return Mal(422, "objeto-no-entregado");

                        // Y el peso, como hace el comando .item: sin esto la barra de pods se
                        // queda vieja hasta el siguiente movimiento de inventario.
                        sesion.SendAsync(ConnectionProtocol.Push(Op.Iun,
                            ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max(estado))))
                            .GetAwaiter().GetResult();
                    }

                    Managers.HavenBagStore.StoredItem? mount = null;
                    if (update.MountGid.HasValue)
                    {
                        mount = CommandHandler.GrantItemAsync(sesion.Stream,
                            (int)update.MountGid.Value, 1).GetAwaiter().GetResult();
                        if (mount == null) return Mal(422, "montura-no-entregada");

                        byte[] move = ConnectionProtocol.Push(Op.Iuk, Pb.New()
                            .Var(1, 1).Var(2, mount.Uid).Var(3, Managers.Mounts.Slot).Build());
                        EquipmentHandler.MoveAsync(sesion.Stream, move, sesion.AccountId)
                            .GetAwaiter().GetResult();
                    }

                    int? landed = null;
                    if (update.MapId.HasValue)
                    {
                        int targetCell = (int)Math.Clamp(update.Cell ?? TeleportHandler.MapCentre,
                                                         0, int.MaxValue);
                        landed = TeleportHandler.ToMapAsync(sesion.Stream, update.MapId.Value,
                                                           targetCell).GetAwaiter().GetResult();
                    }

                    Console.WriteLine($"[Contrôle] Personnage {estado.CharacterName} : caractéristiques " +
                                      $"{estado.StatVitality}/{estado.StatWisdom}/{estado.StatStrength}/" +
                                      $"{estado.StatIntelligence}/{estado.StatChance}/{estado.StatAgility}, " +
                                      $"kamas {estado.Kamas}" +
                                      (levelChange != null ? $", niveau {estado.CharacterLevel}" : "") +
                                      (granted != null ? $", objet {granted.Gid} (uid {granted.Uid})" : "") +
                                      (mount != null ? $", monture {mount.Gid}" : "") +
                                      (landed != null ? $", carte {estado.MapId} case {landed}" : "") + ".");
                    string staff = DatabaseManager.GetAccountById(administrador)?.Nickname ?? "";
                    JournalStaff.Don(new DonStaff(administrador, staff, sesion.AccountId, estado.CharacterName,
                        Math.Max(0, estado.Kamas - kamasAntes), granted?.Gid ?? 0,
                        granted != null ? update.Quantity ?? 1 : 0, origen));
                    ActivityJournal.Current.Write("admin.character.updated", administrador,
                        estado.CharacterId,
                        new
                        {
                            character = estado.CharacterName,
                            vitality = estado.StatVitality,
                            wisdom = estado.StatWisdom,
                            strength = estado.StatStrength,
                            intelligence = estado.StatIntelligence,
                            chance = estado.StatChance,
                            agility = estado.StatAgility,
                            kamas = estado.Kamas,
                        });
                    return Bien(new
                    {
                        bien = true,
                        personaje = estado.CharacterName,
                        vitalidad = estado.StatVitality,
                        sabiduria = estado.StatWisdom,
                        fuerza = estado.StatStrength,
                        inteligencia = estado.StatIntelligence,
                        suerte = estado.StatChance,
                        agilidad = estado.StatAgility,
                        kamas = estado.Kamas,
                        nivel = estado.CharacterLevel,
                        experiencia = estado.Experience,
                        puntos = estado.CharacterRemainingPoints,
                        nivelAnterior = levelChange?.PreviousLevel,
                        mapa = estado.MapId,
                        celda = estado.CellId,
                        llegada = landed,
                        objetoUid = granted?.Uid,
                        monturaUid = mount?.Uid,
                    });
                }
            }
            finally
            {
                sesion.UnoCadaVez.Release();
            }
        }

        /// <summary>
        /// The ceiling a characteristic set from outside the game is clamped to.
        /// </summary>
        /// <remarks>
        /// It used to be int.MaxValue, which is the one value guaranteed to break: max HP is
        /// computed as <c>50 + level * 5 + vitality</c> in StatsHandler, in int arithmetic and
        /// with no check, so a vitality of int.MaxValue overflows to a NEGATIVE maximum. The
        /// character then has a life bar the client cannot draw and the fight engine treats as
        /// already dead.
        ///
        /// Ten million is far above anything the game reaches — the highest vitality a level 200
        /// character can hold is in the low thousands — and leaves the sum three orders of
        /// magnitude short of overflowing.
        /// </remarks>
        private const int TopeDeCaracteristica = 10_000_000;

        /// <summary>How long to wait for the session's turn before giving up on it.</summary>
        private static readonly TimeSpan PlazoDelTurno = TimeSpan.FromSeconds(5);

        private static bool Assign(long? raw, Action<int> assign)
        {
            if (!raw.HasValue) return false;
            assign((int)Math.Clamp(raw.Value, 0, TopeDeCaracteristica));
            return true;
        }

        private static bool AssignKamas(long? raw, Action<long> assign)
        {
            if (!raw.HasValue) return false;
            assign(Math.Max(0, raw.Value));
            return true;
        }

        // ─── Cada verbo ─────────────────────────────────────────────────────────────────────

        /// <summary>Las líneas de consola desde la que ya tenga el lanzador.</summary>
        internal static Respuesta Registro(string cuerpo)
        {
            long desde = Numero(cuerpo, "desde");
            return new Respuesta(200, ConsoleLogBuffer.GetLogsJson(desde));
        }

        /// <summary>
        /// Apaga el servidor, pero DESPUÉS de haber contestado.
        ///
        /// Llamando a RequestShutdown aquí mismo, el proceso se moría —y con él el HttpListener—
        /// antes de que la respuesta saliera por el cable: el lanzador se quedaba esperando y daba
        /// el apagado por fallido justo cuando había funcionado. Medido: la petición volvía con el
        /// cuerpo vacío.
        /// </summary>
        internal static Respuesta Apagar(long administrador)
        {
            Console.WriteLine("[Contrôle] Le launcher demande l'arrêt du serveur.");
            ActivityJournal.Current.Write("admin.server.shutdown", administrador);
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                await System.Threading.Tasks.Task.Delay(300);
                Program.RequestShutdown("ordre du launcher");
            });
            return Bien(new { bien = true });
        }

        /// <summary>Códigos de motivo. Son códigos, no frases: el idioma lo pone el lanzador.</summary>
        public const string MotivoSesionCaducada = "sesion-caducada";
        public const string MotivoCuentaYaAbierta = "cuenta-ya-abierta";
        public const string MotivoTopeDeClientes = "tope-de-clientes";

        // ─── Leer el cuerpo sin ceremonia ───────────────────────────────────────────────────

        private static string Texto(string json, string campo)
        {
            try
            {
                using var doc = JsonDocument.Parse(json.Length == 0 ? "{}" : json);
                return doc.RootElement.TryGetProperty(campo, out var v) && v.ValueKind == JsonValueKind.String
                    ? (v.GetString() ?? "")
                    : "";
            }
            catch { return ""; }
        }

        private static long Numero(string json, string campo)
        {
            try
            {
                using var doc = JsonDocument.Parse(json.Length == 0 ? "{}" : json);
                return doc.RootElement.TryGetProperty(campo, out var v) && v.ValueKind == JsonValueKind.Number
                    ? v.GetInt64()
                    : 0;
            }
            catch { return 0; }
        }

    }
}
