using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Commun
{
    /// <summary>À qui un objet est lié.</summary>
    public enum Liaison
    {
        /// <summary>Échangeable.</summary>
        Libre,
        /// <summary>Lié au compte : passe d'un personnage à l'autre du même compte, jamais à un autre compte [S6.3].</summary>
        Compte,
        /// <summary>Lié au personnage : ne quitte jamais son personnage.</summary>
        Personnage,
    }

    /// <summary>
    /// Dit si un objet est lié (étape D1b-02), d'après trois sources :
    /// <list type="bullet">
    /// <item>le modèle de l'objet : pas échangeable si le bit de valeur 4 de ses <c>m_flags</c> est
    /// absent (le bit « échangeable » de la table ItemsDataRoot du client) → lié au compte ;</item>
    /// <item>les effets de l'objet lui-même : 981 « Lié au personnage », 982 « Lié au compte »,
    /// 983 « Échangeable : date » (lié au compte jusqu'à cette date, si c'est une vraie date) ;</item>
    /// <item>le réglage <c>garde.objets_lies_compte</c> : les objets d'Astresang liés au compte
    /// (les Osatons [S6.3], quand ils existeront).</item>
    /// </list>
    /// </summary>
    public static class ObjetsLies
    {
        public const int EffetLiePersonnage = 981;
        public const int EffetLieCompte = 982;
        public const int EffetEchangeableLe = 983;

        /// <summary>Le bit « échangeable » des m_flags d'un modèle d'objet.</summary>
        public const int BitEchangeable = 4;

        /// <summary>En dessous (septembre 2001), la valeur d'un effet 983 n'est pas une date.</summary>
        public const long DateEchangeableMin = 1_000_000_000;

        private static readonly ConcurrentDictionary<int, int?> DrapeauxModeles = new();

        /// <summary>Pour les tests : remplace la lecture du modèle (gid → m_flags, null = modèle absent).</summary>
        internal static Func<int, int?>? LireDrapeaux { get; set; }

        /// <summary>
        /// La liaison d'un objet. <paramref name="effets"/> : le texte des effets tel qu'en base
        /// (<c>[[981,0,0,0],…]</c>). <paramref name="maintenant"/> sert à l'effet 983.
        /// </summary>
        public static Liaison De(int gid, string? effets, DateTime maintenant)
        {
            Liaison liaison = Liaison.Libre;

            foreach (var (id, valeur) in Effets(effets))
            {
                if (id == EffetLiePersonnage) return Liaison.Personnage;
                if (id == EffetLieCompte) liaison = Liaison.Compte;
                // 983 : une date en secondes depuis 1970, lié au compte jusque-là. Les objets donnés
                // par le serveur portent la valeur copiée du modèle (0, 90, 124, 180 : 488 objets en
                // base le 04/11/2026, tous de modèle échangeable) : ce n'est pas une date, ignorée.
                if (id == EffetEchangeableLe && valeur >= DateEchangeableMin
                    && DateTimeOffset.FromUnixTimeSeconds(Math.Min(valeur, 253402300799)).UtcDateTime > maintenant)
                    liaison = Liaison.Compte;
            }
            if (liaison != Liaison.Libre) return liaison;

            if (ListeDuReglage(gid)) return Liaison.Compte;

            int? drapeaux = Drapeaux(gid);
            if (drapeaux.HasValue && (drapeaux.Value & BitEchangeable) == 0) return Liaison.Compte;
            return Liaison.Libre;
        }

        /// <summary>Les m_flags du modèle, ou null s'il n'existe pas. Une base en panne lève une exception.</summary>
        internal static int? Drapeaux(int gid)
        {
            if (LireDrapeaux != null) return LireDrapeaux(gid);
            if (DrapeauxModeles.TryGetValue(gid, out int? connu)) return connu;

            using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Data FROM ItemTemplates WHERE Id = $gid;";
            command.Parameters.AddWithValue("$gid", gid);
            int? lu = null;
            if (command.ExecuteScalar() is string data && data.Length > 0)
            {
                using var doc = JsonDocument.Parse(data);
                lu = doc.RootElement.TryGetProperty("m_flags", out var f) && f.TryGetInt32(out int n) ? n : 0;
            }
            DrapeauxModeles[gid] = lu;
            return lu;
        }

        private static bool ListeDuReglage(int gid)
        {
            string liste;
            try { liste = ReglagesServeur.Valeur(ReglagesCommun.ObjetsLiesCompte); }
            catch { return false; }
            if (string.IsNullOrWhiteSpace(liste)) return false;
            string g = gid.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return liste.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(g);
        }

        /// <summary>Les (effet, première valeur) d'un texte d'effets ; rien s'il est illisible.</summary>
        internal static (int Id, long Valeur)[] Effets(string? effets)
        {
            if (string.IsNullOrWhiteSpace(effets)) return Array.Empty<(int, long)>();
            try
            {
                using var doc = JsonDocument.Parse(effets);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<(int, long)>();
                return doc.RootElement.EnumerateArray()
                    .Where(e => e.ValueKind == JsonValueKind.Array && e.GetArrayLength() > 0 && e[0].TryGetInt32(out _))
                    .Select(e => (e[0].GetInt32(), e.GetArrayLength() > 1 && e[1].TryGetInt64(out long v) ? v : 0L))
                    .ToArray();
            }
            catch (JsonException)
            {
                return Array.Empty<(int, long)>();
            }
        }

        /// <summary>Pour les tests.</summary>
        internal static void OublierModeles() => DrapeauxModeles.Clear();
    }
}
