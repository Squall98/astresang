using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.ComptesDeJeu;
using Astresang.Server.Admin.ModsDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Server.Network;
using Astresang.Tests.Comptes;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Le contrôle du jeu (étape DP-30) : les deux listes (mods autorisés, fichiers interdits), la réception des signaux
    /// du launcher (note, badge, alerte, rien d'automatique), la route versionnée <c>/api/lanceur/v1/controle/…</c> de bout
    /// en bout avec un vrai jeton du launcher, et les routes du panel. Collection « Secrets » : le service des comptes et
    /// le service du contrôle sont statiques, comme pour les autres tests du launcher.
    /// </summary>
    [Collection("Secrets")]
    public sealed class ControleDuJeuTests : IDisposable
    {
        private const string CleApi = "cle-de-service-pour-les-tests";
        private const string Juste = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        private readonly Banc _b = new();
        private readonly ServiceComptes? _avant = ServiceComptes.Actuel;
        private readonly MagasinSignaux _signaux;
        private readonly MagasinFiches _fiches;
        private readonly List<(string Texte, long Compte)> _alertes = new();
        private DateTime _maintenant = new(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc);

        public ControleDuJeuTests()
        {
            ServiceComptes.Actuel = _b.Service;
            _signaux = new MagasinSignaux(_b.Magasin.Conexion);
            _fiches = new MagasinFiches(_b.Magasin.Conexion);
            ServiceControle.PourLesTests(_signaux, (compte, quand, auteur, texte) => _fiches.AjouterNote(compte, quand, 0, auteur, texte),
                () => _maintenant, (texte, compte) => { lock (_alertes) _alertes.Add((texte, compte)); });
        }

        public void Dispose()
        {
            ServiceControle.PourLesTests(null);
            ServiceComptes.Actuel = _avant;
            for (long id = 1; id <= 10; id++) ClientLaunchRegistry.RemoveByAccount(id);
            _b.Dispose();
            SqliteConnection.ClearAllPools();
        }

        // ─── Les listes ─────────────────────────────────────────────────────────────────────

        [Fact]
        public void Au_depart_seuls_le_mod_du_serveur_et_le_journal_du_client_sont_autorises()
        {
            var l = ListesControle.Depuis(ReglagesMods.ModsDeDepart, ReglagesMods.InterditsDeDepart);
            Assert.Equal(new[] { "Astresang", "AstresangJournal" }, l.ModsAutorises.Select(e => e.Nom));
            Assert.True(l.ModAutorise(new FichierVu("Astresang.dll", "")));
            Assert.True(l.ModAutorise(new FichierVu(@"C:\Jeu\Mods\AstresangJournal.dll", "")));
            Assert.True(l.ModAutorise(new FichierVu("ASTRESANG.DLL", "")));
            Assert.False(l.ModAutorise(new FichierVu("AstresangFix.dll", "")));
            Assert.False(l.ModAutorise(new FichierVu("UnityExplorer.ML.IL2CPP.dll", "")));

            var v = l.Juger(new[] { new FichierVu("Astresang.dll", ""), new FichierVu("Triche.dll", ""), new FichierVu("AstresangJournal.dll", "") });
            Assert.False(v.Permis);
            Assert.Equal("Triche.dll", Assert.Single(v.Inconnus).Nom);
            Assert.True(l.Juger(Array.Empty<FichierVu>()).Permis);
        }

        [Fact]
        public void Les_fichiers_interdits_se_reconnaissent_par_motif_et_jamais_les_fichiers_du_jeu()
        {
            var l = ListesControle.Depuis(ReglagesMods.ModsDeDepart, ReglagesMods.InterditsDeDepart);
            Assert.NotNull(l.Interdit(new FichierVu("UnityExplorer.ML.IL2CPP.CoreCLR.dll", "")));
            Assert.NotNull(l.Interdit(new FichierVu(@"Mods\unityexplorer.dll", "")));
            Assert.NotNull(l.Interdit(new FichierVu("Dofus.CT", "")));
            Assert.NotNull(l.Interdit(new FichierVu("speedhack-x86_64.dll", "")));
            foreach (string jeu in new[] { "version.dll", "Dofus.exe", "GameAssembly.dll", "UnityPlayer.dll", "Astresang.dll", "MelonLoader.dll", "baselib.dll" })
                Assert.Null(l.Interdit(new FichierVu(jeu, "")));

            Assert.True(ListesControle.Correspond("a?c*.dll", "abcdef.dll"));
            Assert.False(ListesControle.Correspond("a?c*.dll", "acdef.dll"));
            Assert.False(ListesControle.Correspond("*.CT", "Dofus.CTX"));
        }

        [Fact]
        public void Une_ligne_avec_empreinte_n_accepte_que_cette_version()
        {
            var l = ListesControle.Depuis("Confort:" + Juste.ToUpperInvariant() + " # mod de confort signé", "*:" + Juste);
            Assert.Equal(Juste, l.ModsAutorises[0].Empreinte);
            Assert.Equal("mod de confort signé", l.ModsAutorises[0].Commentaire);
            Assert.True(l.ModAutorise(new FichierVu("Confort.dll", Juste)));
            Assert.False(l.ModAutorise(new FichierVu("Confort.dll", "")));
            Assert.False(l.ModAutorise(new FichierVu("Confort.dll", new string('f', 64))));

            // « *:empreinte » : ce fichier, quel que soit son nom.
            Assert.NotNull(l.Interdit(new FichierVu("renomme.dll", Juste)));
            Assert.Null(l.Interdit(new FichierVu("renomme.dll", new string('f', 64))));
        }

        [Fact]
        public void Le_reglage_remet_les_listes_en_forme_et_refuse_une_ligne_qui_ne_va_pas()
        {
            Assert.Equal("Astresang # le mod\nAutre", ListesControle.NormaliserMods("  Astresang.dll   #   le mod \r\n\nAutre\nautre"));
            Assert.Null(ListesControle.NormaliserMods("Mods/Triche"));
            Assert.Null(ListesControle.NormaliserMods("Triche*"));
            Assert.Null(ListesControle.NormaliserMods("Triche:pas-une-empreinte"));
            Assert.Null(ListesControle.NormaliserMods("# un commentaire seul"));
            Assert.Equal("", ListesControle.NormaliserMods(""));
            Assert.Equal("UnityExplorer*.dll", ListesControle.NormaliserInterdits("UnityExplorer*.dll"));
            Assert.Null(ListesControle.NormaliserInterdits("*"));
            Assert.Null(ListesControle.NormaliserInterdits("..\\..\\Windows\\x.dll"));

            // Le serveur les vérifie à l'écriture : une liste valable passe, une liste fautive est refusée.
            Assert.NotNull(ListesControle.NormaliserMods(ReglagesMods.ModsDeDepart));
            Assert.NotNull(ListesControle.NormaliserInterdits(ReglagesMods.InterditsDeDepart));
        }

        [Fact]
        public void La_revision_change_avec_les_listes()
        {
            var a = ListesControle.Depuis(ReglagesMods.ModsDeDepart, ReglagesMods.InterditsDeDepart);
            var b = ListesControle.Depuis(ReglagesMods.ModsDeDepart + "\nConfort", ReglagesMods.InterditsDeDepart);
            var c = ListesControle.Depuis(ReglagesMods.ModsDeDepart.Replace("# le mod du serveur", "# autre commentaire"), ReglagesMods.InterditsDeDepart);
            Assert.Equal(16, a.Revision.Length);
            Assert.NotEqual(a.Revision, b.Revision);
            Assert.Equal(a.Revision, c.Revision);   // un commentaire ne change pas ce que le launcher juge
        }

        [Fact]
        public void Le_fichier_des_textes_a_toutes_les_cles()
        {
            string chemin = Path.Combine(Racine(), "datos", TextesControle.Fichier);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            var fr = doc.RootElement.GetProperty("fr");
            foreach (string cle in TextesControle.Cles)
                Assert.True(fr.TryGetProperty(cle, out var v) && v.GetString()!.Length > 0, "clé absente : " + cle);
            Assert.True(doc.RootElement.GetProperty("es").TryGetProperty(TextesControle.JoueurModInconnu, out _));
            Assert.True(doc.RootElement.GetProperty("en").TryGetProperty(TextesControle.JoueurModInconnu, out _));
        }

        private static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            return d?.FullName ?? throw new DirectoryNotFoundException("Astresang.sln");
        }

        // ─── Les signaux ────────────────────────────────────────────────────────────────────

        [Fact]
        public void Un_mod_inconnu_refuse_le_jeu_et_pose_une_note_sans_badge_ni_sanction()
        {
            long id = _b.Actif();
            var (verdict, message) = ServiceControle.VerifierMods(id, new[] { new FichierVu("Astresang.dll", ""), new FichierVu("Triche.dll", "abc") }, "10.0.0.1");
            Assert.False(verdict.Permis);
            Assert.Contains("Triche.dll", message);
            Assert.Contains("Mods", message);

            var note = Assert.Single(_fiches.Notes(id));
            Assert.Contains("Triche.dll", note.Texte);
            Assert.Equal(0, note.Auteur);
            var s = Assert.Single(_signaux.Liste(id));
            Assert.Equal(TypeSignal.ModInconnu, s.Type);
            Assert.Equal("abc", s.Empreinte);
            Assert.False(_signaux.ABadge(id));
            Assert.Single(_alertes);

            // Rien d'automatique : le compte n'est ni gelé, ni verrouillé, ni déconnecté.
            Assert.True(_b.Service.ControlerEntree(id, "10.0.0.1").Permis);
            Assert.False(_b.Service.ControlerEntree(id, "10.0.0.1").Gele);
            Assert.Empty(_b.Deconnectes);

            // Un dossier propre : permis, rien de noté.
            var (ok, vide) = ServiceControle.VerifierMods(id, new[] { new FichierVu("AstresangJournal.dll", "") }, "10.0.0.1");
            Assert.True(ok.Permis);
            Assert.Equal("", vide);
            Assert.Single(_signaux.Liste(id));
        }

        [Fact]
        public void Un_outil_detecte_pose_le_badge_une_note_et_une_alerte_et_le_doublon_est_ignore()
        {
            long id = _b.Actif();
            var r = ServiceControle.Recevoir(id, TypeSignal.OutilDetecte, new[] { new FichierVu(@"D:\Outils\injecteur.dll", "") }, "10.0.0.2");
            Assert.True(r.Ok);
            Assert.Equal(1, r.Notes);
            Assert.True(r.NotePosee);
            Assert.True(r.Badge);
            Assert.Equal("injecteur.dll", _signaux.Liste(id)[0].Fichier);   // jamais le dossier du PC du joueur
            Assert.Contains("injecteur.dll", Assert.Single(_fiches.Notes(id)).Texte);
            Assert.Contains("Outil détecté", Assert.Single(_alertes).Texte);

            // Le même dans les 10 minutes : rien de plus ; après, noté à nouveau.
            Assert.Equal(0, ServiceControle.Recevoir(id, TypeSignal.OutilDetecte, new[] { new FichierVu("injecteur.dll", "") }, "10.0.0.2").Notes);
            _maintenant = _maintenant.AddMinutes(11);
            Assert.Equal(1, ServiceControle.Recevoir(id, TypeSignal.OutilDetecte, new[] { new FichierVu("injecteur.dll", "") }, "10.0.0.2").Notes);
            Assert.Equal(2, _fiches.Notes(id).Count);

            // Sorte inconnue : refusée.
            Assert.Equal("type", ServiceControle.Recevoir(id, "autre", new[] { new FichierVu("x.dll", "") }, "").Motif);
        }

        [Fact]
        public void Un_compte_ne_remplit_pas_la_base()
        {
            long id = _b.Actif();
            int total = 0;
            for (int i = 0; i < 10; i++)
                total += ServiceControle.Recevoir(id, TypeSignal.FichierModifie,
                    Enumerable.Range(0, 30).Select(k => new FichierVu($"f{i}-{k}.bundle", "")), "10.0.0.3").Notes;
            Assert.Equal(50, total);   // controle.signaux_par_jour
            Assert.Equal(50, _signaux.Liste(id, combien: 500).Count);
        }

        // ─── La route du launcher, de bout en bout ──────────────────────────────────────────

        private (int Code, JsonElement Corps) Lanceur(string route, object corps)
        {
            var r = ControlApi.Responder(LauncherApi.Prefixe + route, "POST", JsonSerializer.Serialize(corps), null, _b.Ip);
            Assert.NotNull(r);
            return (r!.Value.Codigo, JsonDocument.Parse(r.Value.Json).RootElement.Clone());
        }

        [Fact]
        public void Le_launcher_lit_les_listes_par_la_route_versionnee_avec_son_jeton()
        {
            long id = _b.Actif();
            string jeton = LauncherTests.EntrerLauncher(_b, id, appareil: "pc-controle");

            var etat = ControlApi.Responder(LauncherApi.Prefixe + "etat", "GET", "", null, _b.Ip)!.Value;
            Assert.Equal("v1", JsonDocument.Parse(etat.Json).RootElement.GetProperty("controle")[0].GetString());

            Assert.Equal(401, Lanceur("v1/controle/listes", new { jeton }).Code);
            Assert.Equal(401, Lanceur("v1/controle/listes", new { jeton, appareil = "autre-pc" }).Code);
            Assert.Equal(404, Lanceur("v9/controle/listes", new { jeton, appareil = "pc-controle" }).Code);

            var (code, l) = Lanceur("v1/controle/listes", new { jeton, appareil = "pc-controle" });
            Assert.Equal(200, code);
            Assert.Equal("v1", l.GetProperty("version").GetString());
            Assert.Equal(16, l.GetProperty("revision").GetString()!.Length);
            var mods = l.GetProperty("modsAutorises").EnumerateArray().Select(e => e.GetProperty("nom").GetString()).ToList();
            Assert.Contains("Astresang", mods);
            Assert.Contains("AstresangJournal", mods);
            Assert.Contains(l.GetProperty("fichiersInterdits").EnumerateArray(), e => e.GetProperty("motif").GetString() == "UnityExplorer*.dll");
        }

        [Fact]
        public void Le_launcher_envoie_ses_mods_puis_un_outil_et_le_staff_voit_note_et_badge()
        {
            long id = _b.Actif();
            string jeton = LauncherTests.EntrerLauncher(_b, id, appareil: "pc-controle");

            var (code, ok) = Lanceur("v1/controle/mods", new { jeton, appareil = "pc-controle", mods = new[] { new { nom = "Astresang.dll", empreinte = "" }, new { nom = "AstresangJournal.dll", empreinte = "" } } });
            Assert.Equal(200, code);
            Assert.True(ok.GetProperty("permis").GetBoolean());
            Assert.Empty(_fiches.Notes(id));

            var (_, refus) = Lanceur("v1/controle/mods", new { jeton, appareil = "pc-controle", idioma = "en", mods = new object[] { "Astresang.dll", new { nom = "Triche.dll", empreinte = "" } } });
            Assert.False(refus.GetProperty("permis").GetBoolean());
            Assert.Equal("Triche.dll", refus.GetProperty("inconnus")[0].GetString());
            Assert.StartsWith("The game cannot start", refus.GetProperty("message").GetString());
            Assert.Single(_fiches.Notes(id));

            // Discret : la réponse ne dit rien au joueur ; « mod_inconnu » ne passe pas par « signal ».
            var (c2, discret) = Lanceur("v1/controle/signal", new { jeton, appareil = "pc-controle", type = TypeSignal.OutilDetecte, fichiers = new[] { new { nom = "greffe.dll", empreinte = "" } } });
            Assert.Equal(200, c2);
            Assert.Equal("{\"bien\":true}", discret.GetRawText());
            Assert.Equal(400, Lanceur("v1/controle/signal", new { jeton, appareil = "pc-controle", type = TypeSignal.ModInconnu }).Code);

            Assert.True(_signaux.ABadge(id));
            Assert.Equal(2, _fiches.Notes(id).Count);
            Assert.Equal(new[] { TypeSignal.OutilDetecte, TypeSignal.ModInconnu }, _signaux.Liste(id).Select(s => s.Type));
        }

        // ─── Les routes du panel ────────────────────────────────────────────────────────────

        private static Task<ReponseAdmin> Api(string methode, string route, string staff, string corps = "", string requete = "")
            => new ApiAdmin(() => CleApi, new ComptesFaux(), new ActionsFausses())
                .RepondreAsync(new DemandeAdmin(methode, "/admin/v1/mods" + route, requete, CleApi, staff, corps));

        [Fact]
        public async Task Le_staff_lit_les_listes_les_signaux_et_classe_un_signal_ce_qui_retire_le_badge()
        {
            long id = _b.Actif();
            ServiceControle.Recevoir(id, TypeSignal.FichierInterdit, new[] { new FichierVu("UnityExplorer.dll", "") }, "10.0.0.4");
            ServiceControle.Recevoir(id, TypeSignal.ModInconnu, new[] { new FichierVu("Triche.dll", "") }, "10.0.0.4");

            Assert.Equal(403, (await Api("GET", "", "jeton-joueur")).Code);
            var lu = await Api("GET", "", "jeton-modo");
            Assert.Equal(200, lu.Code);
            var l = JsonDocument.Parse(lu.Json).RootElement;
            Assert.Equal(2, l.GetProperty("modsAutorises").GetArrayLength());
            Assert.Equal("controle.mods_autorises", l.GetProperty("cleMods").GetString());
            Assert.Equal(2, l.GetProperty("aClasser").GetInt32());
            Assert.Equal(id, l.GetProperty("badges")[0].GetProperty("compte").GetInt64());

            var sig = JsonDocument.Parse((await Api("GET", "/signaux", "jeton-modo", requete: $"compte={id}")).Json).RootElement;
            Assert.True(sig.GetProperty("badge").GetBoolean());
            Assert.Equal(2, sig.GetProperty("signaux").GetArrayLength());
            long interdit = sig.GetProperty("signaux").EnumerateArray().First(s => s.GetProperty("type").GetString() == TypeSignal.FichierInterdit).GetProperty("id").GetInt64();

            Assert.Equal(403, (await Api("POST", $"/signaux/{interdit}/classer", "jeton-joueur")).Code);
            var classe = await Api("POST", $"/signaux/{interdit}/classer", "jeton-modo");
            Assert.Equal(200, classe.Code);
            Assert.False(JsonDocument.Parse(classe.Json).RootElement.GetProperty("badge").GetBoolean());
            Assert.Equal(409, (await Api("POST", $"/signaux/{interdit}/classer", "jeton-modo")).Code);
            Assert.Equal(404, (await Api("POST", "/signaux/999999/classer", "jeton-modo")).Code);
            Assert.False(_signaux.ABadge(id));
            Assert.Equal(1, _signaux.CompterEtat(EtatSignal.Nouveau));
        }

        [Theory]
        [InlineData("Astresang.dll", "autorise")]
        [InlineData("Triche.dll", "inconnu")]
        [InlineData("UnityExplorer.ML.IL2CPP.dll", "interdit")]
        [InlineData("table.CT", "interdit")]
        [InlineData("Dofus.exe", "libre")]
        public async Task Essayer_un_fichier_dit_ce_que_le_controle_en_penserait(string fichier, string attendu)
        {
            var r = await Api("POST", "/essayer", "jeton-modo", JsonSerializer.Serialize(new { fichier }));
            Assert.Equal(200, r.Code);
            Assert.Equal(attendu, JsonDocument.Parse(r.Json).RootElement.GetProperty("verdict").GetString());
        }
    }
}
