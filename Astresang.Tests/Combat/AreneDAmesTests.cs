using System.Net;
using System.Net.Sockets;
using Astresang.Launcher;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Ajouts.Combat;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Combat
{
    [CollectionDefinition("Arène des âmes", DisableParallelization = true)]
    public sealed class CollectionAreneDAmes { }

    [Collection("Arène des âmes")]
    public sealed class AreneDAmesTests
    {
        private const int AmeBouftouRoyal = 33684;
        private const long SalleBonta = 220201729;
        private const long PlateauBonta = 220201730;
        private const long VilleBonta = 212599808;
        private const long Personnage = 9_181_000_001;

        [Fact]
        public void Les_95_pierres_choisissent_le_groupe_et_le_grade_du_modele()
        {
            ChargerLeMonde();
            using var cx = new SqliteConnection($"Data Source={Paths.WorldDb};Mode=ReadOnly");
            cx.Open();
            using var q = cx.CreateCommand();
            q.CommandText = """
                SELECT DISTINCT t.Id
                FROM ItemTemplates t, json_each(t.Data, '$.possibleEffects.Array') p
                JOIN ItemEffects e ON e.Rid = json_extract(p.value, '$.rid')
                WHERE e.EffectId = 4057 ORDER BY t.Id;
                """;
            using var lu = q.ExecuteReader();
            int total = 0;
            int monstres = 0;
            var session = GameSession.SinSocket();
            session.State.CharacterId = Personnage;
            session.State.MapId = SalleBonta;
            session.State.CharacterLevel = 40;
            using var contexte = SessionContext.Push(session);
            while (lu.Read())
            {
                int modele = lu.GetInt32(0);
                var effets = ItemUseHandler.EffetsDuModele(modele)!;
                var plan = UsageObjets.Planifier(effets, ItemUseHandler.Criteres(modele),
                    new EtatUsage(40, 0, new Dictionary<int, int>(), 100), false);
                Assert.False(plan.SansEffetConnu);
                Assert.Empty(plan.Inconnus);
                Assert.True(plan.Consomme);
                Assert.Equal(4057, Assert.Single(plan.Actions).Effet.Effect);
                var combat = Assert.IsType<FightInstance>(FightHandler.PreparerAreneDAmes(effets));
                Assert.Equal(PlateauBonta, combat.MapId);
                Assert.Equal(effets.Where(e => e.Effect == 4058).Select(e => ((int)e.Value, (int)e.DiceNum - 1)),
                    combat.Rojo.Select(m => (m.MonsterId, m.GradeIndex)));
                Assert.All(combat.Rojo, m => Assert.Contains(m.CellId, combat.RedPlacementCells));
                Assert.Equal(combat.Rojo.Count, combat.Rojo.Select(m => m.CellId).Distinct().Count());
                total++;
                monstres += combat.Rojo.Count;
            }
            Assert.Equal(95, total);
            Assert.Equal(114, monstres);
            Assert.False(session.State.IsInFight);
            Assert.Equal(8, AreneDAmes.Salles.Count);
            foreach (var (salle, plateau) in AreneDAmes.Salles)
            {
                session.State.MapId = salle;
                var combat = Assert.IsType<FightInstance>(FightHandler.PreparerAreneDAmes(
                    ItemUseHandler.EffetsDuModele(AmeBouftouRoyal)!));
                Assert.Equal(plateau, combat.MapId);
                Assert.All(combat.RedPlacementCells, c => Assert.Contains(c, MapManager.GetFightWalkable(plateau)));
            }
        }

        [Fact]
        public async Task Usage_refuse_hors_arene_et_si_le_debit_echoue()
        {
            ChargerLeMonde();
            var session = GameSession.SinSocket();
            session.State.CharacterId = Personnage;
            session.State.CharacterLevel = 40;
            session.State.MapId = VilleBonta;
            using var contexte = SessionContext.Push(session);
            var pierre = Equipment.Create(AmeBouftouRoyal, 2, Array.Empty<Equipment.ItemEffect>())!;
            try
            {
                Assert.Equal(0, await ItemUseHandler.UtiliserAsync(session, null, pierre.Uid, 1));
                Assert.Equal(2, Quantite(pierre.Uid));
                Assert.Equal(2, pierre.Quantity);
                session.State.MapId = SalleBonta;
                long uidSansLigne = DatabaseManager.NextItemUid();
                Equipment.Add(uidSansLigne, AmeBouftouRoyal, 1, Equipment.Bag, "[]");
                Assert.Equal(0, await ItemUseHandler.UtiliserAsync(session, null, uidSansLigne, 1));
                Assert.Equal(1, Equipment.ByUid(uidSansLigne)!.Quantity);
                Assert.Null(FightHandler.FightOf(Personnage));
            }
            finally
            {
                DatabaseManager.DestroyCharacterItem(Personnage, pierre.Uid, int.MaxValue);
            }
        }

        /// <summary>
        /// D1b-181b (relecture D1b-192, M2) : une faute pendant l'installation du combat ne coûte pas la pierre,
        /// et le porteur n'est ni en combat ni ailleurs que dans la salle.
        /// </summary>
        [Fact]
        public async Task Une_faute_d_installation_rend_la_pierre_et_la_session_intactes()
        {
            ChargerLeMonde();
            var session = GameSession.SinSocket();
            session.State.CharacterId = Personnage;
            session.State.CharacterName = "Essai arène";
            session.State.CharacterLevel = 40;
            session.State.MapId = SalleBonta;
            session.State.CellId = MapManager.GetNearestWalkableCell(SalleBonta, 250);
            int caseDepart = session.State.CellId;
            session.BindAccount(Personnage, 1);
            session.EnterWorld();
            FightHandler.FauteDInstallationPourTests = _ => throw new InvalidOperationException("faute d'essai");
            try
            {
                using var contexte = SessionContext.Push(session);
                var pierre = Equipment.Create(AmeBouftouRoyal, 1, ItemUseHandler.EffetsDuModele(AmeBouftouRoyal)!)!;
                Assert.Equal(1, Quantite(pierre.Uid));
                await ItemUseHandler.UtiliserAsync(session, null, pierre.Uid, 1);
                Assert.Equal(1, Quantite(pierre.Uid));
                Assert.NotNull(Equipment.ByUid(pierre.Uid));
                Assert.Null(FightHandler.FightOf(Personnage));
                Assert.False(session.State.IsInFight);
                Assert.Equal(0, session.State.FightId);
                Assert.Equal(SalleBonta, session.State.MapId);
                Assert.Equal(caseDepart, session.State.CellId);
            }
            finally
            {
                FightHandler.FauteDInstallationPourTests = null;
                var combat = FightHandler.FightOf(Personnage);
                if (combat != null) FightHandler.RejeuRetirer(combat);
                foreach (var item in DatabaseManager.LoadInventory(Personnage))
                    DatabaseManager.DestroyCharacterItem(Personnage, item.Uid, int.MaxValue);
            }
        }

        /// <summary>D1b-290 : le compagnon équipé du porteur de la pierre entre dans l'arène des âmes, de son côté.</summary>
        [Fact]
        public void Le_compagnon_du_porteur_entre_dans_l_arene()
        {
            ChargerLeMonde();
            var session = GameSession.SinSocket();
            session.State.CharacterId = Personnage;
            session.State.CharacterName = "Essai arène";
            session.State.CharacterLevel = 40;
            session.State.MapId = SalleBonta;
            session.State.CellId = MapManager.GetNearestWalkableCell(SalleBonta, 250);
            FightHandler.PorteDesCompagnonsPourTests = id => id == Personnage ? 1 : 0;
            FightInstance? combat = null;
            try
            {
                using var contexte = SessionContext.Push(session);
                combat = Assert.IsType<FightInstance>(FightHandler.PreparerAreneDAmes(ItemUseHandler.EffetsDuModele(AmeBouftouRoyal)!));
                FightHandler.InstallerAreneDAmes(combat);
                var compagnon = Assert.Single(combat.Azul, f => f.MaitreCompagnon == Personnage);
                Assert.Equal(1, compagnon.CompagnonId);
                Assert.Equal(FightInstance.Azules, compagnon.TeamId);
                Assert.Contains(compagnon.CellId, combat.BluePlacementCells);
                Assert.Equal(combat.Todos.Count(), combat.Todos.Select(f => f.Id).Distinct().Count());
                Assert.Equal(2, combat.Azul.Count);
            }
            finally
            {
                FightHandler.PorteDesCompagnonsPourTests = null;
                if (combat != null) FightHandler.RejeuRetirer(combat);
                session.State.IsInFight = false;
                session.State.FightId = 0;
            }
        }

        [Theory]
        [InlineData(FightInstance.Azules)]
        [InlineData(FightInstance.Rojos)]
        public async Task La_pierre_part_une_fois_et_le_combat_se_termine_sans_client(int gagnant)
        {
            ChargerLeMonde();
            using var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)ecoute.LocalEndpoint).Port);
            using var serveur = await ecoute.AcceptTcpClientAsync();
            using var lecture = new CancellationTokenSource();
            var vider = client.GetStream().CopyToAsync(Stream.Null, lecture.Token);
            var session = new GameSession(serveur.GetStream());
            session.State.CharacterId = Personnage;
            session.State.CharacterName = "Essai arène";
            session.State.CharacterLevel = 40;
            session.State.MapId = SalleBonta;
            session.State.CellId = MapManager.GetNearestWalkableCell(SalleBonta, 250);
            session.State.CarteSauvegarde = VilleBonta;
            int caseDepart = session.State.CellId;
            session.BindAccount(Personnage, 1);
            session.EnterWorld();
            SessionRegistry.Register(session);

            string dossier = Path.Combine(Path.GetTempPath(), $"arene-ames-{Guid.NewGuid():N}");
            var journal = new MagasinCombats(Path.Combine(dossier, "combats.db"), Path.Combine(dossier, "archives"));
            JournalCombats.Brancher(journal, new EcrivainCombats(direct: true));
            try
            {
                using var contexte = SessionContext.Push(session);
                var anciensEffets = ItemUseHandler.EffetsDuModele(AmeBouftouRoyal)!;
                var pierre = Equipment.Create(AmeBouftouRoyal, 2, anciensEffets)!;
                var demande = ConnectionProtocol.Push(ItemUseHandler.Message, Pb.New().Var(3, pierre.Uid).Build());
                await ItemUseHandler.UseAsync(session, session.Stream, demande);
                var combat = Assert.IsType<FightInstance>(FightHandler.FightOf(Personnage));
                Assert.Same(FightRules.AreneDAmes, combat.Reglas);
                Assert.Equal(PlateauBonta, session.State.MapId);
                Assert.Equal(SalleBonta, session.State.RoleplayMapId);
                var bouftou = Assert.Single(combat.Rojo);
                Assert.Equal(147, bouftou.MonsterId);
                Assert.Equal(4, bouftou.GradeIndex);
                Assert.Equal(1, Quantite(pierre.Uid));
                for (int i = 0; i < 2; i++) await ItemUseHandler.UseAsync(session, session.Stream, demande);
                Assert.Equal(1, Quantite(pierre.Uid));

                long xpAvant = session.State.Experience;
                long kamasAvant = session.State.Kamas;
                Assert.Null(await FightHandler.GanarPorElStaffAsync(combat, gagnant));
                Assert.Null(FightHandler.FightOf(Personnage));
                Assert.False(session.State.IsInFight);
                Assert.Equal(SalleBonta, session.State.MapId);
                Assert.Equal(caseDepart, session.State.CellId);
                Assert.Equal(gagnant == FightInstance.Azules, session.State.Experience > xpAvant);
                Assert.Equal(gagnant == FightInstance.Azules, session.State.Kamas > kamasAvant);
                Assert.Equal(1, Quantite(pierre.Uid));

                long numero = JournalCombats.NumeroDe(combat);
                Assert.True(numero > 0);
                SessionRegistry.Unregister(session);
                var rejeu = await BancRejeu.RejouerAsync(journal, numero);
                Assert.True(rejeu.Identique, rejeu.Ecart);
                Assert.Equal(gagnant == FightInstance.Azules ? "bleu" : "rouge", rejeu.Gagnant);
            }
            finally
            {
                var combat = FightHandler.FightOf(Personnage);
                if (combat != null)
                {
                    combat.CancelPlacementTimer();
                    combat.CancelTurnTimer();
                    FightHandler.RejeuRetirer(combat);
                }
                SessionRegistry.Unregister(session);
                JournalCombats.Debrancher();
                foreach (var item in DatabaseManager.LoadInventory(Personnage))
                    DatabaseManager.DestroyCharacterItem(Personnage, item.Uid, int.MaxValue);
                await lecture.CancelAsync();
                try { await vider; } catch (OperationCanceledException) { }
            }
        }

        [Fact]
        public void Les_gains_appliquent_le_bonus_de_la_pierre_sans_ceux_du_jour()
        {
            var reglages = new ServiceReglages(new[]
            {
                Reglage.Texte("taux.xp", "Taux", "", "1"),
                Reglage.Texte("taux.evenement.xp", "Taux", "", "2"),
                Reglage.Texte("taux.evenement.debut", "Taux", "", ""),
                Reglage.Texte("taux.evenement.fin", "Taux", "", ""),
                Reglage.Nombre("taux.bonus_du_jour.xp", "Taux", "", 50),
                Reglage.Nombre("taux.plafond_personnel.xp", "Taux", "", 50),
                Reglage.Nombre(AreneDAmes.CleBonus, "Arène", "", 10),
            }, null, Profil.Developpement);
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            var contexte = new ContexteTaux { Reglages = reglages };
            Assert.Equal(300L, registre.Appliquer(GainTaux.Xp, contexte, 100));
            var enArene = contexte with { EnAreneDAmes = true };
            Assert.Equal(110L, registre.Appliquer(GainTaux.Xp, enArene, 100));
            Assert.Equal(80L, registre.Appliquer(GainTaux.Xp, enArene with { BonusGroupeArene = -20 }, 100));
            var effets = AreneDAmes.EffetsCaptures(AmeBouftouRoyal, 42);
            Assert.Equal(42, AreneDAmes.BonusEnregistre(Equipment.ParseEffects(effets)));
        }

        [Fact]
        public void Une_ancienne_pierre_affiche_le_groupe_et_le_grade()
        {
            var ligne = ConnectionProtocol.ItemBody(AmeBouftouRoyal, Array.Empty<Equipment.ItemEffect>(), 1, 1).Build();
            var effets = ProtoMessage.Parse(ligne).Fields.Where(f => f.FieldNumber == 2)
                .Select(f => ProtoMessage.Parse(f.BytesValue)).ToList();
            Assert.Equal(2, effets.Count);
            var groupe = effets.Single(e => e.Fields.Any(f => f.FieldNumber == 11 && f.VarIntValue == 4058));
            var des = ProtoMessage.Parse(groupe.Fields.Single(f => f.FieldNumber == 6).BytesValue);
            Assert.Equal(147L, des.Fields.Single(f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal(5L, des.Fields.Single(f => f.FieldNumber == 2).VarIntValue);
        }

        [Fact]
        public void Retour_sur_la_case_de_depart_quand_les_listes_de_marche_divergent()
        {
            var session = GameSession.SinSocket();
            session.State.MapId = PlateauBonta;
            session.State.RoleplayMapId = SalleBonta;
            session.State.RoleplayCellId = 250;
            MapManager.WalkableCells.TryGetValue(SalleBonta, out var marche);
            MapManager.RoleplayCells.TryGetValue(SalleBonta, out var role);
            try
            {
                MapManager.WalkableCells.Remove(SalleBonta);
                MapManager.RoleplayCells[SalleBonta] = new HashSet<int> { 263 };
                using var contexte = SessionContext.Push(session);
                FightHandler.BackToRoleplayMap();
                Assert.Equal(SalleBonta, session.State.MapId);
                Assert.Equal(250, session.State.CellId);
            }
            finally
            {
                if (marche == null) MapManager.WalkableCells.Remove(SalleBonta);
                else MapManager.WalkableCells[SalleBonta] = marche;
                if (role == null) MapManager.RoleplayCells.Remove(SalleBonta);
                else MapManager.RoleplayCells[SalleBonta] = role;
            }
        }

        private static void ChargerLeMonde()
        {
            MobSpawnManager.EnsureMonsterData();
            if (MapManager.GetMapInfo(PlateauBonta) == null) MapManager.Initialize();
        }

        private static int Quantite(long uid)
            => DatabaseManager.LoadInventory(Personnage).Single(i => i.Uid == uid).Quantity;
    }
}
