using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-84 : les restes de D1b-77. Marteau-Aigri n'accepte que ceux du groupe qui ont la
    /// quête ; la horde d'Au-delà de la Côte se relève par Aquazomb, le sort de comportement de ses
    /// Submergés (la résurrection « non codée » l'était déjà : il manquait de la voir).
    /// </summary>
    [Collection("MapManager")]
    public class MecaniquesRestantesTests
    {
        private static string Depot()
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "Astresang.sln"))) d = Path.GetDirectoryName(d);
            return d ?? throw new InvalidOperationException("Astresang.sln introuvable");
        }

        private static readonly Lazy<List<Vagues.CombatDeQuete>> Combats =
            new(() => Vagues.ChargerQuetes(Path.Combine(Depot(), "datos", "meca-donjon", "quetes")));

        private static Vagues.CombatDeQuete Combat(int quete, string id) => Combats.Value.Single(c => c.Quete == quete && c.Id == id);

        // ─── Marteau-Aigri ──────────────────────────────────────────────────────

        [Fact]
        public void Marteau_Aigri_est_le_seul_combat_de_quete_reserve_a_ceux_qui_ont_la_quete()
        {
            var reserves = Combats.Value.Where(c => c.Rejoindre == Vagues.RejoindreSiQuete).Select(c => c.Cle).ToList();
            Assert.Equal(new[] { "2473/MAR-C1" }, reserves);
            Assert.All(Combats.Value.Where(c => c.Cle != "2473/MAR-C1"), c => Assert.Equal(Vagues.RejoindreGroupe, c.Rejoindre));
        }

        [Fact]
        public void Marteau_Aigri_laisse_entrer_la_quete_a_l_etape_plus_loin_ou_finie_et_rien_d_autre()
        {
            if (!File.Exists(Paths.QuestsJson)) return;
            var book = new QuestCatalogue();
            var mar = Combat(2473, "MAR-C1");
            var etapes = book.Of(2473)!.Steps.Select(s => s.Id).ToList();
            int ici = etapes.IndexOf(mar.Etape);
            Assert.True(ici >= 0, "l'étape du combat est dans la quête");

            QuestLog Journal() => new QuestLog(book, () => 200, () => 0);

            var sans = Journal();
            Assert.False(Astresang.Server.Managers.Quests.PeutRejoindre(sans, mar, book));
            Assert.False(Astresang.Server.Managers.Quests.PeutRejoindre(null, mar, book));

            var aLEtape = Journal();
            aLEtape.Restore(2473, mar.Etape, null, false);
            Assert.True(Astresang.Server.Managers.Quests.PeutRejoindre(aLEtape, mar, book));

            var finie = Journal();
            finie.Restore(2473, 0, null, true);
            Assert.True(Astresang.Server.Managers.Quests.PeutRejoindre(finie, mar, book));

            if (ici > 0)
            {
                var avant = Journal();
                avant.Restore(2473, etapes[ici - 1], null, false);
                Assert.False(Astresang.Server.Managers.Quests.PeutRejoindre(avant, mar, book));
            }
            if (ici < etapes.Count - 1)
            {
                var apres = Journal();
                apres.Restore(2473, etapes[ici + 1], null, false);
                Assert.True(Astresang.Server.Managers.Quests.PeutRejoindre(apres, mar, book));
            }
        }

        [Fact]
        public void Un_combat_ouvert_au_groupe_laisse_entrer_tout_le_monde()
        {
            var qru = Combat(2534, "QRU-C1");
            Assert.True(Astresang.Server.Managers.Quests.PeutRejoindre(null, qru));
        }

        // ─── Au-delà de la Côte : la résurrection des Submergés ─────────────────

        private const int Aquazomb = 9450;
        private const int Nodeceso = 9353;      // ce que la mort lance (déclencheur X)
        private const int EtatNodeceso = 279;   // mort sous Nécronyx : relevé, il ne joue plus
        private const int EtatNecronyx = 571;   // posé par le sort Nécronyx : il ne se relève plus

        [Theory]
        [InlineData(5112)]
        [InlineData(5113)]
        [InlineData(5114)]
        [InlineData(5115)]
        public void Chaque_Submerge_de_la_horde_porte_Aquazomb(int monstre)
        {
            Assert.Contains(monstre, Combat(1943, "COT-C1").LesVagues.Liste[0].Pool);
            MobSpawnManager.EnsureMonsterData();
            var groupe = MobSpawnManager.ComposeOffMap(new[] { (monstre, 0) })!;
            var lui = FightHandler.BuildMonsterFighter(groupe.Members[0], -1, 300);
            Assert.Equal(Aquazomb, lui.Conducta.Spell);
        }

        private static Fighter Submerge(long id, int cellule) => new()
        {
            Id = id, TeamId = 1, CellId = cellule, MaxHP = 6000, CurrentHP = 6000, Level = 150,
            IsMonster = true, MonsterId = 5115, MaxAP = 12, CurrentAP = 12, MaxMP = 5, CurrentMP = 5,
        };

        [Fact]
        public void Aquazomb_arme_la_mort_le_debut_et_la_fin_de_tour()
        {
            var fight = new FightInstance(1, 1);
            var a = Submerge(-1, 300);
            var b = Submerge(-2, 330);
            var joueur = new Fighter { Id = 10, TeamId = 0, CellId = 250, MaxHP = 5000, CurrentHP = 5000, Level = 200, MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6 };
            fight.AddMonster(a); fight.AddMonster(b); fight.AddPlayer(joueur);

            var armes = EffectEngine.Resolver(fight, a, Aquazomb, 1, a, EffectEngine.AlLanzar, fight.RoundNumber, celdaApuntada: a.CellId)
                                    .Where(o => o.FilaArmada).ToList();

            Assert.Contains(armes, o => o.Sobre == a && o.Efecto.Triggers == EffectEngine.AlMorir && o.Efecto.DiceNum == Nodeceso);
            Assert.Contains(armes, o => o.Sobre == a && o.Efecto.Triggers == "TB" && o.Efecto.DiceNum == 9350);
            Assert.Contains(armes, o => o.Efecto.Triggers == "TE" && o.Efecto.DiceNum == 9451);
        }

        /// <summary>
        /// Ce que la mort lance (Nodeceso, « C,E571 ») ne marque pour de bon (état 279) que celui qui
        /// meurt sous Nécronyx : relevé, il reste pétrifié (l'officiel). Sans Nécronyx, rien : il se
        /// relève entier au tour d'un autre Submergé (banc : essais\cot-avant-lu.txt).
        /// </summary>
        [Fact]
        public void A_sa_mort_seul_un_Submerge_sous_Necronyx_est_marque_pour_de_bon()
        {
            var fight = new FightInstance(1, 1);
            var a = Submerge(-1, 300);
            var joueur = new Fighter { Id = 10, TeamId = 0, CellId = 250, MaxHP = 5000, CurrentHP = 5000, Level = 200, MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6 };
            fight.AddMonster(a); fight.AddPlayer(joueur);

            bool Marque() => EffectEngine.Resolver(fight, a, Nodeceso, 1, a, EffectEngine.AlLanzar, fight.RoundNumber, celdaApuntada: a.CellId)
                                         .Any(o => o.Sobre == a && o.Efecto.EffectId == 950 && o.Efecto.Value == EtatNodeceso);

            Assert.False(Marque());
            a.Buffs.PonerEstado(EtatNecronyx);
            Assert.True(Marque());
        }
    }
}
