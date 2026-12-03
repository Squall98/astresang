using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Admin.JournalDuStaff;

namespace Astresang.Server.Network
{
    /// <summary>
    /// L'ancien lien du launcher (<c>/api/entrar</c>, <c>crear-cuenta</c>, <c>lanzamiento</c>…), rangé ici
    /// par l'étape DL-02 à côté du nouveau (<see cref="LauncherApi"/>) : avant, ces routes vivaient dans
    /// <see cref="ControlApi"/>, qui ne fait plus que les renvoyer ici. <b>Aucun comportement n'a changé</b> :
    /// mêmes routes, mêmes corps, mêmes codes (prouvé par <c>Astresang.Tests/Launcher/AncienLienTests.cs</c>
    /// et les tests de DP-15).
    ///
    /// Il reste pour l'ancienne fenêtre du launcher tant que <c>comptes.launcher_ancien_chemin</c> est allumé
    /// (contrat : <c>docs\api-launcher.md</c>, « L'ancien lien »). Les gestes d'administration partagés avec le
    /// panel (<c>Registro</c>, <c>Apagar</c>, <c>CambiarRol</c>, <c>AdministrarPersonaje</c>) restent dans
    /// <see cref="ControlApi"/> : ce ne sont pas des routes du launcher, le panel les appelle aussi.
    /// </summary>
    public static class AncienLien
    {
        /// <summary>Le préfixe de l'ancien lien (<c>/api/</c>), le même que le contrat partagé.</summary>
        public const string Prefijo = Contract.Prefijo;

        /// <summary>Les routes servies ici, dans l'ordre du tableau de <c>docs\api-launcher.md</c>.</summary>
        public static readonly IReadOnlyList<string> Routes = new[]
        {
            "estado", "entrar", "crear-cuenta", "activos", "personajes", "recordar-token",
            "lanzamiento", "fin-de-lanzamiento", "registro", "apagar", "rol", "personaje",
        };

        /// <summary>Les routes coupées par le réglage <c>comptes.launcher_ancien_chemin</c>.</summary>
        public static readonly IReadOnlyList<string> RoutesDeLAncienChemin = new[] { "entrar", "crear-cuenta", "recordar-token", "lanzamiento" };

        /// <summary>Les routes d'administration, refusées en production (DP-15).</summary>
        public static readonly IReadOnlyList<string> RoutesDAdministration = new[] { "registro", "apagar", "rol", "personaje" };

        /// <summary>
        /// Répond à une route de l'ancien lien (<paramref name="ruta"/> commence par <c>/api/</c> et n'est pas
        /// du nouveau lien). Exactement ce que faisait <c>ControlApi.Responder</c> avant DL-02.
        /// </summary>
        public static ControlApi.Respuesta Responder(string ruta, string metodo, string cuerpo, string ip)
        {
            string verbo = ruta.Length > Prefijo.Length ? ruta.Substring(Prefijo.Length) : "";

            // L'ancien chemin (mot de passe seul, jeton sans PC) : coupé par le réglage, dangereux en production.
            if (Contient(RoutesDeLAncienChemin, verbo) && !Comptes.ReglagesComptes.Actuelles().LauncherAncienChemin)
                return Bien(new { bien = false, motivo = ControlApi.MotivoAncienChemin });

            // Les routes d'administration ne s'ouvrent jamais en production : le staff passe par le panel (DP-15).
            if (Contient(RoutesDAdministration, verbo) && ControlApi.EnProduccion())
                return Mal(403, "production");

            switch (verbo)
            {
                // ─── Abiertas ───────────────────────────────────────────────────────────
                // Cualquiera puede llamarlas, porque hay que poder entrar antes de tener con
                // qué demostrar quién eres.
                case "estado": return Estado();
                case "entrar": return Entrar(cuerpo, ip);
                case "crear-cuenta": return CrearCuenta(cuerpo, ip);

                // ─── Con sesión ─────────────────────────────────────────────────────────
                case "activos": return ConSesion(cuerpo, _ => Activos());
                case "personajes": return ConSesion(cuerpo, Personajes);
                case "recordar-token": return RecordarToken(cuerpo);
                case "lanzamiento": return ConSesion(cuerpo, cuenta => Lanzamiento(cuerpo, cuenta, ip));
                case "fin-de-lanzamiento": return ConSesion(cuerpo, cuenta => FinDeLanzamiento(cuenta));

                // ─── De administración ──────────────────────────────────────────────────
                // El derecho se comprueba aquí, en el servidor, cada vez. Que el lanzador enseñe o
                // no el botón es cosmético.
                case "registro": return ConDerecho(cuerpo, Admin.Socle.DroitsStaff.ConsoleDiagnostic, _ => ControlApi.Registro(cuerpo));
                case "apagar": return ConDerecho(cuerpo, Admin.Socle.DroitsStaff.ServeurPiloter,
                    cuenta => Anotado(cuenta, "arret", "", null, () => ControlApi.Apagar(cuenta)));
                case "rol": return ConDerecho(cuerpo, Admin.Socle.DroitsStaff.RolesAttribuer,
                    cuenta => Anotado(cuenta, "role", Texto(cuerpo, "cuenta"), new { rol = Numero(cuerpo, "rol") },
                                      () => ControlApi.CambiarRol(cuerpo, cuenta)));
                case "personaje":
                    return !metodo.Equals("POST", StringComparison.OrdinalIgnoreCase)
                        ? Mal(405, "metodo")
                        : ConDerecho(cuerpo, Admin.Socle.DroitsStaff.ProgressionModifier,
                            cuenta => Anotado(cuenta, "personnage", Texto(cuerpo, "personaje"),
                                              ControlApi.DetallesDePersonaje(cuerpo),
                                              () => ControlApi.AdministrarPersonaje(cuerpo, cuenta, JournalStaff.OrigineLanceur)));

                default: return Mal(404, "ruta");
            }
        }

