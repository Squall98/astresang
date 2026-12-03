using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.VentePnj
{
    /// <summary>
    /// Le prix auquel un PNJ marchand rachète un objet (étape D1b-29).
    ///
    /// <para><b>La règle officielle</b>, lue dans le client 3.6.10.11
    /// (<c>Core.UILogic.TradeCenter.NpcStore.TradeStockItemData..ctor</c>, 0x1825b98b0) : le prix
    /// affiché dans l'onglet « Vendre » est <c>max(1, prix / 10)</c>, la division étant entière ;
    /// <c>prix</c> est le « price » du modèle de l'objet. Donc 10 % du prix, arrondi en dessous,
    /// 1 kama au moins ; un objet sans prix (0) ne rapporte rien et ne se vend pas.</para>
    ///
    /// <para><b>Le plafond</b> : si un PNJ vend cet objet contre des kamas, le rachat ne dépasse
    /// jamais son prix d'achat (<see cref="NpcShops.PriceOf(int)"/>, qui suit le réglage
    /// <c>pnj.prix</c>). Avec « tournoi » (presque tout à 1 kama), acheter puis revendre au prix
    /// officiel créerait des kamas à l'infini ; le plafond l'empêche quel que soit le réglage.</para>
    /// </summary>
    public static class PrixRachat
    {
        /// <summary>
        /// Le prix unitaire de rachat, ou 0 si l'objet ne se vend pas.
        /// <paramref name="prixAchat"/> : ce que coûte l'objet chez un PNJ en kamas, null s'il n'est
        /// vendu par aucun.
        /// </summary>
        public static long Unitaire(long prixModele, long? prixAchat)
        {
            if (prixModele <= 0) return 0;
            long prix = Math.Max(1, prixModele / 10);
            if (prixAchat is long achat) prix = Math.Min(prix, Math.Max(0, achat));
            return prix;
        }

        /// <summary>Le prix unitaire de rachat de ce modèle, avec le plafond du prix d'achat.</summary>
        public static long De(int gid) => Unitaire(PrixDuModele(gid), Plafond(gid));

        /// <summary>
        /// Ce que l'objet coûte au moins en kamas chez un PNJ, null si aucun ne le vend pour des kamas.
        /// Étape D1b-119 (INV-325) : aussi par une boutique à jetons dont la monnaie s'achète elle-même en
        /// kamas chez un PNJ (jetons × prix du jeton) ; sinon acheter le jeton, puis l'objet, puis le
        /// revendre ferait une boucle à kamas. La boutique des rêves (<c>DreamHandler</c>) ne vend que des
        /// bonus de songe, jamais un objet : rien à plafonner.
        /// </summary>
        internal static long? Plafond(int gid)
        {
            long? enKamas = NpcShops.SoldForKamas(gid) ? NpcShops.PriceOf(gid) : null;
            long? parJetons = CoutParJetons(gid);
            if (enKamas is long k && parJetons is long j) return Math.Min(k, j);
            return enKamas ?? parJetons;
        }

        /// <summary>Le coût en kamas le plus bas par une boutique à jetons (les tests le remplacent).</summary>
        internal static Func<int, long?> CoutParJetons { get; set; } = LireCoutParJetons;

        private static long? LireCoutParJetons(int gid)
        {
            long? min = null;
            foreach (int pnj in VendeursAJetons.Value)
            {
                var boutique = TokenShops.Of(pnj);
                if (boutique == null || !NpcShops.SoldForKamas(boutique.TokenGid)) continue;
                if (!NpcShops.CatalogueOf(pnj).Contains(gid)) continue;
                long cout = CoutEnKamas(TokenShops.PriceOf(boutique, gid), NpcShops.PriceOf(boutique.TokenGid));
                min = min is long m ? Math.Min(m, cout) : cout;
            }
            return min;
        }

        /// <summary>jetons × prix d'un jeton, sans déborder (au pire long.MaxValue : pas de plafond utile).</summary>
        internal static long CoutEnKamas(long jetons, long prixDuJeton)
        {
            jetons = Math.Max(0, jetons);
            prixDuJeton = Math.Max(0, prixDuJeton);
            if (jetons != 0 && prixDuJeton > long.MaxValue / jetons) return long.MaxValue;
            return jetons * prixDuJeton;
        }

        /// <summary>Les vendeurs du fichier des boutiques à jetons (lus une fois).</summary>
        private static Lazy<int[]> VendeursAJetons = new(LireVendeursAJetons);

        private static int[] LireVendeursAJetons()
        {
            try
            {
                string chemin = Astresang.Launcher.Paths.TokenShopsJson;
                if (!System.IO.File.Exists(chemin)) return Array.Empty<int>();
                using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                if (!doc.RootElement.TryGetProperty("tiendas", out var tiendas)) return Array.Empty<int>();
                var liste = new System.Collections.Generic.List<int>();
                foreach (var t in tiendas.EnumerateObject())
                    if (int.TryParse(t.Name, out int pnj)) liste.Add(pnj);
                return liste.ToArray();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VentePnj] Boutiques à jetons illisibles : {ex.Message}");
                return Array.Empty<int>();
            }
        }

        // ─── Le prix du modèle ─────────────────────────────────────────────────────────────────

        private static readonly ConcurrentDictionary<int, long> _modeles = new();

        /// <summary>Qui lit le « price » d'un modèle (les tests le remplacent).</summary>
        internal static Func<int, long> LireModele { get; set; } = LireEnBase;

        /// <summary>Le « price » du modèle de l'objet (0 s'il n'en a pas).</summary>
        public static long PrixDuModele(int gid) => _modeles.GetOrAdd(gid, g => LireModele(g));

        /// <summary>Pour les tests.</summary>
        internal static void Oublier()
        {
            _modeles.Clear(); LireModele = LireEnBase;
            CoutParJetons = LireCoutParJetons; VendeursAJetons = new(LireVendeursAJetons);
        }

        private static long LireEnBase(int gid)
        {
            try
            {
                using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = "SELECT Data FROM ItemTemplates WHERE Id = $g;";
                t.Parameters.AddWithValue("$g", gid);
                return t.ExecuteScalar() is string data ? PrixDansLeJson(data) : 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VentePnj] Prix du modèle {gid} illisible : {ex.Message}");
                return 0;
            }
        }

        /// <summary>Le « price » d'un modèle tel qu'il est rangé en base (JSON), 0 sinon.</summary>
        internal static long PrixDansLeJson(string data)
        {
            try
            {
                using var doc = JsonDocument.Parse(data);
                if (!doc.RootElement.TryGetProperty("price", out var p) || p.ValueKind != JsonValueKind.Number) return 0;
                if (p.TryGetInt64(out long entier)) return entier;
                return (long)Math.Floor(p.GetDouble());
            }
            catch { return 0; }
        }
    }
}
