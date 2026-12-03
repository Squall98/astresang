using System;
using System.Collections.Generic;
using System.Text.Json;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.RechercheDonjon
{
    /// <summary>
    /// Le nom d'un donjon dans la langue du joueur (étape D1b-98).
    /// </summary>
    /// <remarks>
    /// <c>dungeons.json</c> (donc <c>DungeonManager.Dungeon.Name</c>) ne garde que l'espagnol : l'appel du groupe
    /// écrivait « Cripta de Chadalid » dans un chat français au lieu de « Crypte de Kardorim ». Le client a le
    /// nom dans chaque langue (<c>Content/I18n/&lt;langue&gt;.bin</c>) ; <c>datos/noms_donjons.json</c> donne,
    /// pour chaque donjon, la clé de ce texte (fabriqué par script : nom espagnol cherché dans <c>es.bin</c>,
    /// contrôlé par le nom français de la base de référence, 187/187). Repli : le nom de <c>dungeons.json</c>.
    /// </remarks>
    public static class NomsDonjons
    {
        public const string Fichier = "noms_donjons.json";

        private static readonly object Verrou = new();
        private static Dictionary<int, long>? _cles;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Pour les tests : remplace la table du client (clé, langue → texte).</summary>
        internal static Func<long, string?, string>? TexteForce { get; set; }

        /// <summary>Le nom du donjon dans cette langue (code « fr », « es »… ; null = français).</summary>
        public static string Nom(DungeonManager.Dungeon d, string? langue)
        {
            string repli = string.IsNullOrWhiteSpace(d.Name) ? $"donjon {d.Id}" : d.Name;
            var cles = Lire();
            if (cles == null || !cles.TryGetValue(d.Id, out long cle) || cle <= 0) return repli;
            string texte;
            try { texte = (TexteForce ?? TextesClient.Nom)(cle, string.IsNullOrWhiteSpace(langue) ? "fr" : langue); }
            catch (Exception) { return repli; }
            return string.IsNullOrWhiteSpace(texte) ? repli : texte.Trim();
        }

        /// <summary>La clé de texte du client de ce donjon ; 0 si le fichier ne la donne pas.</summary>
        public static long Cle(int donjon) => Lire() is { } c && c.TryGetValue(donjon, out long k) ? k : 0;

        private static Dictionary<int, long>? Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                if (!System.IO.File.Exists(chemin)) return null;
                var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_cles != null && _chemin == chemin && _date == date) return _cles;
                    var cles = new Dictionary<int, long>();
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    if (doc.RootElement.TryGetProperty("cles", out var c) && c.ValueKind == JsonValueKind.Object)
                        foreach (var p in c.EnumerateObject())
                            if (int.TryParse(p.Name, out int id) && p.Value.TryGetInt64(out long k)) cles[id] = k;
                    (_cles, _chemin, _date) = (cles, chemin, date);
                    return cles;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
