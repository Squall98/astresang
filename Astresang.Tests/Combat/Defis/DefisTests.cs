using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;
using W = Astresang.Server.Handlers.ChallengeWatcher;

namespace Astresang.Tests.Combat.Defis
{
    /// <summary>
    /// Les défis d'Astresang (D1a-27) : le tableau du cahier, ce qui se propose à qui, le choix à la
    /// fin du délai, et ce qui fait rater ou non chaque défi (S10.55, S10.57).
    /// </summary>
    [Collection("Défis")]   // la table des défis est commune (Initialize) : jamais en même temps que DefisBossTests
    public sealed class DefisTests : IDisposable
    {
        private readonly TcpListener _ecoute;
        private readonly TcpClient _client;
        private readonly TcpClient _serveur;
        private readonly NetworkStream _stream;

        public DefisTests()
        {
            _ecoute = new TcpListener(IPAddress.Loopback, 0);
            _ecoute.Start();
            _client = new TcpClient();
            _client.Connect((IPEndPoint)_ecoute.LocalEndpoint);
            _serveur = _ecoute.AcceptTcpClient();
            _stream = _serveur.GetStream();
        }

        public void Dispose()
        {
            _stream.Dispose();
            _serveur.Dispose();
            _client.Dispose();
            _ecoute.Stop();
        }

        private static Fighter Combattant(long id, int team, int cell, long invocateur = 0) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, Invocador = invocateur,
        };

        private static int Voisine(int cell, int laquelle = 0) => MapGeometry.GetNeighbors(cell).ElementAt(laquelle);

