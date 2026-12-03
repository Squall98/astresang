using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Alignements;
using Astresang.Server.Network;
using Astresang.World.Quests;
using Xunit;
using GestionQuetes = Astresang.Server.Managers.Quests;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-235 (30/11) : une liaison peut avoir une variante par camp d'alignement (« Ramener X à la milice » :
    /// la milice de Bonta ou celle de Brâkmar) et attendre un autre objectif (« after » : livrer après la capture).
    /// </summary>
    public sealed class LiaisonsParCampTests
    {
        private const long MiliceBonta = 217449476, MiliceBrakmar = 216663298;

        private static QuestBindingBook Lire(string json)
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"liaisons-camp-{Guid.NewGuid():N}.json");
            File.WriteAllText(fichier, json);
            try { return QuestBindingContent.Load(fichier); }
            finally { File.Delete(fichier); }
        }

        private const string Milice = @"{""bindings"": [
            {""objective"": 10336, ""quest"": 1680, ""after"": 10335, ""why"": ""livrer a la milice"",
             ""camps"": {""bonta"": {""kind"": ""enter"", ""map"": 217449476},
                         ""brakmar"": {""kind"": ""enter"", ""map"": 216663298, ""why"": ""Brakmar""}}}]}";

        [Fact]
        public void Chaque_camp_a_sa_carte_et_un_neutre_n_a_rien()
        {
            var livre = Lire(Milice);

            var bonta = Assert.IsType<QuestBinding>(livre.Of(10336, 1));
            Assert.Equal(QuestBindingKind.Enter, bonta.Kind);
            Assert.Equal(MiliceBonta, bonta.MapId);
            Assert.Equal(1, bonta.Camp);

            var brakmar = Assert.IsType<QuestBinding>(livre.Of(10336, 2));
            Assert.Equal(MiliceBrakmar, brakmar.MapId);
            Assert.Equal("Brakmar", brakmar.Why);

            // L'officiel n'a pas de milice pour les neutres : rien ne ferme l'objectif pour eux.
            Assert.Null(livre.Of(10336, 0));

            // La ligne existe quand même : l'objectif est lié (les avis ne lui ajoutent pas leur repli).
            Assert.NotNull(livre.Of(10336));
        }

        [Fact]
        public void La_variante_herite_de_la_quete_de_l_ordre_et_de_la_raison()
        {
            var bonta = Lire(Milice).Of(10336, 1)!;
            Assert.Equal(10336, bonta.ObjectiveId);
            Assert.Equal(1680, bonta.QuestId);
            Assert.Equal(10335, bonta.After);
            Assert.Equal("livrer a la milice", bonta.Why);
        }

        [Fact]
        public void Une_variante_ne_vaut_que_pour_son_camp()
        {
            var ligne = Lire(Milice).Of(10336)!;
            var bonta = ligne.For(1)!;
            Assert.True(bonta.AppliesTo(1));
            Assert.False(bonta.AppliesTo(2));
            Assert.False(bonta.AppliesTo(0));
            Assert.False(ligne.AppliesTo(0));
            Assert.False(ligne.AppliesTo(1));
        }

        [Fact]
        public void Une_ligne_avec_sa_propre_sorte_vaut_pour_les_camps_sans_variante()
        {
            var livre = Lire(@"{""bindings"": [
                {""objective"": 5, ""quest"": 6, ""kind"": ""talk"", ""npc"": 100, ""why"": ""commun"",
                 ""camps"": {""2"": {""kind"": ""talk"", ""npc"": 200}}}]}");
            Assert.Equal(100, livre.Of(5, 0)!.NpcId);
            Assert.Equal(100, livre.Of(5, 1)!.NpcId);
            Assert.Equal(200, livre.Of(5, 2)!.NpcId);
            Assert.True(livre.Of(5)!.AppliesTo(1));
            Assert.False(livre.Of(5)!.AppliesTo(2));
        }

        [Fact]
        public void Les_elements_des_variantes_se_trouvent_par_carte_et_par_element()
        {
            var livre = Lire(@"{""bindings"": [
                {""objective"": 7, ""quest"": 8, ""why"": ""x"",
                 ""camps"": {""bonta"": {""kind"": ""click"", ""elements"": [{""map"": 11, ""element"": 1}]},
                             ""brakmar"": {""kind"": ""click"", ""elements"": [{""map"": 22, ""element"": 2}]}}}]}");
            var ici = Assert.Single(livre.At(11, 1));
            Assert.True(ici.AppliesTo(1));
            Assert.False(ici.AppliesTo(2));
            Assert.False(Assert.Single(livre.OnMap(22)).AppliesTo(1));
        }

        [Fact]
        public void Une_ligne_sans_camps_ne_change_pas()
        {
            var livre = Lire(@"{""bindings"": [{""objective"": 9, ""quest"": 10, ""kind"": ""enter"", ""map"": 33, ""why"": ""x""}]}");
            var ligne = livre.Of(9)!;
            Assert.Same(ligne, livre.Of(9, 0));
            Assert.Same(ligne, livre.Of(9, 2));
            Assert.True(ligne.AppliesTo(0) && ligne.AppliesTo(1) && ligne.AppliesTo(2));
            Assert.Equal(0, ligne.After);
            Assert.Equal(QuestBinding.AnyCamp, ligne.Camp);
        }

        [Fact]
        public void Retirer_une_liaison_la_retire_partout()
        {
            var livre = Lire(@"{""bindings"": [
                {""objective"": 7, ""quest"": 8, ""why"": ""x"",
                 ""camps"": {""bonta"": {""kind"": ""click"", ""elements"": [{""map"": 11, ""element"": 1}]}}},
                {""objective"": 9, ""quest"": 8, ""kind"": ""click"", ""elements"": [{""map"": 11, ""element"": 1}], ""why"": ""y""}]}");
            Assert.True(livre.Remove(7));
            Assert.Null(livre.Of(7));
            Assert.Equal(9, Assert.Single(livre.At(11, 1)).ObjectiveId);
            Assert.False(livre.Remove(7));
        }

        [Theory]
        [InlineData("bonta", 1)]
        [InlineData("Brakmar", 2)]
        [InlineData("brâkmar", 2)]
        [InlineData("neutre", 0)]
        [InlineData("1", 1)]
        [InlineData("amakna", -1)]
        public void Les_noms_des_camps_sont_ceux_du_serveur(string nom, int camp)
            => Assert.Equal(camp, QuestBindingContent.CampNumber(nom));
    }

    /// <summary>
    /// Étape D1b-235 (30/11) : arriver dans la milice livre le recherché, seulement dans celle de son camp et seulement
    /// une fois capturé (avis 1680, « Ramener Sam Sagaz à la milice »).
    /// </summary>
    [Collection("MapManager")]
    public sealed class LivraisonMiliceParCampTests
    {
        private const int Quete = 1680, Capture = 10335, Livraison = 10336;
        private const long MiliceBonta = 217449476, MiliceBrakmar = 216663298;

        [Theory]
        [InlineData(1, MiliceBonta, MiliceBrakmar)]
        [InlineData(2, MiliceBrakmar, MiliceBonta)]
        public async Task La_milice_du_camp_livre_apres_la_capture(int camp, long sienne, long autre)
        {
            GestionQuetes.Load();
            var etape = GestionQuetes.Book?.Of(Quete)?.Steps.FirstOrDefault();
            if (etape == null || etape.Objectives.All(o => o.Id != Livraison)) return;   // catalogue absent

            var avant = GestionQuetes.Bindings.Of(Livraison);
            GestionQuetes.Bindings.Add(new QuestBinding
            {
                ObjectiveId = Livraison, QuestId = Quete, After = Capture, Why = "test",
                Camps = new Dictionary<int, QuestBinding>
                {
                    [1] = new QuestBinding { ObjectiveId = Livraison, QuestId = Quete, After = Capture, Camp = 1, Kind = QuestBindingKind.Enter, MapId = MiliceBonta },
                    [2] = new QuestBinding { ObjectiveId = Livraison, QuestId = Quete, After = Capture, Camp = 2, Kind = QuestBindingKind.Enter, MapId = MiliceBrakmar },
                },
            });

            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            using var client = new TcpClient();
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            using var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            var flux = serveur.GetStream();
            var session = new GameSession(flux);
            session.State.Alignement = new EtatAlignement(camp);
            session.State.Quests = new QuestLog(GestionQuetes.Book!, () => 200, () => session.State.MapId);
            try
            {
                using var _ = SessionContext.Push(session);
                var run = session.State.Quests.Restore(Quete, etape.Id, null, false);

                // Pas encore capturé : passer par sa milice ne livre rien.
                session.State.MapId = sienne;
                await GestionQuetes.OnMapEnteredAsync(flux, sienne, 0);
                Assert.DoesNotContain(Livraison, run.Done);

                run.Done.Add(Capture);

                // La milice de l'autre cité ne le prend pas.
                session.State.MapId = autre;
                await GestionQuetes.OnMapEnteredAsync(flux, autre, 0);
                Assert.DoesNotContain(Livraison, run.Done);

                session.State.MapId = sienne;
                await GestionQuetes.OnMapEnteredAsync(flux, sienne, 0);
                Assert.True(run.Finished || run.Done.Contains(Livraison), $"Livraison non faite pour le camp {camp}.");
            }
            finally
            {
                // Le livre des liaisons revient à celui du contenu.
                GestionQuetes.Bindings.Remove(Livraison);
                if (avant != null) GestionQuetes.Bindings.Add(avant);
            }
        }
    }
}
