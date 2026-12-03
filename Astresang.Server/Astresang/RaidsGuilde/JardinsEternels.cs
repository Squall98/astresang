using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.RaidsGuilde
{
    /// <summary>
    /// Le raid de guilde « Sanctuaire des Jardins éternels » (étape D1b-307) : les quatre gardiens
    /// et les deux boss posés sur leurs cartes, le score de chaque victoire, les PV partagés et la fin.
    ///
    /// L'achat, le lancement, l'entrée, l'horloge et le classement sont ceux de
    /// <see cref="GuildRaidManager"/> ; ici, seulement ce qui est propre aux Jardins. Tout se règle
    /// dans <c>content/raids/jardins-eternels.json</c> (mesuré et supposé y sont dits).
    ///
    /// Les succès 9044 (« Gardiennes ») et 9045 (« Monstres spéciaux ») demandent « Ef » : un défi
    /// réussi contre le monstre. Ils tombent par le comptage commun des succès dès qu'on peut
    /// combattre ces monstres ; ce module ne fait que les poser.
    /// </summary>
    public static class JardinsEternels
    {
        public const string Fichier = "raids/jardins-eternels.json";

        /// <summary>Un gardien ou un boss : qui, où, combien de points.</summary>
        public sealed record Etape(string Cle, string Nom, int Monstre, int SousZone, long Carte, int Points);

        public sealed record Reglage
        {
            public bool Actif { get; init; }
            public int Grade { get; init; }
            public int RetourSecondes { get; init; } = 60;
            public int Pv { get; init; } = 20;
            public bool OrdreImpose { get; init; } = true;
            public bool FinQuandBossVaincus { get; init; } = true;
            public IReadOnlyList<Etape> Gardiens { get; init; } = Array.Empty<Etape>();
            public IReadOnlyList<Etape> Boss { get; init; } = Array.Empty<Etape>();
            public IReadOnlyList<long> CartesCouloir { get; init; } = Array.Empty<long>();
            public int CouloirVictoires { get; init; }
            public int CouloirPoints { get; init; }

            public IEnumerable<Etape> Toutes => Gardiens.Concat(Boss);
        }

        // Les compteurs du raid (espace de noms de RaidInstance) : ils meurent avec lui.
        public static string Vaincu(int monstre) => "jardins_vaincu_" + monstre;
        public const string CouloirCompte = "jardins_couloir";
        public const string CouloirFini = "jardins_couloir_fini";
        public const string PvPerdus = "jardins_pv_perdus";

        private static readonly object _verrou = new();
        private static Reglage? _reglage;

        public static Reglage Actuel
        {
            get { lock (_verrou) return _reglage ??= Lire(Paths.ContentFile(Fichier)); }
        }

        /// <summary>Pour les tests et le rechargement : oublie le réglage lu.</summary>
        internal static void Oublier() { lock (_verrou) _reglage = null; }

        public static Reglage Vide() => new() { Actif = false };

        public static Reglage Lire(string chemin)
        {
            if (!File.Exists(chemin))
            {
                Console.WriteLine($"[Jardins] {Path.GetFileName(chemin)} manquant : gardiens et boss non posés.");
                return Vide();
            }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                var r = doc.RootElement;
                int Entier(JsonElement e, string nom, int defaut) => e.TryGetProperty(nom, out var v) ? v.GetInt32() : defaut;
                bool Booleen(string nom, bool defaut) => r.TryGetProperty(nom, out var v) ? v.ValueKind == JsonValueKind.True : defaut;

                List<Etape> Etapes(string nom)
                {
                    var liste = new List<Etape>();
                    if (!r.TryGetProperty(nom, out var tab)) return liste;
                    foreach (var e in tab.EnumerateArray())
                    {
                        var etape = new Etape(
                            e.TryGetProperty("cle", out var c) ? c.GetString() ?? "" : "",
                            e.TryGetProperty("nom", out var n) ? n.GetString() ?? "" : "",
                            Entier(e, "monstre", 0), Entier(e, "sous_zone", 0),
                            e.TryGetProperty("carte", out var ca) ? ca.GetInt64() : 0,
                            Entier(e, "points", 0));
                        if (etape.Monstre != 0 && etape.Carte != 0) liste.Add(etape);
                    }
                    return liste;
                }

                var cartes = new List<long>();
                int victoires = 0, pointsCouloir = 0;
                if (r.TryGetProperty("couloir", out var co))
                {
                    if (co.TryGetProperty("cartes", out var cc)) foreach (var c in cc.EnumerateArray()) cartes.Add(c.GetInt64());
                    victoires = Entier(co, "victoires", 0);
                    pointsCouloir = Entier(co, "points", 0);
                }

                return new Reglage
                {
                    Actif = Booleen("actif", true),
                    Grade = Entier(r, "grade", 0),
                    RetourSecondes = Entier(r, "retour_s", 60),
                    Pv = Entier(r, "pv", 20),
                    OrdreImpose = Booleen("ordre_impose", true),
                    FinQuandBossVaincus = Booleen("fin_quand_boss_vaincus", true),
                    Gardiens = Etapes("gardiens"),
                    Boss = Etapes("boss"),
                    CartesCouloir = cartes,
                    CouloirVictoires = victoires,
                    CouloirPoints = pointsCouloir,
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Jardins] {Path.GetFileName(chemin)} illisible : {ex.Message}");
                return Vide();
            }
        }

        // ─── Poser ──────────────────────────────────────────────────────────────

        /// <summary>Pose chaque gardien et chaque boss absent de sa carte. Rend le nombre posé.</summary>
        public static int PoserCeQuiManque(Reglage r, Func<long, int, bool> present,
            Func<long, List<(int Monstre, int Grade)>, bool> poser, Action<string>? dire = null)
        {
            if (!r.Actif) return 0;
            int poses = 0;
            foreach (var e in r.Toutes)
            {
                if (present(e.Carte, e.Monstre)) continue;
                if (poser(e.Carte, new List<(int, int)> { (e.Monstre, r.Grade) }))
                {
                    poses++;
                    dire?.Invoke($"[Jardins] Posé : {e.Nom} ({e.Monstre}) sur la carte {e.Carte}.");
                }
                else dire?.Invoke($"[Jardins] Impossible de poser {e.Nom} ({e.Monstre}) sur la carte {e.Carte}.");
            }
            return poses;
        }

        internal static bool PresentSurLaCarte(long carte, int monstre)
            => MobSpawnManager.GetMobsForMap(carte).Any(g => g.Members.Any(m => m.Monster?.Id == monstre));

        internal static bool PoserSurLaCarte(long carte, List<(int Monstre, int Grade)> membres)
            => MobSpawnManager.SpawnComposed(carte, membres) != null;

        // ─── Le score ───────────────────────────────────────────────────────────

        /// <summary>Ce qu'un combat a fait au raid.</summary>
        /// <param name="Points">Points ajoutés au score (0 si rien).</param>
        /// <param name="Fini">Le raid doit se clore (boss battus, ou PV à zéro).</param>
        /// <param name="Echec">Les PV sont tombés à zéro : score remis à zéro.</param>
        /// <param name="Quoi">Pour le journal du serveur.</param>
        public sealed record Issue(long Points, bool Fini, bool Echec, IReadOnlyList<string> Quoi);

        public static bool GardiensFinis(Reglage r, RaidInstance raid)
            => r.Gardiens.All(g => raid.Get(Vaincu(g.Monstre)) > 0);

        public static bool BossFinis(Reglage r, RaidInstance raid)
            => r.Boss.Count > 0 && r.Boss.All(b => raid.Get(Vaincu(b.Monstre)) > 0);

        public static long PvRestants(Reglage r, RaidInstance raid) => Math.Max(0, r.Pv - raid.Get(PvPerdus));

        /// <summary>
        /// Applique un combat fini au raid (pur : pas de session, pas de réseau). Gagné : chaque
        /// gardien ou boss battu pour la première fois rapporte ses points ; une victoire sur une carte
        /// du couloir compte pour le couloir. Avec l'ordre imposé, le couloir ne compte qu'après les
        /// quatre gardiens et les boss qu'après le couloir (le combat reste permis, il ne rapporte rien).
        /// Perdu : un PV par personnage engagé ; à zéro, le score retombe à zéro et le raid finit.
        /// </summary>
        public static Issue ApresCombat(Reglage r, RaidInstance raid, long carte, IReadOnlyCollection<int> monstres,
                                        bool gagne, int engages)
        {
            var quoi = new List<string>();
            if (raid == null || !raid.Running || raid.RaidId != Raids.EternalGardens)
                return new Issue(0, false, false, quoi);

            if (!gagne)
            {
                if (r.Pv <= 0) return new Issue(0, false, false, quoi);
                long perdus = raid.Add(PvPerdus, Math.Max(1, engages));
                quoi.Add($"combat perdu : {Math.Max(1, engages)} PV en moins, {PvRestants(r, raid)}/{r.Pv}");
                if (perdus >= r.Pv)
                {
                    raid.Set(RaidInstance.ScoreVariable, 0);
                    quoi.Add("PV à zéro : score remis à zéro, raid fini");
                    return new Issue(0, true, true, quoi);
                }
                return new Issue(0, false, false, quoi);
            }

            long points = 0;
            bool etapeBattue = false;
            foreach (var g in r.Gardiens.Where(g => monstres.Contains(g.Monstre)))
            {
                etapeBattue = true;
                if (raid.Get(Vaincu(g.Monstre)) > 0) continue;
                raid.Set(Vaincu(g.Monstre), 1);
                points += g.Points;
                quoi.Add($"{g.Nom} vaincu : +{g.Points}");
            }

            bool couloirOuvert = !r.OrdreImpose || GardiensFinis(r, raid);
            bool tourOuverte = !r.OrdreImpose || (couloirOuvert && raid.Get(CouloirFini) > 0);
            foreach (var b in r.Boss.Where(b => monstres.Contains(b.Monstre)))
            {
                etapeBattue = true;
                if (raid.Get(Vaincu(b.Monstre)) > 0) continue;
                if (!tourOuverte)
                {
                    quoi.Add($"{b.Nom} vaincu avant les gardiens et le couloir : rien au score");
                    continue;
                }
                raid.Set(Vaincu(b.Monstre), 1);
                points += b.Points;
                quoi.Add($"{b.Nom} vaincue : +{b.Points}");
            }

            if (!etapeBattue && r.CartesCouloir.Contains(carte) && raid.Get(CouloirFini) == 0)
            {
                if (couloirOuvert)
                {
                    long fait = raid.Add(CouloirCompte, 1);
                    if (fait >= Math.Max(1, r.CouloirVictoires))
                    {
                        raid.Set(CouloirFini, 1);
                        points += r.CouloirPoints;
                        quoi.Add($"couloir vidé ({fait} victoires) : +{r.CouloirPoints}");
                    }
                    else quoi.Add($"couloir : {fait}/{r.CouloirVictoires}");
                }
                else quoi.Add("couloir encore fermé (gardiens d'abord) : rien au score");
            }

            if (points > 0) raid.Add(RaidInstance.ScoreVariable, points);
            bool fini = r.FinQuandBossVaincus && BossFinis(r, raid);
            if (fini) quoi.Add("les deux boss sont battus : raid fini");
            return new Issue(points, fini, false, quoi);
        }

        // ─── Démarrage et fin des combats ───────────────────────────────────────

        /// <summary>Au démarrage, après les groupes du monde : pose gardiens et boss, puis écoute les fins de combat.</summary>
        internal static void Demarrer()
        {
            var r = Actuel;
            if (!r.Actif)
            {
                Console.WriteLine("[Jardins] Raid coupé (jardins-eternels.json : actif = false).");
                return;
            }
            int poses = PoserCeQuiManque(r, PresentSurLaCarte, PoserSurLaCarte, Program.LogDebug);
            Console.WriteLine($"[Jardins] {r.Gardiens.Count} gardiens et {r.Boss.Count} boss, {poses} posé(s).");
            FightEvents.Acaba += AuFin;
        }

        private static void AuFin(FightInstance combat, bool bleuGagne)
        {
            var r = Actuel;
            if (!r.Actif) return;
            long carte = combat.RoleplayMapId;
            int sousZone = GuildRaidManager.SubAreaOf(carte);
            if (Raids.BySubArea(sousZone)?.Id != Raids.EternalGardens) return;

            var joueurs = combat.Azul.Where(f => f != null && !f.IsMonster && !f.EsInvocado && !f.EsIlusion)
                                     .Select(f => f.Id).ToList();
            var raid = joueurs.Select(GuildRaidManager.RaidOf).FirstOrDefault(x => x != null);
            var monstres = combat.Rojo.Where(f => f != null && f.IsMonster && f.MonsterId != 0)
                                      .Select(f => f.MonsterId).ToHashSet();

            if (raid != null)
            {
                Issue issue;
                lock (raid) issue = ApresCombat(r, raid, carte, monstres, bleuGagne, joueurs.Count);
                foreach (var q in issue.Quoi) Console.WriteLine($"[Jardins] Guilde {raid.GuildId} : {q} (score {raid.Score}).");
                if (issue.Fini)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await GuildRaidManager.FinishAsync(raid, RaidInstance.Ending.Beaten);
                        }
                        catch (Exception ex) { Console.WriteLine($"[Jardins] Fin du raid : {ex.Message}"); }
                    });
                }
            }

            if (bleuGagne && r.Toutes.Any(e => monstres.Contains(e.Monstre))) Reposer(carte, r.RetourSecondes);
        }

        /// <summary>Le gardien ou le boss battu revient sur sa carte après le délai (les autres guildes le combattent aussi).</summary>
        private static void Reposer(long carte, int delai)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(2, delai)));
                    if (PoserCeQuiManque(Actuel, PresentSurLaCarte, PoserSurLaCarte, Console.WriteLine) == 0) return;
                    foreach (var g in MobSpawnManager.GetMobsForMap(carte))
                    {
                        await Network.SessionRegistry.BroadcastToMapAsync(carte,
                            Network.ConnectionProtocol.Push(Astresang.Protocol.Op.Jsn,
                                Network.Pb.New().Msg(1, Network.ConnectionProtocol.MobGroupActor(g)).Build()));
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Jardins] Retour sur la carte {carte} : {ex.Message}");
                }
            });
        }
    }

    /// <summary>Le module du raid des Jardins éternels (étape D1b-307), après les groupes du monde.</summary>
    internal sealed class ModuleJardinsEternels : Reglages.Demarrage.IFournitModules
    {
        public IEnumerable<Reglages.Demarrage.ModuleDemarrage> Modules()
        {
            yield return new Reglages.Demarrage.ModuleDemarrage("JardinsEternels",
                "le raid de guilde des Jardins éternels : 4 gardiens et 2 boss (sous-zones 1126-1130)", JardinsEternels.Demarrer)
            { Apres = new[] { "MobSpawn" } };
        }
    }
}
