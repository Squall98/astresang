using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Almanax
{
    /// <summary>Ce que le bonus du jour a besoin de savoir du monde : la sous-zone d'une carte, la zone d'une sous-zone, la race d'un monstre.</summary>
    internal interface IMondeAlmanax
    {
        int SousZone(long carte);
        int Zone(int sousZone);
        int Race(int monstre);
    }

    /// <summary>
    /// Le bonus du jour de l'Almanax dans le registre des taux (étape D1b-36) : la source « almanax »,
    /// couche des bonus personnels, comme le bonus du jour prévu par le registre [MA.14].
    /// </summary>
    /// <remarks>
    /// Seuls les bonus qui touchent un gain du registre comptent : XP, butin, XP des métiers (types
    /// réglables, <c>almanax.types_*</c> ; officiel lu sur les textes du client : 1 XP, 16 butin,
    /// 2 XP des métiers). Les conditions du client sont lues ainsi (mesuré sur les descriptions) :
    /// 1 zone, 2 sous-zone, 3 monstre, 4 race de monstre, 5 métier. Une seule suffit (le jour 4 :
    /// « les pirates », quatre races et cinq monstres). Une condition d'un autre type ne se juge pas
    /// ici : le bonus ne compte pas, plutôt que compter partout.
    /// </remarks>
    internal static class BonusDuJour
    {
        internal const string Source = "almanax";

        /// <summary>Le bonus de ce jour pour ce gain, en pour cent (0 : rien).</summary>
        internal static decimal Pourcent(JourAlmanax? jour, GainTaux gain, ContexteTaux c, IMondeAlmanax monde,
                                         Func<GainTaux, ISet<int>> typesDe)
        {
            if (jour == null) return 0m;
            var types = typesDe(gain);
            if (types.Count == 0) return 0m;

            decimal total = 0m;
            foreach (var bonus in jour.Bonus)
            {
                if (!types.Contains(bonus.Type)) continue;
                if (!Rempli(bonus, c, monde)) continue;
                total += bonus.Montant;
            }
            return total;
        }

        /// <summary>
        /// « Challenges augmentés » (type 17 du client, étape D1b-135b) : la part en plus du bonus des
        /// défis réussis, en pour cent du gain. Ex. : défis +30 % d'XP, jour à +125 % : +37,5 % de plus.
        /// Rien sans défi réussi ; l'XP et le butin seulement, comme les défis eux-mêmes [S10.54].
        /// </summary>
        /// <remarks>
        /// Le bonus des défis que voit le registre (<see cref="ContexteTaux.DefisXp"/>) comprend aussi celui
        /// de la difficulté du songe : il est augmenté avec, faute de pouvoir les séparer ici.
        /// </remarks>
        internal static decimal DefisAugmentes(JourAlmanax? jour, GainTaux gain, ContexteTaux c, IMondeAlmanax monde,
                                               ISet<int> typesDefis)
        {
            decimal defis = gain switch
            {
                GainTaux.Xp => c.DefisXp,
                GainTaux.Butin => c.DefisButin,
                _ => 0m,
            };
            if (defis <= 0m) return 0m;
            decimal pourcent = Pourcent(jour, gain, c, monde, _ => typesDefis);
            return pourcent <= 0m ? 0m : defis * pourcent / 100m;
        }

        /// <summary>Si les conditions du bonus valent pour ce gain : aucune, ou au moins une qui va.</summary>
        internal static bool Rempli(BonusAlmanax bonus, ContexteTaux c, IMondeAlmanax monde)
        {
            if (bonus.Criteres.Length == 0) return true;

            int sousZone = -1, zone = -1, race = -1;
            foreach (var critere in bonus.Criteres)
            {
                switch (critere.Type)
                {
                    case 1:
                        if (c.Carte == 0) break;
                        if (sousZone < 0) sousZone = monde.SousZone(c.Carte);
                        if (zone < 0) zone = sousZone > 0 ? monde.Zone(sousZone) : 0;
                        if (zone > 0 && zone == critere.Valeur) return true;
                        break;
                    case 2:
                        if (c.Carte == 0) break;
                        if (sousZone < 0) sousZone = monde.SousZone(c.Carte);
                        if (sousZone > 0 && sousZone == critere.Valeur) return true;
                        break;
                    case 3:
                        if (c.Monstre > 0 && c.Monstre == critere.Valeur) return true;
                        break;
                    case 4:
                        if (c.Monstre == 0) break;
                        if (race < 0) race = monde.Race(c.Monstre);
                        if (race > 0 && race == critere.Valeur) return true;
                        break;
                    case 5:
                        if (c.Metier > 0 && c.Metier == critere.Valeur) return true;
                        break;
                }
            }
            return false;
        }

        /// <summary>Lit une liste de types réglée (« 1 » ou « 1, 16 ») ; ce qui ne se lit pas est ignoré.</summary>
        internal static HashSet<int> LireTypes(string? texte)
        {
            var sortie = new HashSet<int>();
            foreach (string morceau in (texte ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                if (int.TryParse(morceau, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) sortie.Add(n);
            return sortie;
        }
    }

    /// <summary>Le monde lu dans world.db, une fois par valeur (cache).</summary>
    internal sealed class MondeAlmanaxBase : IMondeAlmanax
    {
        private static readonly Regex RaceRe = new("\"race\"\\s*:\\s*(-?\\d+)", RegexOptions.Compiled);
        private static readonly Regex ZoneRe = new("\"areaId\"\\s*:\\s*(-?\\d+)", RegexOptions.Compiled);

        private readonly ConcurrentDictionary<long, int> _sousZones = new();
        private readonly ConcurrentDictionary<int, int> _zones = new();
        private readonly ConcurrentDictionary<int, int> _races = new();

        public int SousZone(long carte) => _sousZones.GetOrAdd(carte, DatabaseManager.SubAreaOfMap);

        public int Zone(int sousZone) => _zones.GetOrAdd(sousZone, s => Lire("SELECT Data FROM SubAreaTemplates WHERE Id = $i;", s, ZoneRe));

        public int Race(int monstre) => _races.GetOrAdd(monstre, m => Lire("SELECT Data FROM MonsterTemplates WHERE Id = $i;", m, RaceRe));

        private static int Lire(string requete, int id, Regex champ)
        {
            try
            {
                using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = requete;
                q.Parameters.AddWithValue("$i", id);
                if (q.ExecuteScalar() is not string data) return 0;
                var m = champ.Match(data);
                return m.Success && int.TryParse(m.Groups[1].Value, out int n) ? n : 0;
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Almanax] Lecture du monde impossible ({id}) : {ex.Message}");
                return 0;
            }
        }
    }
}
