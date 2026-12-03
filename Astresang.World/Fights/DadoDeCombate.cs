using System;

namespace Astresang.World.Fights
{
    /// <summary>
    /// El azar de UN combate: su propia semilla y su propia serie de tiradas (étape D1a-16).
    /// </summary>
    /// <remarks>
    /// Antes había dos Random estáticos para todo el servidor, así que lo que le salía a un combate
    /// dependía de lo que hubieran tirado los demás a la vez, y no había manera de volver a jugarlo
    /// igual. Con la semilla apuntada en el diario, las mismas acciones dan los mismos golpes.
    ///
    /// <see cref="Random"/> con semilla usa siempre el mismo algoritmo, de una versión de .NET a
    /// otra: es la garantía de la propia biblioteca, y lo que deja rejugar un combate viejo.
    ///
    /// Con candado porque en un desafío llegan dos clientes por dos conexiones.
    /// </remarks>
    public sealed class DadoDeCombate
    {
        private readonly Random _azar;
        private readonly object _candado = new object();

        public DadoDeCombate(int semilla)
        {
            Semilla = semilla;
            _azar = new Random(semilla);
        }

        /// <summary>Un dado con una semilla nueva.</summary>
        public static DadoDeCombate Nuevo() => new DadoDeCombate(Random.Shared.Next());

        /// <summary>
        /// El de lo que no pertenece a ningún combate: una prueba que llama al motor sin sesión, por
        /// ejemplo. Lo que sale de aquí no se puede rejugar.
        /// </summary>
        public static DadoDeCombate Suelto { get; } = Nuevo();

        public int Semilla { get; }

        /// <summary>Un número de 0 (incluido) a 1 (sin incluir).</summary>
        public double Siguiente()
        {
            lock (_candado) return _azar.NextDouble();
        }

        /// <summary>Un entero de <paramref name="minimo"/> (incluido) a <paramref name="tope"/> (sin incluir).</summary>
        public int Entre(int minimo, int tope)
        {
            lock (_candado) return _azar.Next(minimo, tope);
        }

        /// <summary>
        /// Un Random nuevo sacado de este dado, para lo que pide un Random entero: el de una oleada.
        /// Es de quien lo pide: no comparte candado ni serie con el dado.
        /// </summary>
        public Random Derivado() => new Random(Entre(0, int.MaxValue));
    }
}
