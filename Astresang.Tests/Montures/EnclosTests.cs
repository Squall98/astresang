using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Ajouts.Montures;
using Astresang.Server.Network;
using Xunit;
using Champs = Astresang.Server.Ajouts.Banque.Champs;

namespace Astresang.Tests.Montures
{
    /// <summary>Étape D1b-293 : les enclos (jauges, objets d'élevage, ticks, XP de monture à l'enclos).</summary>
    [Collection("Montures")]
    public sealed class EnclosTests : IDisposable
    {
        private const int Perso = 4293;
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "enclos-" + Guid.NewGuid().ToString("N"));
        private long _heure = 1_800_000_000_000;

        public EnclosTests()
        {
            DonneesMontures.Forcees = DonneesMontures.Lire(File.ReadAllText(Path.Combine(Racine(), "datos", DonneesMontures.Fichier)));
            DonneesEnclos.Forcees = DonneesEnclos.Lire(File.ReadAllText(Path.Combine(Racine(), "datos", DonneesEnclos.Fichier)));
            TextesMontures.CheminForce = Path.Combine(Racine(), "datos", TextesMontures.Fichier);
            ServiceEnclos.Maintenant = () => _heure;
            ServiceEnclos.NiveauForce = _ => 1;
        }

        public void Dispose()
        {
            DonneesMontures.Forcees = null;
            DonneesEnclos.Forcees = null;
            TextesMontures.CheminForce = null;
            ServiceEnclos.Maintenant = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            ServiceEnclos.NiveauForce = null;
            ServiceEnclos.Fermer(Perso);
            MagasinMontures.ConnexionPourTests = null;
            MagasinMontures.OublierCache();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch { }
        }

