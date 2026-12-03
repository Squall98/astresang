using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;
using W = Astresang.Server.Handlers.ChallengeWatcher;

namespace Astresang.Tests.Combat.Defis
{
    /// <summary>
    /// Étape D1b-53 : le filtre de groupe des défis imposés, et les défis de boss qui attendaient
    /// un signal du moteur (déplacé par qui, état, résurrection, vague), un test par règle, chacun
    /// sur un vrai défi de la table, qui rate et qui tient.
    /// </summary>
    [Collection("Défis")]
    public sealed class DefisSignauxTests : IDisposable
    {
        private readonly TcpListener _ecoute;
        private readonly TcpClient _client;
        private readonly TcpClient _serveur;
        private readonly NetworkStream _stream;

        public DefisSignauxTests()
        {
            _ecoute = new TcpListener(IPAddress.Loopback, 0);
            _ecoute.Start();
            _client = new TcpClient();
            _client.Connect((IPEndPoint)_ecoute.LocalEndpoint);
            _serveur = _ecoute.AcceptTcpClient();
            _stream = _serveur.GetStream();
            Challenges.Initialize();
        }

        public void Dispose()
        {
            _stream.Dispose();
            _serveur.Dispose();
            _client.Dispose();
            _ecoute.Stop();
        }

        private const string Empuje = "P", Teletransporte = "TP", Intercambio = "MS";

        private static Fighter Combattant(long id, int team, int cell, int monstre = 0, long invocateur = 0) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100, Name = "f" + id,
            MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, Invocador = invocateur, MonsterId = monstre,
        };

