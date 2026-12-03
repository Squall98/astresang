using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Hdv;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Hdv
{
    /// <summary>Étape D1b-12 : l'HDV, ouvrir et lister.</summary>
    [Collection("HdvBase")]
    public sealed class HdvTests
    {
        private static Dictionary<int, List<ProtoField>> Champs(byte[] message)
            => ProtoMessage.Parse(message).Fields.GroupBy(f => f.FieldNumber).ToDictionary(g => g.Key, g => g.ToList());

        private static List<long> Paquet(byte[] octets)
        {
            var valeurs = new List<long>();
            int i = 0;
            while (i < octets.Length)
            {
                long v = 0; int s = 0;
                while (true) { byte b = octets[i++]; v |= (long)(b & 0x7F) << s; if ((b & 0x80) == 0) break; s += 7; }
                valeurs.Add(v);
            }
            return valeurs;
        }

        private static ProtocoleHdv.Descripteur Descripteur()
            => new(515298, 1261, 200, 400, 2f, 1f, 672, new[] { 34, 35 }, HotelsDeVente.Lots);

        [Fact]
        public void Le_descripteur_suit_le_client()
        {
            var kfw = Champs(ProtocoleHdv.Kfw(Descripteur()).Build());
            Assert.Equal(515298, kfw[1][0].VarIntValue);    // id renvoyé dans iov
            Assert.Equal(200, kfw[2][0].VarIntValue);
            Assert.Equal(400, kfw[3][0].VarIntValue);
            Assert.Equal(1261, kfw[4][0].VarIntValue);      // SetAuctionHouseByBidId
            Assert.Equal(5, kfw[5][0].WireType);
            Assert.Equal(2f, BitConverter.ToSingle(BitConverter.GetBytes(kfw[5][0].Fixed32Value)));
            Assert.Equal(672, kfw[6][0].VarIntValue);
            Assert.Equal(1f, BitConverter.ToSingle(BitConverter.GetBytes(kfw[7][0].Fixed32Value)));
            Assert.Equal(new long[] { 34, 35 }, Paquet(kfw[9][0].BytesValue));
            Assert.Equal(new long[] { 1, 10, 100, 1000 }, Paquet(kfw[10][0].BytesValue));
        }

        [Fact]
        public void Achat_et_vente_portent_le_descripteur_a_leur_place()
        {
            var kdw = Champs(ProtocoleHdv.OuvrirAchat(Descripteur()));
            Assert.Single(kdw);
            Assert.True(kdw.ContainsKey(1));

            var offre = new MagasinHdv.Offre(1, 1261, 7, 8, 21000001, 289, 10, 500, "[]", 0, 7200);
            var kby = Champs(ProtocoleHdv.OuvrirVente(Descripteur(), new[] { offre }, 0));
            Assert.Single(kby[1]);
            Assert.True(kby.ContainsKey(3));
            var kbw = Champs(kby[1][0].BytesValue);
            Assert.Equal(500, kbw[3][0].VarIntValue);
            Assert.Equal(7200, kbw[4][0].VarIntValue);       // secondes restantes (D1b-13, vu en jeu)
            var kfa = Champs(kbw[2][0].BytesValue);
            Assert.Equal(21000001, kfa[1][0].VarIntValue);   // uid en f1, gid en f3 (D1b-13, vu en jeu)
            Assert.Equal(289, kfa[3][0].VarIntValue);
            Assert.Equal(10, kfa[4][0].VarIntValue);
        }

        [Fact]
        public void Les_offres_se_regroupent_par_effets_avec_le_meilleur_prix_de_chaque_lot()
        {
            var offres = new[]
            {
                new MagasinHdv.Offre(1, 1261, 1, 1, 100, 289, 1, 50, "[]", 0, 99),
                new MagasinHdv.Offre(2, 1261, 1, 1, 101, 289, 1, 40, "[]", 0, 99),
                new MagasinHdv.Offre(3, 1261, 1, 1, 102, 289, 10, 300, "[]", 0, 99),
                new MagasinHdv.Offre(4, 1261, 1, 1, 103, 289, 1, 900, "[[118, 10, 0, 0]]", 0, 99),
            };
            var groupes = ProtocoleHdv.Regrouper(offres, HotelsDeVente.Lots);
            Assert.Equal(2, groupes.Count);
            Assert.Equal(new long[] { 40, 300, 0, 0 }, groupes[0].Prix);
            Assert.Equal(new long[] { 900, 0, 0, 0 }, groupes[1].Prix);

            var kbt = Champs(ProtocoleHdv.OffresObjet(34, 289, offres, HotelsDeVente.Lots));
            Assert.Equal(34, kbt[1][0].VarIntValue);
            Assert.Equal(289, kbt[2][0].VarIntValue);
            Assert.Equal(2, kbt[3].Count);
            var kbr = Champs(kbt[3][1].BytesValue);
            Assert.Equal(289, kbr[5][0].VarIntValue);
            Assert.Equal(new long[] { 900, 0, 0, 0 }, Paquet(kbr[6][0].BytesValue));
            Assert.True(kbr.ContainsKey(4));                 // l'effet 118 (force)
        }

        [Fact]
        public void La_liste_d_une_categorie_est_kda()
        {
            var kda = Champs(ProtocoleHdv.ObjetsDuType(34, new[] { 289, 400 }));
            Assert.Equal(new long[] { 289, 400 }, Paquet(kda[1][0].BytesValue));
            Assert.Equal(34, kda[2][0].VarIntValue);
        }

        [Fact]
        public void Les_demandes_du_jeu_se_lisent()
        {
            Assert.Equal((34, true), ProtocoleHdv.LireCategorie(Pb.New().Var(2, 1).Var(4, 34).Build()));
            Assert.Equal((289, false), ProtocoleHdv.LireObjet(Pb.New().Var(1, 289).Build()));
            Assert.Equal((6L, 191104004L, 515220L), ProtocoleHdv.LireActionPnj(Pb.New().Var(1, 6).Var(2, 191104004).Var(3, 515220).Build()));
        }

        [Fact]
        public void Les_sept_hdv_du_client_sans_type_partage()
        {
            var ids = HotelsDeVente.ParTypeInteractif.Values.Select(h => h.Id).OrderBy(i => i).ToList();
            Assert.Equal(Enumerable.Range(1261, 7).ToList(), ids);
            var types = HotelsDeVente.ParTypeInteractif.Values.SelectMany(h => h.TypesObjets).ToList();
            Assert.Equal(types.Count, types.Distinct().Count());
            Assert.Equal(1261, HotelsDeVente.QuiVend(34)?.Id);   // céréale → ressources
            Assert.Equal(1264, HotelsDeVente.QuiVend(78)?.Id);   // rune → runes
            Assert.Equal(1262, HotelsDeVente.QuiVend(16)?.Id);   // chapeau → équipements
            // D1b-136 : classement refait depuis le client, rien de ce qui se vendait n'est fermé, sauf 114 et 297.
            Assert.Equal(1266, HotelsDeVente.QuiVend(328)?.Id);  // âme d'archimonstre → âmes
            Assert.Equal(1261, HotelsDeVente.QuiVend(167)?.Id);  // essence de gardien : ressources, comme le client (QUESTIONS.md, point 1)
            Assert.Null(HotelsDeVente.QuiVend(114));             // arme magique : aucun objet échangeable
            Assert.Null(HotelsDeVente.QuiVend(126));             // objet de quête : aucun HDV
        }

        [Fact]
        public void Les_routes_de_l_hdv_sont_dans_l_aiguillage()
        {
            var routes = new RoutesHdv().Messages().Select(r => r.Type).ToList();
            Assert.Equal(new[] { "kdk", "keh", "iov", "kge", "kch", "kbm", "kbz", "kcr", "lar", "kla" }, routes);   // lar : D1b-66
            // kge, kch, kcr et kla sont partagés (banque, échange, mode marchand…) : l'HDV ne les prend que s'il est ouvert.
            Assert.All(new RoutesHdv().Messages().Where(r => r.Type is "kge" or "kch" or "kcr" or "kla"), r => Assert.NotNull(r.Prend));
            Assert.All(new RoutesHdv().Messages(), r => Assert.True(r.DansLeMonde));
        }

        [Fact]
        public void Un_onglet_sans_hdv_ouvert_repart_chez_les_pnj()
        {
            var s = GameSession.SinSocket();
            Assert.False(ServiceHdv.ChangerOngletAsync(null!, s, ServiceHdv.ActionVendre, 1).GetAwaiter().GetResult());
            var etat = ServiceHdv.Etat(s);
            etat.Ouvert = HotelsDeVente.ParId(1261); etat.Element = 515298;
            Assert.False(ServiceHdv.ChangerOngletAsync(null!, s, 3, 515298).GetAwaiter().GetResult());   // parler à un PNJ
            Assert.False(ServiceHdv.ChangerOngletAsync(null!, s, ServiceHdv.ActionVendre, 42).GetAwaiter().GetResult());
            Assert.True(ServiceHdv.EstOuvert(s));
        }

        [Fact]
        public void Le_magasin_liste_par_type_sans_les_offres_expirees()
        {
            string chemin = Path.Combine(Path.GetTempPath(), $"hdv-{Guid.NewGuid():N}.db");
            var avant = MagasinHdv.Chaine;
            try
            {
                string chaine = new SqliteConnectionStringBuilder { DataSource = chemin, Pooling = false }.ToString();
                using (var c = new SqliteConnection(chaine))
                {
                    c.Open();
                    using var cmd = c.CreateCommand();
                    cmd.CommandText = "CREATE TABLE ItemTemplates (Id INTEGER PRIMARY KEY, NameId INTEGER, Type INTEGER, Data TEXT);" +
                                      "INSERT INTO ItemTemplates VALUES (289, 0, 34, '{}'), (400, 0, 34, '{}'), (16000, 0, 16, '{}');";
                    cmd.ExecuteNonQuery();
                }
                MagasinHdv.Chaine = () => chaine;
                MagasinHdv.Ajouter(new MagasinHdv.Offre(0, 1261, 1, 1, 10, 289, 1, 60, "[]", 0, 1000));
                MagasinHdv.Ajouter(new MagasinHdv.Offre(0, 1261, 1, 1, 11, 289, 1, 40, "[]", 0, 1000));
                MagasinHdv.Ajouter(new MagasinHdv.Offre(0, 1261, 2, 2, 12, 400, 1, 40, "[]", 0, 50));    // expirée à 100
                MagasinHdv.Ajouter(new MagasinHdv.Offre(0, 1262, 2, 2, 13, 16000, 1, 40, "[]", 0, 1000));

                Assert.Equal(new[] { 289 }, MagasinHdv.ObjetsEnVente(1261, 34, 100));
                Assert.Empty(MagasinHdv.ObjetsEnVente(1261, 16, 100));
                Assert.Equal(new long[] { 40, 60 }, MagasinHdv.OffresDe(1261, 289, 100).Select(o => o.Prix));
                Assert.Single(MagasinHdv.OffresDuCompte(1261, 2));                               // expirée comprise
                Assert.Equal(34, MagasinHdv.TypeDe(400));
            }
            finally
            {
                MagasinHdv.Chaine = avant;
                SqliteConnection.ClearAllPools();
                try { File.Delete(chemin); } catch { }
            }
        }
    }
}
