using System;
using System.IO;
using System.Linq;
using Astresang.Server.Ajouts.Emotes;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Les attitudes (étape D1b-32) : messages, liste de départ, gains retenus, règles de jeu.</summary>
    public class EmotesTests
    {
        private static readonly object Verrou = new();
        private static long _prochain = 9_100_000_000;

        private static long PersonnageNeuf()
        {
            lock (Verrou)
            {
                Attitudes.Base ??= "Data Source=" + Path.Combine(Path.GetTempPath(), $"attitudes-{Guid.NewGuid():N}.db");
                return ++_prochain;
            }
        }

        [Fact]
        public void Le_catalogue_a_les_attitudes_du_jeu_avec_leur_animation()
        {
            Assert.Equal(324, CatalogueAttitudes.Toutes.Length);   // la table EmoticonData du client 3.6.10.11 (D1b-136 : 352 et 353 n'y sont pas)
            Assert.Equal(CatalogueAttitudes.Toutes.Length, CatalogueAttitudes.Toutes.Select(a => a.Id).Distinct().Count());
            Assert.Equal("AnimEmoteSit", Attitudes.Fiche(1)!.Animation);
            Assert.Equal("Jongler", Attitudes.Fiche(ModuleAttitudes.Jongler)!.Nom);
            Assert.Null(Attitudes.Fiche(999_999));
        }

        [Fact]
        public void La_demande_khl_donne_l_attitude()
        {
            Assert.Equal(1, ProtocoleEmotes.LireDemande(new byte[] { 0x08, 0x01 }));      // mesuré : clic sur « S'asseoir »
            Assert.Equal(0, ProtocoleEmotes.LireDemande(null));
            Assert.Equal(0, ProtocoleEmotes.LireDemande(new byte[] { 0xFF }));
        }

        [Fact]
        public void La_lecture_khh_porte_l_acteur_l_attitude_et_le_nom_de_l_animation()
        {
            byte[] khh = ProtocoleEmotes.ConstruireJoue(29, "AnimEmoteJuggle", 13825562, 1_700_000_000_000);
            var champs = ProtoMessage.Parse(khh).Fields.ToDictionary(f => f.FieldNumber);
            Assert.Equal(13825562L, (long)champs[1].VarIntValue);
            Assert.Equal(29L, (long)champs[3].VarIntValue);
            Assert.Equal("AnimEmoteJuggle", System.Text.Encoding.UTF8.GetString(champs[6].BytesValue));
            Assert.Equal(1_700_000_000_000L, (long)champs[7].VarIntValue);
            Assert.False(champs.ContainsKey(5));                                            // f5 ≠ 0 passe par une autre file du jeu
        }

        [Fact]
        public void La_liste_khn_est_triee_sans_doublon()
        {
            var champ = ProtoMessage.Parse(ProtocoleEmotes.ConstruireListe(new[] { 19, 1, 19, 0 })).Fields.Single();
            Assert.Equal(1, champ.FieldNumber);
            Assert.Equal(new byte[] { 1, 19 }, champ.BytesValue);                             // empaqueté
            Assert.Empty(ProtocoleEmotes.ConstruireListe(Array.Empty<int>()));
        }

        [Fact]
        public void La_liste_de_depart_ecarte_ce_que_le_jeu_ne_connait_pas()
        {
            Assert.Equal(new[] { 1, 2, 9 }, Attitudes.LireListe("1, 2;9 9 999999 abc"));
            Assert.Empty(Attitudes.LireListe(""));
            Assert.Equal(new[] { 1 }, Attitudes.LireListe(Attitudes.DepartOfficiel));
        }

        [Fact]
        public void Une_attitude_gagnee_est_retenue_une_fois_et_survit_a_l_oubli()
        {
            long p = PersonnageNeuf();
            Assert.Equal(new[] { 1 }, Attitudes.Connues(p));                                  // départ officiel : s'asseoir
            Assert.False(Attitudes.Connait(p, 29));

            var nouvelles = Attitudes.Ajouter(p, new[] { 29, 29, 999_999 }, "essai");
            Assert.Equal(new[] { 29 }, nouvelles);
            Assert.Empty(Attitudes.Ajouter(p, new[] { 29 }, "essai"));                        // déjà gagnée

            Attitudes.Oublier(p);                                                             // relue depuis la base
            Assert.Equal(new[] { 1, 29 }, Attitudes.Connues(p));
            Assert.Equal(new[] { 29 }, Attitudes.Gagnees(p));
        }

        [Fact]
        public void L_attitude_de_depart_gagnee_n_est_pas_annoncee()
        {
            long p = PersonnageNeuf();
            Assert.Empty(Attitudes.Ajouter(p, new[] { 1 }, "essai"));                        // déjà connue (départ)
            Assert.Equal(new[] { 1 }, Attitudes.Gagnees(p));
        }

        [Fact]
        public void Une_attitude_se_joue_seulement_connue_hors_combat_et_pas_trop_vite()
        {
            long p = PersonnageNeuf();
            var t = new DateTime(2026, 11, 8, 10, 0, 0, DateTimeKind.Utc);
            Assert.Null(ModuleAttitudes.Refus(p, 1, false, t, null));
            Assert.Equal("pas apprise", ModuleAttitudes.Refus(p, 29, false, t, null));
            Assert.Equal("en combat", ModuleAttitudes.Refus(p, 1, true, t, null));
            Assert.Equal("inconnue du jeu", ModuleAttitudes.Refus(p, 0, false, t, null));
            Assert.Equal("trop vite", ModuleAttitudes.Refus(p, 1, false, t, t.AddMilliseconds(-200)));
            Assert.Null(ModuleAttitudes.Refus(p, 1, false, t, t.AddSeconds(-2)));
        }

        [Fact]
        public void Les_succes_qui_donnent_une_attitude_sont_lus_dans_les_donnees()
        {
            if (!File.Exists(Astresang.Launcher.Paths.AchievementsJson)) return;
            var r = ModuleAttitudes.RecompensesDeSucces();
            Assert.Equal(9, r.Count);
            Assert.Equal(new[] { 93 }, r[991]);
            Assert.Equal(new[] { 208 }, r[1705]);
        }
    }
}
