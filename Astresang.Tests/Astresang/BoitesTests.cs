using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Boites;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-27 : les boîtes de rangement (onglets Box1 à Box8 de l'inventaire), avec les messages lus
    /// dans le client 3.6.10.11 (eqs.bbna, bbnd, bbng, bbmu, bbmx ; eqq.bbgq, bbha, bbgr, bbgv, bbgx,
    /// RefreshTagsWhenContentReceived).
    /// </summary>
    [Collection("Boites")]
    public sealed class BoitesTests : IDisposable
    {
        private const long Perso = 990_027_001;
        private const long Autre = 990_027_002;
        private static readonly HashSet<long> Sac = new() { 5001, 5002, 5003 };

        public BoitesTests() => Nettoyer();
        public void Dispose() => Nettoyer();

        private static void Nettoyer()
        {
            foreach (long p in new[] { Perso, Autre })
                foreach (var b in MagasinBoites.De(p)) MagasinBoites.Retirer(p, b.Uuid);
        }

        private static List<ProtoField> Champs(byte[] corps) => ProtoMessage.Parse(corps).Fields.ToList();
        private static string Txt(ProtoField f) => Encoding.UTF8.GetString(f.BytesValue);

        private static string CreerBoite(long perso, string nom, int icone = 3)
        {
            var r = ServiceBoites.Traiter(perso, ServiceBoites.Creer, Pb.New().Str(1, nom).Var(2, icone).Build(), Sac)!.Value;
            Assert.Equal("hlp", r.Op);
            return Txt(Champs(r.Corps).Single(f => f.FieldNumber == 3));
        }

        private static byte[] Hmc(long uid, string uuid) => Pb.New().Var(1, uid).Str(2, uuid).Build();

        [Fact]
        public void Les_messages_sont_ceux_du_client_et_chacun_a_sa_route()
        {
            Assert.Equal(new[] { "hlx", "hme", "hlq", "hmb", "hlz" }, ServiceBoites.Routes.Select(r => r.Op).ToArray());
            Assert.Equal(("hlm", "hlp", "hmd", "hlr", "hly", "hlv"),
                (ServiceBoites.Liste, ServiceBoites.Creee, ServiceBoites.Modifiee, ServiceBoites.Supprimee, ServiceBoites.Rangees, ServiceBoites.Sorties));
        }

        [Fact]
        public void Creer_repond_hlp_avec_l_uuid_en_champ_3_et_garde_nom_et_icone()
        {
            string uuid = CreerBoite(Perso, "  Runes  ", 7);
            var b = MagasinBoites.Une(Perso, uuid)!;
            Assert.Equal("Runes", b.Nom);
            Assert.Equal(7, b.Icone);
            Assert.Equal(0, b.Rang);
        }

        [Fact]
        public void Creer_au_dela_de_8_boites_ou_sans_nom_repond_hlp_vide()
        {
            for (int i = 0; i < 8; i++) CreerBoite(Perso, $"B{i}");
            var trop = ServiceBoites.Traiter(Perso, ServiceBoites.Creer, Pb.New().Str(1, "Neuvième").Build(), Sac)!.Value;
            Assert.Equal("hlp", trop.Op);
            Assert.Empty(trop.Corps);                           // f3 vide : le client oublie sa demande
            Assert.Equal(8, MagasinBoites.De(Perso).Count);

            Nettoyer();
            var vide = ServiceBoites.Traiter(Perso, ServiceBoites.Creer, Pb.New().Str(1, "   ").Build(), Sac)!.Value;
            Assert.Empty(vide.Corps);
            Assert.Empty(MagasinBoites.De(Perso));
        }

        [Fact]
        public void Un_nom_trop_long_est_coupe_a_25_caracteres()
        {
            string uuid = CreerBoite(Perso, new string('x', 40));
            Assert.Equal(25, MagasinBoites.Une(Perso, uuid)!.Nom.Length);
        }

        [Fact]
        public void Sans_icone_la_boite_prend_l_icone_1_du_client()
        {
            var r = ServiceBoites.Traiter(Perso, ServiceBoites.Creer, Pb.New().Str(1, "Sans").Build(), Sac)!.Value;
            string uuid = Txt(Champs(r.Corps).Single());
            Assert.Equal(1, MagasinBoites.Une(Perso, uuid)!.Icone);
        }

        [Fact]
        public void Modifier_change_nom_et_icone_et_repond_hmd_avec_l_uuid()
        {
            string uuid = CreerBoite(Perso, "Runes", 2);
            var hme = Pb.New().Bytes(1, Pb.New().Str(1, uuid).Str(2, "Runes Vi").Var(3, 5).Build()).Build();
            var r = ServiceBoites.Traiter(Perso, ServiceBoites.Modifier, hme, Sac)!.Value;
            Assert.Equal("hmd", r.Op);
            Assert.Equal(uuid, Txt(Champs(r.Corps).Single(f => f.FieldNumber == 1)));
            var b = MagasinBoites.Une(Perso, uuid)!;
            Assert.Equal(("Runes Vi", 5), (b.Nom, b.Icone));
        }

        [Fact]
        public void Modifier_la_boite_d_un_autre_ne_repond_rien_et_ne_change_rien()
        {
            string uuid = CreerBoite(Autre, "A moi");
            var hme = Pb.New().Bytes(1, Pb.New().Str(1, uuid).Str(2, "Volée").Var(3, 5).Build()).Build();
            Assert.Null(ServiceBoites.Traiter(Perso, ServiceBoites.Modifier, hme, Sac));
            Assert.Equal("A moi", MagasinBoites.Une(Autre, uuid)!.Nom);
        }

        [Fact]
        public void Supprimer_repond_hlr_avec_l_uuid_et_vide_si_refuse()
        {
            string uuid = CreerBoite(Perso, "Runes");
            MagasinBoites.Ranger(uuid, new long[] { 5001 });
            var r = ServiceBoites.Traiter(Perso, ServiceBoites.Supprimer, Pb.New().Str(1, uuid).Build(), Sac)!.Value;
            Assert.Equal("hlr", r.Op);
            Assert.Equal(uuid, Txt(Champs(r.Corps).Single()));
            Assert.Empty(MagasinBoites.De(Perso));

            string autre = CreerBoite(Autre, "Pas à toi");
            var non = ServiceBoites.Traiter(Perso, ServiceBoites.Supprimer, Pb.New().Str(1, autre).Build(), Sac)!.Value;
            Assert.Empty(non.Corps);
            Assert.NotNull(MagasinBoites.Une(Autre, autre));
        }

        [Fact]
        public void Ranger_repond_hly_f3_avec_les_seuls_objets_du_sac()
        {
            string uuid = CreerBoite(Perso, "Runes");
            var hmb = Pb.New().Bytes(1, Hmc(5001, uuid)).Bytes(1, Hmc(5002, uuid)).Bytes(1, Hmc(9999, uuid)).Build();
            var r = ServiceBoites.Traiter(Perso, ServiceBoites.Ranger, hmb, Sac)!.Value;
            Assert.Equal("hly", r.Op);
            Assert.Equal(new long[] { 5001, 5002 }, Champs(r.Corps).Where(f => f.FieldNumber == 3).Select(f => (long)f.VarIntValue).ToArray());
            Assert.Equal(new long[] { 5001, 5002 }, MagasinBoites.Une(Perso, uuid)!.Objets.ToArray());
        }

        [Fact]
        public void Ranger_dans_la_boite_d_un_autre_ne_range_rien_mais_repond_quand_meme()
        {
            string autre = CreerBoite(Autre, "Pas à toi");
            var r = ServiceBoites.Traiter(Perso, ServiceBoites.Ranger, Pb.New().Bytes(1, Hmc(5001, autre)).Build(), Sac)!.Value;
            Assert.Equal("hly", r.Op);
            Assert.Empty(r.Corps);                              // le client libère sa demande
            Assert.Empty(MagasinBoites.Une(Autre, autre)!.Objets);
        }

        [Fact]
        public void Sortir_lit_le_champ_2_de_hlz_et_repond_hlv_f1()
        {
            string uuid = CreerBoite(Perso, "Runes");
            MagasinBoites.Ranger(uuid, new long[] { 5001, 5002 });
            var hlz = Pb.New().Bytes(2, Hmc(5001, uuid)).Build();
            var r = ServiceBoites.Traiter(Perso, ServiceBoites.Sortir, hlz, Sac)!.Value;
            Assert.Equal("hlv", r.Op);
            Assert.Equal(5001L, (long)Champs(r.Corps).Single(f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal(new long[] { 5002 }, MagasinBoites.Une(Perso, uuid)!.Objets.ToArray());
        }

        [Fact]
        public void La_liste_hlm_garde_les_boites_d_une_connexion_a_l_autre()
        {
            // Première connexion : l'onglet Runes, avec deux runes.
            string runes = CreerBoite(Perso, "Runes", 4);
            string favoris = CreerBoite(Perso, "Favoris", 2);
            ServiceBoites.Traiter(Perso, ServiceBoites.Ranger, Pb.New().Bytes(1, Hmc(5001, runes)).Bytes(1, Hmc(5003, runes)).Build(), Sac);

            // Reconnexion : ce que le serveur envoie à l'entrée en jeu, relu depuis la base.
            var hlm = ServiceBoites.ListeComplete(MagasinBoites.De(Perso), Sac);
            var hma = Champs(hlm).Where(f => f.FieldNumber == 2).ToList();
            Assert.Equal(2, hma.Count);
            var premier = Champs(hma[0].BytesValue);
            var hls = Champs(premier.Single(f => f.FieldNumber == 2).BytesValue);
            Assert.Equal(runes, Txt(hls.Single(f => f.FieldNumber == 1)));
            Assert.Equal("Runes", Txt(hls.Single(f => f.FieldNumber == 2)));
            Assert.Equal(4UL, (ulong)hls.Single(f => f.FieldNumber == 3).VarIntValue);
            var hlw = Champs(premier.Single(f => f.FieldNumber == 1).BytesValue);
            Assert.Equal(new long[] { 5001, 5003 }, hlw.Select(f => (long)f.VarIntValue).ToArray());
            var hls2 = Champs(Champs(hma[1].BytesValue).Single(f => f.FieldNumber == 2).BytesValue);
            Assert.Equal(favoris, Txt(hls2.Single(f => f.FieldNumber == 1)));   // l'ordre des onglets est gardé
        }

        [Fact]
        public void Un_objet_parti_du_sac_est_oublie_de_sa_boite()
        {
            string uuid = CreerBoite(Perso, "Runes");
            MagasinBoites.Ranger(uuid, new long[] { 5001, 5002 });
            Assert.Equal(1, MagasinBoites.Nettoyer(Perso, new HashSet<long> { 5001 }));
            Assert.Equal(new long[] { 5001 }, MagasinBoites.Une(Perso, uuid)!.Objets.ToArray());
            var hlw = Champs(Champs(Champs(ServiceBoites.ListeComplete(MagasinBoites.De(Perso), new HashSet<long> { 5001 }))
                .Single().BytesValue).Single(f => f.FieldNumber == 1).BytesValue);
            Assert.Single(hlw);
        }

        [Fact]
        public void La_suppression_rend_la_place_et_l_onglet_suivant_vient_apres()
        {
            string a = CreerBoite(Perso, "A");
            CreerBoite(Perso, "B");
            ServiceBoites.Traiter(Perso, ServiceBoites.Supprimer, Pb.New().Str(1, a).Build(), Sac);
            string c = CreerBoite(Perso, "C");
            Assert.Equal(new[] { "B", "C" }, MagasinBoites.De(Perso).Select(b => b.Nom).ToArray());
            Assert.Equal(2, MagasinBoites.Une(Perso, c)!.Rang);
        }

        [Fact]
        public void L_aiguillage_trouve_les_cinq_routes_des_boites()
        {
            Astresang.Server.Ajouts.Commun.Aiguillage.Decouvrir();
            var types = Astresang.Server.Ajouts.Commun.Aiguillage.Toutes().Select(r => r.Type).ToList();
            foreach (var op in new[] { "hlx", "hme", "hlq", "hmb", "hlz" })
                Assert.Single(types, t => t == op);
        }

        [Fact]
        public void Un_message_inconnu_ne_repond_rien()
            => Assert.Null(ServiceBoites.Traiter(Perso, "zzz", null, Sac));
    }
}
