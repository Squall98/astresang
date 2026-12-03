using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Handlers;
using Astresang.Server.Journaux.Combats;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Journaux.Combats
{
    /// <summary>
    /// Étape D1b-84 : le « décompte de PM bizarre » du Commandant Rhoarim (D1b-77) venait du journal,
    /// pas du moteur. Son CouRRRrrrage lui donne 1 PM par allié vivant (5 + 7 = 12, l'officiel), puis
    /// il marche : le journal écrivait « -4 PM, reste 9 » parce qu'il gardait les 5 PM d'avant le sort.
    /// </summary>
    [Collection("JournalCombats")]
    public class JournalPmGagnesTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "journal-pm-" + Guid.NewGuid().ToString("N"));
        private readonly MagasinCombats _magasin;

        public JournalPmGagnesTests()
        {
            _magasin = new MagasinCombats(Path.Combine(_dossier, "combats.db"), Path.Combine(_dossier, "archives"));
            JournalCombats.Brancher(_magasin, new EcrivainCombats(direct: true));
        }

        public void Dispose()
        {
            JournalCombats.Debrancher();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch { }
        }

        private static JsonElement Donnees(Evenement e) => JsonDocument.Parse(e.Donnees).RootElement;

        private static int[] Paire(JsonElement e, string cle) => e.GetProperty(cle).EnumerateArray().Select(x => x.GetInt32()).ToArray();

        private static (FightInstance, Fighter) Combat(long id)
        {
            var fight = new FightInstance(id, 1, 1);
            var joueur = new Fighter
            {
                Id = 4300, Name = "Essai", Level = 200, CellId = 10, MaxHP = 5000, CurrentHP = 5000,
                MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6,
            };
            var commandant = new Fighter
            {
                Id = -1, Name = "Commandant", IsMonster = true, MonsterId = 8192, Level = 200, CellId = 118,
                MaxHP = 8200, CurrentHP = 8200, MaxAP = 13, CurrentAP = 13, MaxMP = 5, CurrentMP = 5,
            };
            fight.AddPlayer(joueur);
            fight.AddMonster(commandant);
            return (fight, commandant);
        }

        [Fact]
        public void Des_PM_gagnes_par_un_sort_puis_une_marche_se_notent_gain_puis_cout()
        {
            var (fight, commandant) = Combat(990841);
            FightEvents.AvisarEmpieza(fight);
            long n = JournalCombats.NumeroDe(fight);

            FightEvents.AvisarEmpiezaTurno(fight, commandant);
            commandant.CurrentAP -= 4;
            FightEvents.AvisarLanzaMonstruo(fight, commandant, new Lanzamiento(31583, 1, 118, -1, false, 4));
            commandant.CurrentMP += 7;                   // CouRRRrrrage : 7 alliés vivants
            commandant.CurrentMP -= 3;
            commandant.MoverA(105);
            FightEvents.AvisarCamina(fight, commandant, new[] { 118, 132, 119, 105 });
            FightEvents.AvisarAcabaTurno(fight, commandant);
            FightEvents.AvisarAcaba(fight, false);

            var j = _magasin.Journal(n).ToList();
            var marche = Donnees(j.Single(e => e.Genre == "deplacement"));
            Assert.Equal(new[] { 12, 9 }, Paire(marche, "pm"));

            int iMarche = j.FindIndex(e => e.Genre == "deplacement");
            var effets = j[iMarche - 1];
            Assert.Equal("effets", effets.Genre);
            var lui = Donnees(effets).EnumerateArray().Single(x => x.GetProperty("id").GetInt64() == -1);
            Assert.Equal(new[] { 5, 12 }, Paire(lui, "pm"));
        }

        [Fact]
        public void Une_marche_sans_gain_avant_reste_comme_avant()
        {
            var (fight, commandant) = Combat(990842);
            FightEvents.AvisarEmpieza(fight);
            long n = JournalCombats.NumeroDe(fight);

            FightEvents.AvisarEmpiezaTurno(fight, commandant);
            commandant.CurrentMP -= 2;
            commandant.MoverA(105);
            FightEvents.AvisarCamina(fight, commandant, new[] { 118, 132, 105 });
            // Une perte en route (placage) reste dans la ligne de la marche : 5 → 1 pour 2 pas.
            commandant.CurrentMP -= 2;
            commandant.MoverA(120);
            FightEvents.AvisarCamina(fight, commandant, new[] { 105, 119, 120 });
            FightEvents.AvisarAcaba(fight, false);

            var marches = _magasin.Journal(n).Where(e => e.Genre == "deplacement").Select(Donnees).ToList();
            Assert.Equal(new[] { 5, 3 }, Paire(marches[0], "pm"));
            Assert.Equal(new[] { 3, 1 }, Paire(marches[1], "pm"));
        }

        [Fact]
        public void Les_pas_faits_d_une_marche_coupee_net_sont_zero()
        {
            var f = new Fighter { Id = 1, CellId = 300 };
            Assert.Equal(0, JournalCombats.PasFaits(f, new[] { 300, 301, 302 }));
            f.CellId = 302;
            Assert.Equal(2, JournalCombats.PasFaits(f, new[] { 300, 301, 302 }));
            Assert.Equal(0, JournalCombats.PasFaits(f, new[] { 302 }));
        }
    }
}
