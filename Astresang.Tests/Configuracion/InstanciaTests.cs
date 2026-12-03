using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Astresang.Launcher;
using Xunit;

namespace Astresang.Tests.Configuracion
{
    /// <summary>
    /// instancia.json: los puertos, el candado y las bases de una copia del emulador (étape D1a-02).
    /// Lo que más importa: sin fichero, todo como siempre; con un fichero roto, error y no
    /// los valores de siempre (que serían los de la instalación normal).
    /// </summary>
    public class InstanciaTests : IDisposable
    {
        private readonly System.Collections.Generic.List<string> _carpetas = new System.Collections.Generic.List<string>();

        public void Dispose()
        {
            foreach (string dir in _carpetas)
                try { Directory.Delete(dir, recursive: true); } catch { }
        }

        [Fact]
        public void SinFicheroSonLosDeSiempre()
        {
            string dir = CarpetaTemporal();
            Instancia i = Instancia.Cargar(dir);
            Assert.Equal(new[] { 8888, 15881, 5555, 5556, 6337, 7443 }, i.Puertos);
            Assert.Equal("", i.Nombre);
            Assert.Equal("bases", i.Bases);
            Assert.False(i.BasesPropias);
            Assert.Equal("", i.Origen);
            Assert.Equal("AstresangServidor", i.Candado("AstresangServidor"));
            Assert.Equal("lanzador.cfg", i.FicheroDelPerfil("lanzador.cfg"));
        }

        [Fact]
        public void ElDesfaseSeSumaATodos()
        {
            Instancia i = Instancia.Leer(@"{ ""nombre"": ""D1a-02"", ""desfase"": 100 }");
            Assert.Equal(new[] { 8988, 15981, 5655, 5656, 6437, 7543 }, i.Puertos);
            Assert.Equal("AstresangServidor-D1a-02", i.Candado("AstresangServidor"));
            Assert.Equal("AstresangLanzador-D1a-02", i.Candado("AstresangLanzador"));
            Assert.Equal("lanzador-D1a-02.cfg", i.FicheroDelPerfil("lanzador.cfg"));
            Assert.Equal("control-D1a-02.secreto", i.FicheroDelPerfil("control.secreto"));
        }

        [Fact]
        public void UnPuertoEscritoMandaSobreElDesfaseEscribaseDondeSeEscriba()
        {
            Instancia antes = Instancia.Leer(@"{ ""puertos"": { ""chat"": 7000 }, ""desfase"": 200 }");
            Instancia despues = Instancia.Leer(@"{ ""desfase"": 200, ""puertos"": { ""chat"": 7000 } }");
            foreach (Instancia i in new[] { antes, despues })
            {
                Assert.Equal(9088, i.PuertoHaapi);
                Assert.Equal(16081, i.PuertoZaap);
                Assert.Equal(5755, i.PuertoJuego);
                Assert.Equal(5756, i.PuertoNodo);
                Assert.Equal(7000, i.PuertoChat);
            }
        }

        [Fact]
        public void AdmiteComentariosYComasFinales()
        {
            Instancia i = Instancia.Leer("{\n // taller\n \"puertos\": { \"haapi\": 9000, },\n}");
            Assert.Equal(9000, i.PuertoHaapi);
            Assert.Equal(5555, i.PuertoJuego);
        }

