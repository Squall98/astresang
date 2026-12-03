using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Identite.ChangementClasse;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.ChangementClasse
{
    /// <summary>
    /// Le moteur du changement de classe (étape D1b-295) sur une base en mémoire : une transaction, classe, tête,
    /// aspect, capital rendu, sorts et barre de l'ancienne classe effacés, objets interdits remis au sac.
    /// </summary>
    public sealed class ChangementClasseTests : IDisposable
    {
        private const long Perso = 4242;
        private readonly SqliteConnection _c;

        // Sorts de la classe 9 (Crâ) : 100 à 103 ; classe 8 (Iop) : 200 à 203 ; communs (19) : 900, 901.
        private sealed class Donnees : IDonneesClasse
        {
            public bool Jouable(int classe, int sexe) => classe is >= 1 and <= 18 or 20;
            public int TeteParDefaut(int classe, int sexe) => 1000 + classe * 10 + sexe;
            public string Aspect(int classe, int sexe, int tete, long personnage) => $"ASPECT{classe:X2}{tete:X4}";
            public IReadOnlyCollection<int> SortsDeLaClasse(int classe) => classe switch
            {
                9 => new[] { 100, 101, 102, 103 },
                8 => new[] { 200, 201, 202, 203 },
                _ => Array.Empty<int>(),
            };
            public string Conditions(int modele) => modele switch
            {
                5001 => "PG=9",            // arc réservé au Crâ
                5002 => "PG=8",            // épée réservée à l'Iop
                5003 => "PG=8|PG=9",       // pour les deux
                5004 => "PG=9&CS>100",     // Crâ et force
                5005 => "CS>5000",         // condition sans classe : pas rejugée ici
                _ => "",
            };
            public int Capital(int niveau) => (niveau - 1) * 5;
        }

        public ChangementClasseTests()
        {
            _c = new SqliteConnection("Data Source=:memory:");
            _c.Open();
            Executer(@"
                CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER, Name TEXT, Breed INTEGER, Sex INTEGER,
                    Level INTEGER, RemainingPoints INTEGER, Vitality INTEGER, Wisdom INTEGER, Strength INTEGER,
                    Intelligence INTEGER, Chance INTEGER, Agility INTEGER, Look TEXT, HeadId INTEGER,
                    ScrolledVitality INTEGER, ScrolledStrength INTEGER);
                CREATE TABLE CharacterSpellChoices (CharacterId INTEGER, PairId INTEGER, SpellId INTEGER, PRIMARY KEY (CharacterId, PairId));
                CREATE TABLE CharacterSpellBar (CharacterId INTEGER, Slot INTEGER, SpellId INTEGER, PRIMARY KEY (CharacterId, Slot));
                CREATE TABLE CharacterItems (CharacterId INTEGER, Uid INTEGER, Gid INTEGER, Quantity INTEGER, Position INTEGER, Effects TEXT);
                INSERT INTO Characters VALUES (4242, 1, 'Essai', 9, 1, 200, 3, 400, 100, 0, 0, 0, 492, 'VIEUX', 91, 101, 101);
                INSERT INTO Characters VALUES (4243, 1, 'Autre', 9, 0, 50, 0, 245, 0, 0, 0, 0, 0, 'AUTRE', 90, 0, 0);
                INSERT INTO CharacterSpellChoices VALUES (4242, 11, 101), (4242, 12, 103), (4242, 50, 900), (4242, -77, 77);
                INSERT INTO CharacterSpellChoices VALUES (4243, 11, 101);
                INSERT INTO CharacterSpellBar VALUES (4242, 0, 100), (4242, 1, 102), (4242, 2, 900), (4242, -104, 103), (4242, -902, 901);
                INSERT INTO CharacterSpellBar VALUES (4243, 0, 100);
                INSERT INTO CharacterItems VALUES
                    (4242, 1, 5001, 1, 1, ''), (4242, 2, 5002, 1, 63, ''), (4242, 3, 5003, 1, 6, ''),
                    (4242, 4, 5004, 1, 2, ''), (4242, 5, 5005, 1, 3, ''), (4242, 6, 7000, 1, 0, ''),
                    (4242, 7, 5001, 1, 63, ''), (4243, 8, 5001, 1, 1, '');");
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

        private List<long> Liste(string sql)
        {
            using var cmd = _c.CreateCommand();
            cmd.CommandText = sql;
            using var r = cmd.ExecuteReader();
            var l = new List<long>();
            while (r.Read()) l.Add(r.GetInt64(0));
            return l;
        }

        [Fact]
        public void Le_changement_complet_se_fait_en_une_fois()
        {
            var r = MoteurChangementClasse.Appliquer(_c, Perso, 8, new Donnees());

            Assert.True(r.Fait);
            Assert.Equal((9, 8, 1, 200), (r.Ancienne, r.Nouvelle, r.Sexe, r.Niveau));
            Assert.Equal(8, Un<int>("SELECT Breed FROM Characters WHERE Id = 4242"));
            Assert.Equal(1081, Un<int>("SELECT HeadId FROM Characters WHERE Id = 4242"));
            Assert.Equal("ASPECT080439", Un<string>("SELECT Look FROM Characters WHERE Id = 4242"));

            // Capital rendu : tout à zéro, capital du niveau ; les parchemins restent.
            Assert.Equal(995, r.Capital);
            Assert.Equal(992, r.PointsRepartisAvant);
            Assert.Equal(995, Un<int>("SELECT RemainingPoints FROM Characters WHERE Id = 4242"));
            Assert.Equal(0, Un<int>("SELECT Vitality + Wisdom + Strength + Intelligence + Chance + Agility FROM Characters WHERE Id = 4242"));
            Assert.Equal(202, Un<int>("SELECT ScrolledVitality + ScrolledStrength FROM Characters WHERE Id = 4242"));

            // Sorts : ceux du Crâ partent ; le commun (900) et l'appris (-77) restent.
            Assert.Equal(2, r.ChoixEffaces);
            Assert.Equal(new long[] { -77, 50 }, Liste("SELECT PairId FROM CharacterSpellChoices WHERE CharacterId = 4242 ORDER BY PairId"));
            Assert.Equal(3, r.CasesEffacees);
            Assert.Equal(new long[] { -902, 2 }, Liste("SELECT Slot FROM CharacterSpellBar WHERE CharacterId = 4242 ORDER BY Slot"));

            // Objets : l'arc (PG=9) et l'objet Crâ + force partent au sac ; le reste ne bouge pas.
            Assert.Equal(new long[] { 1, 4 }, r.ObjetsAuSac.OrderBy(u => u).ToArray());
            Assert.Equal(new long[] { 63, 63, 6, 63, 3, 0, 63 },
                Liste("SELECT Position FROM CharacterItems WHERE CharacterId = 4242 ORDER BY Uid"));

            // L'autre personnage n'est pas touché.
            Assert.Equal(9, Un<int>("SELECT Breed FROM Characters WHERE Id = 4243"));
            Assert.Equal(1, Un<int>("SELECT COUNT(*) FROM CharacterSpellChoices WHERE CharacterId = 4243"));
            Assert.Equal(1, Un<int>("SELECT COUNT(*) FROM CharacterSpellBar WHERE CharacterId = 4243"));
            Assert.Equal(1, Un<int>("SELECT Position FROM CharacterItems WHERE Uid = 8"));
        }

        [Theory]
        [InlineData(9, "meme_classe")]
        [InlineData(19, "classe_invalide")]
        [InlineData(21, "classe_invalide")]
        [InlineData(0, "classe_invalide")]
        public void Un_refus_ne_change_rien(int classe, string refus)
        {
            var r = MoteurChangementClasse.Appliquer(_c, Perso, classe, new Donnees());
            Assert.False(r.Fait);
            Assert.Equal(refus, r.Refus);
            Assert.Equal(9, Un<int>("SELECT Breed FROM Characters WHERE Id = 4242"));
            Assert.Equal(400, Un<int>("SELECT Vitality FROM Characters WHERE Id = 4242"));
            Assert.Equal(4, Un<int>("SELECT COUNT(*) FROM CharacterSpellChoices WHERE CharacterId = 4242"));
        }

        [Fact]
        public void Un_personnage_inconnu_est_refuse()
            => Assert.Equal("inconnu", MoteurChangementClasse.Appliquer(_c, 1, 8, new Donnees()).Refus);

        [Fact]
        public void Une_erreur_au_milieu_annule_tout()
        {
            // Plus de table d'objets : la transaction tombe après la fiche et les sorts, et tout revient.
            Executer("DROP TABLE CharacterItems;");
            var r = MoteurChangementClasse.Appliquer(_c, Perso, 8, new Donnees());
            Assert.False(r.Fait);
            Assert.Equal("erreur", r.Refus);
            Assert.Equal(9, Un<int>("SELECT Breed FROM Characters WHERE Id = 4242"));
            Assert.Equal(400, Un<int>("SELECT Vitality FROM Characters WHERE Id = 4242"));
            Assert.Equal(4, Un<int>("SELECT COUNT(*) FROM CharacterSpellChoices WHERE CharacterId = 4242"));
            Assert.Equal(5, Un<int>("SELECT COUNT(*) FROM CharacterSpellBar WHERE CharacterId = 4242"));
        }

        [Theory]
        [InlineData("PG=9", 8, true)]
        [InlineData("PG=9", 9, false)]
        [InlineData("PG=8|PG=9", 9, false)]
        [InlineData("PG!8", 8, true)]
        [InlineData("PG=9&CS>100", 8, true)]
        [InlineData("CS>100", 8, false)]
        [InlineData("", 8, false)]
        [InlineData(null, 8, false)]
        public void La_condition_de_classe(string? conditions, int classe, bool interdit)
            => Assert.Equal(interdit, MoteurChangementClasse.InterditALaClasse(conditions, classe));

        [Theory]
        [InlineData("8", 8)]
        [InlineData("iop", 8)]
        [InlineData("  CRA ", 9)]
        [InlineData("Crâ", 9)]
        [InlineData("forgelance", 20)]
        [InlineData("xelor", 5)]
        public void La_commande_lit_le_numero_ou_le_nom(string tape, int classe)
        {
            var (lue, refus) = CommandeClasse.Lire(tape);
            Assert.Null(refus);
            Assert.Equal(classe, lue);
        }

        [Theory]
        [InlineData("")]
        [InlineData("19")]
        [InlineData("0")]
        [InlineData("zzz")]
        public void La_commande_refuse_le_reste(string tape)
        {
            var (lue, refus) = CommandeClasse.Lire(tape);
            Assert.Equal(0, lue);
            Assert.False(string.IsNullOrEmpty(refus));
        }

        [Fact]
        public void La_reponse_dit_ce_qui_a_change()
        {
            var r = new ResultatChangementClasse { Fait = true, Ancienne = 9, Nouvelle = 8, Capital = 995, ObjetsAuSac = new long[] { 1, 4 } };
            string texte = CommandeClasse.Reponse(r);
            Assert.Contains("Iop", texte);
            Assert.Contains("Crâ", texte);
            Assert.Contains("995", texte);
            Assert.Contains("2 objet", texte);
        }

        [Fact]
        public void La_commande_est_au_registre_avec_le_droit_de_progression()
        {
            var c = RegistreCommandesJeu.Trouver(".classe");
            Assert.NotNull(c);
            Assert.Equal("progression.modifier", c!.Droit);
            Assert.Same(c, RegistreCommandesJeu.Trouver(".changerclasse"));
        }

        [Fact]
        public void Le_fichier_de_textes_a_toutes_les_cles()
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "Astresang.sln"))) d = Path.GetDirectoryName(d);
            Assert.NotNull(d);
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(d!, "datos", TextesChangementClasse.Fichier)));
            var fr = doc.RootElement.GetProperty("fr");
            foreach (string cle in TextesChangementClasse.Cles)
                Assert.True(fr.TryGetProperty(cle, out var v) && v.GetString()!.Length > 0, $"Clé absente : {cle}");
        }
    }
}
