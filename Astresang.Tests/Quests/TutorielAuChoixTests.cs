using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Ajouts.Tutoriel;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>Un magasin de l'état du tutoriel en mémoire, pour les tests.</summary>
    internal sealed class MagasinTutorielMemoire : IMagasinTutoriel
    {
        public readonly Dictionary<long, LigneTutoriel> Lignes = new();
        public readonly List<(long, long, int)> Cases = new();

        public LigneTutoriel? Lire(long personnage) => Lignes.TryGetValue(personnage, out var l) ? l : null;

        public void Ecrire(long personnage, EtatTutoriel etat, bool kitDonne, bool questionPosee, bool choixFait = false)
        {
            var avant = Lire(personnage);
            Lignes[personnage] = new LigneTutoriel(personnage, etat, kitDonne || (avant?.KitDonne ?? false),
                questionPosee || (avant?.QuestionPosee ?? false), choixFait || (avant?.ChoixFait ?? false));
        }

        public void PoserCase(long personnage, long carte, int cellule) => Cases.Add((personnage, carte, cellule));
    }

    /// <summary>
    /// Étape D1b-217 (DV.170, revient sur S4.7) : le tutoriel au choix au départ, le kit donné une seule fois quel
    /// que soit le chemin, et la question de Ganymède faite des phrases du client.
    /// </summary>
    [Collection("Tutoriel")]
    public sealed class TutorielAuChoixTests : IDisposable
    {
        private readonly MagasinTutorielMemoire _magasin = new();
        private static readonly IReadOnlyList<int> Kit = new[] { 10207, 10784, 10785, 10794, 10797, 10798, 10799, 10800, 10801 };

        public TutorielAuChoixTests() => Tutoriel.Magasin = _magasin;
        public void Dispose() => Tutoriel.Magasin = null!;

        [Theory]
        [InlineData("choix", Tutoriel.Mode.Choix)]
        [InlineData("jamais", Tutoriel.Mode.Jamais)]
        [InlineData("toujours", Tutoriel.Mode.Toujours)]
        [InlineData(" Jamais ", Tutoriel.Mode.Jamais)]
        [InlineData("n'importe quoi", Tutoriel.Mode.Choix)]
        [InlineData(null, Tutoriel.Mode.Choix)]
        public void Le_mode_se_lit_du_reglage(string? valeur, Tutoriel.Mode attendu)
            => Assert.Equal(attendu, Tutoriel.LireMode(valeur));

        [Fact]
        public void Au_choix_on_nait_au_debut_du_tutoriel_sans_le_kit()
        {
            var d = Tutoriel.DepartPour(Tutoriel.Mode.Choix, 154010371, Tutoriel.CarteDebut, Tutoriel.CaseDebut, _ => true);
            Assert.True(d.EnTutoriel);
            Assert.Equal(Tutoriel.CarteDebut, d.Carte);
            Assert.False(d.KitTout);
        }

        [Fact]
        public void Jamais_c_est_Incarnam_directement_avec_le_kit_comme_avant()
        {
            var d = Tutoriel.DepartPour(Tutoriel.Mode.Jamais, 154010371, Tutoriel.CarteDebut, Tutoriel.CaseDebut, _ => true);
            Assert.False(d.EnTutoriel);
            Assert.Equal(154010371, d.Carte);
            Assert.True(d.KitTout);
        }

        [Fact]
        public void Une_carte_de_tutoriel_absente_du_monde_renvoie_a_Incarnam_avec_le_kit()
        {
            var d = Tutoriel.DepartPour(Tutoriel.Mode.Toujours, 154010371, 999, 1, _ => false);
            Assert.False(d.EnTutoriel);
            Assert.True(d.KitTout);
        }

        [Fact]
        public void Le_kit_n_est_donne_qu_une_fois_quel_que_soit_le_chemin()
        {
            // Directement à Incarnam : le kit est donné à la création, la sortie n'en redonne pas.
            Tutoriel.Cree(1, new Tutoriel.Depart(false, 154010371, -1, true));
            Assert.Empty(Tutoriel.KitADonner(1, Kit));

            // Dans le tutoriel : rien à la création, tout à la sortie, puis plus rien.
            Tutoriel.Cree(2, new Tutoriel.Depart(true, Tutoriel.CarteDebut, Tutoriel.CaseDebut, false));
            Assert.Equal(EtatTutoriel.EnCours, _magasin.Lire(2)!.Etat);
            Assert.Equal(Kit, Tutoriel.KitADonner(2, Kit));
            _magasin.Ecrire(2, EtatTutoriel.Quitte, true, true, true);
            Assert.Empty(Tutoriel.KitADonner(2, Kit));
            _magasin.Ecrire(2, EtatTutoriel.Fini, false, true);          // une écriture sans kit ne l'efface pas
            Assert.Empty(Tutoriel.KitADonner(2, Kit));

            // Un personnage d'avant (sans ligne) a déjà eu le sien.
            Assert.Empty(Tutoriel.KitADonner(3, Kit));
            Assert.Contains(_magasin.Cases, c => c == (2L, Tutoriel.CarteDebut, Tutoriel.CaseDebut));
        }

        [Fact]
        public void Ganymede_pose_la_question_une_fois_dans_sa_salle_et_au_choix_seulement()
        {
            var enCours = new LigneTutoriel(5, EtatTutoriel.EnCours, false, true);
            Assert.True(ChoixTutoriel.AOuvrir(enCours, Tutoriel.Mode.Choix, Tutoriel.Ganymede, ChoixTutoriel.SalleRepli));
            Assert.False(ChoixTutoriel.AOuvrir(enCours with { ChoixFait = true }, Tutoriel.Mode.Choix, Tutoriel.Ganymede, ChoixTutoriel.SalleRepli));
            Assert.False(ChoixTutoriel.AOuvrir(enCours, Tutoriel.Mode.Toujours, Tutoriel.Ganymede, ChoixTutoriel.SalleRepli));
            Assert.False(ChoixTutoriel.AOuvrir(enCours, Tutoriel.Mode.Choix, Tutoriel.Ganymede, Tutoriel.CarteTemple));
            Assert.False(ChoixTutoriel.AOuvrir(enCours, Tutoriel.Mode.Choix, Tutoriel.MaitreDarm, ChoixTutoriel.SalleRepli));
            Assert.False(ChoixTutoriel.AOuvrir(enCours with { Etat = EtatTutoriel.Quitte }, Tutoriel.Mode.Choix, Tutoriel.Ganymede, ChoixTutoriel.SalleRepli));
            Assert.False(ChoixTutoriel.AOuvrir(null, Tutoriel.Mode.Choix, Tutoriel.Ganymede, ChoixTutoriel.SalleRepli));
        }

        [Fact]
        public void Maitre_Darm_laisse_passer_au_Temple_apres_le_combat_avec_un_allie()
        {
            var etapes = new[] { 3163, 3164, 3190, 3191, 3192 };
            Assert.False(Tutoriel.DarmLaissePasser(true, false, 3190, etapes));
            Assert.True(Tutoriel.DarmLaissePasser(true, false, 3191, etapes));
            Assert.True(Tutoriel.DarmLaissePasser(true, false, 3192, etapes));
            Assert.True(Tutoriel.DarmLaissePasser(false, true, 0, etapes));   // finie
            Assert.True(Tutoriel.DarmLaissePasser(false, false, 0, etapes));  // pas commencée : rien ne bloque
        }

        [Fact]
        public void Le_bouton_Quitter_le_tutoriel_du_jeu_idt_n_est_pris_que_dans_le_tutoriel()
        {
            var route = Assert.Single(new RoutesTutoriel().Messages());
            Assert.Equal("idt", route.Type);
            Assert.NotNull(route.Prend);

            _magasin.Ecrire(5, EtatTutoriel.EnCours, false, false);
            _magasin.Ecrire(6, EtatTutoriel.Quitte, true, true);
            Assert.True(RoutesTutoriel.EstDansLeTutoriel(5));
            Assert.False(RoutesTutoriel.EstDansLeTutoriel(6));   // déjà sorti : idt suit son chemin d'avant
            Assert.False(RoutesTutoriel.EstDansLeTutoriel(7));   // personnage d'avant le tutoriel
            Assert.False(RoutesTutoriel.EstDansLeTutoriel(0));
        }

        [Fact]
        public void La_naissance_est_au_milieu_de_la_dalle_ou_le_jeu_lance_la_Voix()
            => Assert.Equal(329, Tutoriel.CaseDebut);   // 466 (posé en 470, au bord) : jeu figé, essai du 26/11/2026

        [Fact]
        public void Les_cartes_du_tutoriel_sont_la_sous_zone_536_et_le_Temple_Celeste()
        {
            var cartes = Tutoriel.Nombres(Tutoriel.CartesDuTutoriel).ToHashSet();
            Assert.Contains(Tutoriel.CarteDebut, cartes);
            Assert.Contains(Tutoriel.CarteDarm, cartes);
            Assert.Contains(Tutoriel.CarteTemple, cartes);
            Assert.Contains(ChoixTutoriel.SalleRepli, cartes);
            Assert.DoesNotContain(154010371L, cartes);
            Assert.Equal(new[] { 2545, 2502 }, Tutoriel.Nombres(Tutoriel.QuetesDeDepart).Select(n => (int)n));
        }

        [Fact]
        public void Le_fichier_de_textes_a_toutes_les_phrases_dans_les_trois_langues_et_les_numeros_du_dialogue()
        {
            string chemin = Paths.Resolve(TextesTutoriel.Fichier);
            Assert.True(File.Exists(chemin), chemin);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            string[] cles = { "bienvenue", "rappel", "reste", "quitte", "fini", "vers_le_temple", "pas_dans_le_tutoriel", "en_combat", "echec" };
            foreach (string langue in new[] { "fr", "es", "en" })
                foreach (string cle in cles)
                    Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty(langue).GetProperty(cle).GetString()), $"{langue}.{cle}");
            var d = doc.RootElement.GetProperty("dialogue");
            Assert.Equal(ChoixTutoriel.PhraseRepli, d.GetProperty("phrase").GetInt64());
            Assert.Equal(ChoixTutoriel.FaireRepli, d.GetProperty("reponse_faire").GetInt64());
            Assert.Equal(ChoixTutoriel.PasserRepli, d.GetProperty("reponse_passer").GetInt64());
            Assert.Equal(ChoixTutoriel.SalleRepli, d.GetProperty("salle_question").GetInt64());
            Assert.Equal(57134, TextesTutoriel.Nombre("phrase", 1));
            Assert.Contains(".tutoriel passer", TextesTutoriel.Get("fr", "bienvenue"));
            Assert.Equal("cle_inconnue", TextesTutoriel.Get("fr", "cle_inconnue"));
        }

        [Fact]
        public void La_question_et_ses_reponses_sont_bien_celles_de_Ganymede_dans_le_client()
        {
            if (!File.Exists(Paths.WorldDb)) return;
            using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Paths.WorldDb};Mode=ReadOnly");
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Data FROM NpcTemplates WHERE Id=$id";
            cmd.Parameters.AddWithValue("$id", Tutoriel.Ganymede);
            string? data = cmd.ExecuteScalar() as string;
            Assert.NotNull(data);
            using var doc = JsonDocument.Parse(data!);
            var messages = doc.RootElement.GetProperty("dialogMessages").GetProperty("Array").EnumerateArray()
                .Select(m => m.GetProperty("values").GetProperty("Array")[0].GetInt64()).ToHashSet();
            var reponses = doc.RootElement.GetProperty("dialogReplies").GetProperty("Array").EnumerateArray()
                .Select(m => m.GetProperty("values").GetProperty("Array")[0].GetInt64()).ToHashSet();
            Assert.Contains(ChoixTutoriel.PhraseRepli, messages);
            Assert.Contains(ChoixTutoriel.FaireRepli, reponses);
            Assert.Contains(ChoixTutoriel.PasserRepli, reponses);
        }

        [Fact]
        public void A_la_sortie_seules_les_quetes_du_tutoriel_encore_ouvertes_sont_effacees()
        {
            var journal = new List<(int, bool)> { (2545, false), (2502, true), (1629, false) };
            Assert.Equal(new[] { 2545 }, Tutoriel.QuetesAEffacer(journal, new[] { 2545, 2502 }));
            Assert.Empty(Tutoriel.QuetesAEffacer(new List<(int, bool)>(), new[] { 2545, 2502 }));
            Assert.Equal(new[] { 2545, 2502 }, Tutoriel.QuetesAEffacer(new List<(int, bool)> { (2502, false), (2545, false) }, Tutoriel.QuetesAuDepart));
        }
    }
}
