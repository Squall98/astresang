using System.Runtime.CompilerServices;
using Astresang.Server.Journaux;
using Astresang.Tests.Sqlite;
using Microsoft.Data.Sqlite;

namespace Astresang.Tests.Journaux
{
    /// <summary>
    /// Las pruebas de combate pasan por efectos que el motor no sabe aplicar, y cada uno se apunta
    /// en la lista de acciones sin manejar. Sin esto acabarían en la paquetes.db de verdad, que es
    /// la que lee el staff: se manda todo a una base de pruebas desde que carga el ensamblado.
    /// </summary>
    internal static class BaseDePruebas
    {
        // Mantiene viva la base compartida entre las conexiones cortas del diario.
        private static SqliteConnection _ancla = null!;

        [ModuleInitializer]
        internal static void Apartar()
        {
            _ancla = SqlitePourTests.OuvrirBasePartagee("acciones-pruebas");
            ActionsNonGerees.Conexion = _ancla.ConnectionString;
        }
    }
}
