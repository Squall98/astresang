using System;
using System.Linq;
using Astresang.Server;
using Astresang.Server.Ajouts.Decouvertes;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.Tests.Sqlite;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Une base jetable commune à tous les tests des découvertes (étape D1b-39).</summary>
    internal static class BaseDecouvertes
    {
        private static readonly object Verrou = new();
        private static SqliteConnection? _ancre;
        private static long _prochain = 9_000_000_000;

        /// <summary>Pose la base jetable (une fois) et rend un numéro de personnage neuf.</summary>
        public static long PersonnageNeuf()
        {
            lock (Verrou)
            {
                if (Decouvertes.Base == null)
                {
                    _ancre ??= SqlitePourTests.OuvrirBasePartagee("decouvertes");
                    Decouvertes.Base = _ancre.ConnectionString;
                }
                return ++_prochain;
            }
        }
    }

    /// <summary>La mémoire des découvertes : ce qui est retenu l'est une fois, et pour de bon.</summary>
    public class DecouvertesTests
    {
        [Fact]
        public void Une_decouverte_est_retenue_une_fois_et_survit_a_l_oubli_de_la_memoire()
        {
            long p = BaseDecouvertes.PersonnageNeuf();

            Assert.Empty(Decouvertes.De(p, Genre.Titre));
            Assert.True(Decouvertes.Ajouter(p, Genre.Titre, 12));
            Assert.False(Decouvertes.Ajouter(p, Genre.Titre, 12));                // déjà là
            Assert.Equal(new long[] { 5 }, Decouvertes.Ajouter(p, Genre.Titre, new long[] { 12, 5, 5, 0, -3 }));

            Decouvertes.Oublier(p);                                                 // relu depuis la base
            Assert.Equal(new long[] { 5, 12 }, Decouvertes.De(p, Genre.Titre));
            Assert.True(Decouvertes.Contient(p, Genre.Titre, 12));

            // Chaque genre et chaque personnage a sa liste.
            Assert.Empty(Decouvertes.De(p, Genre.Ornement));
            Assert.Empty(Decouvertes.De(p, Genre.Zaap));
            Assert.Empty(Decouvertes.De(BaseDecouvertes.PersonnageNeuf(), Genre.Titre));
        }

        [Fact]
        public void Sans_personnage_rien_n_est_retenu()
        {
            BaseDecouvertes.PersonnageNeuf();
            Assert.False(Decouvertes.Ajouter(0, Genre.Zaap, 154010371));
            Assert.Empty(Decouvertes.De(0, Genre.Zaap));
            Assert.False(Decouvertes.SurCarte(0, 154010371));
        }
    }

    /// <summary>Titres et ornements gagnés, et leurs réglages « d'office ».</summary>
    [Collection("Réglages du serveur")]
    public class TitresGagnesTests
    {
        private static void Avec(string valeur, Action essai)
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            s.Changer(Decouvertes.ReglageTitres, valeur, "test");
            s.Changer(Decouvertes.ReglageOrnements, valeur, "test");
            s.Changer(Decouvertes.ReglageZaaps, valeur, "test");
            ReglagesServeur.Remplacer(s);
            try { essai(); }
            finally { ReglagesServeur.Remplacer(null); }
        }

        [Fact]
        public void Coupes_un_personnage_n_a_que_ce_qu_il_a_gagne_allumes_il_a_tout()
        {
            Titles.Initialize();
            Assert.True(Titles.Catalogue.Count > 2 && Titles.CatalogueOrnements.Count > 1);
            long p = BaseDecouvertes.PersonnageNeuf();
            long t1 = Titles.Catalogue[0], t2 = Titles.Catalogue[1], o1 = Titles.CatalogueOrnements[0];

            Avec("non", () =>
            {
                Assert.Empty(Titles.Of(p));
                Assert.Empty(Titles.OrnamentsOf(p));

                // Un id hors du catalogue du client n'est pas retenu (il ne s'afficherait pas).
                int n = GainsTitres.Retenir(p, new[] { (int)t1, 999_999 }, new[] { (int)o1 }, "test");
                Assert.Equal(2, n);
                Assert.Equal(new[] { t1 }, Titles.Of(p));
                Assert.Equal(new[] { o1 }, Titles.OrnamentsOf(p));
                Assert.Equal(0, GainsTitres.Retenir(p, new[] { (int)t1 }, new[] { (int)o1 }, "test"));   // rien de neuf
                Assert.DoesNotContain(t2, Titles.Of(p));
            });

            Avec("oui", () =>
            {
                Assert.Equal(Titles.Catalogue.Count, Titles.Of(p).Count);
                Assert.Equal(Titles.CatalogueOrnements.Count, Titles.OrnamentsOf(p).Count);
                Assert.True(Decouvertes.ZaapConnu(p, 1));                         // zaaps d'office
            });

            // Rallumer puis recouper n'a rien effacé.
            Avec("non", () => Assert.Equal(new[] { t1 }, Titles.Of(p)));
        }
    }

    /// <summary>Les zaaps : découverts en entrant sur leur carte, seuls proposés et seuls rejoints.</summary>
    [Collection("MapManager")]
    public class ZaapsDecouvertsTests
    {
        private static bool Charger()
        {
            Interactives.Initialize();
            if (Interactives.Waypoints.Count < 3) return false;
            if (MapManager.GetMapInfo(ReglagesDepart.CarteIncarnam) == null) MapManager.Initialize();
            return MapManager.GetMapInfo(ReglagesDepart.CarteIncarnam) != null;
        }

        [Fact]
        public void Un_zaap_se_decouvre_en_entrant_sur_sa_carte_une_seule_fois()
        {
            Interactives.Initialize();
            Assert.True(Interactives.HasZaap(ReglagesDepart.CarteIncarnam));
            long p = BaseDecouvertes.PersonnageNeuf();

            Assert.False(Decouvertes.ZaapConnu(p, ReglagesDepart.CarteIncarnam));
            Assert.True(Decouvertes.SurCarte(p, ReglagesDepart.CarteIncarnam));
            Assert.False(Decouvertes.SurCarte(p, ReglagesDepart.CarteIncarnam));   // déjà connu
            Assert.True(Decouvertes.ZaapConnu(p, ReglagesDepart.CarteIncarnam));

            // Une carte sans zaap n'ajoute rien.
            long sansZaap = ReglagesDepart.CarteIncarnam + 1;
            if (!Interactives.HasZaap(sansZaap)) Assert.False(Decouvertes.SurCarte(p, sansZaap));
            Assert.Equal(new[] { ReglagesDepart.CarteIncarnam }, Decouvertes.De(p, Genre.Zaap));
        }

        [Fact]
        public void La_liste_ne_propose_que_le_zaap_ou_l_on_est_et_ceux_deja_decouverts()
        {
            Assert.True(Charger());
            long p = BaseDecouvertes.PersonnageNeuf();
            long ici = ReglagesDepart.CarteIncarnam;
            var autre = Interactives.Waypoints.First(w => w.Activated && w.MapId != ici
                                                         && MapManager.GetMapInfo(w.MapId) != null
                                                         && Interactives.CanLeaveFrom(w.MapId));
            int zaaps(System.Collections.Generic.List<Astresang.Server.Network.ConnectionProtocol.ZaapDestination> l)
                => l.Count(d => d.Kind != Anomalies.Kind);

            // Jamais rien vu : seulement le zaap d'ici (gratuit), plus la pestaña des anomalies.
            var avant = ZaapTravelHandler.Destinations(ici, p);
            Assert.Contains(avant, d => d.MapId == ici);
            Assert.Equal(1, zaaps(avant));
            Assert.DoesNotContain(avant, d => d.MapId == autre.MapId && d.Kind != Anomalies.Kind);

            // Passé devant l'autre : il est proposé.
            Assert.True(Decouvertes.SurCarte(p, autre.MapId));
            var apres = ZaapTravelHandler.Destinations(ici, p);
            Assert.Contains(apres, d => d.MapId == autre.MapId);
            Assert.Equal(2, zaaps(apres));
        }
    }
}
