using Astresang.Server.Handlers;
using Astresang.Server.Journaux.Combats;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Journaux.Combats
{
    public sealed class BancEffetsSortTests
    {
        [Fact]
        public void PayerLeSortEtCompterLeLancerNeSontPasDesEffets()
        {
            const int sort = 12;
            var combat = new FightInstance(1, 1);
            var lanceur = new Fighter { Id = 1, CurrentAP = 8, MaxAP = 8 };
            combat.AddPlayer(lanceur);
            var avant = BancEffetsSort.Empreinte(combat, lanceur.Id, sort);
            lanceur.CurrentAP -= 3;
            lanceur.Recarga[sort] = 4;
            lanceur.LanzadosEsteTurno[sort] = 1;
            Assert.Empty(BancEffetsSort.Ecarts(avant, BancEffetsSort.Empreinte(combat, lanceur.Id, sort, cout: 3)));

            lanceur.CurrentAP += 2;
            Assert.Contains("PA 10/8", Assert.Single(BancEffetsSort.Ecarts(avant,
                BancEffetsSort.Empreinte(combat, lanceur.Id, sort, cout: 3))));
        }

        [Fact]
        public void UnBonusUnDeclencheurEtUneMarquePeuventChangerSansChangerDeNombre()
        {
            var combat = new FightInstance(1, 1);
            var lanceur = new Fighter { Id = 1, CurrentHP = 100, MaxHP = 100 };
            combat.AddPlayer(lanceur);
            var buff = lanceur.Buffs.Poner(new Buff { EffectId = 118, Cuanto = 5 }, combat.SiguienteEmbrujo);
            lanceur.Buffs.ArmarFilas(12, 1, 3, lanceur.Id, 1, new[] { 20 });
            var marque = new Glifo(lanceur.Id, new[] { 13 }, 12, 1, 0, 3, "A", Disparo.AlPisar) { Id = 1 };
            combat.Glifos.Add(marque);
            var avant = BancEffetsSort.Empreinte(combat, lanceur.Id, 12);

            buff.Cuanto = 7;
            lanceur.Buffs.ActiveSpells[0].Filas.Add(24);
            marque.Casillas.Add(14);
            var ecarts = BancEffetsSort.Ecarts(avant, BancEffetsSort.Empreinte(combat, lanceur.Id, 12)).ToArray();
            Assert.Equal(3, ecarts.Length);
            Assert.Contains(ecarts, e => e.Contains("envoûtements") && e.Contains("× 7"));
            Assert.Contains(ecarts, e => e.Contains("lignes [20 24]"));
            Assert.Contains(ecarts, e => e.Contains("cases [13 14]"));
        }

        [Fact]
        public void LesRetraitsEtDegatsSontAttribuesAuLancerDuBonCombat()
        {
            const int sort = 12;
            var combat = new FightInstance(1, 1);
            var autreCombat = new FightInstance(2, 1);
            var lanceur = new Fighter { Id = 1 };
            combat.AddPlayer(lanceur);
            using var observation = new BancEffetsSort(combat, lanceur, sort);
            var lancer = new Lanzamiento(sort, 1, 300, -1, false, 0);
            var retrait = new RetiroDePuntos(-1, lanceur.Id, 101, 1, 2, sort);
            FightEvents.AvisarLanzaConducta(combat, lanceur, lancer with { Origen = "conduite" });
            FightEvents.AvisarLanza(autreCombat, lanceur, lancer);
            FightEvents.AvisarRetiraPuntos(combat, retrait);
            Assert.Null(observation.Lancer);
            Assert.Empty(observation.Effets);

            FightEvents.AvisarLanza(combat, lanceur, lancer);
            FightEvents.AvisarRetiraPuntos(autreCombat, retrait);
            FightEvents.AvisarRetiraPuntos(combat, retrait with { Autor = -1 });
            FightEvents.AvisarRetiraPuntos(combat, retrait with { Cuanto = 0 });
            FightEvents.AvisarRetiraPuntos(combat, retrait);
            Assert.Equal(lancer, observation.Lancer);
            Assert.Contains("retrait", Assert.Single(observation.Effets));
        }
    }
}
