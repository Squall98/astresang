using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Identite.ChangementClasse;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.ChangementClasse
{
    /// <summary>
    /// Les potions de remodelage et la fenêtre du jeu (étape D1b-296) : palier (condition PL du modèle), attente en base,
    /// messages kkz / lwe / lvq / lwd, choix appliqué par le moteur de D1b-295 (classe) puis nom, sexe, visage, couleurs.
    /// </summary>
    public sealed class RemodelageTests : IDisposable
    {
        private const long Perso = 4242;
        private readonly SqliteConnection _c;

        private sealed class Donnees : IDonneesRemodelage
        {
            public bool Jouable(int classe, int sexe) => classe is >= 1 and <= 18 or 20;
            public int TeteParDefaut(int classe, int sexe) => 1000 + classe * 10 + sexe;
            public string Aspect(int classe, int sexe, int tete, long personnage) => $"ASPECT{classe:X2}{tete:X4}";
            public IReadOnlyCollection<int> SortsDeLaClasse(int classe) => classe == 9 ? new[] { 100, 101 } : Array.Empty<int>();
            public string Conditions(int modele) => "";
            public int Capital(int niveau) => (niveau - 1) * 5;
            // Les têtes 1000 + classe*10 + sexe, et une seconde (+5) par classe et sexe.
            public bool TeteValide(int tete, int classe, int sexe) => tete == 1000 + classe * 10 + sexe || tete == 1005 + classe * 10 + sexe;
            public string AspectAvecCouleurs(int classe, int sexe, int tete, IReadOnlyList<long>? couleurs, long personnage)
                => $"ASPECT{classe:X2}{tete:X4}" + (couleurs == null ? "" : "C" + string.Join("-", couleurs));
            public string? NomRefuse(string nom, long compte) => nom == "Pris" ? "pris" : null;
        }

        public RemodelageTests()
        {
            _c = new SqliteConnection("Data Source=:memory:");
            _c.Open();
            Executer(@"
                CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER, Name TEXT, Breed INTEGER, Sex INTEGER,
                    Level INTEGER, RemainingPoints INTEGER, Vitality INTEGER, Wisdom INTEGER, Strength INTEGER,
                    Intelligence INTEGER, Chance INTEGER, Agility INTEGER, Look TEXT, HeadId INTEGER);
                CREATE TABLE CharacterSpellChoices (CharacterId INTEGER, PairId INTEGER, SpellId INTEGER, PRIMARY KEY (CharacterId, PairId));
                CREATE TABLE CharacterSpellBar (CharacterId INTEGER, Slot INTEGER, SpellId INTEGER, PRIMARY KEY (CharacterId, Slot));
                CREATE TABLE CharacterItems (CharacterId INTEGER, Uid INTEGER, Gid INTEGER, Quantity INTEGER, Position INTEGER, Effects TEXT);
                INSERT INTO Characters VALUES (4242, 1, 'Essai', 9, 0, 40, 0, 195, 0, 0, 0, 0, 0, 'VIEUX', 1090);
                INSERT INTO CharacterSpellBar VALUES (4242, 0, 100);");
        }

        public void Dispose() => _c.Dispose();

        private void Executer(string sql)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private T Un<T>(string sql)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = sql;
            return (T)Convert.ChangeType(cmd.ExecuteScalar()!, typeof(T));
        }

        private ResultatRemodelage Appliquer(ChoixRemodelage choix, long compte = 1)
            => AppliquerRemodelage.Appliquer(_c, compte, Perso, choix, new Donnees());

        // ─── Les potions ────────────────────────────────────────────────────

        [Fact]
        public void Chaque_effet_donne_ce_qu_il_permet_et_ce_qu_il_oblige()
        {
            Assert.Equal(ChangementsPermis.Classe | ChangementsPermis.Sexe | ChangementsPermis.Visage | ChangementsPermis.Couleurs,
                         Remodelage.DeLEffet(854));
            Assert.Equal(ChangementsPermis.Classe, Remodelage.ObligatoireDe(854));
            Assert.Equal(ChangementsPermis.Nom, Remodelage.DeLEffet(850));
            Assert.Equal(ChangementsPermis.Couleurs, Remodelage.DeLEffet(851));
            Assert.Equal(ChangementsPermis.Sexe | ChangementsPermis.Visage, Remodelage.DeLEffet(852));
            Assert.Equal(ChangementsPermis.Aucun, Remodelage.DeLEffet(110));
        }

        [Theory]
        [InlineData(854)]
        [InlineData(850)]
        [InlineData(851)]
        [InlineData(852)]
        public void Les_quatre_effets_sont_inscrits_a_l_usage(int effet)
        {
            var t = UsageObjets.Traitement(effet);
            Assert.NotNull(t);
            Assert.NotNull(t!.Ecrire);
        }

        private static EtatUsage Niveau(int n) => new(n, 0, new Dictionary<int, int>(), 100);

        private static readonly Equipment.ItemEffect[] Potion =
            { new(854, 0, 0, 0), new(983, 0, 0, 0) };

        [Fact]
        public void La_potion_60_passe_au_niveau_40_et_part()
        {
            var plan = UsageObjets.Planifier(Potion, "PL<61", Niveau(40), enCombat: false);
            Assert.Null(plan.Refus);
            Assert.True(plan.Consomme);
            Assert.Contains(plan.Actions, a => a.Traitement.Effet == 854);
        }

        [Theory]
        [InlineData(61)]
        [InlineData(70)]
        [InlineData(200)]
        public void Au_dessus_du_palier_la_potion_est_refusee_et_reste(int niveau)
        {
            var plan = UsageObjets.Planifier(Potion, "PL<61", Niveau(niveau), enCombat: false);
            Assert.Equal(MessageJeu.PasLeNiveau, plan.Refus);
            Assert.False(plan.Consomme);
        }

        [Fact]
        public void En_combat_la_potion_est_refusee()
        {
            var plan = UsageObjets.Planifier(Potion, "PL<61", Niveau(40), enCombat: true);
            Assert.Equal(MessageJeu.ImpossibleEnCombat, plan.Refus);
        }

        [Fact]
        public void La_potion_sans_palier_passe_a_tout_niveau()
        {
            Assert.Null(UsageObjets.Planifier(Potion, "", Niveau(200), enCombat: false).Refus);
        }

        // ─── L'attente en base ──────────────────────────────────────────────

        [Fact]
        public void Une_potion_bue_attend_puis_s_efface()
        {
            Assert.Equal(ChangementsPermis.Aucun, Remodelage.EnAttente(_c, Perso).Permis);
            Assert.True(Remodelage.Ajouter(_c, Perso, 854, 29124));
            Assert.False(Remodelage.Ajouter(_c, Perso, 854, 29124));   // déjà en attente
            var (permis, obligatoire) = Remodelage.EnAttente(_c, Perso);
            Assert.Equal(Remodelage.DeLEffet(854), permis);
            Assert.Equal(ChangementsPermis.Classe, obligatoire);

            Assert.True(Remodelage.Ajouter(_c, Perso, 850, 10860));     // le nom s'ajoute
            Assert.Equal(Remodelage.DeLEffet(854) | ChangementsPermis.Nom, Remodelage.EnAttente(_c, Perso).Permis);

            Remodelage.Effacer(_c, Perso);
            Assert.Equal(ChangementsPermis.Aucun, Remodelage.EnAttente(_c, Perso).Permis);
        }

        [Fact]
        public void L_ecriture_se_fait_dans_la_transaction_du_retrait()
        {
            Remodelage.CreerTable(_c);
            using (var tx = _c.BeginTransaction())
            {
                Remodelage.Ajouter(_c, Perso, 854, 29124, tx);
                tx.Rollback();
            }
            Assert.Equal(ChangementsPermis.Aucun, Remodelage.EnAttente(_c, Perso).Permis);
        }

        // ─── Le choix appliqué ──────────────────────────────────────────────

        [Fact]
        public void Le_choix_de_la_fenetre_change_la_classe_par_le_moteur()
        {
            Remodelage.Ajouter(_c, Perso, 854, 29124);
            var r = Appliquer(new ChoixRemodelage(Classe: 8, Sexe: 0, Tete: 1080));

            Assert.True(r.Fait, r.Refus);
            Assert.Equal(new[] { "classe" }, r.Changes);
            Assert.True(r.Classe!.Fait);
            Assert.Equal((9, 8), (r.Classe.Ancienne, r.Classe.Nouvelle));
            Assert.Equal(8, Un<int>("SELECT Breed FROM Characters WHERE Id = 4242"));
            Assert.Equal(195, Un<int>("SELECT RemainingPoints FROM Characters WHERE Id = 4242"));
            Assert.Equal(0, Un<int>("SELECT COUNT(*) FROM CharacterSpellBar WHERE CharacterId = 4242"));
            Assert.Equal(ChangementsPermis.Aucun, Remodelage.EnAttente(_c, Perso).Permis);   // la potion est consommée pour de bon
        }

        [Fact]
        public void Avec_la_classe_le_sexe_le_visage_et_les_couleurs_suivent()
        {
            Remodelage.Ajouter(_c, Perso, 854, 29124);
            var r = Appliquer(new ChoixRemodelage(8, 1, 1081, "Autre", new long[] { 255, -1, 65280 }, 1086));

            Assert.True(r.Fait, r.Refus);
            Assert.Equal(new[] { "classe", "sexe", "visage", "couleurs" }, r.Changes);   // pas le nom : la potion 854 ne le permet pas
            Assert.Equal(1, Un<int>("SELECT Sex FROM Characters WHERE Id = 4242"));
            Assert.Equal(1086, Un<int>("SELECT HeadId FROM Characters WHERE Id = 4242"));      // le visage choisi (valable)
            Assert.Equal("ASPECT08043EC255--1-65280", Un<string>("SELECT Look FROM Characters WHERE Id = 4242"));
            Assert.Equal("Essai", Un<string>("SELECT Name FROM Characters WHERE Id = 4242"));
        }

        [Fact]
        public void Sans_potion_rien_ne_change()
        {
            var r = Appliquer(new ChoixRemodelage(Classe: 8));
            Assert.False(r.Fait);
            Assert.Equal("rien_en_attente", r.Refus);
            Assert.Equal(9, Un<int>("SELECT Breed FROM Characters WHERE Id = 4242"));
        }

        [Fact]
        public void La_meme_classe_est_refusee_et_la_potion_attend_encore()
        {
            Remodelage.Ajouter(_c, Perso, 854, 29124);
            var r = Appliquer(new ChoixRemodelage(Classe: 9));
            Assert.Equal("classe_obligatoire", r.Refus);
            Assert.NotEqual(ChangementsPermis.Aucun, Remodelage.EnAttente(_c, Perso).Permis);
        }

        [Fact]
        public void Une_classe_injouable_est_refusee()
        {
            Remodelage.Ajouter(_c, Perso, 854, 29124);
            Assert.Equal("classe_invalide", Appliquer(new ChoixRemodelage(Classe: 19)).Refus);
            Assert.Equal(9, Un<int>("SELECT Breed FROM Characters WHERE Id = 4242"));
        }

        [Fact]
        public void Le_personnage_d_un_autre_compte_est_refuse()
        {
            Remodelage.Ajouter(_c, Perso, 854, 29124);
            Assert.Equal("pas_a_toi", Appliquer(new ChoixRemodelage(Classe: 8), compte: 2).Refus);
        }

        [Fact]
        public void La_potion_de_nom_change_le_nom_et_seulement_lui()
        {
            Remodelage.Ajouter(_c, Perso, 850, 10860);
            Assert.Equal("nom_obligatoire", Appliquer(new ChoixRemodelage(Nom: "Essai")).Refus);
            Assert.Equal("nom_forme", Appliquer(new ChoixRemodelage(Nom: "[MJ]bob")).Refus);
            Assert.Equal("nom_refuse", Appliquer(new ChoixRemodelage(Nom: "Pris")).Refus);

            var r = Appliquer(new ChoixRemodelage(Classe: 8, Sexe: 1, Nom: "Nouveau-nom"));
            Assert.True(r.Fait, r.Refus);
            Assert.Equal(new[] { "nom" }, r.Changes);
            Assert.Equal("Nouveau-nom", Un<string>("SELECT Name FROM Characters WHERE Id = 4242"));
            Assert.Equal(9, Un<int>("SELECT Breed FROM Characters WHERE Id = 4242"));
            Assert.Equal(0, Un<int>("SELECT Sex FROM Characters WHERE Id = 4242"));
        }

        [Fact]
        public void La_potion_de_sexe_remet_le_visage_par_defaut_du_nouveau_sexe()
        {
            Remodelage.Ajouter(_c, Perso, 852, 10862);
            Assert.Equal("sexe_obligatoire", Appliquer(new ChoixRemodelage(Sexe: 0)).Refus);
            var r = Appliquer(new ChoixRemodelage(Sexe: 1, Tete: 9999));
            Assert.True(r.Fait, r.Refus);
            Assert.Equal(1, Un<int>("SELECT Sex FROM Characters WHERE Id = 4242"));
            Assert.Equal(1091, Un<int>("SELECT HeadId FROM Characters WHERE Id = 4242"));
        }

        [Fact]
        public void La_potion_de_couleurs_ne_change_que_les_couleurs()
        {
            Remodelage.Ajouter(_c, Perso, 851, 10861);
            var r = Appliquer(new ChoixRemodelage(Classe: 8, Sexe: 1, Couleurs: new long[] { 1, 2 }));
            Assert.True(r.Fait, r.Refus);
            Assert.Equal(new[] { "couleurs" }, r.Changes);
            Assert.Equal("ASPECT090442C1-2", Un<string>("SELECT Look FROM Characters WHERE Id = 4242"));
            Assert.Equal(9, Un<int>("SELECT Breed FROM Characters WHERE Id = 4242"));
        }

        // ─── Les messages ───────────────────────────────────────────────────

        [Fact]
        public void Le_message_avec_classe_se_lit()
        {
            byte[] lwe = Pb.New().Var(1, 8).Var(2, 1080).Var(3, 1).Var(4, 1085).Str(5, "Nom").Packed(6, new long[] { 255, -1 }).Build();
            var c = ProtocoleRemodelage.LireAvecClasse(lwe);
            Assert.Equal((8, 1, 1080, 1085, "Nom"), (c.Classe, c.Sexe, c.Tete, c.Cosmetique, c.Nom));
            Assert.Equal(new long[] { 255, -1 }, c.Couleurs);
        }

        [Fact]
        public void Le_message_sans_classe_se_lit()
        {
            byte[] lvq = Pb.New().Var(1, 1085).Packed(2, new long[] { 7 }).Str(3, "Nom").Var(4, 1).Var(5, 1080).Build();
            var c = ProtocoleRemodelage.LireSansClasse(lvq);
            Assert.Null(c.Classe);
            Assert.Equal((1, 1080, 1085, "Nom"), (c.Sexe, c.Tete, c.Cosmetique, c.Nom));
            Assert.Equal(new long[] { 7 }, c.Couleurs);
        }

        [Fact]
        public void La_fenetre_ouverte_depend_de_ce_qui_attend()
        {
            Assert.Equal(4, ProtocoleRemodelage.FenetrePour(Remodelage.DeLEffet(854)));
            Assert.Equal(3, ProtocoleRemodelage.FenetrePour(Remodelage.DeLEffet(850)));
            Assert.Equal(new byte[] { 0x08, 0x04 }, ProtocoleRemodelage.Ouvrir(4));
            Assert.Empty(ProtocoleRemodelage.Reponse(0));
        }

        [Fact]
        public void Le_personnage_modifie_porte_nom_sexe_classe_tete_et_aspect()
        {
            // lwb (D1b-296b, REA fqb.bhqv) : c'est lui qui ferme la fenêtre du jeu.
            byte[] aspect = { 0x10, 0x01 };
            var champs = ProtoMessage.Parse(ProtocoleRemodelage.PersonnageModifie("Nom", 1, 2, 17, aspect)).Fields;
            Assert.Equal("Nom", System.Text.Encoding.UTF8.GetString(champs.Single(f => f.FieldNumber == 1).BytesValue));
            Assert.Equal(1, champs.Single(f => f.FieldNumber == 2).VarIntValue);
            Assert.Equal(2, champs.Single(f => f.FieldNumber == 3).VarIntValue);
            Assert.Equal(17, champs.Single(f => f.FieldNumber == 4).VarIntValue);
            Assert.Equal(aspect, champs.Single(f => f.FieldNumber == 5).BytesValue);
            Assert.DoesNotContain(ProtoMessage.Parse(ProtocoleRemodelage.PersonnageModifie("Nom", 0, 2, 17, aspect)).Fields, f => f.FieldNumber == 2);
            Assert.Equal("lwb", ProtocoleRemodelage.Modifie);
        }

        [Fact]
        public void Chaque_refus_a_son_texte()
        {
            foreach (string motif in new[] { "rien_en_attente", "classe_obligatoire", "nom_obligatoire", "sexe_obligatoire", "nom_forme", "nom_refuse", "en_combat" })
                Assert.False(string.IsNullOrWhiteSpace(TextesChangementClasse.Get(TextesChangementClasse.RemodelageRefuse + motif)));
            Assert.Contains("Iop", TextesChangementClasse.Get(TextesChangementClasse.RemodelageFait, "classe Iop"));
        }
    }
}
