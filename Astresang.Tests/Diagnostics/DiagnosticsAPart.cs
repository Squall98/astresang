using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace Astresang.Tests.Diagnostics
{
    /// <summary>
    /// Les tests n'écrivent pas dans les vrais journaux (étape D1b-123, INV-202 et INV-228) : dès le
    /// chargement de l'assemblage, les journaux et paquetes.db du processus vont dans un dossier
    /// temporaire. Lancés depuis la copie principale, ils remplissaient logs\activity.jsonl de triches refusées.
    /// </summary>
    internal static class DiagnosticsAPart
    {
        internal static string Dossier { get; private set; } = "";

        [ModuleInitializer]
        internal static void Ecarter()
        {
            Sqlite.SqlitePourTests.Installer();
            Dossier = Path.Combine(Path.GetTempPath(), $"astresang-journaux-tests-{Environment.ProcessId}");
            Directory.CreateDirectory(Dossier);
            Astresang.Launcher.Paths.DiagnosticsApart = Dossier;
        }
    }
}