        private static bool Contient(IReadOnlyList<string> liste, string verbo)
        {
            foreach (var r in liste) if (r == verbo) return true;
            return false;
        }

        // ─── Quién llama ────────────────────────────────────────────────────────────────────

        private static ControlApi.Respuesta ConSesion(string cuerpo, Func<long, ControlApi.Respuesta> hacer)
        {
            long cuenta = ClientLaunchRegistry.ResolveToken(Texto(cuerpo, "token"));
            if (cuenta <= 0) return Mal(401, "sesion");
            return hacer(cuenta);
        }

        /// <summary>
        /// El lanzador sólo conoce el nivel de 1 a 5, pero aquí manda el derecho (DP-10). Y lo que pida un
        /// segundo miembro del staff no se hace desde aquí: se pide en el panel, que es donde se valida.
        /// </summary>
        private static ControlApi.Respuesta ConDerecho(string cuerpo, string derecho, Func<long, ControlApi.Respuesta> hacer)
        {
            long cuenta = ClientLaunchRegistry.ResolveToken(Texto(cuerpo, "token"));
            if (cuenta <= 0) return Mal(401, "sesion");

            int rol = DatabaseManager.GetAccountRole(cuenta);
            if (!Admin.Droits.Autorisations.A(cuenta, derecho))
            {
                Console.WriteLine($"[Contrôle] Le compte {cuenta} ({Roles.Nombre(rol)}) a tenté une action qui demande {derecho}. Refusé.");
                ActivityJournal.Current.Write("admin.denied", cuenta, details: new { role = rol, droit = derecho });
                return Mal(403, "rol");
            }
            if (Admin.Droits.DoubleValidation.Actuelle?.Exigee(derecho) == true && !Admin.Droits.Autorisations.SansValidation(cuenta))
                return Mal(403, "double-validation");
            return hacer(cuenta);
        }

        /// <summary>
        /// Un gesto del staff desde el lanzador: se anota en el journal du staff ANTES de hacerse, y
        /// sin journal no se hace. Lo mismo que hace ApiAdmin con los gestos que llegan del panel.
        /// </summary>
        private static ControlApi.Respuesta Anotado(long cuenta, string accion, string cible, object? detalles, Func<ControlApi.Respuesta> hacer)
        {
            string nombre = DatabaseManager.GetAccountById(cuenta)?.Nickname ?? "";
            if (!JournalStaff.Noter(JournalStaff.OrigineLanceur, cuenta, nombre, accion, cible, detalles))
                return Mal(503, "journal");
            var r = hacer();
            if (r.Codigo >= 400)
                JournalStaff.Noter(JournalStaff.OrigineLanceur, cuenta, nombre, accion + ".echec", cible, new { r.Codigo });
            return r;
        }

