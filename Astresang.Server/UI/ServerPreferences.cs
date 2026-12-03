using Astresang.Launcher;
using Astresang.Launcher.UI;
using System;
using System.IO;

namespace Astresang.Server.UI
{
    /// <summary>
    /// Lo que la ventana del servidor recuerda entre un arranque y el siguiente.
    ///
    /// Aparte de las del lanzador a propósito: pueden estar en máquinas distintas y de personas
    /// distintas, y el idioma en el que quiere ver su consola quien lleva el servidor no tiene por
    /// qué ser el mismo en el que juega nadie.
    /// </summary>
    internal static class ServerPreferences
    {
        private static string Fichero => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Astresang",
            Instancia.Actual.FicheroDelPerfil("servidor.cfg"));

        public static Language Language
        {
            get
            {
                try
                {
                    return LauncherTexts.FromCode(File.Exists(Fichero) ? File.ReadAllText(Fichero) : null);
                }
                catch { return Language.Fr; }
            }
            set
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Fichero)!);
                    File.WriteAllText(Fichero, LauncherTexts.Code(value));
                }
                catch { }
            }
        }
    }
}
