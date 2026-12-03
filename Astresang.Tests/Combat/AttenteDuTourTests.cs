using System;
using System.Linq;
using Astresang.Server.Ajouts.Combat;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-111 : à la Mémoire d'Orukam, le combat à vagues se figeait à la ronde 3 (vu trois fois par le bot,
    /// D1a-82). L'échéance du sort 18516 du Roi Imagami (grade 2, effet 2023) active les glyphes-auras de tout le
    /// monde au début du tour du joueur ; chaque déclenchement ouvrait une séquence « glyphe » au nom de celui qui
    /// était dessus, celle du joueur DANS sa propre séquence d'action. Le jeu n'a plus jamais accusé ce tour (aucun
    /// jti, aucun jwz) et le serveur attendait sans fin.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class AttenteDuTourTests : IDisposable
    {
        private readonly ServiceReglages _reglages;

        public AttenteDuTourTests()
        {
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
        }

        public void Dispose() => ReglagesServeur.Remplacer(null);

        private static FightInstance Combat(long numero = 1021)
        {
            var combat = new FightInstance(numero, 211551232);
            combat.AddPlayer(new Fighter { Id = 13825562, TeamId = 0, CellId = 283, MaxHP = 1000, CurrentHP = 1000, Initiative = 900 });
            combat.AddOpponent(new Fighter { Id = -1, TeamId = 1, CellId = 297, IsMonster = true, MonsterId = 6472, MaxHP = 1000, CurrentHP = 1000 });
            combat.StartFight();
            return combat;
        }

        [Fact]
        public void Les_reglages_sont_declares_avec_leur_valeur_de_depart()
        {
            Assert.Equal(30, AttenteDuTour.DelaiSecondes);
            Assert.True(AttenteDuTour.ActivationSansSequence);
        }

        [Fact]
        public void Un_tour_pas_encore_confirme_attend()
        {
            var c = Combat();
            var qui = c.CurrentFighter!;
            Assert.True(FightHandler.SigueEsperando(c, c.FightId, c.RoundNumber, c.CurrentTurnIndex, qui.Id));
        }

        [Fact]
        public void Un_tour_confirme_par_le_jeu_n_attend_plus()
        {
            var c = Combat();
            var qui = c.CurrentFighter!;
            int ronda = c.RoundNumber, puesto = c.CurrentTurnIndex;
            Assert.True(c.AtenderElTurnoUnaVez(ronda, puesto));
            Assert.False(FightHandler.SigueEsperando(c, c.FightId, ronda, puesto, qui.Id));
        }

        [Fact]
        public void Le_tour_d_un_autre_ou_un_autre_combat_n_est_pas_touche()
        {
            var c = Combat();
            var qui = c.CurrentFighter!;
            int ronda = c.RoundNumber, puesto = c.CurrentTurnIndex;
            Assert.False(FightHandler.SigueEsperando(c, c.FightId + 1, ronda, puesto, qui.Id));
            Assert.False(FightHandler.SigueEsperando(c, c.FightId, ronda + 1, puesto, qui.Id));

            c.AtenderElTurnoUnaVez(ronda, puesto);
            c.NextTurn();
            Assert.False(FightHandler.SigueEsperando(c, c.FightId, ronda, puesto, qui.Id));
        }

        [Fact]
        public void Un_combat_fini_n_attend_plus()
        {
            var c = Combat();
            var qui = c.CurrentFighter!;
            foreach (var m in c.Rojo) m.CurrentHP = 0;
            c.CheckFightEnd();
            Assert.False(FightHandler.SigueEsperando(c, c.FightId, c.RoundNumber, c.CurrentTurnIndex, qui.Id));
        }

        [Fact]
        public void Un_glyphe_active_par_un_sort_n_ouvre_pas_sa_propre_sequence()
        {
            Assert.True(FightHandler.GlifoConSecuenciaPropia(activado: false));   // début de tour, pas dessus
            Assert.False(FightHandler.GlifoConSecuenciaPropia(activado: true));   // 2023 ou 1026

            Assert.True(_reglages.Changer(ReglagesAttenteDuTour.Activation, "false", "test").Ok);
            Assert.True(FightHandler.GlifoConSecuenciaPropia(activado: true));    // l'ancienne forme, si on la veut
        }

        [Fact]
        public void Le_delai_zero_rend_l_attente_sans_fin()
        {
            Assert.True(_reglages.Changer(ReglagesAttenteDuTour.Delai, "0", "test").Ok);
            Assert.Equal(0, AttenteDuTour.DelaiSecondes);
        }

        /// <summary>
        /// La famille (essais\famille.py) : les sorts des combats à vagues qui activent les glyphes ou runes posés
        /// au tour suivant. Orukam (18516) et Imagiro (18494) posent leurs glyphes-auras puis, une ronde plus tard,
        /// les activent : c'est ce geste qui passe désormais sans séquence propre.
        /// </summary>
        [Theory]
        [InlineData(18516, 1, 2)]   // Roi Imagami, Mémoire d'Orukam : grade 1 relance le grade 2 une ronde plus tard
        [InlineData(18494, 1, 3)]   // Souvenir d'Imagiro : grade 1 relance le grade 3 une ronde plus tard
        public void Les_rois_imagami_activent_leurs_glyphes_une_ronde_plus_tard(int sort, int grade, int gradeActive)
        {
            var relance = SpellEffects.De(sort, grade).Single(e => e.Delay == 1);
            Assert.Equal(sort, relance.DiceNum);
            Assert.Equal(gradeActive, relance.DiceSide);
            Assert.Contains(SpellEffects.De(sort, gradeActive), e => e.EffectId == EffectEngine.ActivaLasRunas);
        }
    }
}
