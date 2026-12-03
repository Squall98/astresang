using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.CoffreGuilde;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Emotes;
using Astresang.Server.Ajouts.Guilde;
using Astresang.Server.Ajouts.XpGuilde;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;
using Coffre = Astresang.Server.Ajouts.CoffreGuilde.CoffreGuilde;

namespace Astresang.Tests.Guilde
{
    /// <summary>
    /// Étape D1b-122 (lot J16) : les droits des rangs, les boutons de guilde lus dans le client, l'en-tête,
    /// la liste des membres, et ce qui manquait au coffre (suite d'onglets, journal, qui regarde, banques).
    /// Seule dans sa collection sans parallèle : elle déplace des interrupteurs statiques de guilde et de coffre.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class GuildeLotJ16Tests : IDisposable
    {
        private const long Meneur = 990_122_001, Officier = 990_122_002, Bleu = 990_122_003, Autre = 990_122_004;
        private const long Carte = 154010883, BanqueDAstrub = 192415750;
        private const int RangOfficier = 2, RangInitie = 3, RangEssai = 4;

        private readonly string _fichier = Path.Combine(Path.GetTempPath(), "guilde122-" + Guid.NewGuid().ToString("N") + ".db");
        private readonly List<IDisposable> _aFermer = new();
        private readonly List<GameSession> _sessions = new();
        private readonly Func<IReadOnlyList<int>> _tousAvant = TypesObjets.Tous;
        private readonly Func<IEnumerable<GameSession>> _enJeuAvant = Coffre.SessionsEnJeu;
        private readonly GuildStore.Guild _guilde;
        private readonly StockCoffreGuilde _stock;

        public GuildeLotJ16Tests()
        {
            string connexion = $"Data Source={_fichier};Pooling=False";
            GuildStore.ConnectionStringOverride = connexion;
            _guilde = GuildStore.Create(Meneur, "Essais J16", 1, 1, 1, 1);
            _stock = StockCoffreGuilde.Creer(connexion);
            StockCoffreGuilde.Actuel = _stock;
            TypesObjets.Tous = () => new[] { 16, 41 };
            Coffre.SessionsEnJeu = () => _sessions;
        }

        public void Dispose()
        {
            foreach (var s in _sessions) { EtatModules.Oublier(s); SessionRegistry.Unregister(s); }
            foreach (var d in _aFermer) d.Dispose();
            GuildStore.ConnectionStringOverride = null;
            StockCoffreGuilde.Actuel = null!;
            TypesObjets.Tous = _tousAvant;
            Coffre.SessionsEnJeu = _enJeuAvant;
            SqliteConnection.ClearAllPools();
            try { File.Delete(_fichier); } catch (IOException) { }
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────────

        private sealed record Client(GameSession Session, NetworkStream Flux);

        private Client Joueur(long perso, string nom)
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            var client = new TcpClient();
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            _aFermer.Add(client);
            _aFermer.Add(serveur);

            var s = new GameSession(serveur.GetStream());
            s.BindAccount(perso, 1);
            s.State.CharacterId = perso;
            s.State.CharacterName = nom;
            s.State.MapId = Carte;
            s.EnterWorld();
            Assert.True(SessionRegistry.Register(s));
            _sessions.Add(s);
            return new Client(s, client.GetStream());
        }

        private void Membre(long perso, int rang)
        {
            GuildStore.Join(perso, _guilde.Id, rang);
        }

        private static async Task Envoie(Client c, string op, Pb corps, Func<NetworkStream, byte[], Task> geste)
        {
            using (SessionContext.Push(c.Session))
                await geste(c.Session.Stream, ConnectionProtocol.Push(op, corps.Build()));
        }

        /// <summary>Tout ce que le client a reçu : le code et le corps de chaque message, dans l'ordre.</summary>
        private static async Task<List<(string Op, byte[] Corps)>> Recu(Client c)
        {
            var recu = new List<(string, byte[])>();
            while (true)
            {
                for (int i = 0; i < 20 && !c.Flux.DataAvailable; i++) await Task.Delay(10);
                if (!c.Flux.DataAvailable) return recu;
                byte[] trame = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(c.Flux);
                string op = Aiguillage.TypeDe(Encoding.Latin1.GetString(trame)) ?? "";
                recu.Add((op, ConnectionProtocol.ReadPayload(trame, op) ?? Array.Empty<byte>()));
            }
        }

        private static long Var(byte[] corps, int numero)
            => ProtoMessage.Parse(corps).Fields.FirstOrDefault(f => f.FieldNumber == numero && f.WireType == 0)?.VarIntValue ?? 0;

        private static List<byte[]> Sous(byte[] corps, int numero)
            => ProtoMessage.Parse(corps).Fields.Where(f => f.FieldNumber == numero && f.WireType == 2).Select(f => f.BytesValue).ToList();

        private static string Dit(List<(string Op, byte[] Corps)> recu)
            => string.Concat(recu.Where(r => r.Op == Op.Lqn).Select(r => Encoding.UTF8.GetString(r.Corps)));

        private PlaceDansLaGuilde Place(long perso, int rang) => new(perso, rang, GuildStore.Ranks(_guilde.Id));

        private static byte[] Droits(params int[] droits) => droits.Select(d => (byte)d).ToArray();

        private static GuildStore.Member Fiche(long perso, int rang) => new() { CharacterId = perso, Rank = rang };

        // ─── Exclure (INV-006) ──────────────────────────────────────────────────────────────────

        [Theory]
        [InlineData(1, 2, true)]
        [InlineData(1, 4, true)]
        [InlineData(2, 3, true)]
        [InlineData(2, 4, true)]
        [InlineData(2, 2, false)]
        [InlineData(2, 1, false)]
        [InlineData(3, 4, false)]
        [InlineData(4, 3, false)]
        public void On_exclut_avec_le_droit_et_seulement_plus_bas_que_soi(int qui, int cible, bool permis)
            => Assert.Equal(permis, Place(Meneur, qui).PeutExclure(Fiche(Bleu, cible)));

        [Fact]
        public async Task Le_bouton_exclure_d_un_officier_exclut_la_cible_et_pas_lui()
        {
            Membre(Officier, RangOfficier);
            Membre(Bleu, RangEssai);
            var officier = Joueur(Officier, "Officier");
            var bleu = Joueur(Bleu, "Bleu");

            await Envoie(officier, Op.Jho, Pb.New().Var(1, Bleu), GuildHandler.LeaveAsync);

            Assert.Null(GuildStore.GuildOf(Bleu));
            Assert.Equal(_guilde.Id, GuildStore.GuildOf(Officier)?.Id);
            var chezLui = await Recu(bleu);
            Assert.Contains(chezLui, r => r.Op == Op.Jhc);
            Assert.Contains("exclu", Dit(chezLui));
            Assert.Contains(chezLui, r => r.Op == Op.Iun);
        }

        [Theory]
        [InlineData(RangOfficier, Meneur)]
        [InlineData(RangEssai, Officier)]
        public async Task Une_exclusion_refusee_ne_fait_partir_personne(int rang, long cible)
        {
            Membre(Officier, RangOfficier);
            Membre(Bleu, RangEssai);
            long qui = rang == RangOfficier ? Officier : Bleu;
            var client = Joueur(qui, "Qui");

            await Envoie(client, Op.Jho, Pb.New().Var(1, cible), GuildHandler.LeaveAsync);

            Assert.Equal(3, GuildStore.Members(_guilde.Id).Count);
            Assert.Contains("rang", Dit(await Recu(client)));
        }

        [Fact]
        public async Task Le_meneur_qui_veut_partir_avec_des_membres_se_le_fait_dire()
        {
            Membre(Bleu, RangEssai);
            var meneur = Joueur(Meneur, "Meneur");
            await Envoie(meneur, Op.Jho, Pb.New().Var(1, Meneur), GuildHandler.LeaveAsync);
            Assert.Equal(2, GuildStore.Members(_guilde.Id).Count);
            Assert.Contains("maître de guilde", Dit(await Recu(meneur)));
        }

        [Fact]
        public async Task Un_membre_qui_part_de_lui_meme_part()
        {
            Membre(Bleu, RangEssai);
            var bleu = Joueur(Bleu, "Bleu");
            await Envoie(bleu, Op.Jho, Pb.New().Var(1, Bleu), GuildHandler.LeaveAsync);
            Assert.Null(GuildStore.GuildOf(Bleu));
        }

        // ─── Rangs et droits (INV-006, INV-318) ─────────────────────────────────────────────────

        [Fact]
        public async Task Une_affectation_deja_autorisee_ne_destitue_pas_le_nouveau_meneur()
        {
            Membre(Officier, RangOfficier);
            Membre(Bleu, RangEssai);
            var ancienneCible = GuildStore.MemberOf(Bleu);
            Assert.True(Place(Officier, RangOfficier).PeutAttribuer(ancienneCible, RangInitie));
            Assert.True(GuildStore.TransferLeadership(_guilde.Id, Meneur, Bleu, RangOfficier));

            var appliquer = typeof(GuildHandler).GetMethod("ChangeRankAsync",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            await (Task)appliquer!.Invoke(null, new object[] { _guilde, Officier, ancienneCible, RangInitie })!;

            Assert.Equal(Bleu, Assert.Single(GuildStore.Members(_guilde.Id), m => m.Rank == GuildStore.RankLeader).CharacterId);
        }

        [Fact]
        public void On_attribue_des_rangs_sous_le_sien_et_seul_le_meneur_donne_sa_place()
        {
            var officier = Place(Officier, RangOfficier);
            Assert.True(officier.PeutAttribuer(Fiche(Bleu, RangEssai), RangInitie));
            Assert.False(officier.PeutAttribuer(Fiche(Bleu, RangEssai), RangOfficier));
            Assert.False(officier.PeutAttribuer(Fiche(Bleu, RangEssai), GuildStore.RankLeader));
            Assert.False(officier.PeutAttribuer(Fiche(Autre, RangOfficier), RangInitie));
            Assert.False(officier.PeutAttribuer(Fiche(Officier, RangOfficier), RangInitie));
            Assert.False(officier.PeutAttribuer(Fiche(Bleu, RangEssai), 99));
            Assert.False(Place(Bleu, RangEssai).PeutAttribuer(Fiche(Autre, RangEssai), RangInitie));
            Assert.True(Place(Meneur, GuildStore.RankLeader).PeutAttribuer(Fiche(Bleu, RangEssai), GuildStore.RankLeader));
        }

        [Fact]
        public void Un_officier_ne_donne_ni_un_droit_qu_il_n_a_pas_ni_rien_au_dessus_de_lui()
        {
            var officier = Place(Officier, RangOfficier);
            Assert.True(officier.PeutChangerLesDroits(RangInitie, Droits(), Droits(DroitsGuilde.Exclure)));
            Assert.True(officier.PeutChangerLesDroits(RangInitie, Droits(), Droits(8, 24, 23)));
            Assert.False(officier.PeutChangerLesDroits(RangInitie, Droits(), Droits(31)));          // onglet 2 : il ne l'a pas
            Assert.False(officier.PeutChangerLesDroits(RangOfficier, Droits(), Droits(13)));
            Assert.False(Place(Bleu, RangEssai).PeutChangerLesDroits(RangEssai, Droits(), Droits(13)));
            var meneur = Place(Meneur, GuildStore.RankLeader);
            Assert.True(meneur.PeutChangerLesDroits(RangOfficier, Droits(), Droits(31, 30)));
            Assert.False(meneur.PeutChangerLesDroits(GuildStore.RankLeader, Droits(1, 2), Droits(1)));
        }

        [Fact]
        public void Les_droits_generaux_et_ceux_du_coffre_se_gerent_separement()
        {
            var rangs = GuildStore.DefaultRanks(_guilde.Id);
            rangs.Single(r => r.Id == RangOfficier).Rights = Droits(DroitsGuilde.GererLeCoffre, 8, 13);
            var tresorier = new PlaceDansLaGuilde(Officier, RangOfficier, rangs);
            Assert.True(tresorier.PeutChangerLesDroits(RangInitie, Droits(), Droits(8)));
            Assert.False(tresorier.PeutChangerLesDroits(RangInitie, Droits(), Droits(13)));
        }

        [Fact]
        public async Task Les_droits_changes_partent_tout_de_suite_chez_les_autres_membres()
        {
            Membre(Bleu, RangEssai);
            var meneur = Joueur(Meneur, "Meneur");
            var bleu = Joueur(Bleu, "Bleu");

            await Envoie(meneur, Op.Jck, Pb.New().Bytes(1, Droits(8, 24)).Var(2, RangEssai), GuildHandler.SetRightsAsync);

            Assert.Equal(Droits(8, 24), GuildStore.Ranks(_guilde.Id).Single(r => r.Id == RangEssai).Rights);
            var chezLui = await Recu(bleu);
            Assert.Contains(chezLui, r => r.Op == Op.Jco);
            Assert.Contains(chezLui, r => r.Op == ProtocoleCoffreGuilde.Onglets);
        }

        [Fact]
        public async Task Le_bouton_de_rang_change_le_rang_et_le_dit_au_membre()
        {
            Membre(Bleu, RangEssai);
            var meneur = Joueur(Meneur, "Meneur");
            var bleu = Joueur(Bleu, "Bleu");
            await Envoie(meneur, GuildProtocol.AssignRank, Pb.New().Var(2, Bleu).Var(4, RangOfficier), GuildHandler.AssignRankAsync);
            Assert.Equal(RangOfficier, GuildStore.RankOf(Bleu));
            Assert.Contains(await Recu(bleu), r => r.Op == Op.Jco);
        }

        [Fact]
        public async Task Donner_le_rang_de_meneur_ne_fait_jamais_deux_meneurs()
        {
            Membre(Bleu, RangEssai);
            var meneur = Joueur(Meneur, "Meneur");
            await Envoie(meneur, GuildProtocol.AssignRank, Pb.New().Var(2, Bleu).Var(4, GuildStore.RankLeader), GuildHandler.AssignRankAsync);
            Assert.Equal(GuildStore.RankLeader, GuildStore.RankOf(Bleu));
            Assert.Equal(RangOfficier, GuildStore.RankOf(Meneur));
            Assert.Single(GuildStore.Members(_guilde.Id), m => m.Rank == GuildStore.RankLeader);
        }

        [Fact]
        public async Task Supprimer_un_rang_fait_passer_ses_membres_au_remplacant()
        {
            Membre(Bleu, RangInitie);
            var meneur = Joueur(Meneur, "Meneur");
            await Envoie(meneur, GuildProtocol.DeleteRank, Pb.New().Var(1, RangInitie).Var(2, RangEssai), GuildHandler.DeleteRankAsync);
            Assert.Equal(RangEssai, GuildStore.RankOf(Bleu));
            Assert.DoesNotContain(GuildStore.Ranks(_guilde.Id), r => r.Id == RangInitie);
            Assert.Equal(new[] { 0, 1, 2 }, GuildStore.Ranks(_guilde.Id).Select(r => r.Order));
            Assert.False(GuildStore.DeleteRank(_guilde.Id, GuildStore.RankNewcomer, RangOfficier));
        }

        [Fact]
        public async Task Supprimer_un_rang_ne_fait_pas_monter_au_dessus_de_soi()
        {
            Membre(Officier, RangOfficier);
            Membre(Bleu, RangInitie);
            var officier = Joueur(Officier, "Officier");
            await Envoie(officier, GuildProtocol.DeleteRank, Pb.New().Var(1, RangInitie).Var(2, RangOfficier), GuildHandler.DeleteRankAsync);
            Assert.Equal(RangInitie, GuildStore.RankOf(Bleu));
        }

        [Fact]
        public void On_range_les_rangs_sous_le_sien_maitre_premier_et_essai_dernier()
        {
            GuildStore.CreateRank(_guilde.Id, "Cinquième", 114, 3);
            var meneur = Place(Meneur, GuildStore.RankLeader);
            Assert.True(meneur.PeutReordonner(new[] { 1, 3, 2, 5, 4 }));
            Assert.False(meneur.PeutReordonner(new[] { 2, 1, 3, 5, 4 }));
            Assert.False(meneur.PeutReordonner(new[] { 1, 2, 3, 4, 5 }));
            Assert.False(meneur.PeutReordonner(new[] { 1, 2, 3, 4 }));
            var officier = Place(Officier, RangOfficier);
            Assert.True(officier.PeutReordonner(new[] { 1, 2, 5, 3, 4 }));
            Assert.False(officier.PeutReordonner(new[] { 1, 3, 2, 5, 4 }));
            Assert.Equal(2, officier.Borner(0));        // jamais au-dessus de lui
        }

        [Fact]
        public async Task Chacun_change_sa_note_et_le_droit_permet_celle_des_autres()
        {
            Assert.True(Place(Bleu, RangEssai).PeutNoter(Bleu));
            Assert.False(Place(Bleu, RangEssai).PeutNoter(Autre));
            Assert.True(Place(Officier, RangOfficier).PeutNoter(Meneur));
            Assert.Equal(60, GuildHandler.Shorten(new string('x', 90), 60).Length);

            Membre(Bleu, RangEssai);
            var bleu = Joueur(Bleu, "Bleu");
            await Envoie(bleu, Op.Jjj, Pb.New().Str(1, "chef").Var(3, Meneur), GuildHandler.NoteAsync);
            Assert.Equal("", GuildStore.MemberOf(Meneur).Note);
        }

        // ─── Inviter, postuler (INV-238) ────────────────────────────────────────────────────────

        [Fact]
        public async Task Le_bouton_inviter_invite_et_l_acceptation_fait_entrer()
        {
            var meneur = Joueur(Meneur, "Meneur");
            var autre = Joueur(Autre, "Autre");

            await Envoie(meneur, Op.Jjn, Pb.New().Var(2, Autre), GuildHandler.InviteFromMenuAsync);
            Assert.Contains(await Recu(autre), r => r.Op == Op.Jiq);
            Assert.Equal(GuildProtocol.StatusAccepted, Var((await Recu(meneur)).Single(r => r.Op == Op.Jin).Corps, 3));

            await Envoie(autre, Op.Jiz, Pb.New().Var(1, 1), GuildHandler.AnswerInvitationAsync);
            Assert.Equal(_guilde.Id, GuildStore.GuildOf(Autre)?.Id);
            var chezLui = (await Recu(autre)).Select(r => r.Op).ToList();
            Assert.True(chezLui.IndexOf(Op.Jco) >= 0 && chezLui.IndexOf(Op.Jco) < chezLui.IndexOf(Op.Jgw), "les rangs avant l'appartenance");
            Assert.Equal(GuildProtocol.StatusJoined, Var((await Recu(meneur)).Single(r => r.Op == Op.Jin).Corps, 3));
        }

        [Fact]
        public async Task Un_refus_et_une_annulation_referment_l_attente_des_deux_cotes()
        {
            var meneur = Joueur(Meneur, "Meneur");
            var autre = Joueur(Autre, "Autre");
            foreach (bool parCeluiQuiInvite in new[] { false, true })
            {
                await Envoie(meneur, Op.Jjn, Pb.New().Var(2, Autre), GuildHandler.InviteFromMenuAsync);
                await Recu(meneur);
                await Recu(autre);
                await Envoie(parCeluiQuiInvite ? meneur : autre, Op.Jiz, Pb.New(), GuildHandler.AnswerInvitationAsync);
                Assert.Equal(GuildProtocol.StatusCancelled, Var((await Recu(autre)).Single(r => r.Op == Op.Jij).Corps, 1));
                Assert.Equal(GuildProtocol.StatusCancelled, Var((await Recu(meneur)).Single(r => r.Op == Op.Jin).Corps, 3));
                Assert.Null(GuildStore.GuildOf(Autre));
            }
        }

        [Fact]
        public async Task Sans_le_droit_on_n_invite_pas()
        {
            using var _ = Reglage(ReglagesGuilde.EntreesEtAchatsPourTousReglage, "false");
            Membre(Bleu, RangEssai);
            var bleu = Joueur(Bleu, "Bleu");
            var autre = Joueur(Autre, "Autre");
            await Envoie(bleu, Op.Jjn, Pb.New().Var(2, Autre), GuildHandler.InviteFromMenuAsync);
            Assert.DoesNotContain(await Recu(autre), r => r.Op == Op.Jiq);
            Assert.Contains("rang", Dit(await Recu(bleu)));
        }

        // D1b-237 (DV.184) : au départ, comme l'officiel, ce sont les droits des rangs qui décident : un simple
        // membre n'invite pas et ne traite pas les candidatures (« guilde.entrees_et_achats_pour_tous » à non).
        // À oui (la décision du 23/11, réglable au panel), tout membre invite, traite les candidatures et
        // achète un oracle, comme avant les droits des rangs.
        [Fact]
        public async Task Au_depart_un_simple_membre_n_invite_pas_comme_l_officiel()
        {
            Membre(Bleu, RangEssai);
            var bleu = Joueur(Bleu, "Bleu");
            var autre = Joueur(Autre, "Autre");
            await Envoie(bleu, Op.Jjn, Pb.New().Var(2, Autre), GuildHandler.InviteFromMenuAsync);
            Assert.DoesNotContain(await Recu(autre), r => r.Op == Op.Jiq);
            Assert.Contains("rang", Dit(await Recu(bleu)));
            Assert.Null(GuildStore.GuildOf(Autre));
        }

        [Fact]
        public async Task Reglage_a_oui_un_simple_membre_invite_encore()
        {
            using var _ = Reglage(ReglagesGuilde.EntreesEtAchatsPourTousReglage, "true");
            Membre(Bleu, RangEssai);
            var bleu = Joueur(Bleu, "Bleu");
            var autre = Joueur(Autre, "Autre");
            await Envoie(bleu, Op.Jjn, Pb.New().Var(2, Autre), GuildHandler.InviteFromMenuAsync);
            Assert.Contains(await Recu(autre), r => r.Op == Op.Jiq);
            await Envoie(autre, Op.Jiz, Pb.New().Var(1, 1), GuildHandler.AnswerInvitationAsync);
            Assert.Equal(_guilde.Id, GuildStore.GuildOf(Autre)?.Id);
        }

        [Fact]
        public async Task Au_depart_un_simple_membre_ne_repond_pas_aux_candidatures()
        {
            Membre(Bleu, RangEssai);
            GuildStore.Apply(Autre, _guilde.Id, "Moi");
            var bleu = Joueur(Bleu, "Bleu");
            await Envoie(bleu, Op.Jlt, Pb.New().Var(1, 1).Var(2, Autre), GuildHandler.ApplicationDetailAsync);
            Assert.Null(GuildStore.GuildOf(Autre));
        }

        [Fact]
        public async Task Reglage_a_oui_un_simple_membre_repond_encore_aux_candidatures()
        {
            using var _ = Reglage(ReglagesGuilde.EntreesEtAchatsPourTousReglage, "true");
            Membre(Bleu, RangEssai);
            GuildStore.Apply(Autre, _guilde.Id, "Moi");
            var bleu = Joueur(Bleu, "Bleu");
            await Envoie(bleu, Op.Jlt, Pb.New().Var(1, 1).Var(2, Autre), GuildHandler.ApplicationDetailAsync);
            Assert.Equal(_guilde.Id, GuildStore.GuildOf(Autre)?.Id);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Inviter_et_acheter_suivent_le_reglage_et_le_reste_des_droits_non(bool pourTous)
        {
            using var _ = Reglage(ReglagesGuilde.EntreesEtAchatsPourTousReglage, pourTous ? "true" : "false");
            var bleu = Place(Bleu, RangEssai);
            Assert.Equal(pourTous, bleu.A(DroitsGuilde.GererLesEntrees));
            Assert.Equal(pourTous, bleu.A(DroitsGuilde.GererLesAchats));
            Assert.False(bleu.A(DroitsGuilde.Exclure));
            Assert.False(bleu.A(DroitsGuilde.GererLeRecrutement));
            Assert.True(Place(Meneur, GuildStore.RankLeader).A(DroitsGuilde.GererLesEntrees));
        }

        /// <summary>Un réglage changé le temps d'un test (collection sans parallèle), puis les valeurs de départ.</summary>
        private static IDisposable Reglage(string cle, string valeur)
        {
            var service = new Astresang.Server.Reglages.ServiceReglages(
                Astresang.Server.Reglages.ReglagesServeur.DeclaresDans(typeof(Astresang.Server.Reglages.ReglagesServeur).Assembly),
                null, Astresang.Server.Reglages.Profil.Developpement);
            Assert.True(service.Changer(cle, valeur, "test").Ok);
            Astresang.Server.Reglages.ReglagesServeur.Remplacer(service);
            return new Remise();
        }

        private sealed class Remise : IDisposable
        {
            public void Dispose() => Astresang.Server.Reglages.ReglagesServeur.Remplacer(null);
        }

        [Fact]
        public void Une_guilde_s_arrete_a_350_et_n_accepte_ni_doublon_ni_guilde_dissoute()
        {
            Assert.Equal(350, GuildStore.OfficialMaxMembers);
            Assert.Equal(GuildStore.JoinResult.Full, GuildStore.TryJoin(Autre, _guilde.Id, 1));
            Assert.Equal(GuildStore.JoinResult.NoGuild, GuildStore.TryJoin(Autre, _guilde.Id + 999, 350));
            Assert.Equal(GuildStore.JoinResult.AlreadyInGuild, GuildStore.TryJoin(Meneur, _guilde.Id, 350));
            Assert.Equal(GuildStore.JoinResult.Joined, GuildStore.TryJoin(Autre, _guilde.Id, 2, "Autre"));
            Assert.Equal(RangEssai, GuildStore.RankOf(Autre));
        }

        [Fact]
        public async Task Postuler_par_le_bouton_puis_accepter_fait_entrer()
        {
            var meneur = Joueur(Meneur, "Meneur");
            var autre = Joueur(Autre, "Autre");

            await Envoie(autre, GuildProtocol.SubmitApplication, Pb.New().Str(11, "Bonjour").Var(13, _guilde.Id), GuildHandler.SubmitApplicationAsync);
            Assert.Equal("Bonjour", GuildStore.ApplicationOf(_guilde.Id, Autre)?.Message);
            Assert.Contains(await Recu(autre), r => r.Op == Op.Jme);
            var chezLeMeneur = await Recu(meneur);
            Assert.Contains(chezLeMeneur, r => r.Op == Op.Jma);
            Assert.Equal(GuildProtocol.ApplicationAdded, Var(chezLeMeneur.Single(r => r.Op == Op.Jly).Corps, 1));

            await Envoie(meneur, Op.Jlt, Pb.New().Var(1, 1).Var(2, Autre), GuildHandler.ApplicationDetailAsync);
            Assert.Equal(_guilde.Id, GuildStore.GuildOf(Autre)?.Id);
            var chezLui = await Recu(autre);
            Assert.Contains(chezLui, r => r.Op == Op.Jgw);
            Assert.Equal(1, Var(chezLui.Single(r => r.Op == GuildProtocol.ApplicationAnswered).Corps, 2));
            Assert.Empty(GuildStore.Applications(_guilde.Id));
        }

        [Fact]
        public async Task Refuser_ou_retirer_une_candidature_la_retire()
        {
            var meneur = Joueur(Meneur, "Meneur");
            var autre = Joueur(Autre, "Autre");
            await Envoie(autre, GuildProtocol.SubmitApplication, Pb.New().Str(11, "Moi").Var(13, _guilde.Id), GuildHandler.SubmitApplicationAsync);
            await Envoie(meneur, Op.Jlt, Pb.New().Var(2, Autre), GuildHandler.ApplicationDetailAsync);
            Assert.Null(GuildStore.GuildOf(Autre));
            Assert.Empty(GuildStore.Applications(_guilde.Id));

            await Envoie(autre, GuildProtocol.SubmitApplication, Pb.New().Str(11, "Encore").Var(13, _guilde.Id), GuildHandler.SubmitApplicationAsync);
            await Envoie(autre, GuildProtocol.CancelApplication, Pb.New(), GuildHandler.CancelApplicationAsync);
            Assert.Empty(GuildStore.Applications(_guilde.Id));
        }

        [Fact]
        public async Task Une_candidature_retiree_et_renouvelee_exige_un_nouvel_accord()
        {
            var meneur = Joueur(Meneur, "Meneur");
            var ancienne = GuildStore.Apply(Autre, _guilde.Id, "Première");
            GuildStore.DropApplication(_guilde.Id, Autre);
            var nouvelle = GuildStore.Apply(Autre, _guilde.Id, "Seconde");

            using (SessionContext.Push(meneur.Session))
                await GuildHandler.AcceptApplicationAsync(meneur.Session.Stream, _guilde, Meneur, ancienne);
            Assert.Null(GuildStore.MemberOf(Autre));
            Assert.Equal(nouvelle.Message, GuildStore.ApplicationOf(_guilde.Id, Autre).Message);
        }

        [Fact]
        public async Task Un_simple_membre_ne_repond_pas_aux_candidatures()
        {
            using var _ = Reglage(ReglagesGuilde.EntreesEtAchatsPourTousReglage, "false");
            Membre(Bleu, RangEssai);
            GuildStore.Apply(Autre, _guilde.Id, "Moi");
            var bleu = Joueur(Bleu, "Bleu");
            await Envoie(bleu, Op.Jlt, Pb.New().Var(1, 1).Var(2, Autre), GuildHandler.ApplicationDetailAsync);
            Assert.Null(GuildStore.GuildOf(Autre));
            Assert.NotNull(GuildStore.ApplicationOf(_guilde.Id, Autre));
        }

        [Fact]
        public async Task Entrer_donne_l_attitude_de_guilde_et_elle_tient_a_la_guilde()
        {
            Assert.DoesNotContain(GuildProtocol.GuildNotice, Attitudes.Connues(Autre));
            var meneur = Joueur(Meneur, "Meneur");
            var autre = Joueur(Autre, "Autre");
            await Envoie(meneur, Op.Jjn, Pb.New().Var(2, Autre), GuildHandler.InviteFromMenuAsync);
            await Envoie(autre, Op.Jiz, Pb.New().Var(1, 1), GuildHandler.AnswerInvitationAsync);
            Assert.Equal(GuildProtocol.GuildNotice, Var((await Recu(autre)).Single(r => r.Op == Op.Khi).Corps, 1));
            Assert.Contains(GuildProtocol.GuildNotice, Attitudes.Connues(Autre));
            GuildStore.Leave(Autre);
            Assert.DoesNotContain(GuildProtocol.GuildNotice, Attitudes.Connues(Autre));
        }

        // ─── La fenêtre et l'entrée en jeu ──────────────────────────────────────────────────────

        [Fact]
        public async Task Ouvrir_la_fenetre_ne_renvoie_jamais_l_annonce_d_entree()
        {
            // Le jgw dit « vous venez d'intégrer la guilde » et fait redemander la fenêtre : 254 tours en
            // quelques secondes sur la version d'avant (essais/avant/boucle-fenetre-guilde.txt).
            var meneur = Joueur(Meneur, "Meneur");
            await Envoie(meneur, Op.Jii, Pb.New().Var(1, 1), GuildHandler.OpenWindowAsync);
            var recu = await Recu(meneur);
            Assert.DoesNotContain(recu, r => r.Op == Op.Jgw);
            Assert.Contains(recu, r => r.Op == Op.Jco);
            Assert.Contains(recu, r => r.Op == Op.Jhh);
        }

        [Fact]
        public async Task L_entree_en_jeu_envoie_les_vrais_rangs_puis_l_appartenance_sans_annonce()
        {
            var rang = GuildStore.Ranks(_guilde.Id).Single(r => r.Id == RangInitie);
            rang.Name = "Trésorier";
            GuildStore.SaveRank(rang);
            var meneur = Joueur(Meneur, "Meneur");

            await GuildHandler.EnteredWorldAsync(meneur.Session);

            var recu = await Recu(meneur);
            var ops = recu.Select(r => r.Op).ToList();
            Assert.DoesNotContain(Op.Jgw, ops);
            Assert.True(ops.IndexOf(Op.Jco) >= 0 && ops.IndexOf(Op.Jco) < ops.IndexOf(Op.Jhe));
            Assert.Contains("Trésorier", Encoding.UTF8.GetString(recu.First(r => r.Op == Op.Jco).Corps));
        }

        [Fact]
        public void La_liste_des_membres_tient_dans_un_seul_jgu()
        {
            var membres = new[]
            {
                (Fiche(Meneur, 1), "Meneur", 200, 11L, 1, 0, 0, true),
                (Fiche(Bleu, 4), "Bleu", 50, 12L, 2, 0, 0, false),
                (Fiche(Autre, 3), "Autre", 80, 13L, 3, 0, 0, true),
            };
            var entrees = Sous(GuildProtocol.BuildMemberList(membres), 1);
            Assert.Equal(new[] { Meneur, Bleu, Autre }, entrees.Select(e => Var(e, 2)));
        }

        [Fact]
        public void La_tete_porte_l_xp_du_niveau_suivant_en_f9_et_les_kamas_de_guilde_en_f7()
        {
            var g = new GuildStore.Guild { Id = 1, Level = 2, Experience = 25_000, GuildKamas = 30, FoundedUtc = "x" };
            byte[] jhh = ServiceXpGuilde.Entete(g, 4);
            var (plancher, suivant) = new ReglesXpGuilde().Bornes(2);
            Assert.Equal(plancher, Var(jhh, 5));
            Assert.Equal(25_000, Var(jhh, 6));
            Assert.Equal(30, Var(jhh, 7));
            Assert.Equal(suivant, Var(jhh, 9));
            Assert.Equal(4, Var(jhh, 10));
        }

        [Theory]
        [InlineData("guild.create.invalidname", 1)]
        [InlineData("guild.create.hasguild", 2)]
        [InlineData("guild.create.exists", 3)]
        [InlineData("guild.create.nogem", 6)]
        [InlineData("guild.create.nocharacter", 10)]
        public void L_editeur_de_guilde_recoit_la_raison_du_refus(string cle, int code)
            => Assert.Equal(code, GuildHandler.CreationRefusal(cle));

        // ─── Le coffre (INV-091, 092, 133, 585) ─────────────────────────────────────────────────

        private void Niveau(int niveau) => Ecrire($"UPDATE Guilds SET Level = {niveau} WHERE Id = {_guilde.Id};");

        private void Ecrire(string sql)
        {
            using var c = new SqliteConnection(GuildStore.ConnectionStringOverride);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            t.ExecuteNonQuery();
        }

        [Fact]
        public void La_liste_des_onglets_n_a_jamais_de_trou()
        {
            Niveau(1);
            Assert.Equal(new[] { 1 }, Coffre.OngletsDe(_guilde.Id, 4, "fr").Select(o => o.Numero));
            // Un objet resté dans l'onglet 3, fermé par le niveau : le jeu lit la liste par sa place.
            Ecrire($"INSERT INTO CoffreGuildeObjets (Uid, Guilde, Onglet, Gid, Quantite) VALUES (7, {_guilde.Id}, 3, 289, 1);");
            var onglets = Coffre.OngletsDe(_guilde.Id, 4, "fr");
            Assert.Equal(new[] { 1, 2, 3 }, onglets.Select(o => o.Numero));
            Assert.Equal(new[] { Coffre.TypeAucun }, onglets[1].Types);      // rien n'entre dans l'onglet fermé
        }

        [Fact]
        public void Le_journal_du_coffre_respecte_consulter_et_afficher_le_nom()
        {
            string Ligne(int onglet, int sens, int vers)
                => $"INSERT INTO CoffreGuildeJournal (Guilde, Onglet, Quand, Personnage, Nom, Gid, Quantite, Sens, Vers) " +
                   $"VALUES ({_guilde.Id}, {onglet}, 1786568000000, {Meneur}, 'Meneur', 289, 5, {sens}, {vers});";
            Ecrire(Ligne(1, 1, 0));     // dépôt
            Ecrire(Ligne(1, 0, 0));     // retrait
            Ecrire(Ligne(1, 0, 2));     // déplacé vers l'onglet 2
            Ecrire(Ligne(4, 1, 0));     // dépôt dans l'onglet 4
            Membre(Bleu, RangInitie);
            var rang = GuildStore.Ranks(_guilde.Id).Single(r => r.Id == RangInitie);
            rang.Rights = Droits(8);
            GuildStore.SaveRank(rang);

            var meneur = Coffre.JournalPour(_guilde.Id, Meneur);
            Assert.Equal(4, meneur.Count);
            var deplace = meneur.Single(l => l.Kind == GuildProtocol.ChestTransfer);
            Assert.Equal((1, 2), (deplace.FromTab, deplace.ToTab));
            var depot = meneur.Single(l => l.Kind == GuildProtocol.ChestDeposit && l.ToTab == 1);
            Assert.Equal(0, depot.FromTab);

            var bleu = Coffre.JournalPour(_guilde.Id, Bleu);
            Assert.Equal(3, bleu.Count);                                    // pas l'onglet 4
            Assert.All(bleu, l => Assert.Equal(("", 0L), (l.Name, l.CharacterId)));
        }

        [Fact]
        public void Le_journal_du_coffre_voyage_en_f5_du_jil()
        {
            var ligne = new GuildProtocol.ChestLogLine(12, 1786568000000, GuildProtocol.ChestTransfer, Meneur, "Meneur", 289, 5, 1, 2);
            byte[] f5 = Sous(GuildProtocol.BuildLog(Array.Empty<GuildStore.LogEntry>(), new[] { ligne }), 5).Single();
            byte[] lkc = Sous(f5, 8).Single();
            Assert.Equal((5, 1, 2, GuildProtocol.ChestTransfer), ((int)Var(lkc, 2), (int)Var(lkc, 4), (int)Var(lkc, 5), (int)Var(lkc, 9)));
            Assert.Equal(289, Var(Sous(lkc, 3).Single(), 1));
            Assert.Equal(1786568000000, Var(f5, 19));
        }

        [Fact]
        public async Task Qui_regarde_le_coffre_se_dit_a_l_arrivee_et_au_depart()
        {
            // D1b-237 (DV.184) : le coffre ne s'ouvre qu'à la banque au départ ; ici, « .coffre » partout.
            using var _ = Reglage(ReglagesCoffreGuilde.ALaBanque, "false");
            Membre(Officier, RangOfficier);
            var meneur = Joueur(Meneur, "Meneur");
            var officier = Joueur(Officier, "Officier");

            using (SessionContext.Push(meneur.Session)) Assert.Equal("", await Coffre.OuvrirAsync(meneur.Session, 1));
            await Recu(meneur);
            using (SessionContext.Push(officier.Session)) Assert.Equal("", await Coffre.OuvrirAsync(officier.Session, 1));
            Assert.Contains(await Recu(meneur), r => r.Op == GuildProtocol.ChestWatcherCame);
            Assert.Equal(2, Sous((await Recu(officier)).Single(r => r.Op == GuildProtocol.ChestWatchers).Corps, 1).Count);

            await Coffre.FermerAsync(officier.Session);
            Assert.Contains(await Recu(meneur), r => r.Op == GuildProtocol.ChestWatcherLeft);
        }

        [Fact]
        public async Task Un_exclu_voit_son_coffre_se_fermer_tout_de_suite()
        {
            // D1b-237 (DV.184) : le coffre ne s'ouvre qu'à la banque au départ ; ici, « .coffre » partout.
            using var _ = Reglage(ReglagesCoffreGuilde.ALaBanque, "false");
            Membre(Officier, RangOfficier);
            var meneur = Joueur(Meneur, "Meneur");
            var officier = Joueur(Officier, "Officier");
            using (SessionContext.Push(officier.Session)) await Coffre.OuvrirAsync(officier.Session, 1);
            await Envoie(meneur, Op.Jho, Pb.New().Var(1, Officier), GuildHandler.LeaveAsync);
            Assert.False(Coffre.EstOuvert(officier.Session));
            Assert.Contains(await Recu(officier), r => r.Op == Op.Khd);
        }

        [Fact]
        public async Task Le_coffre_des_banques_est_declare_et_son_clic_est_reconnu()
        {
            Interactives.Initialize();
            var element = Assert.Single(CoffreDesBanques.Sur(BanqueDAstrub));
            Assert.Equal(524212, element.Id);
            Assert.Empty(CoffreDesBanques.Sur(Carte));

            var meneur = Joueur(Meneur, "Meneur");
            await CoffreDesBanques.DeclarerAsync(meneur.Session, BanqueDAstrub);
            byte[] declaration = Sous((await Recu(meneur)).Single(r => r.Op == Op.Iwm).Corps, 3).Single();
            Assert.Equal((524212, 388), ((int)Var(declaration, 5), (int)Var(declaration, 6)));

            byte[] iwo = ConnectionProtocol.Push(Op.Iwo, Pb.New().Var(1, 3597).Var(2, 524212).Build());
            Assert.Equal(524212, CoffreDesBanques.ElementDe(iwo));
        }

        // ─── La base et les phrases ─────────────────────────────────────────────────────────────

        [Fact]
        public void Une_base_d_avant_les_notes_est_encore_mise_a_jour()
        {
            string vieux = Path.Combine(Path.GetTempPath(), "guilde122-vieux-" + Guid.NewGuid().ToString("N") + ".db");
            try
            {
                using var c = new SqliteConnection($"Data Source={vieux};Pooling=False");
                c.Open();
                using (var t = c.CreateCommand())
                {
                    t.CommandText = "CREATE TABLE GuildMembers (CharacterId INTEGER PRIMARY KEY, GuildId INTEGER NOT NULL, Rank INTEGER NOT NULL DEFAULT 1, JoinedUtcMs INTEGER NOT NULL DEFAULT 0, Experience INTEGER NOT NULL DEFAULT 0);";
                    t.ExecuteNonQuery();
                }
                GuildStore.EnsureTables(c);
                using var lire = c.CreateCommand();
                lire.CommandText = "SELECT COUNT(*) FROM pragma_table_info('GuildMembers') WHERE name IN ('Note', 'NoteMs');";
                Assert.Equal(2L, lire.ExecuteScalar());
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { File.Delete(vieux); } catch (IOException) { }
            }
        }

        [Fact]
        public async Task Une_contribution_sans_debit_persistant_ne_credite_pas_la_guilde()
        {
            var meneur = Joueur(Meneur, "Meneur");
            Astresang.Tests.World.GuildTests.SoldeDeContribution(Meneur, 0);
            meneur.Session.State.Kamas = GuildStore.ContributionKamas;
            await Envoie(meneur, Op.Jlb, Pb.New(), GuildHandler.ContributeAsync);
            Assert.Equal(0, GuildStore.GuildOf(Meneur).GuildKamas);
            Assert.Equal(GuildStore.ContributionsPerWeek, GuildStore.ContributionsLeft(Meneur));
            Assert.Equal(GuildStore.ContributionKamas, meneur.Session.State.Kamas);
        }

        [Fact]
        public async Task Du_banquier_au_coffre_la_banque_se_ferme_puis_le_coffre_s_ouvre_apres_la_reponse_du_jeu()
        {
            var meneur = Joueur(Meneur, "Alice");
            var banque = EtatModules.De<Server.Ajouts.Banque.EtatBanque>(meneur.Session);
            banque.Ouverte = true;
            banque.Carte = meneur.Session.MapId;
            // D1b-237 (DV.184) : « seulement à la banque » est à oui au départ ; la banque ouverte par le
            // banquier laisse son passage (comme Banque.OuvrirAsync).
            EtatModules.De<Server.Ajouts.Banque.PassageBanque>(meneur.Session).Carte = meneur.Session.MapId;
            using (SessionContext.Push(meneur.Session))
                Assert.Equal("", await Coffre.OuvrirAsync(meneur.Session, 1));
            Assert.False(Server.Ajouts.Banque.Banque.EstOuverte(meneur.Session));
            // Le client tarde à acquitter la fermeture.
            await Task.Delay(ReglagesCoffreGuilde.ApresBanqueMs() + 50);
            Assert.False(Coffre.EstOuvert(meneur.Session));
            var route = Assert.Single(new RoutesCoffreGuilde().Messages(), r => r.Type == Op.Kla);
            var contexte = new ContexteMessage(meneur.Session, meneur.Session.Stream, Array.Empty<byte>(), "", Op.Kla);
            Assert.True(route.Prend!(contexte));
            await route.Traiter(contexte);
            Assert.True(Coffre.EstOuvert(meneur.Session));
            var ops = (await Recu(meneur)).Select(r => r.Op).ToList();
            Assert.True(ops.IndexOf(Op.Khd) >= 0 && ops.IndexOf(Op.Khd) < ops.IndexOf(ProtocoleCoffreGuilde.Ouvrir));
        }

        [Fact]
        public async Task Le_second_kla_du_jeu_juste_apres_la_banque_ne_referme_pas_le_coffre()
        {
            // Étape D1b-233 (rejeu avec le jeu) : le jeu envoie deux kla en fermant la banque ; le second
            // refermait le coffre à peine ouvert. Un kla plus tard, lui, le ferme comme avant.
            var meneur = Joueur(Meneur, "Alice");
            var banque = EtatModules.De<Server.Ajouts.Banque.EtatBanque>(meneur.Session);
            banque.Ouverte = true;
            banque.Carte = meneur.Session.MapId;
            EtatModules.De<Server.Ajouts.Banque.PassageBanque>(meneur.Session).Carte = meneur.Session.MapId;
            using (SessionContext.Push(meneur.Session))
                Assert.Equal("", await Coffre.OuvrirAsync(meneur.Session, 1));
            var route = Assert.Single(new RoutesCoffreGuilde().Messages(), r => r.Type == Op.Kla);
            var contexte = new ContexteMessage(meneur.Session, meneur.Session.Stream, Array.Empty<byte>(), "", Op.Kla);
            await route.Traiter(contexte);
            Assert.True(Coffre.EstOuvert(meneur.Session));
            Assert.True(route.Prend!(contexte));
            await route.Traiter(contexte);
            Assert.True(Coffre.EstOuvert(meneur.Session));
            await route.Traiter(contexte);
            Assert.False(Coffre.EstOuvert(meneur.Session));
        }

        [Fact]
        public async Task Une_confirmation_apres_expiration_n_ouvre_pas_le_coffre()
        {
            var meneur = Joueur(Meneur, "Meneur");
            var banque = EtatModules.De<Server.Ajouts.Banque.EtatBanque>(meneur.Session);
            banque.Ouverte = true;
            banque.Carte = meneur.Session.MapId;
            // D1b-237 (DV.184) : « seulement à la banque » est à oui au départ ; la banque ouverte par le
            // banquier laisse son passage (comme Banque.OuvrirAsync).
            EtatModules.De<Server.Ajouts.Banque.PassageBanque>(meneur.Session).Carte = meneur.Session.MapId;
            using var contexte = SessionContext.Push(meneur.Session);
            Assert.Equal("", await Coffre.OuvrirAsync(meneur.Session, 1));
            EtatModules.SiPresent<AttenteFermetureBanque>(meneur.Session)!.Expire = Environment.TickCount64;

            await Coffre.FermerOuOuvrirApresBanqueAsync(meneur.Session);
            Assert.False(Coffre.EstOuvert(meneur.Session));
            Assert.Null(EtatModules.SiPresent<AttenteFermetureBanque>(meneur.Session));
        }

        [Fact]
        public void Les_phrases_de_guilde_sont_dans_leur_fichier_en_trois_langues()
        {
            string chemin = Astresang.Launcher.Paths.Resolve(TextesGuilde.Fichier);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            foreach (string langue in new[] { "fr", "es", "en" })
                foreach (string cle in TextesGuilde.Cles)
                    Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty(langue).GetProperty(cle).GetString()), langue + " " + cle);
        }
    }
}
