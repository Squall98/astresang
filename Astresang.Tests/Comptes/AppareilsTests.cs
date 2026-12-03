using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher.Appareil;
using Astresang.Launcher.Reseau;
using Astresang.Server.Comptes.Appareils;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Tests.Launcher;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Comptes
{
    /// <summary>
    /// L'empreinte tolérante du PC côté serveur (étape DL-09) [S8.10, V.11, RF.11] : le PC reconnu avec 3 éléments sur 4
    /// (réglable), les colonnes ajoutées à <c>AppareilsConfiance</c>, les notes et les alertes sans blocage, la machine
    /// virtuelle notée et refusée seulement si le réglage le dit. Les chaînes <c>appareil</c> sont celles du vrai launcher.
    /// </summary>
    [Collection("Secrets")]
    public sealed class AppareilsTests
    {
        private const string Mdp = "mot de passe sur";

        private sealed class Essai : IDisposable
        {
            public readonly Banc B = new();
            public ReglesAppareils Regles = new();
            public readonly List<(long Compte, string Texte)> Notes = new();
            public readonly List<string> Alertes = new();
            public readonly List<string> Journal = new();

            public Essai()
            {
                B.Service.Materiel = new ServiceAppareils(new MagasinAppareils(B.Magasin.Conexion), B.Service.HmacAppareils, () => Regles,
                    () => B.Maintenant, (c, _, _, t) => Notes.Add((c, t)), (t, _) => Alertes.Add(t), (q, _, _) => Journal.Add(q));
            }

            public void Dispose() => B.Dispose();
        }

        /// <summary>La chaîne <c>appareil</c> que le vrai launcher envoie pour ce matériel.</summary>
        private static string Appareil(MaterielLu m) => new EmpreinteAppareil(new SourceFixe(m), ReglagesAppareil.Charger(Path.GetTempPath())).Calculer()!.Appareil;

        private static readonly MaterielLu Pc = EmpreinteAppareilTests.Portable();
        private static readonly MaterielLu PcDisqueChange = Pc with { DisqueSerie = "NOUVEAU-DISQUE" };
        private static readonly MaterielLu PcDeuxPieces = Pc with { DisqueSerie = "NOUVEAU-DISQUE", Installation = "WINDOWS-REINSTALLE" };
        private static readonly MaterielLu AutrePc = EmpreinteAppareilTests.Portable("-autre");

        private static string Etat(Essai e, string appareil, string login = "lina")
            => Banc.Json(e.B.Service.ConnecterLauncher(login, Mdp, e.B.Pc(appareil))).GetProperty("etat").GetString()!;

        [Fact]
        public void Une_piece_changee_le_PC_reste_reconnu_meme_jeton_et_une_note()
        {
            using var e = new Essai();
            long id = e.B.Actif();
            string jeton = LauncherTests.EntrerLauncher(e.B, id, appareil: Appareil(Pc));

            // Le disque est remplacé : 3 sur 4, pas de code « nouveau PC », le jeton de 30 jours vaut toujours.
            Assert.NotNull(e.B.Service.SessionLauncher(jeton, Appareil(PcDisqueChange)));
            Assert.Equal("ok", Etat(e, Appareil(PcDisqueChange)));
            Assert.Contains(e.Notes, n => n.Compte == id && n.Texte.Contains("disque"));
            Assert.Equal(e.B.Service.EmpreintePc(Appareil(Pc)), e.B.Service.EmpreintePc(Appareil(PcDisqueChange)));

            // Le matériel posé est le nouveau : la ligne est à jour, 4 sur 4 la fois suivante.
            var lignes = e.B.Service.Materiel.Magasin.DuCompte(id);
            Assert.Single(lignes);
            Assert.All(lignes[0].Elements, x => Assert.NotEmpty(x));
        }

        [Fact]
        public void Deux_pieces_changees_c_est_un_nouveau_PC_avec_son_code()
        {
            using var e = new Essai();
            long id = e.B.Actif();
            LauncherTests.EntrerLauncher(e.B, id, appareil: Appareil(Pc));
            var r = Banc.Json(e.B.Service.ConnecterLauncher("lina", Mdp, e.B.Pc(Appareil(PcDeuxPieces))));
            Assert.Equal("code-email", r.GetProperty("etat").GetString());
            Assert.Equal("nouveau-pc", r.GetProperty("raison").GetString());
            Assert.NotEqual(e.B.Service.EmpreintePc(Appareil(Pc)), e.B.Service.EmpreintePc(Appareil(PcDeuxPieces)));
        }

        [Fact]
        public void Le_seuil_change_est_pris_en_compte_tout_de_suite()
        {
            using var e = new Essai();
            long id = e.B.Actif();
            LauncherTests.EntrerLauncher(e.B, id, appareil: Appareil(Pc));

            e.Regles = e.Regles with { SeuilElements = 2 };
            Assert.Equal("ok", Etat(e, Appareil(PcDeuxPieces)));                 // 2 sur 4 suffisent

            e.Regles = e.Regles with { SeuilElements = 4 };
            Assert.Equal("code-email", Etat(e, Appareil(PcDisqueChange)));      // 3 sur 4 ne suffisent plus

            e.Regles = e.Regles with { SeuilElements = 3 };
            Assert.Equal("ok", Etat(e, Appareil(PcDeuxPieces with { CarteMereSerie = "CARTE-NEUVE", SystemeUuid = "", SystemeSerie = "" })));
        }

        [Fact]
        public void Le_seuil_est_un_reglage_du_panel_a_3_au_depart()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.Equal(3, s.Entier(ReglagesAppareils.SeuilElements));
            Assert.False(s.Booleen(ReglagesAppareils.VmRefusee));
            Assert.True(s.Changer(ReglagesAppareils.SeuilElements, "4", "test").Ok);
            Assert.False(s.Changer(ReglagesAppareils.SeuilElements, "5", "test").Ok);
            Assert.False(s.Changer(ReglagesAppareils.SeuilElements, "0", "test").Ok);
        }

        [Fact]
        public void Deux_comptes_sur_le_meme_PC_ont_la_meme_empreinte_et_sont_lies()
        {
            using var e = new Essai();
            long a = e.B.Actif();
            long b = e.B.Actif("mael", "mael@example.com");
            LauncherTests.EntrerLauncher(e.B, a, appareil: Appareil(Pc));
            // Le second compte arrive avec une pièce de différence : c'est le même PC.
            LauncherTests.EntrerLauncher(e.B, b, "mael", Appareil(PcDisqueChange));
            Assert.True(e.B.Magasin.ComptesLies(a, b));
            var lignes = e.B.Service.Materiel.Magasin.ParCode(EmpreinteMaterielle.Lire(Appareil(Pc))!.Code);
            Assert.Contains(lignes, l => l.Compte == a);
        }

        [Fact]
        public void Un_PC_d_avant_DL09_marche_comme_avant()
        {
            using var e = new Essai();
            long id = e.B.Actif();
            string jeton = LauncherTests.EntrerLauncher(e.B, id, appareil: "valeur-tiree-au-hasard-0123456789");
            Assert.NotNull(e.B.Service.SessionLauncher(jeton, "valeur-tiree-au-hasard-0123456789"));
            Assert.Null(e.B.Service.SessionLauncher(jeton, Appareil(Pc)));
            Assert.Empty(e.Notes);
        }

        [Fact]
        public void Le_code_d_appareil_et_le_materiel_sont_dans_les_colonnes_ajoutees()
        {
            using var e = new Essai();
            long id = e.B.Actif();
            LauncherTests.EntrerLauncher(e.B, id, appareil: Appareil(Pc));
            using var c = new SqliteConnection(e.B.Magasin.Conexion);
            c.Open();
            var colonnes = new List<string>();
            using (var q = c.CreateCommand())
            {
                q.CommandText = "PRAGMA table_info(AppareilsConfiance);";
                using var r = q.ExecuteReader();
                while (r.Read()) colonnes.Add(r.GetString(1));
            }
            foreach (string col in new[] { "CarteMere", "Processeur", "Disque", "Installation", "CodeAppareil", "Systeme", "MachineVirtuelle", "IndiceVm", "MaterielVuLe" })
                Assert.Contains(col, colonnes);
            // Les colonnes de DP-07 sont toujours là.
            foreach (string col in new[] { "Compte", "Empreinte", "Nom", "PremierVu", "DernierVu", "DerniereIp" }) Assert.Contains(col, colonnes);
            Assert.True(MagasinAppareils.Migrer(c)); // rejouable

            var ligne = e.B.Service.Materiel.Magasin.DuCompte(id).Single();
            Assert.Equal(EmpreinteMaterielle.Lire(Appareil(Pc))!.Code, ligne.Code);
            Assert.Equal("win", ligne.Systeme);
            // Rien de ce que le launcher a envoyé n'est gardé tel quel.
            Assert.DoesNotContain(ligne.Elements, x => Appareil(Pc).Contains(x));
        }

        [Fact]
        public void Nouveau_PC_une_note_sur_la_fiche_jamais_bloquant()
        {
            using var e = new Essai();
            long id = e.B.Actif();
            LauncherTests.EntrerLauncher(e.B, id, appareil: Appareil(Pc));
            Assert.Empty(e.Notes);   // le premier PC n'est pas une nouvelle
            LauncherTests.EntrerLauncher(e.B, id, appareil: Appareil(AutrePc));
            Assert.Contains(e.Notes, n => n.Compte == id && n.Texte.Contains("autre PC"));
        }

        [Fact]
        public void Alerte_compte_qui_change_de_PC_toutes_les_quelques_minutes()
        {
            using var e = new Essai();
            long id = e.B.Actif();
            for (int i = 0; i < 3; i++)
            {
                LauncherTests.EntrerLauncher(e.B, id, appareil: Appareil(EmpreinteAppareilTests.Portable("-" + i)));
                e.B.Maintenant = e.B.Maintenant.AddMinutes(5);
            }
            Assert.Single(e.Alertes, a => a.Contains("PC différents"));
            // Redite seulement après le délai.
            LauncherTests.EntrerLauncher(e.B, id, appareil: Appareil(EmpreinteAppareilTests.Portable("-3")));
            Assert.Single(e.Alertes, a => a.Contains("PC différents"));
        }

        [Fact]
        public void Alerte_comptes_qui_se_succedent_sur_le_meme_PC()
        {
            using var e = new Essai();
            var ids = new[] { e.B.Actif("lina"), e.B.Actif("mael", "mael@example.com"), e.B.Actif("noe", "noe@example.com") };
            LauncherTests.EntrerLauncher(e.B, ids[0], "lina", Appareil(Pc));
            LauncherTests.EntrerLauncher(e.B, ids[1], "mael", Appareil(Pc));
            Assert.DoesNotContain(e.Alertes, a => a.Contains("se succèdent"));
            LauncherTests.EntrerLauncher(e.B, ids[2], "noe", Appareil(Pc));
            Assert.Single(e.Alertes, a => a.Contains("se succèdent"));

            // Alertes coupées : plus rien.
            e.Regles = e.Regles with { Alertes = false };
            e.B.Maintenant = e.B.Maintenant.AddHours(2);
            LauncherTests.EntrerLauncher(e.B, ids[0], "lina", Appareil(Pc));
            Assert.Single(e.Alertes, a => a.Contains("se succèdent"));
        }

        [Fact]
        public void Machine_virtuelle_notee_et_signalee_refusee_seulement_si_le_reglage_le_dit()
        {
            using var e = new Essai();
            long id = e.B.Actif();
            string vm = Appareil(Pc with { SystemeFabricant = "VMware, Inc.", SystemeModele = "VMware20,1" });

            // Au départ (développement) : la VM entre, mais c'est noté et le staff le sait.
            Assert.Null(AppareilsLanceur.Refus(e.B.Service, vm, e.B.Ip));
            Assert.Single(e.Alertes, a => a.Contains("vmware"));
            Assert.Contains("appareil.vm", e.Journal);
            LauncherTests.EntrerLauncher(e.B, id, appareil: vm);
            Assert.Contains(e.Notes, n => n.Texte.Contains("machine virtuelle"));
            Assert.True(e.B.Service.Materiel.Magasin.DuCompte(id).Single().MachineVirtuelle);

            // Réglage allumé : refus 403 « machine-virtuelle », avec la phrase du serveur.
            e.Regles = e.Regles with { VmRefusee = true };
            var refus = AppareilsLanceur.Refus(e.B.Service, vm, e.B.Ip);
            Assert.NotNull(refus);
            Assert.Equal(403, refus!.Value.Codigo);
            var corps = JsonDocument.Parse(refus.Value.Json).RootElement;
            Assert.Equal("machine-virtuelle", corps.GetProperty("code").GetString());
            Assert.Contains("machine virtuelle", corps.GetProperty("message").GetString());

            // Un vrai PC n'est jamais refusé.
            Assert.Null(AppareilsLanceur.Refus(e.B.Service, Appareil(Pc), e.B.Ip));
            Assert.Null(AppareilsLanceur.Refus(e.B.Service, "valeur-tiree-au-hasard-0123456789", e.B.Ip));
        }

        [Fact]
        public void Une_chaine_bricolee_reste_opaque()
        {
            Assert.Null(EmpreinteMaterielle.Lire("m1.CODE.win.0.a.b.c"));              // un élément manque
            Assert.Null(EmpreinteMaterielle.Lire("m1.code.win.0.a.b.c.d"));            // code en minuscules
            Assert.Null(EmpreinteMaterielle.Lire("m1.CODE.win.2.a.b.c.d"));            // drapeau inconnu
            Assert.Null(EmpreinteMaterielle.Lire("m1.CODE.win.0...."));                // rien de connu
            Assert.Null(EmpreinteMaterielle.Lire("m1.CODE.win.0.a b.b.c.d"));          // caractère interdit
            Assert.NotNull(EmpreinteMaterielle.Lire("m1.ABCD-EFGH.win.1-vmware.a..c.d"));
        }

        [Fact]
        public void Les_phrases_sont_toutes_dans_le_fichier()
        {
            string chemin = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "datos", TextesAppareils.Fichier);
            Assert.True(File.Exists(chemin), chemin);
            var fr = JsonDocument.Parse(File.ReadAllText(chemin)).RootElement.GetProperty("fr");
            foreach (string cle in TextesAppareils.Cles) Assert.True(fr.TryGetProperty(cle, out _), cle);
        }
    }
}
