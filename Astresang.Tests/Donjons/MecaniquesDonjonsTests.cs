using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Donjons
{
    /// <summary>
    /// Étape D1b-58 : les mécaniques des donjons qui butaient sur le moteur des effets.
    /// </summary>
    public class MecaniquesDonjonsTests
    {
        private static Fighter Monstre(int modele, int equipe = 1) => new()
        {
            Id = -modele, TeamId = equipe, IsMonster = true, MonsterId = modele, MaxHP = 100, CurrentHP = 100,
        };

        private const string MasqueOrukam = "a,A,*F6467,*F6501,*F6594,*F6599";

        /// <summary>
        /// Plusieurs « *F » (le lanceur est tel monstre) sont des alternatives : un lanceur ne peut pas
        /// être quatre monstres à la fois. Lus comme « tous », le Lotus d'Orukam et d'Imagiro (18418,
        /// 18457) n'appelait jamais l'homologue qui achève le monstre à 10 % : donjons impossibles.
        /// </summary>
        [Theory]
        [InlineData(6467, true)]   // Imushin
        [InlineData(6501, true)]   // Imushin brutal
        [InlineData(6599, true)]
        [InlineData(6468, false)]  // Imorok : pas sa ligne
        public void Plusieurs_etoile_F_sont_des_alternatives(int lanceur, bool passe)
        {
            Assert.Equal(passe, EffectEngine.CasterQualifies(Monstre(lanceur), MasqueOrukam));
        }

        [Fact]
        public void Un_joueur_ne_passe_pas_un_masque_etoile_F()
        {
            var joueur = new Fighter { Id = 1, TeamId = 0, MaxHP = 100, CurrentHP = 100 };
            Assert.False(EffectEngine.CasterQualifies(joueur, MasqueOrukam));
        }

        /// <summary>Un seul « *F » et les autres conditions étoilées gardent leur sens.</summary>
        [Fact]
        public void Un_seul_etoile_F_et_les_etats_restent_des_conditions()
        {
            Assert.True(EffectEngine.CasterQualifies(Monstre(3725), "a,*F3725"));
            Assert.False(EffectEngine.CasterQualifies(Monstre(3726), "a,*F3725"));

            var avecEtat = Monstre(6467);
            avecEtat.Buffs.PonerEstado(198);
            Assert.True(EffectEngine.CasterQualifies(avecEtat, "a,*F6467,*F6501,*E198"));
            Assert.False(EffectEngine.CasterQualifies(Monstre(6467), "a,*F6467,*F6501,*E198"));
        }

        /// <summary>Même règle pour les masques des déclencheurs (« EK:a,F2992,F2993 »).</summary>
        [Fact]
        public void Plusieurs_F_d_un_declencheur_sont_des_alternatives()
        {
            var qui = Monstre(1);
            Assert.True(EffectEngine.CumpleLaMascara(qui, Monstre(2993), "a,F2992,F2993"));
            Assert.False(EffectEngine.CumpleLaMascara(qui, Monstre(2994), "a,F2992,F2993"));
        }

        /// <summary>
        /// Les vraies lignes du sort 18418 : chaque monstre d'Orukam appelle son seul homologue (une
        /// ligne 181 sur cinq passe), Imushin brutal compris.
        /// </summary>
        [Theory]
        [InlineData(6467, 6491)]
        [InlineData(6501, 6491)]
        [InlineData(6468, 6495)]
        [InlineData(6471, 6493)]
        public void Le_Lotus_d_Orukam_appelle_l_homologue_du_lanceur(int lanceur, int homologue)
        {
            var lignes = SpellEffects.De(18418, 1).Where(r => r.EffectId == 181).ToList();
            Assert.Equal(5, lignes.Count);

            var passent = lignes.Where(r => EffectEngine.CasterQualifies(Monstre(lanceur), r.TargetMask)).ToList();
            Assert.Equal(homologue, Assert.Single(passent).DiceNum);
        }

        /// <summary>
        /// La Bonbombe de la Cour Sombre (sort 4690) porte « 141 sur TE, délai 1 » : elle n'éclate
        /// qu'à la fin de son DEUXIÈME tour, quand son invocateur en a une deuxième sur le terrain
        /// (guide). Tenue comme attitude sans ronde, son délai n'était jamais lu : une seule bombe
        /// tuait le joueur en ligne à la fin de son premier tour.
        /// </summary>
        [Fact]
        public void La_Bonbombe_n_eclate_pas_a_la_fin_de_son_premier_tour()
        {
            var combat = new FightInstance(1, 1);
            var joueur = new Fighter { Id = 1, TeamId = 0, CellId = 100, MaxHP = 1000, CurrentHP = 1000 };
            var bombe = new Fighter { Id = -5, TeamId = 0, CellId = 128, IsMonster = true, MonsterId = 3725, MaxHP = 1, CurrentHP = 1 };
            var reine = new Fighter { Id = -1, TeamId = 1, CellId = 300, IsMonster = true, MonsterId = 3726, MaxHP = 1000, CurrentHP = 1000 };
            combat.AddPlayer(joueur); combat.AddPlayer(bombe); combat.AddOpponent(reine);

            bombe.Buffs.PonerActitud(4690);
            bombe.Buffs.MarcarRondaDeActitud(4690, 3);
            Assert.Equal(3, bombe.Buffs.RondaDeActitud(4690));

            bool Eclate(int ronda) => EffectEngine.Resolver(combat, bombe, 4690, 1, bombe, EffectEngine.AlAcabarElTurno, ronda,
                                                            armar: false, rondaDelEnganche: bombe.Buffs.RondaDeActitud(4690))
                                                   .Any(o => o.Efecto?.EffectId == 141);

            Assert.False(Eclate(3));
            Assert.True(Eclate(4));
        }

        /// <summary>Une attitude sans ronde marquée (objet, passif de classe) garde l'ancien sens.</summary>
        [Fact]
        public void Une_attitude_sans_ronde_n_a_pas_de_ronde()
        {
            var b = new Buffs();
            b.PonerActitud(4690);
            Assert.Equal(-1, b.RondaDeActitud(4690));
            b.MarcarRondaDeActitud(4690, 2);
            b.Vaciar();
            Assert.Equal(-1, b.RondaDeActitud(4690));
        }
    }
}
