using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-114 : un geste de tour envoyé par le client (fin de tour jxy, marche jrw, sort ou
    /// arme jwh/jwn, jzy en plein combat) n'est accepté que pendant le tour de celui qui l'envoie
    /// (lui, son invocation jouable, un monstre qu'il contrôle ou pilote). Et la fiche hors combat
    /// (kub) prend ses PA, PM et vie de base au même calcul que le combat.
    /// </summary>
    [Collection("Percepteurs")]   // PiloteDeMonstre est partagé : pas en parallèle avec les tests du percepteur
    public sealed class TourDuJoueurTests
    {
        private const long Moi = 10;
        private const long Adversaire = 20;

        /// <summary>Un combat en cours : moi (bleu), un adversaire joueur (rouge) et un monstre (rouge).</summary>
        private static FightInstance Combat(long id, bool avecAdversaire = true, bool avecMonstre = true)
        {
            var f = new FightInstance(id, 1000);
            f.AddPlayer(new Fighter { Id = Moi, MaxHP = 50, CurrentHP = 50, MaxAP = 6, MaxMP = 3, CurrentAP = 6, CurrentMP = 3, CellId = 100 });
            if (avecAdversaire) f.AddOpponent(new Fighter { Id = Adversaire, MaxHP = 50, CurrentHP = 50, MaxAP = 6, MaxMP = 3, CellId = 200 });
            if (avecMonstre) f.AddMonster(new Fighter { Id = -1, IsMonster = true, MonsterId = 31, MaxHP = 50, CurrentHP = 50, MaxAP = 6, MaxMP = 3, CurrentAP = 6, CurrentMP = 3, CellId = 300 });
            f.StartFight();
            return f;
        }

        /// <summary>Avance le combat jusqu'au tour de ce combattant.</summary>
        private static void JusquAuTourDe(FightInstance f, Func<Fighter, bool> qui)
        {
            for (int i = 0; i < f.TurnOrder.Count * 2 && !qui(f.CurrentFighter); i++) f.NextTurn();
            Assert.True(qui(f.CurrentFighter));
        }

        // ─── Qui joue ce tour ──────────────────────────────────────────────────────────────────

        [Fact]
        public void En_JcJ_chacun_ne_joue_que_son_propre_tour()
        {
            var f = Combat(11401, avecMonstre: false);
            for (int i = 0; i < f.TurnOrder.Count; i++, f.NextTurn())
            {
                long actuel = f.CurrentFighter.Id;
                Assert.Equal(actuel == Moi, FightHandler.JoueCeTour(f, Moi));
                Assert.Equal(actuel == Adversaire, FightHandler.JoueCeTour(f, Adversaire));
            }
        }

        [Fact]
        public void Personne_ne_joue_le_tour_d_un_monstre_de_l_ordinateur()
        {
            var f = Combat(11402, avecAdversaire: false);
            JusquAuTourDe(f, x => x.IsMonster);
            Assert.False(FightHandler.JoueCeTour(f, Moi));
        }

        [Fact]
        public void Mon_invocation_jouable_est_a_moi_celle_qui_joue_seule_non()
        {
            var f = Combat(11403);
            var moi = f.Buscar(Moi);
            var bouftou = new Fighter { Id = -50, IsMonster = true, MonsterId = 7, MaxHP = 10, CurrentHP = 10, MaxMP = 3, CurrentMP = 3, CellId = 101 };
            f.Invocar(bouftou, moi);
            JusquAuTourDe(f, x => x.Id == bouftou.Id);
            Assert.True(FightHandler.JoueCeTour(f, Moi));
            Assert.False(FightHandler.JoueCeTour(f, Adversaire));

            // Une balise (ni PM ni sort) joue seule : le serveur passe son tour, pas le joueur.
            var balise = new Fighter { Id = -51, IsMonster = true, MonsterId = 8, MaxHP = 10, CurrentHP = 10, MaxMP = 0, CellId = 102 };
            f.Invocar(balise, moi);
            JusquAuTourDe(f, x => x.Id == balise.Id);
            Assert.False(FightHandler.JoueCeTour(f, Moi));
        }

        [Fact]
        public void Le_pilote_joue_le_monstre_qu_il_pilote_et_lui_seul()
        {
            var avant = FightHandler.PiloteDeMonstre;
            try
            {
                var f = Combat(11404);
                FightHandler.PiloteDeMonstre = (c, m) => c.FightId == 11404 && m.Id == -1 ? Adversaire : 0;
                JusquAuTourDe(f, x => x.Id == -1);
                Assert.True(FightHandler.JoueCeTour(f, Adversaire));
                Assert.False(FightHandler.JoueCeTour(f, Moi));
            }
            finally { FightHandler.PiloteDeMonstre = avant; }
        }

        [Fact]
        public void Hors_d_un_combat_en_cours_personne_ne_joue()
        {
            Assert.False(FightHandler.JoueCeTour(null, Moi));
            var enPlacement = new FightInstance(11405, 1000);
            enPlacement.AddPlayer(new Fighter { Id = Moi, MaxHP = 10, CurrentHP = 10 });
            Assert.False(FightHandler.JoueCeTour(enPlacement, Moi));
            var f = Combat(11406, avecAdversaire: false);
            JusquAuTourDe(f, x => x.Id == Moi);
            Assert.False(FightHandler.JoueCeTour(f, 0));
        }

        // ─── Les gestes reçus du client, de bout en bout ───────────────────────────────────────

        /// <summary>Joue une trame comme si elle arrivait du client de <paramref name="personnage"/>.</summary>
        private static async Task RecevoirAsync(FightInstance f, long personnage, byte[] trame, string? texte = null)
        {
            var session = GameSession.SinSocket();
            using (SessionContext.Push(session))
            {
                session.State.CharacterId = personnage;
                session.State.IsInFight = true;
                FightHandler.RejeuInstaller(f);
                try
                {
                    await FightHandler.HandleFightMessageAsync(null!, trame, texte ?? Encoding.UTF8.GetString(trame));
                }
                finally { FightHandler.RejeuRetirer(f); }
            }
        }

        private static (long Qui, int Index, int Ronde) Tour(FightInstance f)
            => (f.CurrentFighter.Id, f.CurrentTurnIndex, f.RoundNumber);

        [Fact]
        public async Task Une_fin_de_tour_envoyee_pendant_le_tour_d_un_monstre_est_ignoree()
        {
            var f = Combat(11407, avecAdversaire: false);
            JusquAuTourDe(f, x => x.IsMonster);
            var avant = Tour(f);

            await RecevoirAsync(f, Moi, Encoding.UTF8.GetBytes("type.ankama.com/jxy"));

            Assert.Equal(avant, Tour(f));
        }

        [Fact]
        public async Task Une_fin_de_tour_envoyee_pendant_le_tour_de_l_adversaire_est_ignoree()
        {
            var f = Combat(11408, avecMonstre: false);
            JusquAuTourDe(f, x => x.Id == Adversaire);
            var avant = Tour(f);

            await RecevoirAsync(f, Moi, Encoding.UTF8.GetBytes("type.ankama.com/jxy"));

            Assert.Equal(avant, Tour(f));
            Assert.False(await FightHandler.PasserLeTourDemandeAsync(null!, f, Moi));
            Assert.Equal(avant, Tour(f));
        }

        [Fact]
        public async Task Marcher_hors_de_son_tour_ne_deplace_personne()
        {
            var f = Combat(11409, avecAdversaire: false);
            var monstre = f.Buscar(-1);
            JusquAuTourDe(f, x => x.IsMonster);
            int pm = monstre.CurrentMP, cellule = monstre.CellId;

            await RecevoirAsync(f, Moi, BancRejeu.TrameDeMarche(f.MapId, new[] { cellule, cellule + 1 }));

            Assert.Equal(pm, monstre.CurrentMP);
            Assert.Equal(cellule, monstre.CellId);
            Assert.Equal(100, f.Buscar(Moi).CellId);
            Assert.Equal(-1, f.CurrentFighter.Id);
        }

        [Fact]
        public async Task Lancer_un_sort_ou_frapper_hors_de_son_tour_ne_coute_ni_ne_touche_rien()
        {
            var f = Combat(11410, avecAdversaire: false);
            var monstre = f.Buscar(-1);
            var moi = f.Buscar(Moi);
            JusquAuTourDe(f, x => x.IsMonster);
            int pa = monstre.CurrentAP, vieMoi = moi.CurrentHP, vieMonstre = monstre.CurrentHP;

            // Un sort (161, Flèche magique) sur moi, puis le coup d'arme (sort 0).
            await RecevoirAsync(f, Moi, BancRejeu.TrameDeSort(moi.CellId, 161));
            await RecevoirAsync(f, Moi, BancRejeu.TrameDeSort(moi.CellId, 0));

            Assert.Equal(pa, monstre.CurrentAP);
            Assert.Equal(vieMoi, moi.CurrentHP);
            Assert.Equal(vieMonstre, monstre.CurrentHP);
            Assert.Equal(-1, f.CurrentFighter.Id);
        }

        // ─── La fiche hors combat = le combat ──────────────────────────────────────────────────

        private static long BaseSurLaFiche(int stat)
        {
            var kub = ProtoMessage.Parse(ConnectionProtocol.BuildCharacteristics());
            var corps = ProtoMessage.Parse(kub.Fields.Single(x => x.FieldNumber == 2).BytesValue);
            foreach (var champ in corps.Fields.Where(x => x.FieldNumber == 11 && x.WireType == 2))
            {
                var entree = ProtoMessage.Parse(champ.BytesValue);
                long id = entree.Fields.FirstOrDefault(x => x.FieldNumber == 1 && x.WireType == 0)?.VarIntValue ?? 0;
                if (id != stat) continue;
                var boite = entree.Fields.First(x => x.WireType == 2);
                var dedans = ProtoMessage.Parse(boite.BytesValue);
                // f5 { f1: base } pour PA et PM ; f4 { f2: base } pour le reste.
                int champBase = boite.FieldNumber == 5 ? 1 : 2;
                return dedans.Fields.FirstOrDefault(x => x.FieldNumber == champBase && x.WireType == 0)?.VarIntValue ?? 0;
            }
            throw new InvalidOperationException($"La caractéristique {stat} n'est pas dans la fiche.");
        }

        // Étape D1b-115 : la fiche montrait 0 invocation de base, le combat en compte 1, et le bot a
        // vu (D1a-82, tour 5) que le client n'ajoute pas ce 1 lui-même.
        [Theory]
        [InlineData(1)]
        [InlineData(100)]
        [InlineData(200)]
        public void Les_invocations_de_base_de_la_fiche_sont_celles_du_combat(int niveau)
        {
            var session = GameSession.SinSocket();
            using (SessionContext.Push(session))
            {
                session.State.CharacterLevel = niveau;
                long fiche = BaseSurLaFiche(ConnectionProtocol.Stat.Summons);

                Assert.Equal(1, fiche);
                Assert.Equal(FightHandler.BasePlayerSummonLimit, fiche);
                // Sans équipement, le combattant du combat peut tenir exactement autant d'invocations.
                var combattant = FightHandler.BuildPlayerFighter(new FightInstance(11413, 1000));
                Assert.Equal(fiche, FightHandler.SummonLimitFor(combattant, 1));
                Assert.Equal(fiche, FightHandler.SummonCharacteristicFor(combattant).Base);
            }
        }

        [Theory]
        [InlineData(1, 6)]
        [InlineData(99, 6)]
        [InlineData(100, 7)]
        [InlineData(200, 7)]
        public void Les_PA_de_base_de_la_fiche_sont_ceux_du_combat(int niveau, int attendus)
        {
            var session = GameSession.SinSocket();
            using (SessionContext.Push(session))
            {
                session.State.CharacterLevel = niveau;
                long fiche = BaseSurLaFiche(ConnectionProtocol.Stat.ActionPoints);

                Assert.Equal(attendus, fiche);
                Assert.Equal(StatsHandler.PlayerInnateAp(), fiche);
                // Sans équipement, le combattant du combat part avec exactement ces PA.
                var combattant = FightHandler.BuildPlayerFighter(new FightInstance(11411, 1000));
                Assert.Equal(fiche, combattant.MaxAP);
            }
        }

        [Theory]
        [InlineData(1)]
        [InlineData(100)]
        [InlineData(200)]
        public void PM_et_vie_de_base_de_la_fiche_sont_ceux_du_combat(int niveau)
        {
            var session = GameSession.SinSocket();
            using (SessionContext.Push(session))
            {
                session.State.CharacterLevel = niveau;
                var combattant = FightHandler.BuildPlayerFighter(new FightInstance(11412, 1000));

                Assert.Equal(combattant.MaxMP, BaseSurLaFiche(ConnectionProtocol.Stat.MovementPoints));
                Assert.Equal(StatsHandler.PlayerBaseMp, combattant.MaxMP);
                // Sans vitalité ni équipement, la vie du combat est la vie de base de la fiche.
                Assert.Equal(combattant.MaxHP, BaseSurLaFiche(ConnectionProtocol.Stat.LifePoints));
                Assert.Equal(50 + 5 * niveau, combattant.MaxHP);
            }
        }
    }
}
