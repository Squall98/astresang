using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Objets
{
    /// <summary>
    /// Étape D1b-304 : les 62 objets utilisables « effet non codé » du tri de D1b-299 (tri-575.json). Mesure : ce que
    /// décide l'usage pour chacun, lu dans world.db avec sa condition (écrit dans le fichier donné par D1B304_MESURE).
    /// </summary>
    [Collection("D1b-177 deblocages")]
    public sealed class ObjetsNonCodesMesureTests
    {
        public static readonly int[] Les62 =
        {
            8522, 9558, 9903, 10664, 10832, 10839, 11498, 11790, 13006, 13007, 13008, 13013, 13141, 13142, 13143, 13144,
            13145, 13146, 13147, 13148, 13149, 13150, 13151, 13152, 13270, 13273, 13617, 14291, 14292, 14485, 15909,
            17216, 17217, 17218, 17219, 17532, 18843, 20133, 20408, 20410, 20412, 20853, 21238, 22042, 22063, 25310,
            25321, 26101, 26142, 26203, 27502, 27503, 28214, 28330, 31493, 32093, 32183, 32467, 32469, 32472, 34334,
            34341,
        };

        internal static string? Condition(int modele)
        {
            using var cx = new SqliteConnection(DatabaseManager.WorldConnectionString);
            cx.Open();
            using var q = cx.CreateCommand();
            q.CommandText = "SELECT json_extract(Data, '$.criterions') FROM ItemTemplates WHERE Id = $id;";
            q.Parameters.AddWithValue("$id", modele);
            return q.ExecuteScalar() as string;
        }

        internal static PlanUsage? Plan(int modele)
        {
            var effets = ItemUseHandler.EffetsDuModele(modele);
            if (effets == null) return null;
            var s = GameSession.SinSocket();
            s.State.CharacterId = 3040;
            using (SessionContext.Push(s))
                return UsageObjets.Planifier(effets, Condition(modele), new EtatUsage(200, 0, new Dictionary<int, int>(), 100, Modele: modele), enCombat: false);
        }

        [Fact]
        public void Mesure_des_62()
        {
            var lignes = new List<string>();
            foreach (int m in Les62)
            {
                var p = Plan(m);
                string effets = string.Join(",", ItemUseHandler.EffetsDuModele(m)?.Select(e => e.Effect) ?? Array.Empty<int>());
                lignes.Add(p == null ? $"{m}\tabsent" :
                    $"{m}\t[{effets}]\tconsomme={p.Consomme}\tsansEffet={p.SansEffetConnu}\trefus={p.Refus?.Id}\tactions={string.Join(",", p.Actions.Select(a => a.Effet.Effect))}\tinconnus={string.Join(",", p.Inconnus)}");
            }
            string? sortie = Environment.GetEnvironmentVariable("D1B304_MESURE");
            if (!string.IsNullOrEmpty(sortie)) File.WriteAllLines(sortie, lignes);
            Assert.Equal(62, lignes.Count);
        }
    }
}
