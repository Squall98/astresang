using System;
using System.IO;
using System.Runtime.CompilerServices;
using Astresang.Launcher;
using Microsoft.Data.Sqlite;

namespace Astresang.Tests.Socle
{
    /// <summary>
    /// Les monstres sont chargés une fois, avant toute collection, comme le serveur les charge avant
    /// d'ouvrir ses ports (étape D1b-123). Les tests qui les chargeaient en parallèle voyaient un
    /// dictionnaire à moitié rempli (2 monstres sur 5 134 au premier instant), d'où la table de butin
    /// des Songes vide sous forte charge.
    /// </summary>
    internal static class MonstresAvantLesTests
    {
        [ModuleInitializer]
        internal static void Charger()
        {
            Diagnostics.DiagnosticsAPart.Ecarter();   // rien ne s'écrit avant que les journaux soient à part
            if (!File.Exists(Paths.WorldDb)) return;  // une copie sans base : les tests sans base tournent quand même
            try { Astresang.Server.Managers.MobSpawnManager.EnsureMonsterData(); }
            catch (SqliteException ex) { Console.WriteLine($"[Tests] Monstres pas chargés d'avance : {ex.Message}"); }
        }
    }
}