        // ─── Cada verbo ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Si esto contesta, el servidor está vivo. Aun así se dice lo que hay dentro, porque una
        /// base a medias con los puertos abiertos también es un problema.
        /// </summary>
        private static ControlApi.Respuesta Estado() => Bien(new
        {
            enLinea = ServiciosEnPie() && BaseEnPie(),
            base_ = BaseEnPie(),
            servicios = ServiciosEnPie(),
            version = Astresang.Server.Network.VersionDuJeu.Annoncee, // D1b-224 (L2) : le client installé, plus la constante
            proceso = Environment.ProcessId,
        });

        private static bool BaseEnPie() => File.Exists(Paths.AuthDb) && File.Exists(Paths.WorldDb);

        private static bool ServiciosEnPie() => ZaapServer.IsRunning && GameServerProxy.IsRunning;

        /// <summary>Quién tiene cliente abierto ahora mismo, y cuántos caben.</summary>
        private static ControlApi.Respuesta Activos()
        {
            var cuentas = new List<long>(ClientLaunchRegistry.ActiveAccounts);
            return Bien(new
            {
                maximo = Contract.ClientesPorIp,
                capacidad = Contract.ClientesEnTotal,
                cuantos = cuentas.Count,
                cuentas,
            });
        }

        /// <summary>
        /// Los personajes de la cuenta que llama, para que el lanzador pinte su equipo. De su PROPIA
        /// cuenta y de ninguna otra: la cuenta sale del token, no de nada que venga escrito en el cuerpo.
        /// El nuevo lien (<c>/api/lanceur/personnages</c>) rend exactement la même chose.
        /// </summary>
        internal static ControlApi.Respuesta Personajes(long cuenta)
        {
            var suyos = new List<object>();
            foreach (var personaje in DatabaseManager.GetCharactersByAccountId(cuenta))
            {
                suyos.Add(new
                {
                    id = personaje.Id,
                    nombre = personaje.Name ?? "",
                    nivel = personaje.Level,
                    raza = personaje.Breed,
                    sexo = personaje.Sex,
                    aspecto = Managers.BreedLookTable.Drawable(personaje),
                });
            }

            return Bien(new { personajes = suyos });
        }

        /// <summary>
        /// Entrar con usuario y contraseña. La IP es la DEL SOCKET, no la que venga escrita en el cuerpo:
        /// con la del cuerpo, el freno de la base se saltaba cambiando un campo del JSON en cada intento.
        /// </summary>
        private static ControlApi.Respuesta Entrar(string cuerpo, string ip)
        {
            string usuario = Texto(cuerpo, "usuario");
            string clave = Texto(cuerpo, "clave");
            if (ip.Length == 0) ip = Contract.LocalIp;
            var servicio = Comptes.ServiceComptes.Actuel;
            if (!DatabaseManager.ValidateAccountCredentials(usuario, clave, ip, out var cuenta, out string fallo,
                    servicio == null ? null : servicio.IdentifiantDesEssais)
                || cuenta == null)
            {
                return Bien(new { bien = false, motivo = fallo });
            }

            // El fundador, sólo desde sus direcciones: la misma respuesta que una clave mala [S2.16].
            if (!Comptes.ServiceComptes.IpDuFondateur(cuenta.Id, ip))
            {
                ActivityJournal.Current.Write("admin.fondateur.refuse", cuenta.Id);
                return Bien(new { bien = false, motivo = "Wrong username or password." });
            }

            // El punto de control único de la entrada (DP-15): el mismo veredicto que el nuevo camino.
            var veredicto = Comptes.ServiceComptes.Actuel?.ControlerEntree(cuenta.Id, ip);
            if (veredicto is { Permis: false }) return Bien(new { bien = false, motivo = veredicto.Message });

            string token = Guid.NewGuid().ToString("N");
            DatabaseManager.SetGameToken(cuenta.Id, token);

            // Y el mismo, aparte, como sesión del lanzador: la rotación del token de juego no deja al
            // lanzador sin sesión para la próxima vez.
            DatabaseManager.SetLauncherToken(cuenta.Id, token);
            ClientLaunchRegistry.RegisterToken(cuenta.Id, token);

            return Bien(new
            {
                bien = true,
                token,
                apodo = cuenta.Nickname ?? "",
                cuenta = cuenta.Id,
                rol = cuenta.Role
            });
        }