        private static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return d!.FullName;
        }

        private void Base()
        {
            Directory.CreateDirectory(_dossier);
            MagasinMontures.ConnexionPourTests = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            MagasinMontures.OublierCache();
        }

        private static EtatEnclos Enclos(params (int Jauge, int Valeur)[] jauges)
        {
            var e = new EtatEnclos { Personnage = Perso, Numero = 1 };
            foreach (var (j, v) in jauges) e = e.Avec(j, v);
            return e with { Actives = jauges.Select(x => x.Jauge).ToList() };
        }

        [Fact]
        public void Les_donnees_des_enclos_viennent_du_client()
        {
            var d = DonneesEnclos.Actuelles;
            Assert.Equal(new[] { 1, 40, 80, 120, 160, 200 }, d.Enclos.Select(e => e.NiveauMetier).ToArray());
            Assert.Equal(new[] { 423, 424, 425, 426, 427, 428 }, d.Enclos.Select(e => e.Competence).ToArray());
            Assert.All(d.Enclos, e => Assert.Equal(ServiceEnclos.MetierEleveur, e.Metier));
            Assert.Equal(6, d.Jauges.Count);
            Assert.Equal("FEEDER", d.Jauges[DonneesEnclos.Mangeoire].Code);
            Assert.Equal(120, d.Extraits.Count);
            // Extrait minuscule de baffeur : +1 000 sans dépasser 40 000 ; élixir : jusqu'au bout (100 000).
            Assert.Equal(new Extrait(33309, DonneesEnclos.Baffeur, 1000, 40000, 5), d.Extraits[33309]);
            Assert.Equal(100000, d.Extraits[33462].Plafond);
            Assert.Equal(DonneesEnclos.Mangeoire, d.Extraits[33314].Jauge);
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(1, 10)]
        [InlineData(40000, 10)]
        [InlineData(40001, 20)]
        [InlineData(70000, 20)]
        [InlineData(89999, 30)]
        [InlineData(100000, 40)]
        public void Une_jauge_perd_selon_son_palier(int valeur, int parTick)
            => Assert.Equal(parTick, ReglesEnclos.ParTick(DonneesEnclos.Dragofesse, valeur));

        [Fact]
        public void Les_jauges_vont_aux_montures_qui_en_ont_besoin()
        {
            var calme = new Monture { Id = 1, Serenite = 100 };
            var nerveuse = new Monture { Id = 2, Serenite = -3000 };
            // Dragofesse (amour) : sérénité positive seulement ; foudroyeur (endurance) : négative seulement.
            var a = ReglesEnclos.Avancer(Enclos((DonneesEnclos.Dragofesse, 1000), (DonneesEnclos.Foudroyeur, 1000)), new[] { calme, nerveuse }, 3);
            Assert.Equal(3, a.Ticks);
            Assert.Equal(30, a.Montures[0].Amour);
            Assert.Equal(0, a.Montures[0].Endurance);
            Assert.Equal(30, a.Montures[1].Endurance);
            Assert.Equal(0, a.Montures[1].Amour);
            Assert.Equal(970, a.Enclos.Valeur(DonneesEnclos.Dragofesse));
            Assert.Equal(970, a.Enclos.Valeur(DonneesEnclos.Foudroyeur));

            // Caresseur : la sérénité monte ; abreuvoir : la maturité entre −2 000 et 2 000.
            var c = ReglesEnclos.Avancer(Enclos((DonneesEnclos.Caresseur, 50000), (DonneesEnclos.Abreuvoir, 500)), new[] { calme }, 2);
            Assert.Equal(140, c.Montures[0].Serenite);
            Assert.Equal(20, c.Montures[0].Maturite);
            Assert.Equal(50000 - 40, c.Enclos.Valeur(DonneesEnclos.Caresseur));
        }

        [Fact]
        public void Une_jauge_dont_personne_n_a_besoin_ne_se_vide_pas()
        {
            var pleine = new Monture { Id = 1, Serenite = 100, Amour = ReglesEnclos.JaugeMontureMax };
            var a = ReglesEnclos.Avancer(Enclos((DonneesEnclos.Dragofesse, 5000)), new[] { pleine }, 100);
            Assert.Equal(0, a.Ticks);
            Assert.False(a.AChange);
            Assert.Equal(5000, a.Enclos.Valeur(DonneesEnclos.Dragofesse));
            Assert.Equal(5000, ReglesEnclos.Avancer(Enclos((DonneesEnclos.Dragofesse, 5000)), Array.Empty<Monture>(), 100).Enclos.Valeur(DonneesEnclos.Dragofesse));
        }

        [Fact]
        public void La_mangeoire_donne_l_xp_et_sage_la_double()
        {
            var m = new Monture { Id = 1, Niveau = 1, Xp = 0 };
            var sage = m with { Id = 2, Capacites = new[] { ReglesEnclos.CapaciteSage } };
            var a = ReglesEnclos.Avancer(Enclos((DonneesEnclos.Mangeoire, 80000)), new[] { m, sage }, 6);   // palier 3 : 30 par tick
            Assert.Equal(180, a.Montures[0].Xp);
            Assert.Equal(ReglesMontures.NiveauPour(180), a.Montures[0].Niveau);
            Assert.True(a.Montures[0].Niveau > 1);
            Assert.Equal(360, a.Montures[1].Xp);
            Assert.Equal(80000 - 180, a.Enclos.Valeur(DonneesEnclos.Mangeoire));
        }

        [Fact]
        public void Une_monture_devient_feconde_quand_ses_trois_jauges_sont_pleines()
        {
            int max = ReglesEnclos.JaugeMontureMax;
            var m = new Monture { Id = 1, Serenite = 0, Amour = max - 5, Maturite = max, Endurance = max };
            var r = ReglesEnclos.Donner(DonneesEnclos.Dragofesse, m, 10);
            Assert.Equal(max, r.Amour);
            Assert.True(r.Fertile);
            Assert.False(ReglesEnclos.Donner(DonneesEnclos.Dragofesse, m with { Senile = true }, 10).Fertile);
        }

        [Fact]
        public void La_serenite_reste_entre_les_bornes()
        {
            var m = new Monture { Serenite = ReglesEnclos.SereniteMax - 5 };
            Assert.Equal(ReglesEnclos.SereniteMax, ReglesEnclos.Donner(DonneesEnclos.Caresseur, m, 40).Serenite);
            Assert.False(ReglesEnclos.ABesoin(DonneesEnclos.Caresseur, m with { Serenite = ReglesEnclos.SereniteMax }));
            Assert.Equal(ReglesEnclos.SereniteMin, ReglesEnclos.Donner(DonneesEnclos.Baffeur, m with { Serenite = -4990 }, 40).Serenite);
        }

        [Fact]
        public void Deux_jauges_actives_au_plus_et_jamais_baffeur_avec_caresseur()
        {
            var r = new ReglesEnclos();
            var e = Enclos((DonneesEnclos.Baffeur, 0));
            Assert.Equal(RefusEnclos.Opposees, r.PeutActiver(e, DonneesEnclos.Caresseur));
            Assert.Equal(RefusEnclos.DejaActive, r.PeutActiver(e, DonneesEnclos.Baffeur));
            Assert.Equal(RefusEnclos.Aucun, r.PeutActiver(e, DonneesEnclos.Mangeoire));
            e = e with { Actives = new[] { DonneesEnclos.Baffeur, DonneesEnclos.Mangeoire } };
            Assert.Equal(RefusEnclos.TropDActives, r.PeutActiver(e, DonneesEnclos.Abreuvoir));
            Assert.Equal(RefusEnclos.Inconnu, r.PeutActiver(e, 7));
        }

        [Fact]
        public void Un_extrait_remplit_sa_jauge_sans_depasser_son_plafond()
        {
            var e = new EtatEnclos { Personnage = Perso }.Avec(DonneesEnclos.Baffeur, 38500);
            var r = ReglesEnclos.Remplir(e, new[] { (11L, 33309, 5) });   // +1 000 jusqu'à 40 000
            Assert.Equal(RefusEnclos.Aucun, r.Refus);
            Assert.Equal(40000, r.Enclos.Valeur(DonneesEnclos.Baffeur));
            Assert.Equal(2, r.Utilises[11]);   // le 3e n'ajouterait rien : pas pris

            var plein = ReglesEnclos.Remplir(r.Enclos, new[] { (11L, 33309, 1) });
            Assert.Equal(RefusEnclos.JaugePleine, plein.Refus);
            Assert.Empty(plein.Utilises);

            // Un élixir passe au-delà, jusqu'à 100 000.
            var elixir = ReglesEnclos.Remplir(r.Enclos, new[] { (12L, 33498, 100) });
            Assert.Equal(100000, elixir.Enclos.Valeur(DonneesEnclos.Baffeur));
            Assert.Equal(RefusEnclos.PasUnExtrait, ReglesEnclos.Remplir(e, new[] { (13L, 7807, 1) }).Refus);
        }

        [Fact]
        public void Les_enclos_s_ouvrent_avec_le_metier_d_eleveur()
        {
            var r = new ReglesEnclos();
            Assert.True(r.Accessible(1, 1));
            Assert.False(r.Accessible(2, 39));
            Assert.True(r.Accessible(2, 40));
            Assert.False(r.Accessible(6, 199));
            Assert.True((r with { Metier = false }).Accessible(6, 1));
            Assert.False(r.Accessible(7, 200));
        }

        [Fact]
        public void L_enclos_avance_avec_le_temps_et_la_monture_garde_ce_qu_elle_a_gagne()
        {
            Base();
            long id = MagasinMontures.Ajouter(new Monture { Personnage = Perso, Modele = 20, Objet = 33001, Niveau = 1, Lieu = LieuMonture.Etable });

            // La monture entre dans l'enclos ouvert (1), on active la mangeoire et on la remplit (+1 000 en base).
            var (etat, _, refus) = ServiceEnclos.Ouvrir(Perso, 1);
            Assert.Equal(RefusEnclos.Aucun, refus);
            Assert.Equal(ServiceMontures.RefusEtable.Aucun, ServiceMontures.Deplacer(Perso, "fr", id, null, LieuMonture.Enclos).Refus);
            Assert.Equal(1, MagasinMontures.Lire(id)!.Enclos);
            Assert.Equal(RefusEnclos.Aucun, ServiceEnclos.Activer(Perso, 1, DonneesEnclos.Mangeoire, true).Refus);
            MagasinEnclos.Ecrire(MagasinEnclos.Lire(Perso, 1).Avec(DonneesEnclos.Mangeoire, 1000));

            _heure += 65_000;   // 6 ticks de 10 s (et 5 s de reste)
            var a = ServiceEnclos.AJour(Perso, 1);
            Assert.Equal(6, a.Ticks);
            Assert.Equal(940, MagasinEnclos.Lire(Perso, 1).Valeur(DonneesEnclos.Mangeoire));
            Assert.Equal(60, MagasinMontures.Lire(id)!.Xp);
            Assert.Equal(_heure - 5_000, MagasinEnclos.Lire(Perso, 1).DernierTick);

            // Rien ne se passe deux fois ; la monture qui sort emporte ce qu'elle a gagné jusque-là.
            Assert.Equal(0, ServiceEnclos.AJour(Perso, 1).Ticks);
            _heure += 20_000;
            Assert.Equal(ServiceMontures.RefusEtable.Aucun, ServiceMontures.Deplacer(Perso, "fr", id, null, LieuMonture.Etable).Refus);
            var m = MagasinMontures.Lire(id)!;
            Assert.Equal(LieuMonture.Etable, m.Lieu);
            Assert.Null(m.Enclos);
            Assert.Equal(80, m.Xp);

            // Jauge désactivée : le temps passe sans rien donner.
            Assert.Equal(RefusEnclos.Aucun, ServiceEnclos.Activer(Perso, 1, DonneesEnclos.Mangeoire, false).Refus);
            Assert.Empty(MagasinEnclos.Actifs());
        }

        [Fact]
        public void Un_enclos_tient_dix_montures_et_les_fermes_refusent()
        {
            Base();
            var ids = Enumerable.Range(0, 11).Select(_ => MagasinMontures.Ajouter(new Monture { Personnage = Perso, Modele = 20, Objet = 33001, Lieu = LieuMonture.Etable })).ToList();
            ServiceEnclos.Ouvrir(Perso, 1);
            foreach (var id in ids.Take(10))
                Assert.Equal(ServiceMontures.RefusEtable.Aucun, ServiceMontures.Deplacer(Perso, "fr", id, null, LieuMonture.Enclos).Refus);
            var refus = ServiceMontures.Deplacer(Perso, "fr", ids[10], null, LieuMonture.Enclos);
            Assert.Equal(ServiceMontures.RefusEtable.Pleine, refus.Refus);
            Assert.Contains("plein", refus.Message);
            Assert.Equal(10, MagasinMontures.DeLEnclos(Perso, 1).Count);

            // L'enclos 2 demande le niveau 40 d'éleveur.
            Assert.Equal(RefusEnclos.Ferme, ServiceEnclos.Ouvrir(Perso, 2).Refus);
            Assert.Equal(new[] { true, false, false, false, false, false }, ServiceEnclos.Accessibles(Perso).Values.ToArray());
            ServiceEnclos.NiveauForce = _ => 40;
            Assert.Equal(RefusEnclos.Aucun, ServiceEnclos.Ouvrir(Perso, 2).Refus);
            Assert.Equal(ServiceMontures.RefusEtable.Aucun, ServiceMontures.Deplacer(Perso, "fr", ids[10], null, LieuMonture.Enclos).Refus);
            Assert.Equal(2, MagasinMontures.Lire(ids[10])!.Enclos);
        }

        [Fact]
        public void Les_messages_de_l_enclos_ont_une_route_et_le_contenu_part_au_client()
        {
            Assert.Equal(new[] { "hue", "hrl", "hqq", "hun", "hqw", "htl", "hub" }, new EnclosHandler().Messages().Select(r => r.Type).ToArray());
            Assert.Equal(DonneesEnclos.Baffeur, EnclosHandler.JaugeDe(0));
            Assert.Equal(5, EnclosHandler.HqfDe(DonneesEnclos.Mangeoire));

            var e = Enclos((DonneesEnclos.Mangeoire, 1234), (DonneesEnclos.Dragofesse, 99));
            byte[] hta = EnclosHandler.Contenu(e, new[] { new Monture { Id = 8, Modele = 20, Objet = 33001, Niveau = 3 } }).Build();
            var jauges = Champs.Messages(hta, 1);
            Assert.Equal(6, jauges.Count);
            Assert.Equal(5, Champs.Var(jauges[5], 1));
            Assert.Equal(1234, Champs.Var(jauges[5], 2));
            Assert.Equal(new long[] { 5, 4 }, Champs.Liste(hta, 2).ToArray());
            var monture = Champs.Messages(hta, 3).Single();
            Assert.Equal(20, Champs.Var(Champs.Messages(monture, 2).Single(), 12));

            // Une map protobuf du client (uid → quantité).
            byte[] hub = Pb.New().Msg(1, Pb.New().Var(1, 777).Var(2, 3)).Msg(1, Pb.New().Var(1, 778).Var(2, 1)).Build();
            Assert.Equal(new Dictionary<long, int> { [777] = 3, [778] = 1 }, EnclosHandler.Map(hub, 1));

            byte[] hus = EnclosHandler.Acces(new SortedDictionary<int, bool> { [1] = true, [2] = false }).Build();
            Assert.Equal(2, Champs.Messages(hus, 1).Count);
            Assert.Equal(1, Champs.Var(Champs.Messages(hus, 1)[0], 2));
        }

        [Fact]
        public void Les_textes_des_enclos_existent_dans_les_trois_langues()
        {
            var cles = new[] { "enclos.titre", "enclos.monture", "enclos.inconnu", "enclos.ferme", "enclos.syntaxe" }
                       .Concat(DonneesEnclos.Toutes.Select(j => "jauge." + j))
                       .Concat(Enum.GetNames<RefusEnclos>().Where(n => n != "Aucun").Select(n => "enclos.refus." + n));
            foreach (string l in new[] { "fr", "es", "en" })
                foreach (string cle in cles)
                    Assert.NotEqual(cle, TextesMontures.Get(l, cle));
        }
    }
}
