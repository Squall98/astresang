using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Admin.ComptesDeJeu;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Comptes;
using Astresang.Tests.Comptes;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Un monde pour de faux, partagé par la création de personnage et la fiche du compte : ce que la création
    /// écrit, la fiche le lit (étape DP-35).
    /// </summary>
    internal sealed class MondeCreationFaux : CharacterCreationHandler.IMondeCreation, IPersonnagesComptes
    {
        public readonly List<DatabaseManager.DbCharacter> Tous = new();
        private long _id = 70_000;

        public List<DatabaseManager.DbCharacter> Personnages(long compte, int serveur)
            => Tous.Where(p => p.AccountId == compte && p.ServerId == serveur).ToList();

        public bool NomPris(string nom) => Tous.Any(p => string.Equals(p.Name, nom, StringComparison.OrdinalIgnoreCase));

        public long Creer(long compte, int serveur, string nom, int classe, int sexe, int tete, IReadOnlyList<long> couleurs,
                          long carte, int niveau, long kamas, int parchemins, IReadOnlyList<(int Gid, int Slot)> kit)
        {
            var p = new DatabaseManager.DbCharacter
            {
                Id = ++_id, AccountId = compte, ServerId = serveur, Name = nom, Breed = classe, Sex = sexe, Level = niveau, HeadId = tete,
            };
            Tous.Add(p);
            return p.Id;
        }

        public IReadOnlyList<PersonnageVu> De(long compte)
            => Tous.Where(p => p.AccountId == compte).Select(p => new PersonnageVu(p.Id, p.Name, p.Breed, p.Level, "")).ToList();

        public IReadOnlyList<long> ComptesDuNom(string nom)
            => Tous.Where(p => p.Name.Contains(nom, StringComparison.OrdinalIgnoreCase)).Select(p => p.AccountId).Distinct().ToList();

        public bool Supprimer(long personnage, long compte) => Tous.RemoveAll(p => p.Id == personnage && p.AccountId == compte) > 0;
    }

    /// <summary>
    /// Le 6e personnage (reprise de DP-11) : la vraie création (<see cref="CharacterCreationHandler.CreateAsync"/>)
    /// jusqu'à la limite du réglage, le refus au-delà avec le motif 3, la liste renvoyée au jeu après chaque
    /// création, les places annoncées dans la liste des serveurs, et la ligne de la fiche du compte.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class SixiemePersonnageTests : IDisposable
    {
        private const int Serveur = DatabaseManager.DefaultServerId;
        private const int Limite = 6;
        private const string Cle = "cle";

        private readonly MondeCreationFaux _monde = new();
        private readonly List<ActivityJournal.LigneActivite> _activite = new();
        private readonly Action<ActivityJournal.LigneActivite>? _copieAvant = ActivityJournal.Current.Copie;
        private readonly Banc _b = new();
        private readonly JournalJetable _journal = new();
        private readonly ApiAdmin _api;

        public SixiemePersonnageTests()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.True(s.Changer(ReglagesFiches.MaxPersonnages, Limite.ToString(), "test").Ok);
            // D1b-253 : la création libre du staff lit le rôle du compte dans la vraie base de l'atelier ; une copie où le
            // compte n° 7 est du staff (Testeur2 du bot) faisait passer « lina » hors limite. Ici, personne ne crée librement.
            Assert.True(s.Changer(ReglagesCreationLibre.Niveau, "0", "test").Ok);
            ReglagesServeur.Remplacer(s);
            CharacterCreationHandler.Monde = _monde;
            ActivityJournal.Current.Copie = l => { lock (_activite) _activite.Add(l); };

            JournalStaff.Brancher(_journal.Magasin);
            FichesComptes.Actuel = new FichesComptes(new MagasinFiches(_b.Magasin.Conexion), _b.Magasin, _b.Restrictions, _monde,
                new BoiteDeTest(_b.Magasin, () => _b.Maintenant), () => _b.Maintenant,
                deconnecter: c => _b.Service.DeconnecterPartout(c), alerteStaff: _ => { });
            _api = new ApiAdmin(() => Cle, new ComptesAvecDroits(), new ActionsFausses(), () => _b.Service, null);
            // Les faux comptes 1 à 6 sont le staff : le joueur vient après.
            for (int i = 0; i < 6; i++) _b.Actif($"reserve{i}", $"reserve{i}@example.com");
        }

        public void Dispose()
        {
            CharacterCreationHandler.Monde = null;
            ActivityJournal.Current.Copie = _copieAvant;
            ReglagesServeur.Remplacer(null);
            FichesComptes.Actuel = null;
            JournalStaff.Brancher(null);
            _journal.Dispose();
            _b.Dispose();
        }

        // ─── Ce que le jeu envoie et ce que le serveur répond ─────────────────────────────

        /// <summary>Le kvz du jeu, comme il arrive : f2 { f1 { f1: type, f2: contenu }, f2: -1 }.</summary>
        private static byte[] Kvz(string nom, int classe)
        {
            var contenu = Pb.New().Msg(1, Pb.New().Str(1, nom).Var(2, 1).Var(7, classe)).Build();
            var any = Pb.New().Str(1, Op.Uri(Op.Kvz)).Bytes(2, contenu);
            return Pb.New().Msg(2, Pb.New().Msg(1, any).Var(2, -1)).Build();
        }

        /// <summary>Les trames écrites par le serveur : longueur en varint, puis la trame.</summary>
        private static List<byte[]> Trames(byte[] flux)
        {
            var trames = new List<byte[]>();
            int p = 0;
            while (p < flux.Length)
            {
                int longueur = 0, decalage = 0;
                byte b;
                do { b = flux[p++]; longueur |= (b & 0x7F) << decalage; decalage += 7; } while ((b & 0x80) != 0);
                trames.Add(flux.AsSpan(p, longueur).ToArray());
                p += longueur;
            }
            return trames;
        }

        private static async Task<List<byte[]>> Creer(long compte, string nom, int classe = 8)
        {
            using var flux = new MemoryStream();
            await CharacterCreationHandler.CreateAsync(flux, Kvz(nom, classe), compte, Serveur);
            return Trames(flux.ToArray());
        }

        /// <summary>Le motif du kvb (f2), 0 quand il est vide, c'est-à-dire « oui ».</summary>
        private static long Motif(List<byte[]> trames)
        {
            byte[] kvb = trames.Select(t => ConnectionProtocol.ReadPayload(t, Op.Kvb)).First(p => p != null)!;
            return ProtoMessage.Parse(kvb).Fields.FirstOrDefault(f => f.FieldNumber == 2)?.VarIntValue ?? 0;
        }

        /// <summary>Les personnages du kvi renvoyé, dans l'ordre : (id, nom).</summary>
        private static List<(long Id, string Nom)> Liste(List<byte[]> trames)
        {
            byte[] kvi = trames.Select(t => ConnectionProtocol.ReadPayload(t, Op.Kvi)).First(p => p != null)!;
            var liste = new List<(long, string)>();
            foreach (var entree in ProtoMessage.Parse(kvi).Fields.Where(f => f.FieldNumber == 1))
            {
                var champs = ProtoMessage.Parse(entree.BytesValue).Fields;
                var details = ProtoMessage.Parse(champs.Single(f => f.FieldNumber == 1).BytesValue).Fields;
                liste.Add((champs.Single(f => f.FieldNumber == 2).VarIntValue,
                           Encoding.UTF8.GetString(details.Single(f => f.FieldNumber == 2).BytesValue)));
            }
            return liste;
        }

        private static readonly string[] Noms = { "Essaiun", "Essaideux", "Essaitrois", "Essaiquatre", "Essaicinq", "Essaisix", "Essaisept" };

        // ─── Les faits ──────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Creation_jusqu_a_la_limite_puis_le_suivant_refuse_avec_le_motif_3()
        {
            long compte = _b.Actif("lina", "lina@example.com");

            for (int i = 0; i < Limite; i++)
            {
                var trames = await Creer(compte, Noms[i]);
                Assert.Equal(0, Motif(trames));
                var liste = Liste(trames);
                // La liste entière revient au jeu, le nouveau en tête (le jeu entre avec le premier).
                Assert.Equal(i + 1, liste.Count);
                Assert.Equal(Noms[i], liste[0].Nom);
                Assert.Equal(_monde.Tous.Last().Id, liste[0].Id);
            }
            Assert.Equal(Limite, _monde.Personnages(compte, Serveur).Count);

            // Le 7e : refusé, motif 3 (« trop de personnages »), rien d'écrit, pas de liste, une ligne au journal.
            var refus = await Creer(compte, Noms[Limite]);
            Assert.Equal(LimitePersonnages.MotifTropDePersonnages, Motif(refus));
            Assert.DoesNotContain(refus, t => ConnectionProtocol.ReadPayload(t, Op.Kvi) != null);
            Assert.Equal(Limite, _monde.Personnages(compte, Serveur).Count);
            Assert.False(_monde.NomPris(Noms[Limite]));
            var ligne = Assert.Single(_activite, l => l.Evenement == "personnage.creation_refusee" && l.Compte == compte);
            Assert.Contains("limite", ligne.Details);
            Assert.Contains($"\"max\":{Limite}", ligne.Details);
        }

        [Fact]
        public async Task Le_sixieme_passe_quand_la_limite_vaut_6_et_pas_quand_elle_vaut_5()
        {
            long compte = _b.Actif("lina", "lina@example.com");
            for (int i = 0; i < 5; i++) Assert.Equal(0, Motif(await Creer(compte, Noms[i])));

            ReglagesServeur.Actuel.Changer(ReglagesFiches.MaxPersonnages, "5", "test");
            Assert.Equal(3, Motif(await Creer(compte, Noms[5])));

            ReglagesServeur.Actuel.Changer(ReglagesFiches.MaxPersonnages, "6", "test");
            var sixieme = await Creer(compte, Noms[5]);
            Assert.Equal(0, Motif(sixieme));
            Assert.Equal(6, Liste(sixieme).Count);
            Assert.Equal("Essaisix", Liste(sixieme)[0].Nom);
        }

        [Fact]
        public async Task La_limite_compte_par_compte_et_par_serveur()
        {
            long lina = _b.Actif("lina", "lina@example.com"), bob = _b.Actif("bob", "bob@example.com");
            for (int i = 0; i < Limite; i++) await Creer(lina, Noms[i]);
            Assert.Equal(0, Motif(await Creer(bob, "Bobun")));
            // Les personnages d'un autre serveur ne comptent pas.
            _monde.Tous.ForEach(p => { if (p.AccountId == lina) p.ServerId = Serveur + 1; });
            Assert.Equal(0, Motif(await Creer(lina, Noms[Limite])));
        }

        [Fact]
        public async Task La_liste_des_serveurs_annonce_au_jeu_les_places_du_reglage()
        {
            long compte = _b.Actif("lina", "lina@example.com");
            for (int i = 0; i < Limite; i++) await Creer(compte, Noms[i]);

            byte[] trame = ConnectionProtocol.BuildAuthenticationAccepted("fr", compte, "Essai", "0001", "2027-01-01T00:00:00+01:00",
                new List<DatabaseManager.DbServer> { new() { Id = Serveur, Type = 1 } }, _monde.Personnages(compte, Serveur));

            static byte[] Seul(byte[] b, int n) => ProtoMessage.Parse(b).Fields.Single(f => f.FieldNumber == n).BytesValue;
            byte[] liste = Seul(Seul(Seul(Seul(trame, 2), 3), 1), 4);
            var champs = ProtoMessage.Parse(liste).Fields;
            var places = champs.Where(f => f.FieldNumber == 2)
                .Select(f => ProtoMessage.Parse(f.BytesValue).Fields.Single(g => g.FieldNumber == 2).VarIntValue).ToList();
            Assert.Equal(7, places.Count);
            Assert.All(places, p => Assert.Equal(Limite, p));
            // Et les 6 résumés de personnages sur le serveur.
            byte[] serveur = champs.Single(f => f.FieldNumber == 1).BytesValue;
            Assert.Equal(Limite, ProtoMessage.Parse(serveur).Fields.Count(f => f.FieldNumber == 3));
        }

        [Fact]
        public async Task La_fiche_du_compte_montre_les_personnages_crees_et_la_limite()
        {
            long compte = _b.Actif("lina", "lina@example.com");
            for (int i = 0; i < Limite; i++) await Creer(compte, Noms[i]);
            await Creer(compte, Noms[Limite]);

            async Task<JsonElement> Lire(string route, string requete = "")
            {
                var r = await _api.RepondreAsync(new DemandeAdmin("GET", "/admin/v1/" + route, requete, Cle, "admin", ""));
                Assert.Equal(200, r.Code);
                return JsonDocument.Parse(r.Json).RootElement.Clone();
            }

            var fiche = await Lire($"comptes/{compte}");
            Assert.Equal(Limite, fiche.GetProperty("limitePersonnages").GetInt32());
            Assert.Equal(Noms.Take(Limite), fiche.GetProperty("personnages").EnumerateArray().Select(p => p.GetProperty("nom").GetString()));

            var liste = await Lire("comptes", "q=lina");
            var ligne = Assert.Single(liste.GetProperty("comptes").EnumerateArray());
            Assert.Equal(Limite, ligne.GetProperty("personnages").GetArrayLength());
            Assert.Equal(Limite, liste.GetProperty("limitePersonnages").GetInt32());
            // Retrouvé par le nom de son 6e personnage.
            var parPerso = await Lire("comptes", "q=essaisix");
            Assert.Equal(compte, Assert.Single(parPerso.GetProperty("comptes").EnumerateArray()).GetProperty("id").GetInt64());
        }

        [Fact]
        public void Le_nom_propose_par_le_de_a_la_forme_que_le_jeu_accepte()
        {
            var forme = new Regex(@"^([A-Z][a-z]+(\-[a-zA-Z][a-z]*){0,2})$");
            for (int i = 0; i < 200; i++) Assert.Matches(forme, CharacterCreationHandler.RandomName());
        }
    }
}