        /// <summary>Un combat : le joueur (10) en 300, le monstre A à son contact, B et C loin, et les défis donnés.</summary>
        private static (FightInstance Fight, Fighter Joueur, Fighter A, Fighter B, Fighter C) Combat(params int[] defis)
        {
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, 300);
            var a = Combattant(-1, 1, Voisine(300));
            var b = Combattant(-2, 1, 200);
            var c = Combattant(-3, 1, 100);
            fight.AddPlayer(joueur);
            fight.AddOpponent(a); fight.AddOpponent(b); fight.AddOpponent(c);
            foreach (int defi in defis) fight.ChallengesFixed.Add((defi, 10, 5));
            return (fight, joueur, a, b, c);
        }

        private static bool Rate(FightInstance fight, int defi) => fight.ChallengesBroken.Contains(defi);

        private static void Tue(Fighter f) => f.TakeDamage(f.CurrentHP);

        // ─── Le tableau du cahier ───────────────────────────────────────────────────

        [Fact]
        public void Le_tableau_de_depart_est_celui_du_cahier()
        {
            var t = Challenges.LeerBonus(ReglagesDefis.BonusDeDepart)!;

            Assert.Equal(15, t.Count);
            Assert.Equal(new Challenges.Bonus(40, 15), t[W.Estatua]);
            Assert.Equal(new Challenges.Bonus(25, 10), t[W.Prudente]);
            Assert.Equal(new Challenges.Bonus(25, 10), t[W.Anacoreta]);
            Assert.Equal(new Challenges.Bonus(25, 10), t[W.Pegajoso]);
            Assert.Equal(new Challenges.Bonus(25, 25), t[W.Versatil]);
            Assert.Equal(new Challenges.Bonus(15, 10), t[W.Zombi]);
            Assert.Equal(new Challenges.Bonus(15, 10), t[W.Nomada]);
            Assert.Equal(new Challenges.Bonus(25, 25), t[W.Superviviente]);
            Assert.Equal(new Challenges.Bonus(15, 15), t[W.Primero]);
            Assert.Equal(new Challenges.Bonus(15, 15), t[W.Ultimo]);
            Assert.Equal(new Challenges.Bonus(20, 20), t[W.Elitista]);
            Assert.Equal(new Challenges.Bonus(30, 30), t[W.Focalizacion]);
            Assert.Equal(new Challenges.Bonus(25, 10), t[W.Audaz]);
            Assert.Equal(new Challenges.Bonus(5, 5), t[W.Barbaro]);
            Assert.Equal(new Challenges.Bonus(60, 60), t[W.Intocable]);
            Assert.All(t.Keys, id => Assert.Contains(id, W.Watched));
        }

        [Theory]
        [InlineData("2:40")]
        [InlineData("2:40/x")]
        [InlineData("2:40/15;2:10/10")]
        [InlineData("0:1/1")]
        [InlineData("2:5000/1")]
        public void Un_tableau_mal_ecrit_est_refuse(string texte)
            => Assert.Null(Challenges.LeerBonus(texte));

        [Fact]
        public void Le_reglage_refuse_un_tableau_mal_ecrit()
        {
            var reglage = new ReglagesDefis().Declarer().Single(r => r.Cle == ReglagesDefis.Bonus);
            Assert.NotNull(reglage.Verifier!("2:40/15"));
            Assert.Null(reglage.Verifier!("2:40"));
        }

        [Fact]
        public void Le_cable_porte_l_xp_et_le_butin_a_part()
        {
            var champs = ProtoMessage.Parse(Astresang.Server.Network.FightProtocol.BuildChallenge(2, 40, 15)).Fields;
            Assert.Equal(15, champs.Single(c => c.FieldNumber == 1).VarIntValue);
            Assert.Equal(2, champs.Single(c => c.FieldNumber == 2).VarIntValue);
            Assert.Equal(40, champs.Single(c => c.FieldNumber == 4).VarIntValue);
        }

        // ─── Ce qui se propose à qui ────────────────────────────────────────────────

        private static Challenges.Challenge Defi(string activation, int niveau = 4) =>
            new() { Id = 1, Activation = activation, MinGroupLevel = niveau };

        [Fact]
        public void Seul_on_ne_propose_pas_ce_qui_demande_un_allie()
        {
            var collant = Defi("GN>1,0&GL>4,0");
            Assert.False(collant.Fits(50, 1, 3));
            Assert.True(collant.Fits(50, 2, 3));
        }

        [Fact]
        public void Contre_un_seul_monstre_on_ne_propose_pas_ce_qui_en_demande_plusieurs()
        {
            var premier = Defi("GL>4,0&GN>1,1");
            Assert.False(premier.Fits(50, 1, 1));
            Assert.True(premier.Fits(50, 1, 2));
        }

        [Fact]
        public void Le_seuil_de_niveau_du_groupe_compte_toujours()
        {
            Assert.False(Defi("GL>4,0").Fits(4, 1, 1));
            Assert.True(Defi("GL>4,0").Fits(5, 1, 1));
        }

        [Fact]
        public void Un_defi_de_donjon_ou_de_monstre_ne_se_propose_jamais()
        {
            Assert.False(new Challenges.Challenge { Activation = "GL>4,0", MinGroupLevel = 4, DungeonOnly = true }.Fits(50, 1, 1));
            Assert.False(new Challenges.Challenge { Activation = "GL>4,0", MinGroupLevel = 4, Monsters = new[] { 1 } }.Fits(50, 1, 1));
        }

        [Fact]
        public void Par_defaut_un_hors_donjon_deux_en_donjon_quinze_secondes()
        {
            var s = ReglagesServeur.Actuel;
            Assert.Equal(1, s.Entier(ReglagesDefis.HorsDonjon));
            Assert.Equal(2, s.Entier(ReglagesDefis.EnDonjon));
            Assert.Equal(15, s.Entier(ReglagesDefis.DureeChoix));
            Assert.True(s.Booleen(ReglagesDefis.Imposes));   // DV.129 : allumés, comme l'officiel
        }

        // ─── La fin du délai ────────────────────────────────────────────────────────

        [Fact]
        public void A_la_fin_du_delai_ce_qui_est_marque_passe()
        {
            var (fight, _, _, _, _) = Combat();
            fight.ChallengesOffered.AddRange(new[] { 2, 6 });
            fight.ChallengeMarked = 6;
            Assert.Equal(6, ChallengeHandler.LoQueVaAlVencer(fight, new Random(1)));
        }

        [Fact]
        public void Sans_rien_de_marque_le_hasard_choisit_parmi_les_deux()
        {
            var (fight, _, _, _, _) = Combat();
            fight.ChallengesOffered.AddRange(new[] { 2, 6 });
            var vus = Enumerable.Range(0, 100)
                .Select(i => ChallengeHandler.LoQueVaAlVencer(fight, new Random(i)))
                .ToHashSet();
            Assert.Equal(new HashSet<int> { 2, 6 }, vus);
        }

        [Fact]
        public async Task Le_delai_d_une_ancienne_proposition_ne_fait_rien()
        {
            var (fight, _, _, _, _) = Combat();
            fight.ChallengesToPick = 1;
            fight.ChallengesOffered.AddRange(new[] { 2, 6 });
            fight.ChallengeProposal = 3;

            await ChallengeHandler.ProposalExpiredAsync(_stream, fight, 2);

            Assert.Empty(fight.ChallengesFixed);
            Assert.Equal(2, fight.ChallengesOffered.Count);
        }

        // ─── Défis de cible et dégâts automatiques [S10.57] ─────────────────────────

        public static IEnumerable<object[]> Automatiques() => new[]
        {
            new object[] { DamageSource.Poison }, new object[] { DamageSource.Reaction },
            new object[] { DamageSource.Splash }, new object[] { DamageSource.Share },
            new object[] { DamageSource.Reflection },
        };

        [Fact]
        public async Task Premier_tenu_si_le_designe_tombe_d_abord_meme_avec_d_autres_morts_apres()
        {
            var (fight, joueur, a, b, _) = Combat(W.Primero);
            fight.ChallengeTargets[W.Primero] = a.Id;

            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Tue(b); await W.DiedAsync(_stream, fight, b, joueur);

            Assert.False(Rate(fight, W.Primero));
        }

        [Fact]
        public async Task Premier_rate_si_un_autre_tombe_d_abord_de_la_main_du_joueur()
        {
            var (fight, joueur, a, b, _) = Combat(W.Primero);
            fight.ChallengeTargets[W.Primero] = a.Id;

            Tue(b); await W.DiedAsync(_stream, fight, b, joueur);

            Assert.True(Rate(fight, W.Primero));
        }

        [Theory]
        [MemberData(nameof(Automatiques))]
        public async Task Premier_tenu_si_un_autre_tombe_sous_un_degat_automatique(DamageSource origine)
        {
            var (fight, joueur, a, b, _) = Combat(W.Primero);
            fight.ChallengeTargets[W.Primero] = a.Id;

            Tue(b); await W.DiedAsync(_stream, fight, b, joueur, origine);

            Assert.False(Rate(fight, W.Primero));
        }

        [Fact]
        public async Task Une_invocation_ennemie_ne_compte_pas_dans_l_ordre()
        {
            var (fight, joueur, a, b, _) = Combat(W.Primero);
            fight.ChallengeTargets[W.Primero] = a.Id;
            var invoque = Combattant(-9, 1, 50, invocateur: b.Id);
            fight.AddOpponent(invoque);

            Tue(invoque); await W.DiedAsync(_stream, fight, invoque, joueur);

            Assert.False(Rate(fight, W.Primero));
        }

        [Fact]
        public async Task Un_monstre_qui_se_tue_seul_ne_fait_rien_rater()
        {
            var (fight, _, a, b, _) = Combat(W.Primero, W.Barbaro);
            fight.ChallengeTargets[W.Primero] = a.Id;

            Tue(b); await W.DiedAsync(_stream, fight, b, b);

            Assert.False(Rate(fight, W.Primero));
            Assert.False(Rate(fight, W.Barbaro));
        }

        [Fact]
        public async Task Dernier_rate_si_le_designe_tombe_avant_les_autres()
        {
            var (fight, joueur, a, _, _) = Combat(W.Ultimo);
            fight.ChallengeTargets[W.Ultimo] = a.Id;

            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);

            Assert.True(Rate(fight, W.Ultimo));
        }

        [Theory]
        [MemberData(nameof(Automatiques))]
        public async Task Dernier_tenu_si_le_designe_tombe_sous_un_degat_automatique(DamageSource origine)
        {
            var (fight, joueur, a, _, _) = Combat(W.Ultimo);
            fight.ChallengeTargets[W.Ultimo] = a.Id;

            Tue(a); await W.DiedAsync(_stream, fight, a, joueur, origine);

            Assert.False(Rate(fight, W.Ultimo));
        }

        [Fact]
        public async Task Dernier_tenu_s_il_ne_reste_que_des_invocations()
        {
            var (fight, joueur, a, b, c) = Combat(W.Ultimo);
            fight.ChallengeTargets[W.Ultimo] = a.Id;
            fight.AddOpponent(Combattant(-9, 1, 50, invocateur: a.Id));
            Tue(b); await W.DiedAsync(_stream, fight, b, joueur);
            Tue(c); await W.DiedAsync(_stream, fight, c, joueur);

            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);

            Assert.False(Rate(fight, W.Ultimo));
        }

        [Fact]
        public async Task Focus_rate_en_touchant_un_autre_monstre_avant_d_achever()
        {
            var (fight, joueur, a, b, _) = Combat(W.Focalizacion);

            await W.DamagedAsync(_stream, fight, a, 10, joueur, 2, DamageSource.Direct);
            await W.DamagedAsync(_stream, fight, a, 10, joueur, 2, DamageSource.Direct);
            Assert.False(Rate(fight, W.Focalizacion));

            await W.DamagedAsync(_stream, fight, b, 10, joueur, 2, DamageSource.Direct);
            Assert.True(Rate(fight, W.Focalizacion));
        }

        [Fact]
        public async Task Focus_tenu_une_fois_le_premier_acheve()
        {
            var (fight, joueur, a, b, _) = Combat(W.Focalizacion);

            await W.DamagedAsync(_stream, fight, a, 10, joueur, 2, DamageSource.Direct);
            Tue(a);
            await W.DamagedAsync(_stream, fight, b, 10, joueur, 2, DamageSource.Direct);

            Assert.False(Rate(fight, W.Focalizacion));
        }

        [Theory]
        [MemberData(nameof(Automatiques))]
        public async Task Focus_et_Elitiste_tenus_sous_les_degats_automatiques(DamageSource origine)
        {
            var (fight, joueur, a, b, _) = Combat(W.Focalizacion, W.Elitista);
            fight.ChallengeTargets[W.Elitista] = a.Id;

            await W.DamagedAsync(_stream, fight, a, 10, joueur, 2, DamageSource.Direct);
            await W.DamagedAsync(_stream, fight, b, 10, joueur, 2, origine);

            Assert.False(Rate(fight, W.Focalizacion));
            Assert.False(Rate(fight, W.Elitista));
        }

        [Fact]
        public async Task Le_choc_d_une_poussee_ne_fait_pas_rater_Focus()
        {
            var (fight, joueur, a, b, _) = Combat(W.Focalizacion);

            await W.DamagedAsync(_stream, fight, a, 10, joueur, 2, DamageSource.Direct);
            await W.DamagedAsync(_stream, fight, b, 10, joueur, -1, DamageSource.Collision);

            Assert.False(Rate(fight, W.Focalizacion));
        }

        [Fact]
        public async Task Elitiste_rate_en_touchant_un_autre_que_le_designe_et_pas_apres_sa_mort()
        {
            var (fight, joueur, a, b, _) = Combat(W.Elitista);
            fight.ChallengeTargets[W.Elitista] = a.Id;

            await W.DamagedAsync(_stream, fight, a, 10, joueur, 2, DamageSource.Direct);
            Assert.False(Rate(fight, W.Elitista));

            await W.DamagedAsync(_stream, fight, b, 10, joueur, 2, DamageSource.Direct);
            Assert.True(Rate(fight, W.Elitista));

            var (autre, j2, a2, b2, _) = Combat(W.Elitista);
            autre.ChallengeTargets[W.Elitista] = a2.Id;
            Tue(a2);
            await W.DamagedAsync(_stream, autre, b2, 10, j2, 2, DamageSource.Direct);
            Assert.False(Rate(autre, W.Elitista));
        }

        [Fact]
        public async Task Un_coup_intercepte_se_juge_sur_celui_qui_etait_vise()
        {
            var (fight, joueur, a, b, _) = Combat(W.Focalizacion);

            // Le joueur vise A ; B se met devant : c'est toujours A qu'il attaque.
            await W.AttackedAsync(_stream, fight, joueur, a, DamageSource.Direct);
            await W.DamagedAsync(_stream, fight, b, 10, joueur, 2, DamageSource.Direct, interceptado: true);
            await W.AttackedAsync(_stream, fight, joueur, a, DamageSource.Direct);

            Assert.False(Rate(fight, W.Focalizacion));
            Assert.Equal(a.Id, fight.ChallengeFocus);
        }

        // ─── Par le vrai moteur : le coup, puis la mort ──────────────────────────────

        private static Astresang.Server.Managers.SpellEffect Fort() =>
            new() { EffectId = 99, EffectUid = 1, DiceNum = 5000, TargetMask = "A", Triggers = "I" };

        [Theory]
        [MemberData(nameof(Automatiques))]
        public async Task Un_monstre_acheve_par_le_moteur_sous_un_degat_automatique_ne_fait_pas_rater(DamageSource origine)
        {
            var (fight, joueur, a, b, _) = Combat(W.Primero, W.Focalizacion, W.Elitista);
            fight.ChallengeTargets[W.Primero] = a.Id;
            fight.ChallengeTargets[W.Elitista] = a.Id;
            fight.ChallengeFocus = a.Id;

            await FightHandler.UnGolpeAsync(_stream, fight, joueur, 1, Fort(), 2, b, 5000, 0, false, origen: origine);

            Assert.False(b.IsAlive);
            Assert.False(Rate(fight, W.Primero));
            Assert.False(Rate(fight, W.Focalizacion));
            Assert.False(Rate(fight, W.Elitista));
        }

        [Fact]
        public async Task Un_monstre_acheve_par_le_moteur_d_un_coup_direct_fait_rater()
        {
            var (fight, joueur, a, b, _) = Combat(W.Primero, W.Focalizacion, W.Elitista);
            fight.ChallengeTargets[W.Primero] = a.Id;
            fight.ChallengeTargets[W.Elitista] = a.Id;
            fight.ChallengeFocus = a.Id;

            await FightHandler.UnGolpeAsync(_stream, fight, joueur, 1, Fort(), 2, b, 5000, 0, false);

            Assert.False(b.IsAlive);
            Assert.True(Rate(fight, W.Primero));
            Assert.True(Rate(fight, W.Focalizacion));
            Assert.True(Rate(fight, W.Elitista));
        }

        [Fact]
        public async Task Un_coup_intercepte_par_le_moteur_reste_sur_la_cible_visee()
        {
            var (fight, joueur, a, b, _) = Combat(W.Focalizacion);
            fight.ChallengeFocus = a.Id;
            // Splitch's 765: B protects A, so B takes the blow aimed at A.
            EffectEngine.ResolveEffects(fight, b, 6221, 1, a, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new Astresang.Server.Managers.SpellEffect { EffectId = 765, EffectUid = 7, Duration = 2, TargetMask = "g", Triggers = "D" } },
                aimedCell: a.CellId);
            int vieA = a.CurrentHP, vieB = b.CurrentHP;

            await FightHandler.UnGolpeAsync(_stream, fight, joueur, 1, new Astresang.Server.Managers.SpellEffect { EffectId = 99, EffectUid = 1, DiceNum = 30, TargetMask = "A", Triggers = "I" }, 2, a, 30, 0, false);

            Assert.Equal(vieA, a.CurrentHP);
            Assert.True(b.CurrentHP < vieB);
            Assert.False(Rate(fight, W.Focalizacion));
        }

        // ─── Barbare et Intouchable, revus [S10.55] ─────────────────────────────────

        [Fact]
        public async Task Barbare_tenu_au_corps_a_corps_rate_a_distance()
        {
            var (fight, joueur, a, b, _) = Combat(W.Barbaro);
            Assert.Equal(1, MapGeometry.Distance(joueur.CellId, a.CellId));

            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Assert.False(Rate(fight, W.Barbaro));

            Tue(b); await W.DiedAsync(_stream, fight, b, joueur);
            Assert.True(Rate(fight, W.Barbaro));
        }

        [Fact]
        public async Task Barbare_rate_si_un_poison_acheve_meme_au_contact()
        {
            var (fight, joueur, a, _, _) = Combat(W.Barbaro);

            Tue(a); await W.DiedAsync(_stream, fight, a, joueur, DamageSource.Poison);

            Assert.True(Rate(fight, W.Barbaro));
        }

        [Fact]
        public async Task Barbare_rate_si_une_invocation_acheve()
        {
            var (fight, joueur, a, _, _) = Combat(W.Barbaro);
            var invoque = Combattant(11, 0, Voisine(a.CellId, 1), invocateur: joueur.Id);
            fight.AddPlayer(invoque);
            Assert.Equal(1, MapGeometry.Distance(invoque.CellId, a.CellId));

            Tue(a); await W.DiedAsync(_stream, fight, a, invoque);

            Assert.True(Rate(fight, W.Barbaro));
        }

        [Fact]
        public async Task Intouchable_ne_regarde_que_le_personnage()
        {
            var (fight, joueur, a, _, _) = Combat(W.Intocable);
            var invoque = Combattant(11, 0, 299, invocateur: joueur.Id);
            fight.AddPlayer(invoque);

            await W.DamagedAsync(_stream, fight, invoque, 10, a, 2, DamageSource.Direct);
            Assert.False(Rate(fight, W.Intocable));

            await W.DamagedAsync(_stream, fight, joueur, 1, a, 2, DamageSource.Poison);
            Assert.True(Rate(fight, W.Intocable));
        }

        [Fact]
        public async Task Intouchable_tenu_si_le_bouclier_prend_tout()
        {
            var (fight, joueur, a, _, _) = Combat(W.Intocable);

            await W.DamagedAsync(_stream, fight, joueur, 0, a, 2, DamageSource.Direct);

            Assert.False(Rate(fight, W.Intocable));
        }

        // ─── Défis de position ──────────────────────────────────────────────────────

        [Fact]
        public async Task Une_invocation_alliee_ne_fait_pas_rater_les_defis_de_position()
        {
            var (fight, joueur, _, _, _) = Combat(W.Estatua, W.Zombi);
            var invoque = Combattant(11, 0, 299, invocateur: joueur.Id);
            fight.AddPlayer(invoque);

            W.TurnStarted(fight, invoque);
            invoque.MoverA(250);
            await W.TurnEndedAsync(_stream, fight, invoque);

            Assert.False(Rate(fight, W.Estatua));
            Assert.False(Rate(fight, W.Zombi));
        }

        [Fact]
        public async Task Statue_rate_si_le_personnage_finit_ailleurs()
        {
            var (fight, joueur, _, _, _) = Combat(W.Estatua);

            W.TurnStarted(fight, joueur);
            joueur.MoverA(250);
            await W.TurnEndedAsync(_stream, fight, joueur);

            Assert.True(Rate(fight, W.Estatua));
        }

        [Fact]
        public async Task Nomade_rate_sur_un_tacle_meme_a_zero_PM()
        {
            var (fight, joueur, _, _, _) = Combat(W.Nomada);
            W.TurnStarted(fight, joueur);
            joueur.CurrentMP = 0;
            fight.TackledThisTurn = true;

            await W.TurnEndedAsync(_stream, fight, joueur);

            Assert.True(Rate(fight, W.Nomada));
        }

        [Fact]
        public async Task Nomade_tenu_a_zero_PM_sans_tacle_et_rate_s_il_en_reste()
        {
            var (fight, joueur, _, _, _) = Combat(W.Nomada);
            W.TurnStarted(fight, joueur);
            joueur.CurrentMP = 0;
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, W.Nomada));

            W.TurnStarted(fight, joueur);
            joueur.CurrentMP = 1;
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, W.Nomada));
        }

        [Fact]
        public async Task Anachorete_ne_regarde_que_les_autres_joueurs()
        {
            var (fight, joueur, _, _, _) = Combat(W.Anacoreta);
            var invoque = Combattant(11, 0, Voisine(300, 1), invocateur: joueur.Id);
            fight.AddPlayer(invoque);
            Assert.Equal(1, MapGeometry.Distance(joueur.CellId, invoque.CellId));

            W.TurnStarted(fight, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);

            Assert.False(Rate(fight, W.Anacoreta));
        }

        [Fact]
        public async Task Survivant_ne_regarde_pas_les_invocations()
        {
            var (fight, joueur, _, _, _) = Combat(W.Superviviente);
            var invoque = Combattant(11, 0, 299, invocateur: joueur.Id);
            fight.AddPlayer(invoque);

            await W.AllyDiedAsync(_stream, fight, invoque);
            Assert.False(Rate(fight, W.Superviviente));

            await W.AllyDiedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, W.Superviviente));
        }

        [Fact]
        public async Task Survivant_rate_quand_un_allie_abandonne()
        {
            // D1b-124 (rejeu à deux du 22/11) : le serveur donne la mort de celui qui abandonne au
            // jeu (jwe) ; le défi le comptait encore debout.
            var (fight, joueur, _, _, _) = Combat(W.Superviviente);
            var invoque = Combattant(11, 0, 299, invocateur: joueur.Id);
            fight.AddPlayer(invoque);

            W.AlAbandonar(fight, invoque, false);
            W.TurnStarted(fight, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, W.Superviviente));

            W.AlAbandonar(fight, joueur, false);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, W.Superviviente));
        }

        // ─── D1a-60 : un test pour chaque défi surveillé qui n'en avait pas ─────────

        private static int Decale(int cell, int dx, int dy)
        {
            var (x, y) = MapGeometry.CellToPoint(cell);
            return MapGeometry.PointToCell(x + dx, y + dy);
        }

        [Fact]
        public async Task Hardi_tient_au_contact_d_un_ennemi_et_Pusillanime_y_rate()
        {
            var (fight, joueur, _, _, _) = Combat(W.Audaz, W.Prudente);
            W.TurnStarted(fight, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);   // A est à son contact
            Assert.False(Rate(fight, W.Audaz));
            Assert.True(Rate(fight, W.Prudente));

            (fight, joueur, _, _, _) = Combat(W.Audaz, W.Prudente);
            joueur.MoverA(450);
            W.TurnStarted(fight, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, W.Audaz));
            Assert.False(Rate(fight, W.Prudente));
        }

        [Fact]
        public async Task Collant_rate_sans_allie_au_contact()
        {
            var (fight, joueur, _, _, _) = Combat(W.Pegajoso);
            var ami = Combattant(12, 0, Voisine(300, 2));
            fight.AddPlayer(ami);
            W.TurnStarted(fight, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, W.Pegajoso));

            ami.MoverA(450);
            W.TurnStarted(fight, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, W.Pegajoso));
        }

        [Fact]
        public async Task Versatile_rate_au_meme_sort_deux_fois_dans_le_tour_et_Econome_dans_le_combat()
        {
            var (fight, joueur, a, _, _) = Combat(W.Versatil, W.Ahorrador);
            await W.CastAsync(_stream, fight, joueur, 100, a, 1);
            await W.CastAsync(_stream, fight, joueur, 101, a, 1);
            Assert.False(Rate(fight, W.Versatil));
            Assert.False(Rate(fight, W.Ahorrador));

            await W.CastAsync(_stream, fight, joueur, 100, a, 1);   // un autre tour
            Assert.False(Rate(fight, W.Versatil));
            Assert.True(Rate(fight, W.Ahorrador));

            await W.CastAsync(_stream, fight, joueur, 101, a, 2);
            Assert.True(Rate(fight, W.Versatil));
        }

        [Fact]
        public async Task Elementaire_rate_en_changeant_d_element()
        {
            var (fight, joueur, a, _, _) = Combat(W.Elemental);
            await W.DamagedAsync(_stream, fight, a, 10, joueur, 2, DamageSource.Direct);
            await W.DamagedAsync(_stream, fight, a, 10, joueur, 2, DamageSource.Direct);
            Assert.False(Rate(fight, W.Elemental));
            await W.DamagedAsync(_stream, fight, a, 10, joueur, 3, DamageSource.Direct);
            Assert.True(Rate(fight, W.Elemental));
        }

        [Fact]
        public async Task Blitzkrieg_rate_si_le_blesse_joue_son_tour()
        {
            var (fight, joueur, a, b, _) = Combat(W.Blitzkrieg);
            await W.CastAsync(_stream, fight, joueur, 100, a, 1);
            await W.EnemyTurnStartedAsync(_stream, fight, b);
            Assert.False(Rate(fight, W.Blitzkrieg));
            await W.EnemyTurnStartedAsync(_stream, fight, a);
            Assert.True(Rate(fight, W.Blitzkrieg));
        }

        [Fact]
        public async Task Cruel_et_Ordonne_suivent_l_ordre_des_niveaux()
        {
            var (fight, joueur, a, b, _) = Combat(W.Cruel, W.Ordenado);
            a.Level = 10; b.Level = 50;
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Tue(b); await W.DiedAsync(_stream, fight, b, joueur);
            Assert.False(Rate(fight, W.Cruel));
            Assert.True(Rate(fight, W.Ordenado));
        }

        [Fact]
        public async Task Tueur_a_gages_rate_si_un_autre_que_le_designe_tombe()
        {
            var (fight, joueur, a, b, _) = Combat(W.AsesinoASueldo);
            fight.ChallengeTargets[W.AsesinoASueldo] = a.Id;
            Tue(b); await W.DiedAsync(_stream, fight, b, joueur);
            Assert.True(Rate(fight, W.AsesinoASueldo));
        }

        [Theory]
        [InlineData(W.Imprevisible)]
        [InlineData(W.AsesinoAOjo)]
        public async Task Les_defis_de_cible_rate_en_frappant_un_autre_que_le_designe(int defi)
        {
            var (fight, joueur, a, b, _) = Combat(defi);
            fight.ChallengeTargets[defi] = a.Id;
            await W.CastAsync(_stream, fight, joueur, 100, a, 1);
            Assert.False(Rate(fight, defi));
            await W.CastAsync(_stream, fight, joueur, 101, b, 1);
            Assert.True(Rate(fight, defi));
        }

        [Fact]
        public async Task Les_petits_d_abord_rate_si_le_plus_haut_niveau_acheve()
        {
            var (fight, joueur, a, b, _) = Combat(W.LosPequenosAntes);
            var petit = Combattant(12, 0, 250);
            petit.Level = 20;
            fight.AddPlayer(petit);
            Tue(a); await W.DiedAsync(_stream, fight, a, petit);
            Assert.False(Rate(fight, W.LosPequenosAntes));
            Tue(b); await W.DiedAsync(_stream, fight, b, joueur);
            Assert.True(Rate(fight, W.LosPequenosAntes));
        }

        [Fact]
        public async Task Duel_rate_si_un_second_allie_frappe_le_meme_ennemi()
        {
            var (fight, joueur, a, _, _) = Combat(W.Duelo);
            var ami = Combattant(12, 0, 250);
            fight.AddPlayer(ami);
            await W.CastAsync(_stream, fight, joueur, 100, a, 1);
            await W.CastAsync(_stream, fight, joueur, 101, a, 1);
            Assert.False(Rate(fight, W.Duelo));
            await W.CastAsync(_stream, fight, ami, 100, a, 1);
            Assert.True(Rate(fight, W.Duelo));
        }

        [Fact]
        public async Task Conquerant_rate_si_on_ne_finit_pas_sur_la_case_du_mort()
        {
            var (fight, joueur, a, _, _) = Combat(W.Conquistador);
            W.TurnStarted(fight, joueur);
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, W.Conquistador));

            (fight, joueur, a, _, _) = Combat(W.Conquistador);
            W.TurnStarted(fight, joueur);
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            joueur.MoverA(a.CellId);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, W.Conquistador));
        }

        [Fact]
        public async Task Dum_rate_si_les_ennemis_tombent_a_des_tours_differents()
        {
            var (fight, _, a, b, _) = Combat(W.Dum);
            fight.KilledOnRound[a.Id] = 1;
            fight.KilledOnRound[b.Id] = 2;
            await W.FightEndedAsync(_stream, fight, won: true);
            Assert.Contains(W.Dum, fight.RetosFallidos!);
        }

        [Fact]
        public async Task Sans_coeur_rate_si_un_allie_soigne_un_autre()
        {
            var (fight, joueur, _, _, _) = Combat(W.SinCorazon);
            var ami = Combattant(12, 0, 250);
            fight.AddPlayer(ami);
            await W.HealedAsync(_stream, fight, joueur, joueur);
            Assert.False(Rate(fight, W.SinCorazon));
            await W.HealedAsync(_stream, fight, ami, joueur);
            Assert.True(Rate(fight, W.SinCorazon));
        }

        [Fact]
        public async Task Meme_lignee_et_Diagonale_regardent_l_alignement_avec_un_allie()
        {
            var (fight, joueur, _, _, _) = Combat(W.MismoLinaje, W.Diagonal);
            var ami = Combattant(12, 0, Decale(300, 3, 0));
            fight.AddPlayer(ami);
            W.TurnStarted(fight, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, W.MismoLinaje));
            Assert.True(Rate(fight, W.Diagonal));

            (fight, joueur, _, _, _) = Combat(W.MismoLinaje, W.Diagonal);
            fight.AddPlayer(Combattant(12, 0, Decale(300, 2, 2)));
            W.TurnStarted(fight, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, W.MismoLinaje));
            Assert.False(Rate(fight, W.Diagonal));
        }

        [Fact]
        public async Task En_ligne_de_mire_tient_et_Si_on_ne_voit_pas_rate_a_decouvert()
        {
            var (fight, joueur, _, _, _) = Combat(W.LineaDeMira, W.SiNoSeVe);
            W.TurnStarted(fight, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, W.LineaDeMira));
            Assert.True(Rate(fight, W.SiNoSeVe));
        }

        [Fact]
        public async Task Pin_merite_et_Entre_les_ombres_veulent_un_obstacle_a_cote()
        {
            const long carte = 990_060_001;   // carte d'essai à part : les tests tournent en parallèle
            var pisables = new HashSet<int>(Enumerable.Range(0, MapGeometry.MaxCells));
            pisables.Remove(Voisine(300, 3));  // un trou à côté du joueur
            Astresang.Server.MapManager.FightWalkableCells[carte] = pisables;
            try
            {
                var fight = new FightInstance(1, carte);
                var joueur = Combattant(10, 0, 300);
                var a = Combattant(-1, 1, Voisine(300));
                var b = Combattant(-2, 1, Decale(300, 6, 0));
                fight.AddPlayer(joueur); fight.AddOpponent(a); fight.AddOpponent(b);
                fight.ChallengesFixed.Add((W.EntreLasSombras, 10, 5));
                fight.ChallengesFixed.Add((W.MerecidoPin, 10, 5));

                W.TurnStarted(fight, joueur);
                await W.TurnEndedAsync(_stream, fight, joueur);
                Assert.False(Rate(fight, W.EntreLasSombras));

                Tue(b); await W.DiedAsync(_stream, fight, b, joueur);   // en plein milieu
                Assert.True(Rate(fight, W.MerecidoPin));
            }
            finally
            {
                Astresang.Server.MapManager.FightWalkableCells.Remove(carte);
            }
        }

        // ─── D1a-60 : le Zombi compte ce qui est marché ──────────────────────────────

        /// <summary>Le joueur marche de 300 vers sa voisine : le bus du combat le dit, comme le moteur.</summary>
        private static void Marche(FightInstance fight, Fighter qui, params int[] cases)
        {
            var chemin = new List<int> { qui.CellId };
            chemin.AddRange(cases);
            qui.MoverA(cases[^1]);
            FightEvents.AvisarCamina(fight, qui, chemin);
        }

        [Fact]
        public async Task Zombi_tenu_a_un_pas_meme_si_un_sort_change_les_PM()
        {
            var (fight, joueur, _, _, _) = Combat(W.Zombi);
            W.TurnStarted(fight, joueur);
            joueur.CurrentMP += 2; // un sort qui donne des PM pendant le tour
            Marche(fight, joueur, Voisine(300, 1));
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, W.Zombi));
        }

        [Fact]
        public async Task Zombi_rate_a_zero_ou_deux_pas()
        {
            var (fight, joueur, _, _, _) = Combat(W.Zombi);
            W.TurnStarted(fight, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, W.Zombi));

            (fight, joueur, _, _, _) = Combat(W.Zombi);
            W.TurnStarted(fight, joueur);
            int un = Voisine(300, 1);
            Marche(fight, joueur, un, MapGeometry.GetNeighbors(un).First(c => c != 300));
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, W.Zombi));
        }

        [Fact]
        public async Task Zombi_un_chemin_coupe_net_par_le_tacle_ne_compte_pas()
        {
            var (fight, joueur, _, _, _) = Combat(W.Zombi);
            W.TurnStarted(fight, joueur);
            // Placajes : à zéro PM, le bus annonce le chemin demandé mais le joueur reste sur place.
            FightEvents.AvisarCamina(fight, joueur, new List<int> { 300, Voisine(300, 1) });
            Marche(fight, joueur, Voisine(300, 2));
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, W.Zombi));
        }

        // ─── D1a-60 : les cinq défis génériques qui manquaient ──────────────────────

        [Fact]
        public async Task Mains_propres_rate_au_coup_direct_et_tient_sous_poison_glyphe_ou_invocation()
        {
            var (fight, joueur, a, _, _) = Combat(W.ManosLimpias);
            var invoque = Combattant(11, 0, 299, invocateur: joueur.Id);
            fight.AddPlayer(invoque);

            foreach (var origine in new[] { DamageSource.Poison, DamageSource.Glyph, DamageSource.Collision })
                await W.DamagedAsync(_stream, fight, a, 10, joueur, 1, origine);
            await W.DamagedAsync(_stream, fight, a, 10, invoque, 1, DamageSource.Direct);
            Assert.False(Rate(fight, W.ManosLimpias));

            await W.DamagedAsync(_stream, fight, a, 10, joueur, 1, DamageSource.Direct);
            Assert.True(Rate(fight, W.ManosLimpias));
        }

        [Fact]
        public async Task Deux_pour_un_tient_a_zero_ou_deux_victimes_et_rate_a_une()
        {
            var (fight, joueur, a, b, c) = Combat(W.DosPorUno);
            W.TurnStarted(fight, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);
            W.TurnStarted(fight, joueur);
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Tue(b); await W.DiedAsync(_stream, fight, b, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, W.DosPorUno));

            W.TurnStarted(fight, joueur);
            Tue(c); await W.DiedAsync(_stream, fight, c, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, W.DosPorUno));
        }

        [Fact]
        public async Task Deux_pour_un_juge_aussi_le_dernier_tour()
        {
            var (fight, joueur, a, _, _) = Combat(W.DosPorUno);
            W.TurnStarted(fight, joueur);
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            await W.FightEndedAsync(_stream, fight, won: true);
            Assert.True(Rate(fight, W.DosPorUno));
        }

        [Fact]
        public async Task Chacun_son_monstre_rate_si_deux_frappent_le_meme_ou_si_un_n_acheve_personne()
        {
            var (fight, joueur, a, b, _) = Combat(W.CadaUnoConSuMonstruo);
            var ami = Combattant(12, 0, 250);
            fight.AddPlayer(ami);
            await W.CastAsync(_stream, fight, joueur, 100, a, 1);
            await W.CastAsync(_stream, fight, ami, 100, b, 1);
            Assert.False(Rate(fight, W.CadaUnoConSuMonstruo));
            await W.CastAsync(_stream, fight, ami, 100, a, 1);
            Assert.True(Rate(fight, W.CadaUnoConSuMonstruo));

            (fight, joueur, a, _, _) = Combat(W.CadaUnoConSuMonstruo);
            fight.AddPlayer(Combattant(12, 0, 250));
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            await W.FightEndedAsync(_stream, fight, won: true);
            Assert.True(Rate(fight, W.CadaUnoConSuMonstruo));
        }

        [Fact]
        public async Task Partage_ne_demande_rien_aux_invocations()
        {
            var (fight, joueur, a, _, _) = Combat(W.Reparto);
            fight.AddPlayer(Combattant(11, 0, 299, invocateur: joueur.Id));
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            await W.FightEndedAsync(_stream, fight, won: true);
            Assert.Contains(fight.ChallengesFixed, x => x.Item1 == W.Reparto);
            Assert.DoesNotContain(W.Reparto, fight.RetosFallidos!);
        }

        [Fact]
        public async Task Contamination_rate_si_le_touche_est_encore_debout_a_son_troisieme_tour()
        {
            var (fight, joueur, a, _, _) = Combat(W.Contaminacion);
            await W.DamagedAsync(_stream, fight, joueur, 10, a, 1, DamageSource.Direct);
            await W.AllyTurnStartedAsync(_stream, fight, joueur);
            await W.AllyTurnStartedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, W.Contaminacion));
            await W.AllyTurnStartedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, W.Contaminacion));
        }

        [Fact]
        public async Task Contamination_tient_sans_perte_de_vie()
        {
            var (fight, joueur, _, _, _) = Combat(W.Contaminacion);
            for (int i = 0; i < 4; i++) await W.AllyTurnStartedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, W.Contaminacion));
        }

        [Fact]
        public async Task Miroir_tient_si_un_allie_est_de_l_autre_cote_du_mort()
        {
            var (fight, joueur, a, b, _) = Combat(W.Espejo);
            int reflet = MapGeometry.Reflejar(joueur.CellId, a.CellId);
            Assert.True(reflet >= 0);
            fight.AddPlayer(Combattant(12, 0, reflet));
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Assert.False(Rate(fight, W.Espejo));

            Tue(b); await W.DiedAsync(_stream, fight, b, joueur);
            Assert.True(Rate(fight, W.Espejo));
        }

        // ─── D1a-60 : les défis imposés suivent la règle de leur générique ──────────

        [Fact]
        public void Un_defi_impose_prend_la_regle_du_generique_au_meme_critere()
        {
            Challenges.Initialize();
            Assert.Equal(W.Duelo, W.Regla(772));       // Duelo du monstre 5781
            Assert.Equal(W.Prudente, W.Regla(773));
            Assert.Equal(W.Superviviente, W.Regla(774));
            Assert.Equal(W.Barbaro, W.Regla(266));     // même critère Ma=1 et même description
            Assert.Equal(W.PrimeroDelSitio, W.Regla(117));
            Assert.Equal(W.UltimoDelSitio, W.Regla(128));
            Assert.Equal(W.Crono, W.Regla(52));        // Dúo, ST<20
            Assert.Equal(W.GuionDeJefe, W.Regla(1921)); // Solo : guion Ma=1, surveillé depuis D1a-63 (defis_boss.json)
            Assert.Equal(W.GuionDeJefe, W.Regla(1027)); // guion propre à Skonk (ordre des poupées) : surveillé depuis D1b-124
            Assert.Equal(0, W.Regla(2086));            // Autelière : l'état de son script n'a pas de lanceur, non surveillé
        }

        [Fact]
        public void On_n_impose_que_ce_qui_est_surveille()
        {
            Challenges.Initialize();
            var puestos = Challenges.Imposed(new[] { 5781, 780, 8037 }, Array.Empty<int>());
            Assert.Contains(puestos, r => r.Id == 772);
            Assert.All(puestos, r => Assert.True(W.SabeVigilar(r.Id)));
            Assert.Contains(puestos, r => r.Id == 1027);
            Assert.DoesNotContain(puestos, r => r.Id == 2086);
        }

        [Fact]
        public async Task Un_defi_impose_rate_avec_son_generique()
        {
            Challenges.Initialize();
            var (fight, joueur, a, _, _) = Combat(W.Duelo);
            fight.ChallengesFixed.Add((772, 0, 0));
            var ami = Combattant(12, 0, 250);
            fight.AddPlayer(ami);
            await W.CastAsync(_stream, fight, joueur, 100, a, 1);
            await W.CastAsync(_stream, fight, ami, 100, a, 1);
            Assert.True(Rate(fight, W.Duelo));
            Assert.True(Rate(fight, 772));
        }

        [Fact]
        public async Task Premier_d_un_lieu_rate_si_un_autre_monstre_tombe_avant()
        {
            Challenges.Initialize();
            var (fight, joueur, a, b, _) = Combat();
            fight.ChallengesFixed.Add((117, 0, 0));    // le monstre 4051 doit tomber le premier
            b.MonsterId = 4051;
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Assert.True(Rate(fight, 117));

            (fight, joueur, a, b, _) = Combat();
            fight.ChallengesFixed.Add((117, 0, 0));
            b.MonsterId = 4051;
            Tue(b); await W.DiedAsync(_stream, fight, b, joueur);
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Assert.False(Rate(fight, 117));
        }

        [Fact]
        public async Task Dernier_d_un_lieu_rate_si_son_monstre_tombe_avant_les_autres()
        {
            Challenges.Initialize();
            var (fight, joueur, a, _, _) = Combat();
            fight.ChallengesFixed.Add((128, 0, 0));    // le monstre 2975 doit tomber le dernier
            a.MonsterId = 2975;
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Assert.True(Rate(fight, 128));
        }

        [Fact]
        public async Task Duo_d_un_lieu_demande_moins_de_N_tours_et_deux_personnages_au_plus()
        {
            Challenges.Initialize();
            var fight = new FightInstance(1, 1);
            fight.AddPlayer(Combattant(10, 0, 300));
            fight.AddOpponent(Combattant(-1, 1, 200));
            fight.ChallengesFixed.Add((52, 0, 0));     // Dúo : ST<20, GN<3,0
            await W.FightEndedAsync(_stream, fight, won: true);
            Assert.DoesNotContain(52, fight.RetosFallidos!);

            fight = new FightInstance(1, 1);
            foreach (long id in new long[] { 10, 12, 13 }) fight.AddPlayer(Combattant(id, 0, 300 - (int)id));
            fight.AddOpponent(Combattant(-1, 1, 200));
            fight.ChallengesFixed.Add((52, 0, 0));
            await W.FightEndedAsync(_stream, fight, won: true);
            Assert.Contains(52, fight.RetosFallidos!);
        }

        // ─── La fin du combat ───────────────────────────────────────────────────────

        [Fact]
        public async Task Les_bonus_reussis_s_additionnent_a_part_et_valent_pour_chaque_vainqueur()
        {
            var fight = new FightInstance(1, 1);
            fight.AddPlayer(Combattant(10, 0, 300));
            fight.AddOpponent(Combattant(-1, 1, 200));
            fight.ChallengesFixed.Add((W.Estatua, 40, 15));
            fight.ChallengesFixed.Add((W.Versatil, 25, 25));
            fight.ChallengesFixed.Add((W.Zombi, 15, 10));
            fight.ChallengesBroken.Add(W.Zombi);

            var premier = await W.FightEndedAsync(_stream, fight, won: true);
            var second = await W.FightEndedAsync(_stream, fight, won: true);

            Assert.Equal(new Challenges.Bonus(65, 40), premier);
            Assert.Equal(premier, second);
        }

        [Fact]
        public async Task Une_defaite_ne_donne_rien()
        {
            var fight = new FightInstance(1, 1);
            fight.AddPlayer(Combattant(10, 0, 300));
            fight.ChallengesFixed.Add((W.Estatua, 40, 15));

            Assert.Equal(default, await W.FightEndedAsync(_stream, fight, won: false));
        }

        [Fact]
        public void Sans_additionner_on_garde_le_meilleur_de_chaque_gain()
        {
            var deux = new[] { new Challenges.Bonus(40, 15), new Challenges.Bonus(25, 25) };
            Assert.Equal(new Challenges.Bonus(65, 40), W.Cumular(deux, sumar: true));
            Assert.Equal(new Challenges.Bonus(40, 25), W.Cumular(deux, sumar: false));
        }

        [Fact]
        public void Le_reglage_d_addition_est_branche()
            => Assert.True(ReglagesServeur.Actuel.Definition("taux.defis.additionner").Branche);

        [Fact]
        public void Les_gains_prennent_chacun_son_bonus_et_pas_les_kamas()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            var c = new ContexteTaux { Niveau = 120, DefisXp = 40, DefisButin = 15 };

            decimal Couche(GainTaux gain)
                => registre.Calculer(gain, c).Couches.Single(x => x.Couche == CoucheTaux.Defis).Facteur;

            Assert.Equal(1.40m, Couche(GainTaux.Xp));
            Assert.Equal(1.15m, Couche(GainTaux.Butin));
            Assert.Equal(1m, Couche(GainTaux.Kamas));
            Assert.Equal(1m, Couche(GainTaux.XpMetier));
        }
    }
}
