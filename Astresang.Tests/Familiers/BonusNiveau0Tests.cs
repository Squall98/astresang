using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Admin.FichesPersonnages;
using Astresang.Server.Ajouts.Familiers;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Familiers
{
    /// <summary>
    /// Étape D1b-80 : comme Dofus 3 (depuis la 3.0), un familier de niveau 0 donne déjà son bonus de départ
    /// (la tranche « 0 niveau » de chaque progression du client), qui monte jusqu'au niveau 100 ; et les
    /// familiers donnés en nombre par le staff arrivent un par ligne, au niveau de départ.
    /// </summary>
    [Collection("familiers-en-base")]
    public sealed class BonusNiveau0Tests : IDisposable
    {
        private const int Chacha = 1728;          // familier (type 18) : 7 + 0,63/niveau puissance, 4 + 0,36/niveau fuite
        private const int Montilier = 12541;      // montilier (type 121)
        private const int Pain = 468;             // n'évolue pas
        private const int FamilierPo = 7710;      // familier avec un palier : +1 PO tous les 40 niveaux (0,025 × 80)
        private const string ChachaComplet = "[[138,70,0,0],[752,40,0,0]]";

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "bonus-niveau0-" + Guid.NewGuid().ToString("N"));
        private readonly string _connexion;
        private long _uid = 9000;

        public BonusNiveau0Tests()
        {
            Directory.CreateDirectory(_dossier);
            _connexion = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            using (var c = new SqliteConnection(_connexion))
            {
                c.Open();
                var cmd = c.CreateCommand();
                cmd.CommandText = @"CREATE TABLE Characters (Id INTEGER PRIMARY KEY);
                    CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL UNIQUE,
                        Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);
                    INSERT INTO Characters (Id) VALUES (500);";
                cmd.ExecuteNonQuery();
            }
            Func<int, int?> types = gid => gid switch { Chacha => 18, FamilierPo => 18, Montilier => 121, _ => 9 };
            EmpilageFamiliers.TypePourTests = types;
            EmpilageFamiliers.EmpilerPourTests = () => false;
            NaissanceFamiliers.TypePourTests = types;
        }

        public void Dispose()
        {
            EmpilageFamiliers.TypePourTests = null;
            EmpilageFamiliers.EmpilerPourTests = null;
            NaissanceFamiliers.TypePourTests = null;
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private static Dictionary<int, long> Bonus(int gid, int niveau, bool bonusNiveau0 = true)
            => ReglesFamiliers.Effets(gid, Array.Empty<Equipment.ItemEffect>(), DonneesFamiliers.XpParNiveau[niveau], bonusNiveau0)
                              .ToDictionary(e => e.Effect, e => e.Value);

        [Fact]
        public void Un_familier_niveau_0_50_100_donne_les_bonus_de_la_regle_officielle()
        {
            // Chacha (base de référence 3.7 : 70 puissance, 40 fuite au maximum).
            var n0 = Bonus(Chacha, 0);
            Assert.Equal(7, n0[138]);                 // départ : ≈ 10 % du maximum dès le niveau 0
            Assert.Equal(4, n0[752]);
            Assert.Equal(0, n0[ReglesFamiliers.EffetNiveau]);
            var n50 = Bonus(Chacha, 50);
            Assert.Equal(38, n50[138]);               // 7 + 0,63 × 50 = 38,5 → 38
            Assert.Equal(22, n50[752]);               // 4 + 0,36 × 50
            var n100 = Bonus(Chacha, 100);
            Assert.Equal(70, n100[138]);
            Assert.Equal(40, n100[752]);

            // Un palier (PO, PA, PM) n'a pas de bonus de départ : rien au niveau 0, comme le client.
            Assert.False(Bonus(FamilierPo, 0).ContainsKey(117));
            Assert.Equal(7, Bonus(FamilierPo, 0)[138]);
            Assert.Equal(2, Bonus(FamilierPo, 80)[117]);

            // Le réglage familiers.bonus_niveau_0 à non : l'ancienne règle (aucun bonus au niveau 0, départ au niveau 1).
            Assert.False(Bonus(Chacha, 0, bonusNiveau0: false).ContainsKey(138));
            Assert.Equal(7, Bonus(Chacha, 1, bonusNiveau0: false)[138]);
            Assert.Equal(70, Bonus(Chacha, 100, bonusNiveau0: false)[138]);
        }

        [Fact]
        public void Toute_progression_avec_depart_donne_son_depart_au_niveau_0_et_son_maximum_au_niveau_100()
        {
            int vues = 0;
            foreach (var (modele, effet, tranches) in DonneesFamiliers.Progressions)
            {
                double depart = 0, total = 0;
                for (int i = 0; i + 1 < tranches.Length; i += 2)
                {
                    if (tranches[i] <= 0) depart += tranches[i + 1];
                    else if (tranches[i] <= 100) total += tranches[i] * tranches[i + 1];
                }
                if (depart <= 0 || tranches.Where((t, i) => i % 2 == 0 && t > 100).Any()) continue;
                vues++;
                Assert.Equal((long)Math.Floor(depart + 1e-6), ReglesFamiliers.Valeur(tranches, 0));
                Assert.Equal((long)Math.Floor(depart + total + 1e-6), ReglesFamiliers.Valeur(tranches, 100));
                Assert.True(ReglesFamiliers.Valeur(tranches, 0) <= ReglesFamiliers.Valeur(tranches, 50));
            }
            Assert.True(vues >= 200, $"{vues} progressions avec départ");   // 195 familiers + 30 montiliers (+4)
        }

        [Fact]
        public void Le_familier_neuf_et_ses_gains_gardent_le_bonus_de_depart()
        {
            var regles = new ReglesFamiliers();
            var neuf = regles.EffetsNeuf(Chacha, 18, Equipment.ParseEffects(ChachaComplet))!;
            Assert.Equal(7, neuf.Single(e => e.Effect == 138).Value);
            // Un gain d'1 XP (niveau 0 → 1) : 7 puissance gardés, pas de chute à 0.
            var d = ServiceFamiliers.Nourrir(Chacha, neuf, 1, regles)!.Value;
            Assert.Equal(1, d.NiveauApres);
            Assert.Equal(7, d.Effets.Single(e => e.Effect == 138).Value);
            // Réglage à non : le familier neuf n'a aucun bonus.
            var ancien = new ReglesFamiliers { BonusNiveau0 = false }.EffetsNeuf(Chacha, 18, Equipment.ParseEffects(ChachaComplet))!;
            Assert.DoesNotContain(ancien, e => e.Effect == 138);
            // Le montilier aussi.
            var m = new ReglesFamiliers().EffetsNeuf(Montilier, 121, Array.Empty<Equipment.ItemEffect>())!;
            Assert.Contains(m, e => e.Effect != ReglesFamiliers.EffetNiveau && e.Effect != ReglesFamiliers.EffetXp && e.Value > 0);
        }

        [Fact]
        public void Le_staff_qui_donne_3_familiers_hors_ligne_cree_3_lignes_au_niveau_de_depart()
        {
            var monde = new MondePersonnages
            {
                EffetsParfaits = gid => gid is Chacha ? ChachaComplet : gid is Pain ? "[[110,10,0,0]]" : null,
                EffetsAleatoires = gid => gid is Chacha ? ChachaComplet : null,
                ProchainUid = () => ++_uid,
            };
            var magasin = new MagasinPersonnages(_connexion, monde);

            Assert.True(magasin.DonnerObjet(500, Chacha, 3, "parfait").Ok);
            Assert.True(magasin.DonnerObjet(500, Pain, 5, "parfait").Ok);

            using var c = new SqliteConnection(_connexion);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Gid, Quantity, Effects FROM CharacterItems ORDER BY Uid;";
            var lignes = new List<(int Gid, int Quantite, string Effets)>();
            using (var r = cmd.ExecuteReader())
                while (r.Read()) lignes.Add((r.GetInt32(0), r.GetInt32(1), r.GetString(2)));

            var chachas = lignes.Where(l => l.Gid == Chacha).ToList();
            Assert.Equal(3, chachas.Count);                      // avant : une pile de 3 familiers complets
            foreach (var l in chachas)
            {
                Assert.Equal(1, l.Quantite);
                var e = Equipment.ParseEffects(l.Effets).ToDictionary(x => x.Effect, x => x.Value);
                Assert.Equal(0, e[ReglesFamiliers.EffetNiveau]);  // niveau de départ (0)
                Assert.Equal(7, e[138]);                          // bonus de départ (D1b-80)
            }
            var pain = Assert.Single(lignes, l => l.Gid == Pain);  // l'ordinaire s'empile toujours
            Assert.Equal(5, pain.Quantite);
            Assert.Equal("[[110,10,0,0]]", pain.Effets);
        }
    }
}
