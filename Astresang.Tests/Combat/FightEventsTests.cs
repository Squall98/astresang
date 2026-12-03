using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Astresang.Server.Handlers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// El bus de sucesos del combate (<see cref="FightEvents"/>).
    /// </summary>
    /// <remarks>
    /// Los sucesos son estáticos y las pruebas corren a la vez: cada prueba escucha sólo a SU
    /// combate (lo compara con el que recibe) y se da de baja al acabar, para no oír ni molestar
    /// a ninguna otra.
    /// </remarks>
    public class FightEventsTests
    {
        private static FightInstance Combate() => new FightInstance(990001, 1, 1);

        // ─── El reparto ─────────────────────────────────────────────────────

        [Fact]
        public void Sin_nadie_escuchando_el_reparto_sale_igual()
        {
            var r = FightEvents.Repartir(Combate(), 7, true, 1234, 56);

            Assert.Equal(1234, r.Experiencia);
            Assert.Equal(56, r.Kamas);
            Assert.Equal(1234, r.ExperienciaDelMotor);
            Assert.Equal(56, r.KamasDelMotor);
            Assert.Equal(7, r.Personaje);
            Assert.True(r.Gano);
        }

        [Fact]
        public void Quien_escucha_puede_cambiar_el_reparto()
        {
            var fight = Combate();
            Action<Reparto> mitad = r =>
            {
                if (r.Combate != fight) return;
                r.Experiencia /= 2;
                r.Kamas /= 2;
            };

            FightEvents.AlRepartir += mitad;
            try
            {
                var r = FightEvents.Repartir(fight, 7, true, 1000, 90);

                Assert.Equal(500, r.Experiencia);
                Assert.Equal(45, r.Kamas);
                Assert.Equal(1000, r.ExperienciaDelMotor);
            }
            finally
            {
                FightEvents.AlRepartir -= mitad;
            }
        }

        [Fact]
        public void El_reparto_nunca_baja_de_cero()
        {
            var fight = Combate();
            Action<Reparto> quitar = r =>
            {
                if (r.Combate != fight) return;
                r.Experiencia -= 5000;
                r.Kamas = -1;
            };

            FightEvents.AlRepartir += quitar;
            try
            {
                var r = FightEvents.Repartir(fight, 7, true, 100, 10);

                Assert.Equal(0, r.Experiencia);
                Assert.Equal(0, r.Kamas);
            }
            finally
            {
                FightEvents.AlRepartir -= quitar;
            }
        }

        // ─── Los sucesos ────────────────────────────────────────────────────

        [Fact]
        public void Un_oyente_que_falla_no_quita_el_aviso_a_los_demas()
        {
            var fight = Combate();
            int oidos = 0;
            Action<FightInstance> roto = f => { if (f == fight) throw new InvalidOperationException("roto"); };
            Action<FightInstance> bueno = f => { if (f == fight) oidos++; };

            FightEvents.Empieza += roto;
            FightEvents.Empieza += bueno;
            try
            {
                FightEvents.AvisarEmpieza(fight);
                Assert.Equal(1, oidos);
            }
            finally
            {
                FightEvents.Empieza -= roto;
                FightEvents.Empieza -= bueno;
            }
        }

        [Fact]
        public void Cada_suceso_llega_con_su_combate_y_su_combatiente()
        {
            var fight = Combate();
            var quien = new Fighter { Id = 42, CurrentHP = 100 };
            Fighter empieza = null, acaba = null;
            bool? azul = null;

            Action<FightInstance, Fighter> alEmpezar = (f, c) => { if (f == fight) empieza = c; };
            Action<FightInstance, Fighter> alAcabar = (f, c) => { if (f == fight) acaba = c; };
            Action<FightInstance, bool> alFinal = (f, a) => { if (f == fight) azul = a; };

            FightEvents.EmpiezaTurno += alEmpezar;
            FightEvents.AcabaTurno += alAcabar;
            FightEvents.Acaba += alFinal;
            try
            {
                FightEvents.AvisarEmpiezaTurno(fight, quien);
                FightEvents.AvisarAcabaTurno(fight, quien);
                FightEvents.AvisarAcaba(fight, false);

                Assert.Same(quien, empieza);
                Assert.Same(quien, acaba);
                Assert.False(azul);
            }
            finally
            {
                FightEvents.EmpiezaTurno -= alEmpezar;
                FightEvents.AcabaTurno -= alAcabar;
                FightEvents.Acaba -= alFinal;
            }
        }

        // ─── Que el motor avisa de verdad ───────────────────────────────────

        /// <summary>
        /// Cada aviso sale de UN sitio del motor. Si desaparece, quien escucha deja de oír sin que
        /// nada se queje; si sale dos veces, un diario apunta dos finales.
        /// </summary>
        [Theory]
        [InlineData("FightEvents.AvisarEmpieza(")]
        [InlineData("FightEvents.AvisarEmpiezaTurno(")]
        [InlineData("FightEvents.AvisarAcabaTurno(")]
        [InlineData("FightEvents.AvisarAcaba(")]
        [InlineData("FightEvents.Repartir(")]
        [InlineData("FightEvents.AvisarCamina(")]
        [InlineData("FightEvents.AvisarCaminaMonstruo(")]
        [InlineData("FightEvents.AvisarLanza(")]
        [InlineData("FightEvents.AvisarLanzaMonstruo(")]
        [InlineData("FightEvents.AvisarLanzaConducta(")]
        [InlineData("FightEvents.AvisarLanzaGlifo(")]
        [InlineData("FightEvents.AvisarAbandona(")]
        [InlineData("FightEvents.AvisarAbandonaDesdeFuera(")]
        [InlineData("FightEvents.AvisarGanaElStaff(")]
        [InlineData("FightEvents.AvisarAnula(")]
        [InlineData("FightEvents.AvisarAnulaSinNadie(")]
        public void El_motor_avisa_desde_un_solo_sitio(string llamada)
        {
            string[] partes =
            {
                "Astresang.Server/Handlers/FightHandler.cs",
                "Astresang.Server/Handlers/FightRewards.cs",
                "Astresang.Server/Handlers/FightWaves.cs",
                "Astresang.Server/Managers/MonsterAi.cs",
            };

            var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
            while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "Astresang.sln")))
            {
                carpeta = carpeta.Parent;
            }
            Assert.NotNull(carpeta);

            int veces = partes
                .Select(p => File.ReadAllText(Path.Combine(carpeta.FullName, p)))
                .Sum(t => Regex.Matches(t, Regex.Escape(llamada)).Count);

            Assert.Equal(1, veces);
        }
    }
}
