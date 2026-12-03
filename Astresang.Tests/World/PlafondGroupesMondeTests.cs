using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Le plafond de taille des groupes sur le vrai monde (étape D1b-182, DV.164) : dans les
    /// sous-zones plafonnées aucun groupe ne le dépasse, ailleurs rien ne change. Sans la base du monde
    /// (240 Mo, jamais dans git), les tests sont IGNORÉS et le disent (relecture D1b-189 : plus de
    /// réussite à vide) ; une initialisation qui plante fait échouer le test.
    /// </summary>
    [Collection("MapManager")]
    public class PlafondGroupesMondeTests
    {
        private static readonly Dictionary<int, int> Plafonds = new()
        {
            [450] = 3, [442] = 3, [443] = 3, [445] = 3, [778] = 3, [449] = 3, [20663] = 3, [95] = 4, // 20663 : Champs d'Incarnam (D1b-193)
        };
        private const int ChampsAstrub = 98, PraduresAstrub = 173;

        /// <summary>Les mêmes dépendances que le démarrage du serveur, dans son ordre : donjons avant les monstres.</summary>
        private static void Charger()
        {
            MapManager.Initialize();
            Interactives.Initialize();
            DungeonManager.Initialize();
            MobSpawnManager.InitializeAndSpawnAll();
        }

        private static Dictionary<long, int> CartesParSousZone()
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT MapId, SubAreaId FROM MapPositions WHERE Outdoor = 1;";
            using var r = q.ExecuteReader();
            var d = new Dictionary<long, int>();
            while (r.Read()) if (!r.IsDBNull(1)) d[r.GetInt64(0)] = r.GetInt32(1);
            return d;
        }

        [MondeDisponible]
        public void Aucun_groupe_ne_depasse_le_plafond_de_sa_sous_zone_et_ailleurs_rien_ne_change()
        {
            Charger();
            var cartes = CartesParSousZone();

            int plafonnes = 0, plusGrandsHorsZone = 0;
            foreach (var (carte, sousZone) in cartes)
            {
                var groupes = MobSpawnManager.GetMobsForMap(carte);
                if (Plafonds.TryGetValue(sousZone, out var max))
                {
                    foreach (var g in groupes)
                    {
                        plafonnes++;
                        Assert.True(g.Members.Count <= max,
                            $"carte {carte} (sous-zone {sousZone}) : un groupe de {g.Members.Count} pour un plafond de {max}");
                    }
                }
                else if (sousZone is ChampsAstrub or PraduresAstrub)
                {
                    plusGrandsHorsZone += groupes.Count(g => g.Members.Count > 4);
                }
            }

            Assert.True(plafonnes > 100, "il doit y avoir des groupes dans les sous-zones plafonnées");
            Assert.True(plusGrandsHorsZone > 0, "hors zone plafonnée (Champs et Prairies d'Astrub), on garde les groupes de 5 à 8");
        }

        [MondeDisponible]
        public void Une_repousse_en_zone_de_depart_respecte_le_plafond()
        {
            Charger();
            var cartes = CartesParSousZone();
            // Des cartes d'Incarnam vérifiées peuplables : le peuplement y a posé au moins un groupe.
            var incarnam = cartes.Where(kv => Plafonds.TryGetValue(kv.Value, out var m) && m == 3)
                                 .Select(kv => kv.Key)
                                 .Where(c => MobSpawnManager.GetMobsForMap(c).Count > 0)
                                 .Take(40).ToList();
            Assert.NotEmpty(incarnam);

            int repousses = 0, cartesRepoussees = 0;
            foreach (var carte in incarnam)
            {
                int avant = repousses;
                for (int i = 0; i < 10; i++)
                {
                    var g = MobSpawnManager.RespawnOneGroup(carte);
                    if (g == null) continue;
                    repousses++;
                    Assert.InRange(g.Members.Count, 1, 3);
                }
                if (repousses > avant) cartesRepoussees++;
                // Tout ce qui est sur la carte après les repousses respecte encore le plafond.
                Assert.All(MobSpawnManager.GetMobsForMap(carte), g => Assert.InRange(g.Members.Count, 1, 3));
            }
            // Une repousse doit vraiment avoir eu lieu, sur plusieurs cartes (relecture D1b-189).
            Assert.True(repousses >= incarnam.Count, $"{repousses} repousses sur {incarnam.Count} cartes peuplables");
            Assert.True(cartesRepoussees >= incarnam.Count / 2, $"repousse sur {cartesRepoussees} cartes sur {incarnam.Count}");
        }
    }

    /// <summary>Un test qui a besoin de la base du monde : ignoré, et dit pourquoi, si elle n'est pas là.</summary>
    public sealed class MondeDisponibleAttribute : FactAttribute
    {
        public MondeDisponibleAttribute()
        {
            if (!File.Exists(Paths.WorldDb)) Skip = "Base du monde absente (world.db) : test ignoré.";
        }
    }
}