        /// <summary>Crear cuenta. La IP, otra vez la del socket y no la que diga el cuerpo.</summary>
        private static ControlApi.Respuesta CrearCuenta(string cuerpo, string ip)
        {
            string usuario = Texto(cuerpo, "usuario");
            string clave = Texto(cuerpo, "clave");
            string apodo = Texto(cuerpo, "apodo");
            if (ip.Length == 0) ip = Contract.LocalIp;

            // Le même contrôle du pseudo que le site (D1b-130) : ce chemin ne doit pas permettre de se dire « Admin ».
            string pseudo = apodo.Trim().Length > 0 ? apodo.Trim() : usuario.Trim();
            if (Comptes.ServiceComptes.Actuel?.RefusDuPseudo?.Invoke(pseudo, usuario.Trim()) is { } refus)
                return Bien(new { bien = false, motivo = refus });
            bool bien = DatabaseManager.RegisterNewAccount(usuario, clave, apodo, ip, out string fallo);
            return Bien(new { bien, motivo = fallo });
        }

        /// <summary>
        /// El lanzador recuerda una sesión de la vez anterior y quiere que el servidor vuelva a dar por
        /// bueno ese token. Sólo se acepta si la base lo reconoce.
        /// </summary>
        private static ControlApi.Respuesta RecordarToken(string cuerpo)
        {
            long cuenta = Numero(cuerpo, "cuenta");
            string token = Texto(cuerpo, "token");
            if (cuenta <= 0 || token.Length == 0) return Bien(new { bien = false });

            // Vale tanto la sesión del lanzador como el token de juego: las bases de antes de que
            // hubiera columna propia sólo tienen el segundo.
            long deLaBase = DatabaseManager.GetAccountIdByLauncherToken(token);
            if (deLaBase == 0) deLaBase = DatabaseManager.GetAccountIdByToken(token);
            if (deLaBase != cuenta) return Bien(new { bien = false });

            DatabaseManager.SetLauncherToken(cuenta, token);

            ClientLaunchRegistry.RegisterToken(cuenta, token);
            return Bien(new { bien = true });
        }

        /// <summary>Le da al lanzador el instanceId y el hash con los que arrancar un cliente.</summary>
        private static ControlApi.Respuesta Lanzamiento(string cuerpo, long cuenta, string ip)
        {
            string token = Texto(cuerpo, "token");
            string idioma = Texto(cuerpo, "idioma");
            if (idioma.Length == 0) idioma = "fr";

            // Cuenta bloqueada o por verificar desde que entró: no arranca (DP-15, punto de control único).
            var veredicto = Comptes.ServiceComptes.Actuel?.ControlerEntree(cuenta, ip);
            if (veredicto is { Permis: false }) return Bien(new { bien = false, motivo = veredicto.Message });

            try
            {
                var lanzamiento = ClientLaunchRegistry.Register(cuenta, token, Guid.NewGuid().ToString("N"), idioma, ip);
                return Bien(new
                {
                    bien = true,
                    instancia = lanzamiento.InstanceId,
                    hash = lanzamiento.Hash,
                    cuenta,
                    rol = Admin.Droits.Autorisations.Niveau(cuenta),
                    idioma,
                });
            }
            catch (InvalidOperationException ex)
            {
                // Register rechaza por dos motivos y los dos son mensajes para el usuario. Viajan
                // como código; la frase la pone el lanzador en su idioma.
                return Bien(new { bien = false, motivo = ex.Message });
            }
        }

        /// <summary>El lanzador avisa de que el cliente de esa cuenta se ha cerrado.</summary>
        private static ControlApi.Respuesta FinDeLanzamiento(long cuenta)
        {
            // La cuenta sale del token, no del cuerpo.
            if (cuenta > 0) ClientLaunchRegistry.RemoveByAccount(cuenta);
            return Bien(new { bien = true });
        }

        // ─── Respuestas y cuerpo ────────────────────────────────────────────────────────────

        private static ControlApi.Respuesta Bien(object cuerpo) => new(200, JsonSerializer.Serialize(cuerpo));

        private static ControlApi.Respuesta Mal(int codigo, string motivo) => new(codigo, JsonSerializer.Serialize(new { error = motivo }));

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
