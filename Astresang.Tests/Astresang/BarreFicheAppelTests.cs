using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Admin.ProfilPublic;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.FicheJoueur;
using Astresang.Server.Ajouts.Raccourcis;
using Astresang.Server.Ajouts.RechercheDonjon;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    [CollectionDefinition("BarreFicheAppel", DisableParallelization = true)]
    public sealed class CollectionBarreFicheAppel { }

    /// <summary>
    /// Étape D1b-213 : la barre de raccourcis (iul, iuv, iuz → ivr / ivk / itg), la fiche du joueur (kxh → lad) et la
    /// réponse à l'appel du groupe (inq). Formes lues dans le client 3.6.10.11 (carte et REA).
    /// </summary>
    [Collection("BarreFicheAppel")]
    public sealed class BarreFicheAppelTests : IDisposable
    {
        private readonly List<IDisposable> _a_fermer = new();

        public void Dispose()
        {
            foreach (var d in _a_fermer) try { d.Dispose(); } catch { }
        }

        private static List<ProtoField> Champs(byte[] corps) => ProtoMessage.Parse(corps).Fields.ToList();

        private static long Var(byte[] corps, int champ)
            => Champs(corps).Where(f => f.FieldNumber == champ && f.WireType == 0).Select(f => f.VarIntValue).DefaultIfEmpty(0).First();

        private static byte[] Sous(byte[] corps, int champ)
            => Champs(corps).Single(f => f.FieldNumber == champ && f.WireType == 2).BytesValue;

        /// <summary>Une demande du jeu : f2 { f1 { type, corps }, f2 : identifiant }.</summary>
        private static byte[] Demande(string op, byte[] corps, long id)
            => Pb.New().Msg(2, Pb.New().Msg(1, Pb.New().Str(1, Op.Prefix + op).Bytes(2, corps)).Var(2, id)).Build();

        private GameSession Session(long compte, long perso)
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            var client = new TcpClient();
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            _a_fermer.Add(client);
            _a_fermer.Add(serveur);
            var s = new GameSession(serveur.GetStream());
            s.BindAccount(compte, 1);
            s.State.CharacterId = perso;
            s.State.CharacterName = "Essai";
            return s;
        }

        // ─── La barre : lecture des demandes ─────────────────────────────────────────────────

        [Fact]
        public void Les_trois_demandes_de_la_barre_se_lisent_comme_le_jeu_les_envoie()
        {
            Assert.Equal((1, 7), BarreRaccourcis.LireRetrait(Pb.New().Var(1, 1).Var(2, 7).Build()));
            Assert.Equal((0, 0), BarreRaccourcis.LireRetrait(Array.Empty<byte>()));          // barre 0, case 0 : rien ne voyage
            Assert.Equal((2, 9, 1), BarreRaccourcis.LireEchange(Pb.New().Var(1, 2).Var(2, 9).Var(3, 1).Build()));
            // Vider : le client remplit f2 (ClearBarAction) ; f1 seul sert de repli.
            Assert.Equal(1, BarreRaccourcis.LireVidage(Pb.New().Var(2, 1).Build()));
            Assert.Equal(1, BarreRaccourcis.LireVidage(Pb.New().Var(1, 1).Build()));
            Assert.Equal(0, BarreRaccourcis.LireVidage(Array.Empty<byte>()));
        }

        // ─── La barre : la règle ─────────────────────────────────────────────────────────────

        [Fact]
        public void Retirer_une_case_repond_ivr_barre_et_case_meme_si_elle_etait_vide()
        {
            var barre = new Dictionary<int, int> { [3] = 161, [4] = 162 };
            var e = Assert.Single(BarreRaccourcis.Retirer(barre, 1, 3));
            Assert.Equal(Op.Ivr, e.Op);
            Assert.Equal((1L, 3L), (Var(e.Corps, 1), Var(e.Corps, 2)));
            Assert.Equal(new[] { 4 }, barre.Keys);

            var vide = Assert.Single(BarreRaccourcis.Retirer(barre, 1, 30));
            Assert.Equal(Op.Ivr, vide.Op);
            Assert.Equal(30L, Var(vide.Corps, 2));
        }

        [Fact]
        public void Echanger_deux_cases_pleines_repond_deux_ivk_avec_le_raccourci_a_sa_nouvelle_case()
        {
            var barre = new Dictionary<int, int> { [1] = 161, [5] = 162 };
            var envois = BarreRaccourcis.Echanger(barre, 1, 1, 5, BarreRaccourcis.RaccourciDeSort);

            Assert.Equal(new Dictionary<int, int> { [1] = 162, [5] = 161 }, barre);
            Assert.Equal(new[] { Op.Ivk, Op.Ivk }, envois.Select(x => x.Op));
            var premier = envois[0].Corps;
            Assert.Equal(1L, Var(premier, 3));                                   // f3 : la barre (eqq.bbhp)
            var raccourci = Sous(premier, 2);
            Assert.Equal(1L, Var(raccourci, 2));                                 // la case
            Assert.Equal(162L, Var(Sous(raccourci, 6), 2));                      // le sort
        }

        [Fact]
        public void Deplacer_vers_une_case_vide_repond_ivr_pour_celle_qui_se_vide()
        {
            var barre = new Dictionary<int, int> { [2] = 161 };
            var envois = BarreRaccourcis.Echanger(barre, 1, 2, 8, BarreRaccourcis.RaccourciDeSort);
            Assert.Equal(new Dictionary<int, int> { [8] = 161 }, barre);
            Assert.Equal(Op.Ivr, envois[0].Op);
            Assert.Equal(2L, Var(envois[0].Corps, 2));
            Assert.Equal(Op.Ivk, envois[1].Op);
            Assert.Equal(8L, Var(Sous(envois[1].Corps, 2), 2));
        }

        [Fact]
        public void Vider_repond_un_ivr_par_case_et_un_itg_vide_si_rien_n_etait_pose()
        {
            var barre = new Dictionary<int, byte[]> { [7] = new byte[] { 1 }, [2] = new byte[] { 2 } };
            var envois = BarreRaccourcis.Vider(barre, 0);
            Assert.Empty(barre);
            Assert.Equal(new[] { Op.Ivr, Op.Ivr }, envois.Select(x => x.Op));
            Assert.Equal(new[] { 2L, 7L }, envois.Select(x => Var(x.Corps, 2)));
            Assert.Empty(Champs(envois[0].Corps).Where(f => f.FieldNumber == 1));   // barre 0 : f1 absent

            var rien = Assert.Single(BarreRaccourcis.Vider(new Dictionary<int, int>(), 1));
            Assert.Equal(Op.Itg, rien.Op);
            Assert.Equal(1L, Var(rien.Corps, 2));
        }

        [Fact]
        public void Le_poing_part_avec_un_f6_vide_comme_dans_l_itg()
        {
            var r = BarreRaccourcis.RaccourciDeSort(0, FightProtocol.HechizoCuerpoACuerpo);
            Assert.Empty(Sous(r, 6));
            Assert.Empty(Champs(r).Where(f => f.FieldNumber == 2));
        }

        // ─── La barre d'objets : raccourcis gardés tels quels ────────────────────────────────

        [Fact]
        public void Un_raccourci_d_objet_change_de_case_sans_toucher_au_reste()
        {
            byte[] atajo = Pb.New().Var(2, 3).Msg(5, Pb.New().Var(1, 123456).Var(2, 289)).Build();
            byte[] ailleurs = BarraDeObjetos.EnHueco(atajo, 9);
            Assert.Equal(9, BarraDeObjetos.HuecoDe(ailleurs));
            Assert.Equal(Sous(atajo, 5), Sous(ailleurs, 5));
            Assert.Equal(0, BarraDeObjetos.HuecoDe(BarraDeObjetos.EnHueco(atajo, 0)));
            Assert.Empty(Champs(BarraDeObjetos.EnHueco(atajo, 0)).Where(f => f.FieldNumber == 2));
        }

        [Fact]
        public void Les_gestes_sur_la_barre_d_objets_sont_enregistres()
        {
            string? avant = BarraDeObjetos.Base;
            BarraDeObjetos.Base = "Data Source=" + Path.Combine(Path.GetTempPath(), $"barre213-{Guid.NewGuid():N}.db");
            try
            {
                const long perso = 213_001;
                byte[] a = Pb.New().Var(2, 3).Msg(5, Pb.New().Var(1, 111).Var(2, 289)).Build();
                byte[] b = Pb.New().Msg(5, Pb.New().Var(1, 222).Var(2, 16)).Build();   // case 0
                BarraDeObjetos.Guardar(perso, a);
                BarraDeObjetos.Guardar(perso, b);
                var s = Session(213_000, perso);

                // Échange 0 <-> 3.
                var envois = BarreRaccourcis.Appliquer(s, 0,
                    _ => throw new InvalidOperationException("pas la barre de sorts"),
                    d => BarreRaccourcis.Echanger(d, 0, 0, 3, (cas, r) => BarraDeObjetos.EnHueco(r, cas)));
                Assert.Equal(new[] { Op.Ivk, Op.Ivk }, envois.Select(x => x.Op));
                var lu = BarraDeObjetos.PorHueco(perso);
                Assert.Equal(111L, Var(Sous(lu[0], 5), 1));
                Assert.Equal(222L, Var(Sous(lu[3], 5), 1));

                // Retirer la case 3.
                BarreRaccourcis.Appliquer(s, 0, _ => new(), d => BarreRaccourcis.Retirer(d, 0, 3));
                Assert.Equal(new[] { 0 }, BarraDeObjetos.PorHueco(perso).Keys);

                // Vider.
                BarreRaccourcis.Appliquer(s, 0, _ => new(), d => BarreRaccourcis.Vider(d, 0));
                Assert.Empty(BarraDeObjetos.PorHueco(perso));
            }
            finally { BarraDeObjetos.Base = avant; }
        }

        // ─── La barre de sorts : un sort retiré ne revient pas tout seul ─────────────────────

        [Fact]
        public void Un_sort_retire_reste_appris_mais_n_est_plus_place_tout_seul()
        {
            var known = new[] { new SpellTable.KnownSpell(1, 101, 1), new SpellTable.KnownSpell(2, 202, 1) };
            var layout = FightSpellLayout.Build(known, new Dictionary<int, int> { [3] = 202 }, new[] { 101 });

            Assert.Contains((101, 1), layout.Spells);
            Assert.DoesNotContain(layout.Bar, b => b.Spell == 101);
            Assert.Contains((3, 202), layout.Bar);
            Assert.Contains((0, FightProtocol.HechizoCuerpoACuerpo), layout.Bar);   // le poing revient toujours
        }

        [Fact]
        public void Les_sorts_retires_vivent_sur_des_cles_negatives_et_reviennent_quand_on_les_repose()
        {
            var s = Session(213_100, 0);
            using (SessionContext.Push(s))
            {
                SpellChoices.PutInBar(1, 101);
                SpellChoices.PutInBar(2, 202);

                // Poser 303 sur la case 1 : 101 n'est plus nulle part, il devient « retiré ».
                SpellChoices.Placer(1, 303);
                Assert.Contains(101, SpellChoices.Caches);
                Assert.Equal(new[] { 1, 2 }, SpellChoices.Bar.Keys.OrderBy(k => k));
                Assert.DoesNotContain(SpellChoices.Bar.Keys, k => k < 0);
                Assert.Empty(SpellChoices.SlotsHolding(101));

                // Le reposer le rend à la barre.
                SpellChoices.Placer(5, 101);
                Assert.DoesNotContain(101, SpellChoices.Caches);
                Assert.Equal(new[] { 5 }, SpellChoices.SlotsHolding(101));

                // Un sort encore posé ailleurs n'est pas « retiré ».
                SpellChoices.PutInBar(6, 202);
                SpellChoices.Placer(2, 404);
                Assert.DoesNotContain(202, SpellChoices.Caches);

                // Le poing n'est jamais « retiré ».
                SpellChoices.Cacher(FightProtocol.HechizoCuerpoACuerpo);
                Assert.DoesNotContain(FightProtocol.HechizoCuerpoACuerpo, SpellChoices.Caches);
            }
        }

        // ─── La fiche du joueur ──────────────────────────────────────────────────────────────

        private static DatabaseManager.DbCharacter Perso() => new()
        {
            Id = 213_555, AccountId = 77, Name = "Lyra", Breed = 8, Sex = 1, Level = 142, LookHex = "",
            LastConnection = "2026-11-20T18:30:00.0000000Z",
        };

        [Fact]
        public void La_fiche_part_en_lad_f2_avec_les_champs_que_lit_PlayerInfoBase()
        {
            var aspect = Pb.New().Var(2, 1).Build();
            var f = FicheDuJoueur.Composer(Perso(), _ => true, true, aspect, false, DateTime.Now);
            var lad = FicheDuJoueur.Corps(f);

            var kzy = Sous(lad, 2);
            Assert.DoesNotContain(Champs(lad), c => c.FieldNumber == 1);
            Assert.Equal(new byte[] { 0 }, Sous(kzy, 1));                       // vues : General seule (packed)
            Assert.Equal(213_555L, Var(kzy, 2));
            string date = Encoding.UTF8.GetString(Sous(kzy, 3));
            Assert.True(DateTime.TryParse(date, out _));                          // le jeu fait DateTime.Parse
            var kzu = Sous(kzy, 4);
            Assert.Equal(8L, Var(kzu, 3));                                        // classe
            Assert.Equal(1L, Var(kzu, 6));                                        // en ligne
            Assert.Equal(142L, Var(kzu, 7));                                      // niveau
            Assert.Equal(1L, Var(kzu, 10));                                       // sexe (0 = homme)
            Assert.Equal("Lyra", Encoding.UTF8.GetString(Sous(kzu, 11)));
            Assert.Equal(aspect, Sous(kzu, 8));
            Assert.Equal(aspect, Sous(kzu, 14));
        }

        [Fact]
        public void La_confidentialite_cache_niveau_presence_et_onglet_equipement()
        {
            // Bloc « personnage » caché : ni niveau ni présence.
            var cache = FicheDuJoueur.Composer(Perso(), b => b != BlocsProfil.Personnage, true, Array.Empty<byte>(), true, DateTime.Now);
            Assert.Equal(0, cache.Niveau);
            Assert.False(cache.EnLigne);
            Assert.Equal("Lyra", cache.Nom);
            Assert.Equal(8, cache.Classe);

            // L'onglet Équipement : réglage ouvert ET bloc visible.
            Assert.Equal(new[] { 0, 1 }, FicheDuJoueur.Composer(Perso(), _ => true, false, Array.Empty<byte>(), true, DateTime.Now).Vues);
            Assert.Equal(new[] { 0 }, FicheDuJoueur.Composer(Perso(), _ => true, false, Array.Empty<byte>(), false, DateTime.Now).Vues);
            Assert.Equal(new[] { 0 }, FicheDuJoueur.Composer(Perso(), b => b != BlocsProfil.Equipement, false, Array.Empty<byte>(), true, DateTime.Now).Vues);

            // Par défaut (réglages de départ du profil), un inconnu voit le personnage, pas l'équipement.
            Assert.True(MagasinProfil.Voit(ReglagesProfil.DefautsDeDepart[BlocsProfil.Personnage], Relation.Inconnu));
            Assert.False(MagasinProfil.Voit(ReglagesProfil.DefautsDeDepart[BlocsProfil.Equipement], Relation.Inconnu));
        }

        [Fact]
        public void Le_proprietaire_voit_toute_sa_fiche()
        {
            var voit = FicheDuJoueur.Visibilite(Perso(), 77);
            Assert.True(voit(BlocsProfil.Personnage));
            Assert.True(voit(BlocsProfil.Equipement));
        }

        [Fact]
        public void Une_fiche_introuvable_repond_lad_f1_et_la_date_n_est_jamais_vide()
        {
            var lad = FicheDuJoueur.Erreur(0);
            var f1 = Assert.Single(Champs(lad));
            Assert.Equal((1, 2), (f1.FieldNumber, f1.WireType));                // oneof f1 présent, même vide
            Assert.Equal(2L, Var(Sous(FicheDuJoueur.Erreur(2), 1), 1));

            var repli = new DateTime(2026, 11, 24, 10, 0, 0);
            Assert.Equal("2026-11-24T10:00:00", FicheDuJoueur.Date("", repli));
            Assert.Equal("2026-11-24T10:00:00", FicheDuJoueur.Date(null, repli));
            Assert.StartsWith("2026-11-20T", FicheDuJoueur.Date("2026-11-20T18:30:00.0000000Z", repli));
        }

        [Fact]
        public void La_demande_kxh_donne_le_personnage_et_la_reponse_reprend_son_identifiant()
        {
            byte[] kxh = Pb.New().Var(1, 1).Var(2, 213_555).Build();
            byte[] trame = Demande(Op.Kxh, kxh, 42);
            Assert.Equal(213_555L, FicheDuJoueur.PersonnageDemande(ConnectionProtocol.ReadPayload(trame, Op.Kxh)));
            long id = ConnectionProtocol.RequestId(trame);
            Assert.Equal(42L, id);

            var reponse = ConnectionProtocol.Answer(Op.Lad, FicheDuJoueur.Erreur(0), id);
            var f3 = Sous(reponse, 3);                                            // f3 : une réponse
            Assert.Equal(42L, Var(f3, 2));
            Assert.Contains("type.ankama.com/lad", Encoding.ASCII.GetString(Sous(f3, 1)));
        }

        // ─── L'appel du groupe (inq) ─────────────────────────────────────────────────────────

        [Fact]
        public void La_reponse_inq_se_lit_donjon_appelant_accepte()
        {
            Assert.Equal((12, 990L, true), RoutesAppelDuGroupe.Lire(Pb.New().Var(1, 12).Var(2, 990).Var(3, 1).Build()));
            Assert.Equal((12, 990L, false), RoutesAppelDuGroupe.Lire(Pb.New().Var(1, 12).Var(2, 990).Build()));   // faux ne voyage pas
        }

        // ─── Les routes ──────────────────────────────────────────────────────────────────────

        [Fact]
        public void Les_cinq_messages_ont_leur_route_et_iur_n_en_a_pas()
        {
            var routes = Aiguillage.RoutesDeclarees(typeof(Aiguillage).Assembly).ToList();
            foreach (var op in new[] { Op.Iul, Op.Iuv, Op.Iuz, Op.Kxh, Op.Inq })
                Assert.Single(routes, r => r.Type == op && r.Prend == null && !r.AncienneChaine);
            Assert.DoesNotContain(routes, r => r.Type == Op.Iur);
            // .venir reste au chat, à côté de la fenêtre.
            var venir = new CommandesAppelDuGroupe().Commandes().Single();
            Assert.Equal(".venir", venir.Fiche.Nom);
        }
    }
}
