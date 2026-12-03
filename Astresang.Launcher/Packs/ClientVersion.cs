using System;
using System.IO;

namespace Astresang.Launcher.Packs
{
    /// <summary>
    /// The version the client folder says it is.
    /// </summary>
    /// <remarks>
    /// Read from <c>Dofus_Data\StreamingAssets\version</c>, a <c>key=value</c> file the client
    /// ships with (<c>Version=3.6.10.11</c>, then the build date and a config URL).
    ///
    /// It is deliberately the ONLY source. <see cref="LauncherService.Version"/> names the
    /// protocol the emulator speaks, and the client beside it may be a later patch of that same
    /// protocol: today it is 3.6.10.11 while the constant says 3.6.10.10. The texture packs are
    /// downloaded for the files actually installed, so there is no fallback to any constant or
    /// to another version: no readable version file means no download.
    /// </remarks>
    internal static class ClientVersion
    {
        /// <summary>Where the version file is, relative to the client folder.</summary>
        public static string RelativePath => VersionDuClient.CheminRelatif;

        /// <summary>The client's version, such as <c>3.6.10.11</c>, or null if it cannot be read.</summary>
        public static string? Read(string clientRoot) => VersionDuClient.Lire(clientRoot); // D1b-224 : un seul lecteur, partagé avec le serveur
    }
}
