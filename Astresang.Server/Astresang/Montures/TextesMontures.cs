using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Astresang.Launcher;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>
    /// Les phrases des montures (étape D1b-291), lues dans <c>datos\textes_montures.json</c> (« fr », « es », « en »),
    /// relu quand il change. Ce qui manque prend le français du fichier, puis la clé elle-même.
    /// </summary>
    public static class TextesMontures
    {
        public const string Fichier = "textes_montures.json";

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier.</summary>
        internal static string? CheminForce { get; set; }

        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            string modele = DuFichier(l, cle) ?? DuFichier("fr", cle) ?? cle;
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        /// <summary>Les clés du fichier en français (le test vérifie que les trois langues les ont toutes).</summary>
        internal static IReadOnlyDictionary<string, Dictionary<string, string>> Tout()
        {
            lock (Verrou) { Charger(); return _lus ?? new(); }
        }

        private static string? DuFichier(string langue, string cle)
        {
            lock (Verrou)
            {
                Charger();
                return _lus != null && _lus.TryGetValue(langue, out var t) && t.TryGetValue(cle, out var s) ? s : null;
            }
        }

        private static void Charger()
        {
            string chemin = CheminForce ?? Paths.Resolve(Fichier);
            if (!File.Exists(chemin)) { _lus = null; return; }
            var date = File.GetLastWriteTimeUtc(chemin);
            if (_lus != null && _chemin == chemin && _date == date) return;
            try
            {
                _lus = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(chemin));
                _chemin = chemin;
                _date = date;
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Montures] {Fichier} illisible : {e.Message}");
                _lus = null;
            }
        }
    }
}