        [Theory]
        [InlineData("no es json")]
        [InlineData("[1, 2]")]
        [InlineData(@"{ ""nombre"": ""con espacio"" }")]
        [InlineData(@"{ ""nombre"": ""Astrésang"" }")]
        [InlineData(@"{ ""nombre"": 12 }")]
        [InlineData(@"{ ""desfase"": -1 }")]
        [InlineData(@"{ ""desfase"": ""100"" }")]
        [InlineData(@"{ ""desfase"": 60000 }")]
        [InlineData(@"{ ""puertos"": { ""haapi"": 0 } }")]
        [InlineData(@"{ ""puertos"": { ""haapi"": 70000 } }")]
        [InlineData(@"{ ""puertos"": { ""web"": 8000 } }")]
        [InlineData(@"{ ""puertos"": { ""juego"": 8888 } }")]
        [InlineData(@"{ ""puertos"": 8888 }")]
        [InlineData(@"{ ""bases"": """" }")]
        [InlineData(@"{ ""bases"": 3 }")]
        [InlineData(@"{ ""puerto"": 9000 }")]
        public void UnFicheroQueNoSeEntiendeEsUnErrorNoLosDeSiempre(string json)
        {
            var ex = Assert.Throws<InvalidOperationException>(() => Instancia.Leer(json, "prueba.json"));
            Assert.StartsWith("prueba.json :", ex.Message);
        }

        [Fact]
        public void CargarLeeElFicheroDeLaRaizYDiceDeDonde()
        {
            string dir = CarpetaTemporal();
            string ruta = Path.Combine(dir, Instancia.Fichero);
            File.WriteAllText(ruta, @"{ ""nombre"": ""copia-b"", ""desfase"": 300, ""bases"": ""otras"" }");
            Instancia i = Instancia.Cargar(dir);
            Assert.Equal(ruta, i.Origen);
            Assert.Equal(9188, i.PuertoHaapi);
            Assert.True(i.BasesPropias);
            Assert.Equal(Path.Combine(dir, "otras"), i.CarpetaDeBases(dir));
            Assert.Contains("copia-b", i.Describir());
        }

        [Fact]
        public void CargarUnFicheroRotoLanza()
        {
            string dir = CarpetaTemporal();
            File.WriteAllText(Path.Combine(dir, Instancia.Fichero), "{ \"desfase\": ");
            Assert.Throws<InvalidOperationException>(() => Instancia.Cargar(dir));
        }

        [Fact]
        public void LasBasesPuedenSerRelativasOAbsolutas()
        {
            string raiz = CarpetaTemporal();
            string fuera = Path.Combine(CarpetaTemporal(), "bases-de-otro-sitio");
            Assert.Equal(Path.Combine(raiz, "bases"), Instancia.DeSiempre().CarpetaDeBases(raiz));
            Assert.Equal(Path.GetFullPath(Path.Combine(raiz, "..", "compartidas")),
                         Instancia.Leer(@"{ ""bases"": ""..\\compartidas"" }").CarpetaDeBases(raiz));
            Assert.Equal(fuera, Instancia.Leer(JsonSerializer.Serialize(new { bases = fuera })).CarpetaDeBases(raiz));
        }

        [Fact]
        public void ElClienteRecibeLosPuertosDeLaCopia()
        {
            string args = LauncherService.ClientArguments(1920, 1080, 7, "h", "fr", "", 15981, 5655);
            Assert.Contains("--port 15981 ", args);
            Assert.Contains("--connectionPort 5655", args);
            Assert.DoesNotContain("15881", args);
            Assert.DoesNotContain("5555", args);
        }

        [Fact]
        public void SinPuertosElClienteRecibeLosDeEstaCopia()
        {
            string args = LauncherService.ClientArguments(1920, 1080, 7, "h", "fr", "");
            Assert.Contains($"--port {Instancia.Actual.PuertoZaap} ", args);
            Assert.Contains($"--connectionPort {Instancia.Actual.PuertoJuego}", args);
        }

        [Fact]
        public void ElPuertoDeMandoEsElHaapiDeEstaCopia()
        {
            Assert.Equal(Instancia.Actual.PuertoHaapi, Contract.Puerto);
        }

        /// <summary>
        /// La configuración que el servidor le da al cliente es un literal interpolado: que siga
        /// siendo JSON válido y lleve los puertos de esta copia.
        /// </summary>
        [Fact]
        public void LaConfiguracionDelClienteEsJsonConLosPuertosDeLaCopia()
        {
            MethodInfo m = typeof(Astresang.Server.Network.HaapiServer)
                .GetMethod("Dofus3ConfigResponse", BindingFlags.NonPublic | BindingFlags.Static)!;
            string json = (string)m.Invoke(null, null)!;
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement r = doc.RootElement;
            Instancia i = Instancia.Actual;
            Assert.Equal($"JMBouftou:127.0.0.1:{i.PuertoJuego}", r.GetProperty("connectionHosts")[0].GetString());
            Assert.Equal(i.PuertoChat, r.GetProperty("chatServerPort").GetInt32());
            Assert.Equal($"http://127.0.0.1:{i.PuertoHaapi}/json/Ankama/v5/", r.GetProperty("haapiAnkamaUrl").GetString());
            Assert.Equal($"http://127.0.0.1:{i.PuertoHaapi}", r.GetProperty("local").GetProperty("cdn_override").GetString());
            Assert.Equal(i.PuertoJuego, r.GetProperty("login").GetProperty("ports")[0].GetInt32());
        }

        private string CarpetaTemporal()
        {
            string dir = Path.Combine(Path.GetTempPath(), "astresang-instancia-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            _carpetas.Add(dir);
            return dir;
        }
    }
}
