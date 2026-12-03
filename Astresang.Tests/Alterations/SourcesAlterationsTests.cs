using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Ajouts.Alterations;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Content;
using Xunit;

namespace Astresang.Tests.Alterations
{
    /// <summary>
    /// Les sources des altérations (étape D1b-287) : objets (2892, 2893, critère HA), oracles de guilde (activés une
    /// fois par membre, avec leur bonus), butin d'altération (objet -1) et critères HA/HS du butin, fiche hors combat.
    /// </summary>
    [Collection("Altérations")]
    public sealed class SourcesAlterationsTests : IDisposable
    {
        private const long Perso = 5252, Autre = 5353, Guilde = 77;
        private readonly string _dossier;
        private readonly MagasinAlterations _magasin;
        private long _maintenant = 1_800_000_000_000;
        private readonly List<string> _ordre = new();

        public SourcesAlterationsTests()
        {
            _dossier = Path.Combine(Path.GetTempPath(), "alterations-287-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dossier);
            _magasin = MagasinAlterations.Creer($"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False");
            ServiceAlterations.PourLesTests(_magasin, () => _maintenant,
                p => (op, corps) => { lock (_ordre) _ordre.Add(op); return Task.CompletedTask; });
            EffetsAlterations.Meta = id => id switch { 118 => (10, 1), 125 => (11, 1), _ => (0, 0) };
            Criteres.Alteration = UsageAlterations.AAlteration;
            Criteres.CategorieAlteration = UsageAlterations.ACategorie;
        }

        public void Dispose()
        {
            EffetsAlterations.Meta = Astresang.Server.DatabaseManager.EffectMeta;
            Criteres.Alteration = null;
            Criteres.CategorieAlteration = null;
            ConditionsDuButin.AlterationDuJoueur = null;
            try { Directory.Delete(_dossier, true); } catch { }
        }

        private static GameSession Session(long perso)
        {
            var s = GameSession.SinSocket();
            s.State.CharacterId = perso;
            return s;
        }

        private static EtatUsage Etat() => new(100, 0, new Dictionary<int, int>(), 100);

        // ─── Objets : 2892, 2893, HA ─────────────────────────────────────────────

        [Fact]
        public void Les_effets_2892_et_2893_ont_leur_traitement()
        {
            Assert.Equal(2892, UsageObjets.Traitement(2892)?.Effet);
            Assert.Equal(2893, UsageObjets.Traitement(2893)?.Effet);
        }

        [Fact]
        public void Un_bonbon_ne_se_reprend_pas_pendant_qu_il_agit()
        {
            // Chiquette exaltante du mercenaire 27469 : 2892 (129) + 983, condition HA!129.
            var effets = new[] { new Equipment.ItemEffect(2892, 0, 129, 0), new Equipment.ItemEffect(983, 0, 0, 0) };
            using (SessionContext.Push(Session(Perso)))
            {
                var plan = UsageObjets.Planifier(effets, "HA!129", Etat(), enCombat: false);
                Assert.True(plan.Consomme);
                Assert.Null(plan.Refus);
                Assert.Single(plan.Actions);

                ServiceAlterations.Donner(Perso, 129);
                var deux = UsageObjets.Planifier(effets, "HA!129", Etat(), enCombat: false);
                Assert.Equal(MessageJeu.PasLesConditions, deux.Refus);
            }
        }

        [Fact]
        public void Un_eclat_ne_se_prend_pas_avec_un_autre_de_sa_categorie()
        {
            // Éclat 30469 : 2892 (548, catégorie 52), condition « PL>19&ha!52 » (minuscules : la catégorie).
            var effets = new[] { new Equipment.ItemEffect(2892, 0, 548, 0) };
            using (SessionContext.Push(Session(Perso)))
            {
                Assert.Null(UsageObjets.Planifier(effets, "PL>19&ha!52", Etat(), enCombat: false).Refus);
                ServiceAlterations.Donner(Perso, 549);   // un autre éclat de la catégorie 52
                Assert.Equal(MessageJeu.PasLesConditions, UsageObjets.Planifier(effets, "PL>19&ha!52", Etat(), enCombat: false).Refus);
            }
        }

        [Fact]
        public async Task L_elixir_pose_son_alteration_et_retire_les_deux_autres()
        {
            // Élixir uchronique mineur 20962 : 2892 (50), 2893 (51), 2893 (52).
            ServiceAlterations.Donner(Perso, 51);
            var session = Session(Perso);
            var objet = new Equipment.Item { Template = 20962, Uid = 1 };
            var c = new ContexteUsage(session, null, objet);
            using (SessionContext.Push(session))
            {
                await UsageObjets.Traitement(2892)!.Appliquer(c, new Equipment.ItemEffect(2892, 0, 50, 0), 1);
                await UsageObjets.Traitement(2893)!.Appliquer(c, new Equipment.ItemEffect(2893, 0, 51, 0), 1);
                await UsageObjets.Traitement(2893)!.Appliquer(c, new Equipment.ItemEffect(2893, 0, 52, 0), 1);
            }
            var l = _magasin.Lire(Perso);
            Assert.Equal(new[] { 50 }, l.Select(a => a.Alteration).ToArray());
            Assert.Equal(UsageAlterations.SourceObjet, l[0].Source);
            Assert.Equal(SorteDuree.Combats, l[0].Sorte);   // 811 : 15 combats
            Assert.Equal(15, l[0].Valeur);
            Assert.Contains("lzs", _ordre);
            Assert.Contains("lzo", _ordre);
        }

        [Fact]
        public void Une_alteration_inconnue_garde_l_objet()
            => Assert.Equal(0, UsageAlterations.PrevoirAjout(new Equipment.ItemEffect(2892, 0, 99999, 0)).Montant);

        // ─── Fiche hors combat ──────────────────────────────────────────────────

        [Fact]
        public void La_fiche_porte_les_caracteristiques_et_se_renvoie()
        {
            int avant = ServiceAlterations.FichesRenvoyees;
            ServiceAlterations.Donner(Perso, 427);   // perlequin : +50 force, 60 min
            Assert.Equal(50, EffetsAlterations.PourLaFiche(Perso, 10));
            Assert.Equal(avant + 1, ServiceAlterations.FichesRenvoyees);
            ServiceAlterations.Donner(Perso, 816);   // XP seulement : la fiche ne bouge pas
            Assert.Equal(avant + 1, ServiceAlterations.FichesRenvoyees);
            _maintenant += 61 * 60_000L;
            Assert.Equal(0, EffetsAlterations.PourLaFiche(Perso, 10));   // finie : retirée
            Assert.Equal(avant + 2, ServiceAlterations.FichesRenvoyees);
            Assert.Equal(0, EffetsAlterations.PourLaFiche(Perso + 9, 10));
        }

        [Theory]
        [InlineData(200, 100)]
        [InlineData(150, 50)]
        [InlineData(100, 0)]
        [InlineData(50, 50)]
        public void Le_bonus_se_lit_comme_un_multiplicateur(int valeur, int bonus)
            => Assert.Equal(bonus, EffetsAlterations.BonusDeLaValeur(valeur));

        // ─── Oracles ────────────────────────────────────────────────────────────

        [Fact]
        public async Task Un_oracle_s_active_une_fois_par_membre_avec_son_bonus()
        {
            var maintenant = DateTimeOffset.FromUnixTimeMilliseconds(_maintenant);
            string achat = maintenant.AddHours(20).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ");

            string? r = await GuildOracles.ActivateAsync(Guilde, Perso, 1, achat, maintenant,
                () => { lock (_ordre) _ordre.Add("jkx"); return Task.CompletedTask; });
            Assert.Null(r);
            var a = _magasin.Lire(Perso).Single();
            Assert.Equal((859, GuildOracles.SourceOracle, SorteDuree.Heure), (a.Alteration, a.Source, a.Sorte));
            Assert.Equal(_maintenant + 120 * 60_000L, a.Valeur);                  // 2 heures
            Assert.Equal(new[] { "jkx", "lzs" }, _ordre.ToArray());               // l'ordre de la capture
            Assert.Equal(50m, EffetsAlterations.Bonus(GainTaux.Xp, Perso, 0));    // savoir : +50 % d'XP

            Assert.Equal("déjà activé", await GuildOracles.ActivateAsync(Guilde, Perso, 1, achat, maintenant));
            Assert.Null(await GuildOracles.ActivateAsync(Guilde, Autre, 1, achat, maintenant));
            Assert.Equal(2, _magasin.ActivationsOracle(Guilde, 1, achat));
            Assert.Null(await GuildOracles.ActivateAsync(Guilde, Perso, 2, achat, maintenant));   // fortune, en même temps
            Assert.Equal(50m, EffetsAlterations.Bonus(GainTaux.Butin, Perso, 0));

            // Un nouvel achat (nouvelle échéance) se réactive ; un achat passé ou absent, non.
            string rachat = maintenant.AddHours(23).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ");
            Assert.Null(await GuildOracles.ActivateAsync(Guilde, Perso, 1, rachat, maintenant));
            Assert.Equal("plus de 24 h", await GuildOracles.ActivateAsync(Guilde, Perso, 1, achat, maintenant.AddHours(21)));
            Assert.Equal("pas acheté", await GuildOracles.ActivateAsync(Guilde, Perso, 3, null!, maintenant));
            Assert.Equal("oracle inconnu", await GuildOracles.ActivateAsync(Guilde, Perso, 9, achat, maintenant));
        }

        // ─── Butin ──────────────────────────────────────────────────────────────

        private sealed class Faits : IFaitsDuButin
        {
            public int Niveau => 200;
            public long Carte => 1;
            public int SousZone => 1;
            public bool MonstreBoss => false;
            public int Quantite(int objet) => 0;
            public bool QueteFinie(int quete) => false;
            public bool QueteEnCours(int quete) => false;
            public bool ObjectifFait(int objectif) => false;
            public bool ObjectifOuvert(int objectif) => false;
            public bool SuccesObtenu(int succes) => false;
            public int NiveauMetier(int metier) => 0;
            public bool ArmeDeChasse => false;
            public bool? AAlteration(int alteration) => ServiceAlterations.A(Perso, alteration);
            public HashSet<int> Etats { get; } = new();
            public bool? AEtat(int etat) => Etats.Contains(etat);
        }

        [Fact]
        public void Une_ligne_d_alteration_qui_tombe_la_pose_une_fois()
        {
            // Exécrabe 8332 : objet -1, alteration 889, 100 %, HA!889.
            var table = new List<MonsterDrop>
            {
                new() { AlterationId = 889, PercentDrop = 100, ReceiverCriterion = "HA!889" },
                new() { ObjectId = 32464, PercentDrop = 100 },
            };
            var faits = new Faits();
            bool Recoit(MonsterDrop d) => Criterion.Met(d.ReceiverCriterion, c => ConditionsDuButin.Repondre(c, faits));

            var butin = new Dictionary<int, int>();
            TirageButin.Tirer(table, Recoit, d => d.PercentDrop, () => 0, butin, d => ServiceAlterations.Butin(Perso, d.AlterationId, 8332));
            Assert.Equal(new[] { 32464 }, butin.Keys.ToArray());
            var a = _magasin.Lire(Perso).Single();
            Assert.Equal((889, ServiceAlterations.SourceButin), (a.Alteration, a.Source));

            // L'a déjà : HA!889 faux, rien de plus ; sans traitement (percepteur), la ligne ne se tire pas.
            TirageButin.Tirer(table, Recoit, d => d.PercentDrop, () => 0, butin, d => throw new InvalidOperationException());
            var autre = new Dictionary<int, int>();
            TirageButin.Tirer(table, _ => true, d => d.PercentDrop, () => 0, autre);
            Assert.Equal(new[] { 32464 }, autre.Keys.ToArray());
        }

        [Fact]
        public void Les_criteres_HA_et_HS_du_butin_se_lisent()
        {
            var faits = new Faits();
            faits.Etats.Add(3383);
            Answer R(string critere) => Criterion.Evaluate(critere, c => ConditionsDuButin.Repondre(c, faits));
            Assert.Equal(Answer.False, R("HA=50"));
            Assert.Equal(Answer.True, R("HA!50"));
            Assert.Equal(Answer.True, R("HS=3383"));
            Assert.Equal(Answer.False, R("HS!3383"));
            ServiceAlterations.Donner(Perso, 50);
            Assert.Equal(Answer.True, R("HA=50"));
            // Un faits sans réponse (hors combat) : HS reste inconnu, comme avant.
            ConditionsDuButin.AlterationDuJoueur = _ => null;
            Assert.Equal(Answer.Unknown, Criterion.Evaluate("HS=3383", c => ConditionsDuButin.Repondre(c, new FaitsSansEtat())));
            Assert.Equal(Answer.Unknown, Criterion.Evaluate("HA=50", c => ConditionsDuButin.Repondre(c, new FaitsSansEtat())));
        }

        private sealed class FaitsSansEtat : IFaitsDuButin
        {
            public int Niveau => 1;
            public long Carte => 1;
            public int SousZone => 1;
            public bool MonstreBoss => false;
            public int Quantite(int objet) => 0;
            public bool QueteFinie(int quete) => false;
            public bool QueteEnCours(int quete) => false;
            public bool ObjectifFait(int objectif) => false;
            public bool ObjectifOuvert(int objectif) => false;
            public bool SuccesObtenu(int succes) => false;
            public int NiveauMetier(int metier) => 0;
            public bool ArmeDeChasse => false;
        }
    }
}
