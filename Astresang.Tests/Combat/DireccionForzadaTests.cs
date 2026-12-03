using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// D1b-233r: the zone's <c>forcedDirection</c>. Chispa (16860), the spell of the Feu de Bengale
    /// (6248) in the Founoroshi's room, lays its glyph Chispa (16863) with a 1091 whose zone is
    /// {shape 76 (L), param1 1, forcedDirection 1}. It is cast on the fire's own cell: without a
    /// direction the L1 was that cell alone, where nobody can stand, and no fire could be put out.
    /// The client keeps the field as a bool; the direction is the client's own, 1 (Zone.cs).
    /// </summary>
    public class DireccionForzadaTests
    {
        private const int Chispa = 16860;
        private const int GlifoDeAura = 1091;

        /// <summary>Interior cells of the map, a fire standing on each, and a caster elsewhere.</summary>
        private static readonly int[] Fuegos = { 145, 230, 258, 316, 400 };

        private static int Vecina(int celda, int direccion)
        {
            var (x, y) = MapGeometry.CellToPoint(celda);
            var (dx, dy) = Zone.Direcciones[direccion];
            return MapGeometry.PointToCell(x + dx, y + dy);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public void La_fila_del_glifo_de_Chispa_lleva_la_direccion_forzada(int grado)
        {
            var filas = SpellEffects.De(Chispa, grado);
            var glifo = filas.Single(e => e.EffectId == GlifoDeAura);

            Assert.Equal(Zone.Linea, glifo.Forma);
            Assert.Equal(1, glifo.Tamano);
            Assert.Equal(16863, glifo.DiceNum);
            Assert.Equal(Zone.DireccionForzadaDelCliente, glifo.DireccionForzada);

            // The other rows of the spell turn with the cast as before.
            Assert.All(filas.Where(e => e.EffectId != GlifoDeAura), e => Assert.Equal(-1, e.DireccionForzada));
        }

        [Fact]
        public void El_glifo_cae_al_lado_del_fuego_siempre_en_la_misma_direccion()
        {
            var glifo = SpellEffects.De(Chispa, 1).Single(e => e.EffectId == GlifoDeAura);

            foreach (int fuego in Fuegos)
            {
                int alLado = Vecina(fuego, Zone.DireccionForzadaDelCliente);
                Assert.True(alLado >= 0);
                // A walking step away: a player standing there is on the glyph.
                Assert.Contains(alLado, MapGeometry.GetNeighbors(fuego));

                // Cast on its own cell, as Chispa is (range 0)...
                var huella = EffectEngine.CasillasDelEfecto(glifo, fuego, fuego);
                Assert.Equal(new[] { fuego, alLado }, huella.OrderBy(c => c == fuego ? 0 : 1));

                // ...and wherever the caster stands, the same way.
                foreach (int desde in Fuegos.Where(c => c != fuego))
                    Assert.Equal(new[] { fuego, alLado },
                                 EffectEngine.CasillasDelEfecto(glifo, desde, fuego).OrderBy(c => c == fuego ? 0 : 1));
            }
        }

        [Fact]
        public void Una_zona_sin_direccion_forzada_no_cambia()
        {
            // The glyph's own L1 rows (16863) carry no forced direction.
            var propias = SpellEffects.De(16863, 1).Where(e => e.Forma == Zone.Linea).ToList();
            Assert.NotEmpty(propias);
            Assert.All(propias, e => Assert.Equal(-1, e.DireccionForzada));

            foreach (int centro in Fuegos)
            {
                // On the caster's own cell an L1 is that cell alone, as before.
                Assert.Equal(new[] { centro }, EffectEngine.CasillasDelEfecto(propias[0], centro, centro));

                // Cast from elsewhere it runs on along the cast, from the caster towards the centre.
                foreach (int desde in Fuegos.Where(c => c != centro))
                {
                    var d = Zone.DireccionEntre(desde, centro)!.Value;
                    var (x, y) = MapGeometry.CellToPoint(centro);
                    int siguiente = MapGeometry.PointToCell(x + d.Dx, y + d.Dy);
                    var esperadas = siguiente >= 0 ? new[] { centro, siguiente } : new[] { centro };
                    Assert.Equal(esperadas, EffectEngine.CasillasDelEfecto(propias[0], desde, centro));
                }
            }

            // And every turning shape draws the same cells with -1 as without the argument.
            int[] formas = { Zone.Linea, Zone.DiagonalLine, Zone.Barra, Zone.LineaPerpendicular, Zone.MedioCirculo,
                             Zone.Cone, Zone.Fork, Zone.Boomerang, Zone.Rectangle, Zone.Segmento };
            foreach (int forma in formas)
                foreach (int centro in Fuegos)
                    foreach (int desde in Fuegos)
                        Assert.Equal(Zone.Casillas(forma, 2, desde, centro, 1),
                                     Zone.Casillas(forma, 2, desde, centro, 1, true, -1));
        }
    }
}
