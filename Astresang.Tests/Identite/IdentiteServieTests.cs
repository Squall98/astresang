using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Astresang.Server.Handlers;
using Astresang.Server.Identite;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Identite
{
    /// <summary>
    /// L'identité servie au mod (étape D1a-21) : noms réglables sans recompiler, textes validés de
    /// datos/identite/textes.json, monnaie et marchands coupés par défaut (MA.13).
    /// </summary>
    [Collection("Réglages du serveur")]
    public class IdentiteServieTests
    {
        private static string Depot()
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "Astresang.sln"))) d = Path.GetDirectoryName(d);
            return d ?? throw new InvalidOperationException("Astresang.sln introuvable");
        }

        private static IdentiteServie.Textes TextesDuDepot()
            => IdentiteServie.Textes.Depuis(File.ReadAllText(Path.Combine(Depot(), "datos", "identite", "textes.json")));

        private static readonly (int, string)[] Marchands = { (835835, "Aurel, chapelier") };

        private static JsonObject Avec(Action<ServiceReglages>? regler = null)
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            regler?.Invoke(s);
            ReglagesServeur.Remplacer(s);
            try { return IdentiteServie.Construire(TextesDuDepot(), new[] { (290, "Osatopia") }, Marchands); }
            finally { ReglagesServeur.Remplacer(null); }
        }

        [Fact]
        public void Par_defaut_le_jeu_s_appelle_Astresang_et_le_serveur_Astropia()
        {
            var j = Avec();
            Assert.Equal("Astresang", (string?)j["fenetre"]!["titre"]);
            var serveurs = j["serveurs"]!.AsArray();
            var officiel = serveurs.Single(s => (string?)s!["role"] == "officiel")!;
            Assert.Equal(290, (int)officiel["id"]!);
            Assert.Equal("Astropia", (string?)officiel["nom"]);
            Assert.Equal("talkasha", (string?)officiel["illustration"]);
            Assert.StartsWith("L'Éclipse rouge", (string?)officiel["description"]);
            var beta = serveurs.Single(s => (string?)s!["role"] == "beta")!;
            Assert.Equal(291, (int)beta["id"]!);
            Assert.Equal("Astropia · Bêta", (string?)beta["nom"]);
            // 290 est l'officiel : il n'apparaît pas une deuxième fois sous le nom de la base.
            Assert.Equal(2, serveurs.Count);
        }

        [Fact]
        public void Un_nom_change_dans_les_reglages_est_servi_tel_quel()
        {
            var j = Avec(s =>
            {
                s.Changer("identite.officiel.nom", "Halo", "test");
                s.Changer("identite.fenetre.titre", "Essai", "test");
                s.Changer("identite.officiel.illustration", "ombre", "test");
            });
            Assert.Equal("Essai", (string?)j["fenetre"]!["titre"]);
            var officiel = j["serveurs"]!.AsArray().Single(s => (string?)s!["role"] == "officiel")!;
            Assert.Equal("Halo", (string?)officiel["nom"]);
            Assert.Equal("ombre", (string?)officiel["illustration"]);
        }

        [Fact]
        public void Une_illustration_inconnue_du_client_est_refusee()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.False(s.Changer("identite.officiel.illustration", "inventee", "test").Ok);
        }

        [Fact]
        public void La_monnaie_et_les_marchands_sont_coupes_par_defaut_puis_servis_une_fois_allumes()
        {
            var coupe = Avec();
            Assert.False((bool)coupe["monnaie"]!["active"]!);
            Assert.Equal("Aurel, chapelier", (string?)coupe["marchands"]![0]!["nom"]);

            // D1b-41 : l'interrupteur attend le redémarrage (les marchands se posent au démarrage).
            ServiceReglages? vu = null;
            var enAttente = Avec(s => { s.Changer("identite.monnaie_maison.active", "oui", "test"); vu = s; });
            Assert.False((bool)enAttente["monnaie"]!["active"]!);
            Assert.Contains(vu!.EnAttenteDeRedemarrage(), r => r.Cle == "identite.monnaie_maison.active");

            // Après le redémarrage : la valeur enregistrée devient l'active.
            var catalogue = ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly)
                .Select(r => r.Cle == "identite.monnaie_maison.active" ? Reglage.OuiNon(r.Cle, r.Module, r.Libelle, true) : r).ToList();
            var apres = new ServiceReglages(catalogue, null, Profil.Developpement);
            ReglagesServeur.Remplacer(apres);
            JsonObject allume;
            try { allume = IdentiteServie.Construire(TextesDuDepot(), new[] { (290, "Osatopia") }, Marchands); }
            finally { ReglagesServeur.Remplacer(null); }
            Assert.True((bool)allume["monnaie"]!["active"]!);
            Assert.Equal("Ogrine", (string?)allume["monnaie"]!["nom"]);
            Assert.Equal(20440, (int)allume["monnaie"]!["objet"]!);
            Assert.Equal("Aurel, chapelier", (string?)allume["marchands"]![0]!["nom"]);
        }

        [Fact]
        public void Seules_les_astuces_du_moment_choisi_sont_servies()
        {
            var textes = TextesDuDepot();
            int ouverture = textes.Astuces().Count(a => a.Des == "ouverture");
            Assert.True(ouverture > 0);
            Assert.Equal(ouverture, Avec()["astuces"]!.AsArray().Count);

            int alteres = textes.Astuces().Count(a => a.Des == "phase-2-alteres");
            Assert.Equal(ouverture + alteres,
                Avec(s => s.Changer("identite.astuces.moments", "ouverture, phase-2-alteres", "test"))["astuces"]!.AsArray().Count);
        }

        [Fact]
        public void Un_autre_serveur_de_la_base_garde_son_nom_avec_une_description()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(s);
            try
            {
                var j = IdentiteServie.Construire(TextesDuDepot(), new[] { (290, "Osatopia"), (350, "Rafal") }, Marchands);
                var autre = j["serveurs"]!.AsArray().Single(x => (int)x!["id"]! == 350)!;
                Assert.Equal("Rafal", (string?)autre["nom"]);
                Assert.False(string.IsNullOrEmpty((string?)autre["description"]));
                Assert.False(string.IsNullOrEmpty((string?)j["etats"]!["2"]));
            }
            finally { ReglagesServeur.Remplacer(null); }
        }

        [Fact]
        public void Les_noms_des_marchands_du_fichier_sont_les_prenoms_valides()
        {
            string json = File.ReadAllText(Path.Combine(Depot(), "datos", "vendedores_astresang.json"));
            var vendeurs = JsonNode.Parse(json)!["vendedores"]!.AsObject();
            var textes = TextesDuDepot();
            foreach (var (pnj, v) in vendeurs)
                Assert.Equal(textes.Fr($"marchand.{pnj}.nom"), (string?)v!["nombre"]);
        }

        [Fact]
        public void Les_reponses_des_commandes_en_francais_sont_celles_validees()
        {
            // Les textes qui citent un nom de commande français pas encore accepté par le serveur
            // gardent l'ancien texte (alias à ajouter dans CommandHandler.cs) : on vérifie les autres.
            var textes = TextesDuDepot();
            Assert.Equal(textes.Fr("commande.usage.kamas"), CommandTexts.Get("fr", "usage.kamas"));
            Assert.Equal(textes.Fr("commande.forgegod.on"), CommandTexts.Get("fr", "forgegod.on"));
            Assert.Equal(textes.Fr("commande.usage.shop"), CommandTexts.Get("fr", "usage.shop"));
        }

        [Fact]
        public void Aucun_texte_servi_ne_parle_de_Astresang()
        {
            var j = Avec(s => s.Changer("identite.monnaie_maison.active", "oui", "test")).ToJsonString();
            Assert.DoesNotContain("Astresang", j, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Osatopia", j, StringComparison.OrdinalIgnoreCase);
        }
    }
}
