using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Astresang.Server.Securite;
using Konscious.Security.Cryptography;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Las contraseñas, cifradas con Argon2id y un poivre [A2].
    ///
    /// Hasta ahora se guardaban tal cual se escribían, y la comparación la hacía el propio SQL
    /// («AND Password = $pass»). Eso quiere decir que cualquiera con el fichero auth.db delante
    /// —una copia de seguridad, el zip que se pasa a un amigo, un volcado por error— tenía las
    /// claves de todo el mundo, y como la gente repite contraseña, no sólo las de aquí.
    ///
    /// Formato de hoy (el de PHC, el mismo que escriben libsodium o la referencia de Argon2):
    ///
    ///     $argon2id$v=19$m=&lt;KiB&gt;,t=&lt;pasadas&gt;,p=&lt;hilos&gt;,keyid=&lt;n.º de poivre&gt;$&lt;sal&gt;$&lt;resumen&gt;
    ///
    /// El poivre es una clave secreta que NO está en la base (Securite/Secrets: el coffre de
    /// Windows en el PC, un fichero protegido en el VPS). Se le pasa a Argon2id como su «secret»
    /// (RFC 9106, parámetro K), no se pega a la contraseña a mano. Así una copia de auth.db sola no
    /// sirve ni para probar contraseñas por fuerza bruta: falta la otra mitad.
    ///
    /// Lo que estaba guardado antes SIGUE VALIENDO y se convierte solo en la siguiente entrada que
    /// sale bien: en claro (de antes de 2026) o «pbkdf2$…» (el formato intermedio). Lo mismo si se
    /// suben los parámetros: cada resumen lleva los suyos y se rehace con los de hoy.
    /// </summary>
    public static class Claves
    {
        private const string MarcaArgon = "$argon2id$";
        private const string MarcaPbkdf2 = "pbkdf2$";

        // Valores de OWASP para Argon2id (19 MiB, 2 pasadas, 1 hilo): la recomendación mínima,
        // pensada justo para un servidor que comprueba muchas entradas a la vez.
        internal const int MemoriaKiB = 19_456;
        internal const int Pasadas = 2;
        internal const int Hilos = 1;
        private const int BytesDeSal = 16;
        private const int BytesDeResumen = 32;

        /// <summary>El poivre con el que se cifran las contraseñas nuevas.</summary>
        internal const int PoivreActual = 1;

        private const int VueltasPbkdf2Minimas = 1;

        /// <summary>
        /// Cuántos Argon2id a la vez como mucho. Cada uno reserva 19 MiB: sin tope, cien entradas
        /// en el mismo segundo son 2 GB de memoria pedidos por quien quiera.
        /// </summary>
        private static readonly SemaphoreSlim _aLaVez = new(Math.Max(2, Environment.ProcessorCount / 2));

        /// <summary>El nombre del secreto que guarda el poivre número <paramref name="numero"/>.</summary>
        internal static string NombreDelPoivre(int numero) => "poivre-" + numero;

        private static byte[] Poivre(int numero)
            => Convert.FromBase64String(Secrets.Exiger(NombreDelPoivre(numero)));

        /// <summary>¿Está esto ya cifrado, o es de las de antes?</summary>
        public static bool EstaCifrada(string? guardado)
            => !string.IsNullOrEmpty(guardado)
               && (guardado.StartsWith(MarcaArgon, StringComparison.Ordinal)
                   || guardado.StartsWith(MarcaPbkdf2, StringComparison.Ordinal));

        /// <summary>¿Está en el formato de hoy, con los parámetros de hoy?</summary>
        public static bool EsDeHoy(string? guardado)
            => Leer(guardado, out var p) && p.Memoria >= MemoriaKiB && p.Pasadas >= Pasadas
               && p.Hilos == Hilos && p.Poivre == PoivreActual;

        /// <summary>Lo que hay que meter en la columna Password.</summary>
        public static string Cifrar(string clave) => Cifrar(clave, PoivreActual, Poivre(PoivreActual));

        internal static string Cifrar(string clave, int numeroPoivre, byte[] poivre)
        {
            byte[] sal = RandomNumberGenerator.GetBytes(BytesDeSal);
            byte[] resumen = Argon(clave, sal, poivre, MemoriaKiB, Pasadas, Hilos, BytesDeResumen);
            return $"{MarcaArgon}v=19$m={MemoriaKiB},t={Pasadas},p={Hilos},keyid={numeroPoivre}" +
                   $"${B64(sal)}${B64(resumen)}";
        }

        /// <summary>
        /// ¿Es ésta la contraseña? Devuelve además si hay que reescribirla: estaba en claro, en
        /// PBKDF2, o en Argon2id con parámetros o poivre de antes.
        /// </summary>
        public static bool Comprueba(string clave, string? guardado, out bool hayQueReescribir)
        {
            hayQueReescribir = false;
            // Argon2id no acepta una clave vacía, y ninguna cuenta puede tenerla.
            if (string.IsNullOrEmpty(guardado) || string.IsNullOrEmpty(clave)) return false;

            if (guardado.StartsWith(MarcaArgon, StringComparison.Ordinal))
            {
                if (!Leer(guardado, out var p)) return false;
                byte[] mio = Argon(clave, p.Sal, Poivre(p.Poivre), p.Memoria, p.Pasadas, p.Hilos, p.Resumen.Length);
                if (!IgualesSinDelatar(mio, p.Resumen)) return false;
                hayQueReescribir = !EsDeHoy(guardado);
                return true;
            }

            if (guardado.StartsWith(MarcaPbkdf2, StringComparison.Ordinal))
            {
                bool acierta = CompruebaPbkdf2(clave, guardado);
                hayQueReescribir = acierta;
                return acierta;
            }

            // De las de antes, en claro. Se compara en tiempo fijo igual, que cuesta lo mismo.
            bool igual = IgualesSinDelatar(Encoding.UTF8.GetBytes(clave), Encoding.UTF8.GetBytes(guardado));
            hayQueReescribir = igual;
            return igual;
        }

        /// <summary>
        /// Gasta lo mismo que comprobar una contraseña de verdad, para una cuenta que no existe.
        /// Sin esto, «no existe» contesta en 1 ms y «clave mala» en 50: midiendo, se sabe qué
        /// nombres de cuenta existen [A5].
        /// </summary>
        public static void GastarComoUnaComprobacion(string clave)
        {
            byte[] sal = new byte[BytesDeSal];
            Argon(string.IsNullOrEmpty(clave) ? "-" : clave, sal, Array.Empty<byte>(), MemoriaKiB, Pasadas, Hilos, BytesDeResumen);
        }

        // ─── Argon2id ───────────────────────────────────────────────────────────────────────

        internal readonly record struct Parametros(int Memoria, int Pasadas, int Hilos, int Poivre, byte[] Sal, byte[] Resumen);

        /// <summary>Lee un «$argon2id$v=19$m=…,t=…,p=…,keyid=…$sal$resumen». Falso si no es eso.</summary>
        internal static bool Leer(string? guardado, out Parametros p)
        {
            p = default;
            if (string.IsNullOrEmpty(guardado) || !guardado.StartsWith(MarcaArgon, StringComparison.Ordinal)) return false;

            // "", "argon2id", "v=19", "m=..,t=..,p=..,keyid=..", sal, resumen
            string[] partes = guardado.Split('$');
            if (partes.Length != 6 || partes[2] != "v=19") return false;

            int m = 0, t = 0, h = 0, k = 0;
            foreach (string par in partes[3].Split(','))
            {
                int igual = par.IndexOf('=');
                if (igual <= 0 || !int.TryParse(par.AsSpan(igual + 1), out int valor) || valor <= 0) return false;
                switch (par.Substring(0, igual))
                {
                    case "m": m = valor; break;
                    case "t": t = valor; break;
                    case "p": h = valor; break;
                    case "keyid": k = valor; break;
                    default: return false;
                }
            }
            // Topes por si alguien escribe a mano en la base: un «m=4000000» no debe tumbar el servidor.
            if (m < 8 || m > 1_048_576 || t > 20 || h > 16 || t == 0 || h == 0 || k == 0) return false;

            byte[]? sal = DeB64(partes[4]), resumen = DeB64(partes[5]);
            if (sal == null || resumen == null || sal.Length < 8 || resumen.Length < 16) return false;

            p = new Parametros(m, t, h, k, sal, resumen);
            return true;
        }

        private static byte[] Argon(string clave, byte[] sal, byte[] poivre, int memoria, int pasadas, int hilos, int largo)
        {
            byte[] texto = Encoding.UTF8.GetBytes(clave);
            _aLaVez.Wait();
            try
            {
                using var argon = new Argon2id(texto)
                {
                    Salt = sal,
                    KnownSecret = poivre.Length == 0 ? null : poivre,
                    MemorySize = memoria,
                    Iterations = pasadas,
                    DegreeOfParallelism = hilos,
                };
                return argon.GetBytes(largo);
            }
            finally
            {
                _aLaVez.Release();
                CryptographicOperations.ZeroMemory(texto);
            }
        }

        // ─── PBKDF2, el formato de antes: sólo se lee ───────────────────────────────────────

        /// <summary>pbkdf2$vueltas$sal$resumen (PBKDF2-SHA256).</summary>
        private static bool CompruebaPbkdf2(string clave, string guardado)
        {
            string[] partes = guardado.Split('$');
            if (partes.Length != 4) return false;
            if (!int.TryParse(partes[1], out int vueltas) || vueltas < VueltasPbkdf2Minimas || vueltas > 10_000_000) return false;

            byte[] sal, esperado;
            try
            {
                sal = Convert.FromBase64String(partes[2]);
                esperado = Convert.FromBase64String(partes[3]);
            }
            catch (FormatException)
            {
                return false;
            }
            if (sal.Length == 0 || esperado.Length == 0) return false;

            byte[] mio = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(clave), sal, vueltas, HashAlgorithmName.SHA256, esperado.Length);
            return IgualesSinDelatar(mio, esperado);
        }

        /// <summary>Lo que escribía la versión de antes. Sólo para las pruebas de la conversión.</summary>
        internal static string CifrarComoAntes(string clave, int vueltas = 210_000)
        {
            byte[] sal = RandomNumberGenerator.GetBytes(16);
            byte[] resumen = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(clave), sal, vueltas, HashAlgorithmName.SHA256, 32);
            return $"{MarcaPbkdf2}{vueltas}${Convert.ToBase64String(sal)}${Convert.ToBase64String(resumen)}";
        }

        // ─── Utilidades ─────────────────────────────────────────────────────────────────────

        /// <summary>Base64 sin «=» al final, como en el formato PHC.</summary>
        private static string B64(byte[] datos) => Convert.ToBase64String(datos).TrimEnd('=');

        private static byte[]? DeB64(string texto)
        {
            if (string.IsNullOrEmpty(texto)) return null;
            int falta = (4 - texto.Length % 4) % 4;
            if (falta == 3) return null;
            try
            {
                return Convert.FromBase64String(texto + new string('=', falta));
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>
        /// Comparación que tarda lo mismo acierte o falle. Con «==» se puede averiguar la clave
        /// letra a letra midiendo cuánto tarda en contestar.
        /// </summary>
        private static bool IgualesSinDelatar(byte[] a, byte[] b)
            => a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}