        private static (FightInstance Fight, Fighter Joueur) Combat(int defi, params Fighter[] ennemis)
        {
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, 300);
            fight.AddPlayer(joueur);
            foreach (var e in ennemis) fight.AddOpponent(e);
            fight.ChallengesFixed.Add((defi, 0, 0));
            return (fight, joueur);
        }

        private static void Ronde(FightInstance fight, int ronde)
            => typeof(FightInstance).GetProperty(nameof(FightInstance.RoundNumber))!.SetValue(fight, ronde);

        private static bool Rate(FightInstance fight, int defi) => fight.ChallengesBroken.Contains(defi);

        /// <summary>Le juge suivant : ce que le bus a noté est annoncé à la fin d'un tour.</summary>
        private Task Juger(FightInstance fight, Fighter qui) => W.TurnEndedAsync(_stream, fight, qui);

        // ─── Le filtre de groupe (ChallengeHandler) ──────────────────────────────────

        [Fact]
        public void Solo_n_est_impose_qu_a_un_seul_personnage_et_les_invocations_ne_comptent_pas()
        {
            var (fight, _) = Combat(0, Combattant(-1, 1, 200, 4051));
            fight.AddPlayer(Combattant(-50, 0, 310, invocateur: 10));   // une invocation du joueur
            Assert.Equal(1, ChallengeHandler.Personajes(fight));
            Assert.Contains(ChallengeHandler.LosQueSeImponen(fight, _ => new HashSet<int>()), r => r.Id == 1921);

            fight.AddPlayer(Combattant(11, 0, 301));
            Assert.Equal(2, ChallengeHandler.Personajes(fight));
            Assert.DoesNotContain(ChallengeHandler.LosQueSeImponen(fight, _ => new HashSet<int>()), r => r.Id == 1921);
        }

        [Fact]
        public void Un_defi_deja_fait_n_est_retire_que_si_tout_le_groupe_l_a_fait()
        {
            // 1922 « Dúo » ou un autre défi du même boss : on prend ceux qu'on impose à deux sans rien de fait.
            var (fight, _) = Combat(0, Combattant(-1, 1, 200, 4051));
            fight.AddPlayer(Combattant(11, 0, 301));
            var tous = ChallengeHandler.LosQueSeImponen(fight, _ => new HashSet<int>());
            Assert.NotEmpty(tous);
            int un = tous[0].Id;

            // Seul le 10 l'a : il reste (le 11 ne l'a pas).
            var restent = ChallengeHandler.LosQueSeImponen(fight, q => q == 10 ? new HashSet<int> { un } : new HashSet<int>());
            Assert.Contains(restent, r => r.Id == un);

            // Les deux l'ont : il part.
            restent = ChallengeHandler.LosQueSeImponen(fight, _ => new HashSet<int> { un });
            Assert.DoesNotContain(restent, r => r.Id == un);
        }

        // ─── Le bus : les signaux arrivent bien ──────────────────────────────────────

        [Fact]
        public async Task Le_bus_SaltaPor_arrive_au_surveillant()
        {
            var ennemi = Combattant(-1, 1, 200, 3306);
            var (fight, joueur) = Combat(1267, ennemi);
            Assert.Equal(W.GuionDeJefe, W.Regla(1267));   // et le surveillant est branché sur le bus
            FightEvents.AvisarSaltaPor(fight, joueur, Empuje, ennemi);
            await Juger(fight, joueur);
            Assert.True(Rate(fight, 1267));
        }

        // ─── Déplacements ────────────────────────────────────────────────────────────

        [Fact]
        public async Task Allies_jamais_deplaces_486()
        {
            var ennemi = Combattant(-1, 1, 200, 6251);
            var (fight, joueur) = Combat(486, ennemi);
            W.AlSaltarPor(fight, ennemi, Empuje, joueur);   // un ennemi poussé : rien
            await Juger(fight, joueur);
            Assert.False(Rate(fight, 486));
            W.AlSaltarPor(fight, joueur, Teletransporte, ennemi);
            await Juger(fight, joueur);
            Assert.True(Rate(fight, 486));
        }

        [Fact]
        public async Task Ni_attires_ni_pousses_1049_la_teleportation_ne_compte_pas()
        {
            var boss = Combattant(-1, 1, 200, 2924);
            var (fight, joueur) = Combat(1049, boss);
            W.AlSaltarPor(fight, boss, Teletransporte, joueur);
            W.AlSaltarPor(fight, boss, Empuje, boss);       // poussé par les siens : pas par un allié
            await Juger(fight, joueur);
            Assert.False(Rate(fight, 1049));
            W.AlSaltarPor(fight, boss, Empuje, joueur);
            await Juger(fight, joueur);
            Assert.True(Rate(fight, 1049));
        }

        [Fact]
        public async Task Les_zombis_ne_se_deplacent_pas_1065()
        {
            var boss = Combattant(-1, 1, 200, 2942);
            var zombi = Combattant(-2, 1, 210);
            var (fight, joueur) = Combat(1065, boss, zombi);
            W.AlSaltarPor(fight, boss, Empuje, joueur);
            await Juger(fight, joueur);
            Assert.False(Rate(fight, 1065));
            zombi.Buffs.PonerEstado(74);
            W.AlSaltarPor(fight, zombi, Empuje, joueur);
            await Juger(fight, joueur);
            Assert.True(Rate(fight, 1065));
        }

        [Fact]
        public async Task Ni_retrait_de_PM_ni_deplacement_1039()
        {
            var boss = Combattant(-1, 1, 200, 1072);
            var (fight, joueur) = Combat(1039, boss);
            W.SenalesAlRetirarPuntos(fight, new RetiroDePuntos(boss.Id, joueur.Id, 168, 1, 2, 0));   // des PA : permis ici
            await Juger(fight, joueur);
            Assert.False(Rate(fight, 1039));
            W.SenalesAlRetirarPuntos(fight, new RetiroDePuntos(boss.Id, joueur.Id, 169, 23, 1, 0));
            await Juger(fight, joueur);
            Assert.True(Rate(fight, 1039));

            (fight, joueur) = Combat(1058, boss = Combattant(-1, 1, 200, 478));
            W.SenalesAlRetirarPuntos(fight, new RetiroDePuntos(boss.Id, joueur.Id, 168, 1, 2, 0));
            await Juger(fight, joueur);
            Assert.True(Rate(fight, 1058));
        }

        [Fact]
        public async Task L_eponge_doit_etre_poussee_a_chaque_ronde_979()
        {
            var eponge = Combattant(-1, 1, 200, 928);
            var (fight, joueur) = Combat(979, eponge);
            Ronde(fight, 2); await W.RoundStartedAsync(_stream, fight);   // la ronde 1 ne compte pas
            Assert.False(Rate(fight, 979));
            W.AlSaltarPor(fight, eponge, Empuje, joueur);
            Ronde(fight, 3); await W.RoundStartedAsync(_stream, fight);   // poussée en ronde 2
            Assert.False(Rate(fight, 979));
            Ronde(fight, 4); await W.RoundStartedAsync(_stream, fight);   // rien en ronde 3
            Assert.True(Rate(fight, 979));
        }

        [Fact]
        public async Task Saute_mouton_l_echange_avec_le_Chouque_tombe_en_moins_de_deux_tours_1009()
        {
            var chouque = Combattant(-1, 1, 200, 230);
            var autre = Combattant(-2, 1, 210);
            var (fight, joueur) = Combat(1009, chouque, autre);
            Ronde(fight, 1);
            W.AlSaltarPor(fight, autre, Intercambio, chouque);
            Ronde(fight, 2); await W.RoundStartedAsync(_stream, fight);
            Assert.False(Rate(fight, 1009));
            Ronde(fight, 3); await W.RoundStartedAsync(_stream, fight);
            Assert.True(Rate(fight, 1009));

            // Tombé à temps : rien.
            chouque = Combattant(-1, 1, 200, 230); autre = Combattant(-2, 1, 210);
            (fight, joueur) = Combat(1009, chouque, autre);
            Ronde(fight, 1);
            W.AlSaltarPor(fight, autre, Intercambio, chouque);
            autre.TakeDamage(autre.CurrentHP);
            Ronde(fight, 3); await W.RoundStartedAsync(_stream, fight);
            Assert.False(Rate(fight, 1009));
        }

        [Fact]
        public async Task Chacun_son_tour_qui_deplace_un_allie_est_deplace_avant_de_rejouer_1011()
        {
            var judini = Combattant(-1, 1, 200, 4860);
            var (fight, joueur) = Combat(1011, judini);
            W.AlSaltarPor(fight, joueur, Empuje, judini);
            W.AlSaltarPor(fight, judini, Empuje, joueur);   // rendu
            await W.EnemyTurnStartedAsync(_stream, fight, judini);
            Assert.False(Rate(fight, 1011));

            W.AlSaltarPor(fight, joueur, Teletransporte, judini);
            await W.EnemyTurnStartedAsync(_stream, fight, judini);
            Assert.True(Rate(fight, 1011));
        }

        [Fact]
        public async Task Qui_deplace_un_ennemi_ne_le_frappe_plus_ce_tour_1032()
        {
            var boss = Combattant(-1, 1, 200, 2854);
            var autre = Combattant(-2, 1, 210);
            var (fight, joueur) = Combat(1032, boss, autre);
            W.TurnStarted(fight, joueur);
            W.AlSaltarPor(fight, boss, Empuje, joueur);
            await W.DamagedAsync(_stream, fight, autre, 10, joueur, 1, DamageSource.Direct);
            Assert.False(Rate(fight, 1032));
            await W.DamagedAsync(_stream, fight, boss, 10, joueur, 1, DamageSource.Direct);
            Assert.True(Rate(fight, 1032));

            // Le tour d'après, il peut.
            boss = Combattant(-1, 1, 200, 2854);
            (fight, joueur) = Combat(1032, boss);
            W.TurnStarted(fight, joueur);
            W.AlSaltarPor(fight, boss, Empuje, joueur);
            W.TurnStarted(fight, joueur);
            await W.DamagedAsync(_stream, fight, boss, 10, joueur, 1, DamageSource.Direct);
            Assert.False(Rate(fight, 1032));
        }

        [Fact]
        public async Task Deplace_avant_de_perdre_de_la_vie_1035()
        {
            var boss = Combattant(-1, 1, 200, 3618);
            var (fight, joueur) = Combat(1035, boss);
            W.AlSaltarPor(fight, boss, Empuje, joueur);
            await W.DamagedAsync(_stream, fight, boss, 10, joueur, 1, DamageSource.Direct);
            Assert.False(Rate(fight, 1035));
            await W.EnemyTurnStartedAsync(_stream, fight, boss);   // ne compte plus comme déplacé
            await W.DamagedAsync(_stream, fight, boss, 10, joueur, 1, DamageSource.Direct);
            Assert.True(Rate(fight, 1035));
        }

        [Fact]
        public async Task Une_fois_deplace_entre_deux_de_ses_tours_1038()
        {
            var boss = Combattant(-1, 1, 200, 6218);
            var (fight, joueur) = Combat(1038, boss);
            W.AlSaltarPor(fight, boss, Empuje, joueur);
            await W.EnemyTurnStartedAsync(_stream, fight, boss);
            W.AlSaltarPor(fight, boss, Empuje, joueur);
            await Juger(fight, joueur);
            Assert.False(Rate(fight, 1038));
            W.AlSaltarPor(fight, boss, Teletransporte, joueur);
            await Juger(fight, joueur);
            Assert.True(Rate(fight, 1038));
        }

        [Fact]
        public async Task Chaise_musicale_echanger_avec_un_allie_entre_ses_tours_1081()
        {
            var larve = Combattant(-1, 1, 200, 4453);
            var (fight, joueur) = Combat(1081, larve);
            await W.EnemyTurnStartedAsync(_stream, fight, larve);   // son premier tour : rien à faire avant
            Assert.False(Rate(fight, 1081));
            W.AlSaltarPor(fight, larve, Intercambio, joueur);
            W.AlSaltarPor(fight, joueur, Intercambio, joueur);
            await W.EnemyTurnStartedAsync(_stream, fight, larve);
            Assert.False(Rate(fight, 1081));
            await W.EnemyTurnStartedAsync(_stream, fight, larve);   // pas d'échange depuis
            Assert.True(Rate(fight, 1081));
        }

        // ─── États ───────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Aucune_geisha_en_Senbonzakura_513()
        {
            var geisha = Combattant(-1, 1, 200, 6385);
            var autre = Combattant(-2, 1, 210, 2471);
            var (fight, joueur) = Combat(513, geisha, autre);
            W.AlSaltarPor(fight, autre, "EON2069", autre);
            W.AlSaltarPor(fight, geisha, "EON12", geisha);
            await Juger(fight, joueur);
            Assert.False(Rate(fight, 513));
            W.AlSaltarPor(fight, geisha, "EON2069", geisha);
            await Juger(fight, joueur);
            Assert.True(Rate(fight, 513));
        }

        [Fact]
        public async Task Aucun_allie_Pacifiste_1070()
        {
            var klime = Combattant(-1, 1, 200, 3384);
            var (fight, joueur) = Combat(1070, klime);
            W.AlSaltarPor(fight, klime, "EON218", klime);
            await Juger(fight, joueur);
            Assert.False(Rate(fight, 1070));
            W.AlSaltarPor(fight, joueur, "EON218", klime);
            await Juger(fight, joueur);
            Assert.True(Rate(fight, 1070));
        }

        [Fact]
        public async Task Chaque_allie_goulifie_au_moins_une_fois_1084()
        {
            var (fight, joueur) = Combat(1084, Combattant(-1, 1, 200, 4882));
            var ami = Combattant(11, 0, 301); fight.AddPlayer(ami);
            W.AlSaltarPor(fight, joueur, "EON534", fight.Rojo.First());
            await W.FightEndedAsync(_stream, fight, won: true);
            Assert.Contains(1084, fight.RetosFallidos!);

            (fight, joueur) = Combat(1084, Combattant(-1, 1, 200, 4882));
            ami = Combattant(11, 0, 301); fight.AddPlayer(ami);
            W.AlSaltarPor(fight, joueur, "EON534", fight.Rojo.First());
            W.AlSaltarPor(fight, ami, "EON534", fight.Rojo.First());
            await W.FightEndedAsync(_stream, fight, won: true);
            Assert.DoesNotContain(1084, fight.RetosFallidos!);
        }

        // ─── Résurrection et vagues ──────────────────────────────────────────────────

        [Fact]
        public async Task Pas_plus_de_deux_resurrections_par_ennemi_1083()
        {
            var tal = Combattant(-1, 1, 200, 4744);
            var momie = Combattant(-2, 1, 210);
            var (fight, joueur) = Combat(1083, tal, momie);
            W.AlResucitar(fight, momie, tal);
            W.AlResucitar(fight, momie, tal);
            await Juger(fight, joueur);
            Assert.False(Rate(fight, 1083));
            W.AlResucitar(fight, momie, tal);
            await Juger(fight, joueur);
            Assert.True(Rate(fight, 1083));
        }

        [Fact]
        public async Task Vague_videe_avant_la_suivante_1055()
        {
            var xlii = Combattant(-1, 1, 200, 3849);
            var (fight, joueur) = Combat(1055, xlii);
            W.AlLlegarOleada(fight, 2);
            await Juger(fight, joueur);
            Assert.True(Rate(fight, 1055));

            xlii = Combattant(-1, 1, 200, 3849);
            (fight, joueur) = Combat(1055, xlii);
            xlii.TakeDamage(xlii.CurrentHP);
            W.AlLlegarOleada(fight, 2);
            await Juger(fight, joueur);
            Assert.False(Rate(fight, 1055));
        }

        [Fact]
        public async Task Ilyzaelle_avant_la_troisieme_vague_1085()
        {
            var ily = Combattant(-1, 1, 200, 4967);
            var (fight, joueur) = Combat(1085, ily);
            W.AlLlegarOleada(fight, 2);
            await Juger(fight, joueur);
            Assert.False(Rate(fight, 1085));
            W.AlLlegarOleada(fight, 3);
            await Juger(fight, joueur);
            Assert.True(Rate(fight, 1085));
        }
    }
}
