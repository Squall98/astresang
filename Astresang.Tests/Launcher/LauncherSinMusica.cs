using System;
using System.Runtime.CompilerServices;
using Astresang.Launcher.UI;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Los tests abren ventanas de verdad del lanzador, y la ventana arranca su música al abrirse:
    /// sonaba por los altavoces de quien lanzaba «dotnet test» (25/10/2026). Esto la calla para todo
    /// el proceso de pruebas antes de que se cree ninguna ventana; el lanzador real no cambia.
    /// </summary>
    internal static class LauncherSinMusica
    {
        [ModuleInitializer]
        internal static void Callar() => Environment.SetEnvironmentVariable(MusicPlayer.MuteVariable, "1");
    }
}
