using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Les effets d'usage ajoutés par l'étape D1b-49 (les restes de D1b-11) :
    ///   826  Téléporte : potions de cité (Bonta, Brâkmar), Multigely, boussoles… La valeur est un
    ///        identifiant de la table MapReferences du client (carte, case), lue dans datos\objets_usage.json.
    ///   193  Donne un objet (DiceNum) : potion de Touflage (donne le bonus 9910), déguisements, œufs…
    ///   209  Donne DiceSide fois l'objet Value : sacs de blé, bourses, coffres de donjon…
    ///   222  « Qu'y a-t-il dedans ? » : boîtes ; la valeur est un groupe de la table RandomDropGroups
    ///        (probabilité -1 partout : tout est donné ; sinon un seul objet, tiré selon les poids).
    /// </summary>
    internal sealed class EffetsSuite : IDeclareEffetsUsage
    {
        public const int Teleporte = 826;
        public const int DonneObjet = 193;
        public const int DonneQuantite = 209;
        public const int Boite = 222;

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(Teleporte, "téléporte (potion de cité…)",
                (e, etat, t) => DonneesUsage.Reference((int)e.Value) is null
                    ? Prevision.Rien(MessageJeu.PasLesConditions) : new Prevision(1),
                AppliquerTeleporte);

            yield return new EffetUsage(DonneObjet, "donne un objet",
                (e, etat, t) => PrevoirDon(etat, (int)e.DiceNum, Math.Max(1, e.DiceSide)),
                (c, e, n) => DonnerAsync(c, (int)e.DiceNum, n)) { ModeleDonne = e => (int)e.DiceNum };

            yield return new EffetUsage(DonneQuantite, "donne des objets (sac)",
                (e, etat, t) => PrevoirDon(etat, (int)e.Value, Math.Max(1, e.DiceSide)),
                (c, e, n) => DonnerAsync(c, (int)e.Value, n)) { ModeleDonne = e => (int)e.Value };

            yield return new EffetUsage(Boite, "boîte : objets tirés au sort",
                (e, etat, t) => DonneesUsage.Groupe((int)e.Value) is { Count: > 0 }
                    ? new Prevision(1) : Prevision.Rien(MessageJeu.PasLesConditions),
                AppliquerBoite);
        }

        /// <summary>
        /// Étape D1b-258 : une boîte (222) dont le groupe manque aux tables du client ne part pas pour ses autres
        /// effets (Lotapes 13521-13526 : 10 PV et une friandise tirée du groupe 16 à 21 ; Wegalo des Weyes Mages
        /// 12184 : un objet et le groupe 11). Avant, elle se mangeait pour ses PV et le contenu était perdu ; même
        /// règle que le coffre aux seuls kamas (D1b-134, <see cref="EffetKamas.CoffreIncomplet"/>) : elle reste entière
        /// dans le sac, « Vous ne remplissez pas les conditions ».
        /// </summary>
        internal static bool BoiteIncomplete(IReadOnlyList<Equipment.ItemEffect> effets, PlanUsage plan)
            => effets.Any(e => e.Effect == Boite)
               && !plan.Actions.Any(a => a.Effet.Effect == Boite);

        // ─── Dons ────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Combien d'objets donner. Un bonus de jeu de rôle qui s'en va en marchant (Touflage) ne se
        /// cumule pas : déjà sur soi, la potion reste dans le sac.
        /// </summary>
        internal static Prevision PrevoirDon(EtatUsage etat, int modele, long quantite)
        {
            if (modele <= 0 || quantite <= 0) return Prevision.Rien(MessageJeu.PasLesConditions);
            if (DisparaitEnMarchant.EnEst(modele) && etat.Quantite(modele) > 0)
                return Prevision.Rien(MessageJeu.PasLesConditions);
            return new Prevision(quantite);
        }

        private static async Task DonnerAsync(ContexteUsage c, int modele, long n)
        {
            if (c.Stream == null || n <= 0) return;
            int q = (int)Math.Min(n, 100_000);
            if (await WorkshopHandler.GiveAsync(c.Stream, modele, q))
                c.Messages.Add(MessageJeu.ObjetObtenu(q, modele));
            else
                Console.WriteLine($"[Objets] L'objet {modele} (x{q}) n'a pas pu être donné (modèle inconnu ?).");
        }

        // ─── Téléporte ───────────────────────────────────────────────────────────────────────

        private static Task AppliquerTeleporte(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            if (DonneesUsage.Reference((int)e.Value) is not (long carte, int cellule)) return Task.CompletedTask;
            if (MapManager.GetMapInfo(carte) == null)
            {
                Console.WriteLine($"[Objets] Téléporte : la carte {carte} (référence {e.Value}) n'est pas dans le monde.");
                return Task.CompletedTask;
            }
            c.Teleportation = (carte, MapManager.GetNearestWalkableCell(carte, cellule));
            return Task.CompletedTask;
        }

        // ─── Boîtes ──────────────────────────────────────────────────────────────────────────

        private static async Task AppliquerBoite(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            var groupe = DonneesUsage.Groupe((int)e.Value);
            if (groupe == null) return;
            var dons = Tirer(groupe, Random.Shared.NextDouble, UsageObjets.TirageAuHasard);
            if (DonneesUsage.Supposee((int)e.Value) is string source)
                Console.WriteLine($"[Objets] Boîte : groupe {e.Value} ({source}) : "
                                  + string.Join(", ", dons.Select(d => $"{d.Modele} x{d.Quantite}")) + ".");
            foreach (var (modele, q) in dons)
                await DonnerAsync(c, modele, q);
        }

        /// <summary>
        /// Ce que donne une boîte : probabilité -1 partout, tout ; sinon un objet, tiré selon les poids.
        /// Quantité entre min et max. Groupe mêlé (étape D1b-303, boîtes supposées) : les lots à -1 sont
        /// toujours donnés, plus un seul tiré parmi les autres (aucun groupe du client n'est mêlé).
        /// </summary>
        internal static List<(int Modele, long Quantite)> Tirer(IReadOnlyList<DonneesUsage.Lot> groupe,
                                                                 Func<double> hasard, Func<long, long, long> tirage)
        {
            var dons = new List<(int, long)>();
            if (groupe.Count == 0) return dons;
            static long Q(DonneesUsage.Lot l, Func<long, long, long> t)
                => l.Max <= l.Min ? Math.Max(1, l.Min) : t(l.Min, l.Max);

            if (groupe.All(l => l.Probabilite < 0))
            {
                foreach (var l in groupe) dons.Add((l.Modele, Q(l, tirage)));
                return dons;
            }
            foreach (var l in groupe.Where(l => l.Probabilite < 0)) dons.Add((l.Modele, Q(l, tirage)));
            double total = groupe.Sum(l => Math.Max(0, l.Probabilite));
            if (total <= 0) return dons;
            double x = hasard() * total;
            foreach (var l in groupe)
            {
                double p = Math.Max(0, l.Probabilite);
                if (x < p) { dons.Add((l.Modele, Q(l, tirage))); return dons; }
                x -= p;
            }
            var dernier = groupe.Last(l => l.Probabilite > 0);
            dons.Add((dernier.Modele, Q(dernier, tirage)));
            return dons;
        }
    }

    /// <summary>
    /// datos\objets_usage.json (étape D1b-49) : les tables du client que l'usage des objets lit.
    /// Sans fichier : aucune téléportation ni boîte, le serveur le dit une fois.
    /// </summary>
    public static class DonneesUsage
    {
        public readonly record struct Lot(int Modele, double Probabilite, long Min, long Max);

        private sealed class Tables
        {
            public Dictionary<int, (long, int)> References { get; } = new();
            public Dictionary<int, List<Lot>> Groupes { get; } = new();
            public Dictionary<int, string> Supposees { get; } = new();
        }

        private static Lazy<Tables> _tables = new(() => Lire(Fichier()));

        private static string Fichier()
            => Path.Combine(Astresang.Launcher.Paths.Root, "datos", "objets_usage.json");

        /// <summary>Pour les tests : lire un autre fichier.</summary>
        internal static void Charger(string fichier) => _tables = new Lazy<Tables>(() => Lire(fichier));

        public static (long Carte, int Case)? Reference(int id)
            => _tables.Value.References.TryGetValue(id, out var r) ? r : ObjetsSupposes.Reference(id);

        public static IReadOnlyList<Lot>? Groupe(int id)
            => _tables.Value.Groupes.TryGetValue(id, out var g) ? g : null;

        /// <summary>Étape D1b-303 : la source d'un groupe pris dans boites_supposees.json (null : groupe du client).</summary>
        public static string? Supposee(int id)
            => _tables.Value.Supposees.TryGetValue(id, out var s) ? s : null;

        private static Tables Lire(string fichier)
        {
            var t = new Tables();
            if (!File.Exists(fichier))
            {
                Console.WriteLine("[Objets] Pas de datos/objets_usage.json : potions de cité et boîtes sans effet.");
                return t;
            }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
                foreach (var p in doc.RootElement.GetProperty("referencias_mapa").EnumerateObject())
                    t.References[int.Parse(p.Name)] = (p.Value[0].GetInt64(), p.Value[1].GetInt32());
                foreach (var p in doc.RootElement.GetProperty("grupos").EnumerateObject())
                    t.Groupes[int.Parse(p.Name)] = p.Value.EnumerateArray()
                        .Select(l => new Lot(l[0].GetInt32(), l[1].GetDouble(), l[2].GetInt64(), l[3].GetInt64())).ToList();
            }
            catch (Exception ex) { Console.WriteLine($"[Objets] objets_usage.json illisible : {ex.Message}"); }
            LireSupposees(Path.Combine(Path.GetDirectoryName(fichier) ?? ".", "boites_supposees.json"), t);
            return t;
        }

        /// <summary>
        /// Étape D1b-303 : boites_supposees.json, à côté d'objets_usage.json. Le contenu SUPPOSÉ des boîtes dont le
        /// groupe manque aux tables RandomDropGroups du client 3.6.10.11 (176 boîtes). Ne remplace jamais un groupe
        /// du client. Réglable : « actif » global ou par famille (false : la boîte redevient sans contenu).
        /// </summary>
        private static void LireSupposees(string fichier, Tables t)
        {
            if (!File.Exists(fichier)) return;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
                var racine = doc.RootElement;
                if (racine.TryGetProperty("actif", out var a) && a.ValueKind == JsonValueKind.False) return;
                var coupees = new HashSet<string>();
                if (racine.TryGetProperty("familles", out var fams))
                    foreach (var f in fams.EnumerateObject())
                        if (f.Value.TryGetProperty("actif", out var fa) && fa.ValueKind == JsonValueKind.False)
                            coupees.Add(f.Name);
                int n = 0;
                foreach (var p in racine.GetProperty("grupos").EnumerateObject())
                {
                    int id = int.Parse(p.Name);
                    if (t.Groupes.ContainsKey(id)) continue;
                    string famille = p.Value.TryGetProperty("famille", out var fe) ? fe.GetString() ?? "" : "";
                    if (coupees.Contains(famille)) continue;
                    var lots = p.Value.GetProperty("lots").EnumerateArray()
                        .Select(l => new Lot(l[0].GetInt32(), l[1].GetDouble(), l[2].GetInt64(), l[3].GetInt64())).ToList();
                    if (lots.Count == 0) continue;
                    t.Groupes[id] = lots;
                    t.Supposees[id] = (p.Value.TryGetProperty("source", out var se) ? se.GetString() : null) ?? "supposé";
                    n++;
                }
                Console.WriteLine($"[Objets] boites_supposees.json : {n} groupes de boîtes supposés.");
            }
            catch (Exception ex) { Console.WriteLine($"[Objets] boites_supposees.json illisible : {ex.Message}"); }
        }
    }

    /// <summary>
    /// Les objets qui s'en vont quand on marche (effet 760, « disparaît en se déplaçant ») : le
    /// Touflage (9910), que donne la potion de Touflage. Appelé à chaque marche acceptée, avant le guet
    /// des monstres agressifs (un joueur qui bouge n'est plus caché).
    /// </summary>
    public static class DisparaitEnMarchant
    {
        public const int Effet = 760;
        private static readonly ConcurrentDictionary<int, bool> Connus = new();

        /// <summary>Pour les tests : déclarer un modèle sans base.</summary>
        internal static void Declarer(int modele, bool disparait) => Connus[modele] = disparait;

        public static bool EnEst(int modele) => Connus.GetOrAdd(modele, m =>
            DatabaseManager.TryGetItemTemplateEffects(m, out string brut)
            && Equipment.ParseEffects(brut).Any(e => e.Effect == Effet));

        /// <summary>Retire du sac ce qui s'en va en marchant, et le dit au jeu.</summary>
        public static async Task ApresMarcheAsync(Stream stream)
        {
            if (!Reglages.ReglagesServeur.Booleen(ItemUseHandler.ReglageActif)) return;
            var moi = SessionContext.State;
            var partants = Equipment.All.Where(i => EnEst(i.Template)).ToList();
            int partis = 0;
            foreach (var objet in partants)
            {
                if (!DatabaseManager.DestroyCharacterItem(moi.CharacterId, objet.Uid, objet.Quantity)) continue;
                Equipment.Remove(objet.Uid, objet.Quantity);
                partis++;
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(objet.Uid)));
                Console.WriteLine($"[Objets] {moi.CharacterName} marche : l'objet {objet.Template} s'en va (effet 760).");
            }
            // Étape D1b-97 : le sac de session (GetInventoryCopy) est aussi relu depuis la base. C'est
            // lui que lit l'immunité des agressifs (Guetteur.FaitsDuPersonnage) : sans cela, le Touflage
            // parti protégeait encore jusqu'à la reconnexion. Equipment.Remove ne le fait pas exprès
            // (le butin s'en sert pour remplacer une entrée du cache, après la même relecture).
            if (partis > 0) moi.SetInventory(DatabaseManager.LoadInventory(moi.CharacterId));
            if (partants.Count > 0) DatabaseManager.SaveCurrentCharacter();
        }
    }
}
