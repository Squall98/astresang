using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Sorts
{
    /// <summary>
    /// Étape D1b-235 (DV.210) : la paire « Maîtrise des Invocations » (18646) se gagne par l'épreuve de Marissa,
    /// comme à l'officiel ; les personnages déjà créés la gardent ; les sorts de l'épreuve ne vivent que le temps
    /// du combat.
    /// </summary>
    public class EpreuveMaitriseInvocationsTests
    {
        private const int Maitrise = 18646;

        private static EpreuveMaitriseInvocations.Donnees D()
            => EpreuveMaitriseInvocations.Actuelles ?? throw new InvalidOperationException("datos/epreuve_maitrise_invocations.json manquant");

        [Fact]
        public void Le_fichier_dit_le_parcours_avec_les_donnees_du_client()
        {
            var d = D();
            Assert.Equal(Maitrise, d.Sort);
            Assert.Equal(7584, d.Pnj);
            Assert.Equal(190055682, d.Carte);
            Assert.Equal(8021, d.Monstre);
            Assert.Equal(24053, d.Pentacle);
            Assert.Equal((520751, 231, 67615), (d.SteleElement, d.SteleCase, d.SteleGfx));
            Assert.Equal(new[] { (30851, 1), (30852, 1) }, d.SortsDuCombat.Select(s => (s.Sort, s.Grade)));
            Assert.Equal(188744199, d.RetourAstrub);
            Assert.Null(EpreuveMaitriseInvocations.Lire(System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"absent-{Guid.NewGuid():N}.json")));
        }

        [Fact]
        public void La_paire_n_est_plus_donnee_a_la_creation()
        {
            var paire = SpellTable.PairOf(Maitrise)!;
            Assert.Contains(Maitrise, SpellTable.LireLesAGagner());
            Assert.True(SpellTable.SeGagne(paire));
            Assert.False(SpellTable.EstOuverte(paire, new Dictionary<int, int>()));

            // Un personnage neuf, sans rien d'appris : ni la base ni la variante.
            foreach (int classe in new[] { 1, 2, 11, 18 })
            {
                var connus = SpellTable.KnownFor(classe, 200, new Dictionary<int, int>()).Select(k => k.SpellId).ToList();
                Assert.DoesNotContain(paire.Base, connus);
                Assert.DoesNotContain(paire.Variant, connus);
            }
        }

        [Fact]
        public void Les_personnages_existants_la_gardent()
        {
            string fichier = System.IO.Path.Combine(Astresang.Launcher.Paths.Root, "datos", "sorts_communs_a_gagner.json");
            Assert.Equal(new[] { Maitrise }, SortsCommunsGardes.LireLesGardes(fichier));

            using var c = new SqliteConnection("Data Source=:memory:");
            c.Open();
            using (var q = c.CreateCommand())
            {
                q.CommandText = "CREATE TABLE Characters (Id INTEGER PRIMARY KEY, Name TEXT);" +
                                "CREATE TABLE CharacterSpellChoices (CharacterId INTEGER NOT NULL, PairId INTEGER NOT NULL, SpellId INTEGER NOT NULL, PRIMARY KEY (CharacterId, PairId));" +
                                "INSERT INTO Characters VALUES (1, 'a'), (2, 'b');";
                q.ExecuteNonQuery();
            }
            Assert.Equal(2, SortsCommunsGardes.Appliquer(c, SortsCommunsGardes.LireLesGardes(fichier), DateTime.UtcNow)[Maitrise]);

            var choix = new Dictionary<int, int>();
            using (var q = c.CreateCommand())
            {
                q.CommandText = "SELECT PairId, SpellId FROM CharacterSpellChoices WHERE CharacterId = 1;";
                using var r = q.ExecuteReader();
                while (r.Read()) choix[r.GetInt32(0)] = r.GetInt32(1);
            }
            Assert.Equal(Maitrise, choix[SpellTable.CleDeSortAppris(Maitrise)]);
            Assert.Contains(SpellTable.KnownFor(11, 200, choix), k => k.SpellId == Maitrise);
        }

        [Fact]
        public void Gagner_l_epreuve_donne_la_paire()
        {
            var d = D();

            // Avant : le duel, avec « j'accepte l'épreuve ».
            Assert.Equal(EpreuveMaitriseInvocations.Etape.Duel, EpreuveMaitriseInvocations.EtapeDe(false, 0));
            var (phrase, reponses) = EpreuveMaitriseInvocations.Dialogue(d, EpreuveMaitriseInvocations.Etape.Duel);
            Assert.Equal(57161, phrase);
            Assert.Contains(77765, reponses);

            // Sans le Pentacle, la stèle n'apprend rien.
            Assert.False(EpreuveMaitriseInvocations.SteleApprend(false, 0));

            // Gagnée : le Pentacle est tombé (butin à 100 % du monstre 8021), Marissa dit d'aller à la stèle.
            Assert.Equal(EpreuveMaitriseInvocations.Etape.Reussie, EpreuveMaitriseInvocations.EtapeDe(false, 1));
            Assert.Equal(57163, EpreuveMaitriseInvocations.Dialogue(d, EpreuveMaitriseInvocations.Etape.Reussie).Phrase);
            Assert.True(EpreuveMaitriseInvocations.SteleApprend(false, 1));

            // La stèle note le sort appris (même clé que SpellChoices.Apprendre) : la paire est ouverte.
            var choix = new Dictionary<int, int> { [SpellTable.CleDeSortAppris(d.Sort)] = d.Sort };
            var paire = SpellTable.PairOf(Maitrise)!;
            Assert.True(SpellTable.EstOuverte(paire, choix));
            Assert.Contains(SpellTable.KnownFor(11, 200, choix), k => k.SpellId == Maitrise);

            // Après : plus de duel ni de stèle, seulement le retour à Astrub.
            Assert.Equal(EpreuveMaitriseInvocations.Etape.Apres, EpreuveMaitriseInvocations.EtapeDe(true, 1));
            Assert.False(EpreuveMaitriseInvocations.SteleApprend(true, 1));
            Assert.Equal(new long[] { 77779 }, EpreuveMaitriseInvocations.Dialogue(d, EpreuveMaitriseInvocations.Etape.Apres).Reponses);
        }

        [Fact]
        public void Les_sorts_de_l_epreuve_ne_sont_que_dans_le_combat()
        {
            var d = D();
            Assert.Null(EpreuveMaitriseInvocations.SortsEnCombat(new SessionState { IsInFight = true }, d));
            Assert.Null(EpreuveMaitriseInvocations.SortsEnCombat(new SessionState { EpreuveInvocations = true }, d));
            Assert.Equal(2, EpreuveMaitriseInvocations.SortsEnCombat(new SessionState { EpreuveInvocations = true, IsInFight = true }, d)!.Count);

            var barre = FightSpellLayout.PourLEpreuve(d.SortsDuCombat);
            Assert.Equal(new[] { (30851, 1), (30852, 1) }, barre.Spells);
            // Sans le corps à corps : « vous possédez seulement 2 sorts » (le guide).
            Assert.Equal(new[] { 30851, 30852 }, barre.Bar.Select(b => b.Spell).OrderBy(x => x));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Les_sorts_de_l_epreuve_partent_a_la_fin_du_combat_gagne_ou_perdu(bool gagne)
        {
            var session = GameSession.SinSocket();
            session.State.CharacterId = 4242;
            session.State.Breed = 11;
            session.State.CharacterLevel = 200;
            session.State.EpreuveInvocations = true;
            session.State.IsInFight = true;
            using (SessionContext.Push(session))
            {
                var pendant = FightSpellLayout.Current(11, 200, 0).Spells.Select(s => s.Spell).ToList();
                Assert.Equal(new[] { 30851, 30852 }, pendant);
                Assert.Equal(1, EpreuveMaitriseInvocations.GradeImpose(30851));

                // Fin du combat (Acaba, gagné ou perdu, ou Anula) : la marque tombe, puis le combat se ferme.
                Assert.Equal(1, EpreuveMaitriseInvocations.OublierLesSorts(new[] { session.State }));
                Assert.Equal(0, EpreuveMaitriseInvocations.OublierLesSorts(new[] { session.State }));
                session.State.IsInFight = gagne;   // qu'il soit encore dans l'écran de fin ou déjà dehors
                var apres = FightSpellLayout.Current(11, 200, 0).Spells.Select(s => s.Spell).ToList();
                Assert.DoesNotContain(30851, apres);
                Assert.DoesNotContain(30852, apres);
                Assert.Null(EpreuveMaitriseInvocations.GradeImpose(30851));
            }
        }
    }
}
