using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Launcher.Ecrans;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Astresang.Launcher.UI.Accueil;
using Astresang.Launcher.UI.Compte;
using Astresang.Launcher.UI.Options;
using Xunit;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Étape D1b-224 (relevé D1b-220) côté launcher : L1 les liens (réglage, puis serveur, puis site local) et
    /// « mot de passe oublié », L2 la version du client installé, L3 le nom du monde, L5 le dernier personnage oublié.
    /// Même collection que les tests qui supposent « aucun site » : <see cref="LiensAppris"/> est partagé.
    /// </summary>
    [Collection("Liens du launcher")]
    public sealed class LiensEtVersionD1b224Tests : IDisposable
    {
        private readonly Func<bool> _localAvant = ReglagesLanceur.ServeurDeCePc;

        public LiensEtVersionD1b224Tests() => LiensAppris.Vider();

        public void Dispose()
        {
            LiensAppris.Vider();
            ReglagesLanceur.ServeurDeCePc = _localAvant;
        }

        private static ReglagesLanceur Reglages(string json)
        {
            var racine = FichierJson.Embarque(ReglagesLanceur.Fichier);
            FichierJson.Fusionner(racine, JsonNode.Parse(json)!.AsObject());
            return new ReglagesLanceur(racine);
        }

        private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();

        private const string VitrineAvecLiens = "{\"enLigne\":true,\"version\":\"3.6.10.11\",\"monde\":\"Astresang\",\"ouverture\":\"ouvert\"," +
            "\"maintenance\":false,\"message\":\"\",\"joueurs\":1,\"plafond\":0,\"redemarrage\":null," +
            "\"liens\":{\"site\":\"https://site.serveur\",\"voter\":\"\",\"discord\":\"https://discord.serveur/x\",\"motDePasseOublie\":\"https://site.serveur/compte/mot-de-passe-oublie\"}}";

        [Fact]
        public void Un_lien_vient_du_reglage_puis_du_serveur_puis_du_site_local()
        {
            ReglagesLanceur.ServeurDeCePc = () => true;
            var vide = Reglages("{}");
            // Rien de réglé, rien appris : le site local, en local seulement.
            Assert.Equal("https://127.0.0.1:8891", vide.Lien("site"));
            Assert.Equal("", vide.Lien("discord"));
            ReglagesLanceur.ServeurDeCePc = () => false;
            Assert.Equal("", vide.Lien("site"));

            // Le serveur a parlé : ses liens comblent ce que les réglages laissent vide.
            Assert.True(LiensAppris.Retenir(Json(VitrineAvecLiens)));
            Assert.Equal("https://site.serveur", vide.Lien("site"));
            Assert.Equal("https://discord.serveur/x", vide.Lien("discord"));
            Assert.Equal("", vide.Lien("voter"));
            Assert.False(LiensAppris.Retenir(Json(VitrineAvecLiens))); // rien de neuf

            // Le réglage passe devant.
            Assert.Equal("https://mon.site", Reglages("{\"liens\":{\"site\":\"https://mon.site\"}}").Lien("site"));

            // Un lien du serveur qui n'est pas http(s) n'est pas gardé.
            LiensAppris.Retenir(Json("{\"liens\":{\"site\":\"javascript:alert(1)\"}}"));
            Assert.Equal("", vide.Lien("site"));
        }

        [Fact]
        public void Mot_de_passe_oublie_va_au_bon_lien()
        {
            ReglagesLanceur.ServeurDeCePc = () => true;
            Assert.Equal("https://127.0.0.1:8891/compte/mot-de-passe-oublie", Reglages("{}").LienMotDePasseOublie);
            LiensAppris.Retenir(Json(VitrineAvecLiens));
            Assert.Equal("https://site.serveur/compte/mot-de-passe-oublie", Reglages("{}").LienMotDePasseOublie);
            // Un site réglé dans le launcher : son lien d'aide se déduit de lui, pas du serveur.
            Assert.Equal("https://mon.site/compte/mot-de-passe-oublie", Reglages("{\"liens\":{\"site\":\"https://mon.site\"}}").LienMotDePasseOublie);
            Assert.Equal("https://aide.site/oubli", Reglages("{\"liens\":{\"mot_de_passe_oublie\":\"https://aide.site/oubli\"}}").LienMotDePasseOublie);
        }

        [Fact]
        public async Task La_vitrine_apprend_le_site_et_les_actualites_partent()
        {
            ReglagesLanceur.ServeurDeCePc = () => false;
            var r = Reglages("{\"liens\":{\"site\":\"\"}}");
            var serveur = new FauxTransport().Repondre("vitrine", 200, VitrineAvecLiens);
            using var s = new SourceAccueil(serveur, new SiteMuet(), r, a => a());
            Assert.Equal("", s.AdresseActualites);
            Assert.Equal(EtatActualites.SansAdresse, s.Actualites);
            int avant = s.VersionDesLiens;

            await s.LireVitrine();
            Assert.True(s.VersionDesLiens > avant);
            Assert.Equal("https://site.serveur/api/launcher/actualites", s.AdresseActualites);
            Assert.Equal("Astresang", r.NomDuMonde);
        }

        [Fact]
        public void Le_nom_du_monde_vient_d_un_reglage()
        {
            Assert.Equal("Astresang", Reglages("{}").NomDuMonde);
            Assert.Equal("Autre monde", Reglages("{\"accueil\":{\"nom_du_monde\":\"Autre monde\"}}").NomDuMonde);
            LiensAppris.Retenir(Json("{\"monde\":\"Monde du serveur\"}"));
            Assert.Equal("Monde du serveur", Reglages("{\"accueil\":{\"nom_du_monde\":\"Autre monde\"}}").NomDuMonde);
            Assert.Equal("Monde Astresang", TextesLanceur.Actuels.T("accueil.mondeNomme", "Astresang"));
            Assert.True(TextesLanceur.Actuels.A("accueil.horsLigneAide"));
        }

        [Fact]
        public void La_version_du_jeu_est_celle_du_client_installe()
        {
            using var jeu = new FauxJeu();
            Directory.CreateDirectory(Path.Combine(jeu.Dossier, "Dofus_Data", "StreamingAssets"));
            File.WriteAllText(Path.Combine(jeu.Dossier, VersionDuClient.CheminRelatif), "Version=3.6.10.11\nBuildDate=x\n");
            var m = new PreferencesEnMemoire();
            var r = ReglagesLanceur.Actuels;
            var client = new ClientLanceur(new FauxTransport(), r);
            using var c = new ControleurLanceur(client, new SessionLanceur(m), new ChercheurClient(m, r, () => jeu.Dossier),
                () => throw new InvalidOperationException("pas de lancement ici"), TextesLanceur.Actuels, r, a => a(), new ComptesMemorises(m, r));
            Assert.True(c.Recherche.Trouve);
            Assert.Equal("3.6.10.11", c.VersionDuJeu);
            Assert.Equal(jeu.Dossier, ControleurLanceur.DossierDuClient(jeu.Exe));

            File.Delete(Path.Combine(jeu.Dossier, VersionDuClient.CheminRelatif));
            Assert.Equal(Contract.Version, c.VersionDuJeu); // illisible, serveur muet : la version du protocole
        }

        [Fact]
        public void Le_dernier_personnage_joue_est_oublie_quand_il_n_existe_plus()
        {
            var o = new OptionsJoueur(new PreferencesEnMemoire(), ReglagesLanceur.Actuels);
            o.DernierPersonnage = 42;
            Assert.False(o.OublierDernierSiAbsent(new long[] { 41, 42 }));
            Assert.Equal(42, o.DernierPersonnage);
            Assert.True(o.OublierDernierSiAbsent(new long[] { 41 }));
            Assert.Null(o.DernierPersonnage);
            Assert.False(o.OublierDernierSiAbsent(Array.Empty<long>()));
        }

        private sealed class SiteMuet : ITransportSite
        {
            public Task<(bool Arrivee, int Http, string Json)> Lire(string adresse, TimeSpan delai, CancellationToken annuler)
                => Task.FromResult((false, 0, ""));
        }
    }
}
