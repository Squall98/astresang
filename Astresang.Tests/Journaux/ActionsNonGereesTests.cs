using System;
using System.IO;
using Astresang.Server.Journaux;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Journaux
{
    /// <summary>
    /// La lista es estática y estas pruebas le cambian la base. Las de combate apuntan en ella a la
    /// vez: una anotación suya a medias marcaba como preparada la base recién cambiada sin haber
    /// creado la tabla («no such table»). Por eso esta colección corre sola.
    /// </summary>
    [CollectionDefinition("Lista de acciones", DisableParallelization = true)]
    public class ListaDeAccionesCollection { }

    /// <summary>
    /// La lista única de lo que el juego no sabe hacer: que agrupe, que cuente y que sobreviva a
    /// un reinicio. Cada prueba escribe en una base temporal, nunca en paquetes.db.
    /// </summary>
    [Collection("Lista de acciones")]
    public class ActionsNonGereesTests : IDisposable
    {
        private readonly string _fichero;
        private readonly string _conexion;
        private readonly string _antes;

        public ActionsNonGereesTests()
        {
            _fichero = Path.Combine(Path.GetTempPath(), $"acciones-{Guid.NewGuid():N}.db");
            _antes = ActionsNonGerees.Conexion;
            _conexion = new SqliteConnectionStringBuilder { DataSource = _fichero, Pooling = false }.ToString();
            ActionsNonGerees.Conexion = _conexion;
            ActionsNonGerees.OlvidarMemoria();
            ActionsNonGerees.Initialize();
        }

        public void Dispose()
        {
            ActionsNonGerees.OlvidarMemoria();
            ActionsNonGerees.Conexion = _antes;
            ActionsNonGerees.Initialize();
            try { File.Delete(_fichero); } catch { }
        }

        private (long Filas, long Veces, string Ejemplos) Leer(string tipo, string clave)
        {
            using var c = new SqliteConnection(_conexion);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*), COALESCE(SUM(Veces),0), COALESCE(MAX(Ejemplos),'') " +
                              "FROM ActionsNonGerees WHERE Tipo=$t AND Clave=$c";
            cmd.Parameters.AddWithValue("$t", tipo);
            cmd.Parameters.AddWithValue("$c", clave);
            using var r = cmd.ExecuteReader();
            r.Read();
            return (r.GetInt64(0), r.GetInt64(1), r.GetString(2));
        }

        [Fact]
        public void Lo_mismo_tres_veces_es_una_fila_con_tres()
        {
            for (int i = 0; i < 3; i++)
                ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Efecto, "efecto 1160", "hechizo 13050 grado 1", 5);

            var (filas, veces, ejemplos) = Leer(ActionsNonGerees.Tipo.Efecto, "efecto 1160");
            Assert.Equal(1, filas);
            Assert.Equal(3, veces);
            Assert.Equal("hechizo 13050 grado 1", ejemplos);
        }

        [Fact]
        public void Tipos_y_claves_distintos_no_se_mezclan()
        {
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Pnj, "pnj 2840 sin diálogo");
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Pnj, "pnj 2841 sin diálogo");
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Objeto, "pnj 2840 sin diálogo");

            Assert.Equal(1, Leer(ActionsNonGerees.Tipo.Pnj, "pnj 2840 sin diálogo").Veces);
            Assert.Equal(1, Leer(ActionsNonGerees.Tipo.Pnj, "pnj 2841 sin diálogo").Veces);
            Assert.Equal(1, Leer(ActionsNonGerees.Tipo.Objeto, "pnj 2840 sin diálogo").Veces);
        }

        [Fact]
        public void Guarda_ejemplos_distintos_y_no_mas_de_cinco()
        {
            for (int i = 0; i < 8; i++)
            {
                ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Efecto, "efecto 289", $"hechizo {i}");
                ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Efecto, "efecto 289", $"hechizo {i}");
            }

            var (_, veces, ejemplos) = Leer(ActionsNonGerees.Tipo.Efecto, "efecto 289");
            Assert.Equal(16, veces);
            Assert.Equal("hechizo 0 · hechizo 1 · hechizo 2 · hechizo 3 · hechizo 4", ejemplos);
        }

        [Fact]
        public void La_cuenta_que_trae_el_que_llama_no_se_suma_dos_veces()
        {
            // Los paquetes se cuentan en UnknownPackets y llegan aquí con la 1.ª y la 100.ª.
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Paquete, "jjm 1:v", "", 0, vecesYaContadas: 1);
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Paquete, "jjm 1:v", "", 0, vecesYaContadas: 100);

            Assert.Equal(100, Leer(ActionsNonGerees.Tipo.Paquete, "jjm 1:v").Veces);
        }

        [Fact]
        public void Tras_un_reinicio_las_cuentas_siguen_sumando()
        {
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Objeto, "objeto 548 sin efecto", "uid 7");
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Objeto, "objeto 548 sin efecto", "uid 7");

            ActionsNonGerees.OlvidarMemoria();
            ActionsNonGerees.Initialize();
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Objeto, "objeto 548 sin efecto", "uid 9");

            var (filas, veces, ejemplos) = Leer(ActionsNonGerees.Tipo.Objeto, "objeto 548 sin efecto");
            Assert.Equal(1, filas);
            Assert.Equal(3, veces);
            Assert.Equal("uid 7 · uid 9", ejemplos);
        }

        [Fact]
        public void Importar_mete_lo_viejo_una_vez_y_no_pisa_lo_que_ya_hay()
        {
            var antes = DateTimeOffset.UtcNow.AddDays(-3);
            ActionsNonGerees.Importar(ActionsNonGerees.Tipo.Paquete, "kny (empty) (sin manejador)", "0 bytes: ",
                                      500, antes, antes, 0);
            ActionsNonGerees.Importar(ActionsNonGerees.Tipo.Paquete, "kny (empty) (sin manejador)", "0 bytes: ",
                                      7, antes, antes, 0);
            Assert.Equal(500, Leer(ActionsNonGerees.Tipo.Paquete, "kny (empty) (sin manejador)").Veces);

            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Paquete, "kny (empty) (sin manejador)", "0 bytes: ", 0, 600);
            Assert.Equal(600, Leer(ActionsNonGerees.Tipo.Paquete, "kny (empty) (sin manejador)").Veces);
        }

        [Fact]
        public void Una_clave_vacia_no_apunta_nada_ni_lanza()
        {
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Pnj, "");
            ActionsNonGerees.Anotar("", "algo");
            Assert.Equal(0, Leer(ActionsNonGerees.Tipo.Pnj, "").Filas);
            Assert.Equal(0, Leer("", "algo").Filas);
        }

        [Fact]
        public void El_uso_de_un_objeto_trae_su_uid_en_el_campo_3()
        {
            // Tal cual salió del cliente al hacer doble clic en una Poción de Regreso (28/10/2026).
            var iuu = Convert.FromHexString("18AE94EBDC03");
            Assert.Equal(1000000046, Astresang.Server.Network.UnknownPackets.UidDelObjeto(iuu));
            Assert.Equal(0, Astresang.Server.Network.UnknownPackets.UidDelObjeto(Array.Empty<byte>()));
        }

        [Theory]
        [InlineData("", "a", "a")]
        [InlineData("a", "", "a")]
        [InlineData("a", "a", "a")]
        [InlineData("a · b", "c", "a · b · c")]
        public void Los_ejemplos_no_se_repiten(string antes, string nuevo, string despues)
            => Assert.Equal(despues, ActionsNonGerees.ConEjemplo(antes, nuevo));
    }
}
