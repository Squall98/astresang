using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Ajouts.Transformations;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Transformations
{
    /// <summary>Étape D1b-288 : les règles pures des potions de transformation.</summary>
    public sealed class ReglesTransformationTests
    {
        private static readonly LigneModele Abraknyde = new(197, 47, 5, 2);        // 1722, sans durée
        private static readonly LigneModele Tofu = new(197, 794, 5, 0);            // 8170
        private static readonly LigneModele UnCombat = new(811, 0, 0, 1);
        private static readonly LigneModele TroisCombats = new(811, 0, 0, 3);      // 17811
        private static readonly LigneModele Jour = new(2833, 0, 0, 1440);          // 12588

        [Fact]
        public void Sans_duree_dure_le_nombre_de_combats_par_defaut()
        {
            var e = ReglesTransformation.Nouveau(7, 1722, new[] { Abraknyde }, 1000, 1);
            Assert.Equal(1, e.Combats);
            Assert.Equal(0, e.Fin);
            Assert.Equal(1722, e.Objet);
        }

        [Fact]
        public void L_effet_811_donne_les_combats_et_2833_l_echeance()
        {
            var e = ReglesTransformation.Nouveau(7, 17811, new[] { new LigneModele(197, 4391, 1, 0), TroisCombats }, 1000, 1);
            Assert.Equal(3, e.Combats);
            var j = ReglesTransformation.Nouveau(7, 12588, new[] { Jour, new LigneModele(146, 0, 0, 204) }, 1000, 1);
            Assert.False(j.ALimiteDeCombats);
            Assert.Equal(1000 + 1440 * 60, j.Fin);
            Assert.True(j.Expiree(1000 + 1440 * 60));
            Assert.False(j.Expiree(1000 + 1440 * 60 - 1));
        }

        [Fact]
        public void Le_monstre_vient_du_DiceNum_du_modele()
        {
            Assert.Equal(47, ReglesTransformation.MonstreDe(new[] { Abraknyde }));
            Assert.Equal(794, ReglesTransformation.MonstreDe(new[] { Tofu, UnCombat }));
            Assert.Equal(0, ReglesTransformation.MonstreDe(new[] { UnCombat }));
        }

        [Fact]
        public void Un_combat_de_moins_puis_la_fin()
        {
            var e = new EtatTransformation(7, 17811, 4391, 0, 0, "", 3, 0, 0);
            var a = ReglesTransformation.ApresCombat(e)!;
            Assert.Equal(2, a.Combats);
            var b = ReglesTransformation.ApresCombat(a)!;
            Assert.Null(ReglesTransformation.ApresCombat(b));
            var sansLimite = e with { Combats = -1 };
            Assert.Same(sansLimite, ReglesTransformation.ApresCombat(sansLimite));
        }

        [Fact]
        public void Les_valeurs_205_sont_gardees_dans_l_ordre()
        {
            var l = new[] { new LigneModele(205, 2, 0, 0), new LigneModele(205, 4, 0, 0), new LigneModele(149, 0, 0, 2913), new LigneModele(205, 38, 0, 0) };
            Assert.Equal("2,4,38", ReglesTransformation.Restrictions(l));
        }
    }

    /// <summary>Étape D1b-288 : l'apparence du monstre au format du bloc d'aspect.</summary>
    public sealed class AspectTransformationTests
    {
        private static Dictionary<int, List<ProtoField>> Champs(byte[] b)
            => ProtoMessage.Parse(b).Fields.GroupBy(f => f.FieldNumber).ToDictionary(g => g.Key, g => g.ToList());

        private static List<long> Paquet(ProtoField f)
        {
            var l = new List<long>();
            int i = 0;
            var o = f.BytesValue;
            while (i < o.Length)
            {
                long v = 0; int s = 0;
                while (true) { byte x = o[i++]; v |= (long)(x & 0x7F) << s; if ((x & 0x80) == 0) break; s += 7; }
                l.Add(v);
            }
            return l;
        }

        [Fact]
        public void Un_nombre_seul_est_l_os()
        {
            var c = Champs(AspectTransformation.DuMonstre("{279}")!);
            Assert.Equal(3, c[2][0].VarIntValue);
            Assert.Equal(279, c[3][0].VarIntValue);
            Assert.False(c.ContainsKey(5));
            Assert.False(c.ContainsKey(6));
        }

        [Fact]
        public void Os_peaux_couleurs_et_echelle()
        {
            var c = Champs(AspectTransformation.DuMonstre("{1|3252,3284||40}")!);
            Assert.Equal(1, c[3][0].VarIntValue);
            Assert.Equal(new long[] { 3252, 3284 }, Paquet(c[6][0]));
            Assert.Equal(new long[] { 40 }, Paquet(c[5][0]));

            var d = Champs(AspectTransformation.DuMonstre("{346||3=15174155,2=6566934|110}")!);
            Assert.Equal(new long[] { (2L << 24) | 6566934, (3L << 24) | 15174155 }, Paquet(d[1][0]));
            Assert.Equal(new long[] { 110 }, Paquet(d[5][0]));
        }

        [Fact]
        public void Une_chaine_sans_os_ne_donne_rien()
        {
            Assert.Null(AspectTransformation.DuMonstre(null));
            Assert.Null(AspectTransformation.DuMonstre("{}"));
            Assert.Null(AspectTransformation.DuMonstre("{abc}"));
        }

        [Fact]
        public void L_apparence_remplace_les_os_de_la_racine_et_garde_le_reste()
        {
            byte[] normal = Pb.New().Packed(1, new long[] { 0x01112233 }).Var(2, 3).Var(3, 1).Packed(6, new long[] { 10, 2172 }).Build();
            var e = new EtatTransformation(7, 8593, 0, 2913, 0, "", 1, 0, 0);
            var c = Champs(AspectTransformation.Appliquer(e, normal, _ => null, a => a == 2913 ? 1234 : 0));
            Assert.Equal(1234, c[3][0].VarIntValue);
            Assert.Equal(new long[] { 10, 2172 }, Paquet(c[6][0]));

            var monstre = new EtatTransformation(7, 1722, 47, 0, 0, "", 1, 0, 0);
            var m = Champs(AspectTransformation.Appliquer(monstre, normal, id => id == 47 ? "{279}" : null, _ => 0));
            Assert.Equal(279, m[3][0].VarIntValue);
            Assert.False(m.ContainsKey(6));

            var paroles = new EtatTransformation(7, 10674, 0, 0, 204, "", 1, 0, 0);
            Assert.Same(normal, AspectTransformation.Appliquer(paroles, normal, _ => null, _ => 0));
        }

        [Fact]
        public void L_apparence_connue_en_entier_donne_tout_l_aspect_D1b_288b()
        {
            byte[] normal = Pb.New().Var(2, 3).Var(3, 1).Packed(6, new long[] { 10, 2172 }).Build();
            var e = new EtatTransformation(7, 8593, 0, 2913, 0, "", 1, 0, 0);
            var c = Champs(AspectTransformation.Appliquer(e, normal, _ => null, _ => 357, a => a == 2913 ? "{357|||120}" : null));
            Assert.Equal(357, c[3][0].VarIntValue);
            Assert.False(c.ContainsKey(6));
            Assert.Equal(new long[] { 120 }, Paquet(c[5][0]));
        }
    }

    /// <summary>Lot D1b-288b : les apparences 149 ajoutées au catalogue et l'infobulle de l'effet 197.</summary>
    public sealed class CatalogueApparences149Tests
    {
        [Fact]
        public void Le_prince_Wey_2913_a_ses_os_et_son_aspect()
        {
            Assert.Equal(357, Cosmetics.AppearanceBones(2913));
            Assert.Equal("{357}", Cosmetics.AppearanceLook(2913));
            Assert.Equal(279, Cosmetics.AppearanceBones(1186));
        }

        [Fact]
        public void Les_apparences_du_client_ne_changent_pas()
        {
            Assert.Equal(9025, Cosmetics.AppearanceBones(1260));
            Assert.Equal("{276}", Cosmetics.AppearanceLook(654));
            Assert.Equal(0, Cosmetics.AppearanceBones(654));
            Assert.Null(Cosmetics.AppearanceLook(884));
        }

        [Fact]
        public void L_infobulle_de_la_potion_1722_nomme_le_monstre_47()
        {
            Assert.True(DatabaseManager.TryGetItemTemplateEffects(1722, out string effets));
            Assert.Contains("[197,47,0,0]", effets);
        }
    }

    /// <summary>Étape D1b-288 : les parlers de l'effet 146.</summary>
    public sealed class ParolesTransformeesTests
    {
        [Theory]
        [InlineData(101, "Transformation en ardilla", "Trinsfirmitiin in irdilli")]
        [InlineData(102, "Transformation rare", "Twansfowmation wawe")]
        [InlineData(204, "Bonjour toi, ça va ?", "Hmmmmmm Mmm, Mmm Mmm ?")]
        [InlineData(999, "Bonjour", "Bonjour")]
        public void Reecrit_selon_le_parler(int parler, string avant, string apres)
            => Assert.Equal(apres, ParolesTransformees.Reecrire(parler, avant));
    }

    /// <summary>Étape D1b-288 : l'état en base, le décompte des combats, l'échéance et l'apparence de remplacement.</summary>
    [Collection("transformations-en-base")]
    public sealed class ServiceTransformationsTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "transformations-" + Guid.NewGuid().ToString("N"));
        private readonly string _connexion;
        private long _heure = 1_000_000;

        public ServiceTransformationsTests()
        {
            Directory.CreateDirectory(_dossier);
            _connexion = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            using (var c = new SqliteConnection(_connexion))
            {
                c.Open();
                var cmd = c.CreateCommand();
                cmd.CommandText = @"
                    CREATE TABLE ItemTemplates (Id INTEGER PRIMARY KEY, NameId INTEGER, Type INTEGER, Data TEXT);
                    CREATE TABLE ItemEffects (Rid INTEGER, EffectId INTEGER, DiceNum INTEGER, DiceSide INTEGER, Value INTEGER);
                    CREATE TABLE MonsterTemplates (Id INTEGER PRIMARY KEY, NameId INTEGER, Look TEXT, Data TEXT);
                    INSERT INTO ItemTemplates VALUES (1722, 0, 27, '{""possibleEffects"": {""Array"": [{""rid"": 11}]}}');
                    INSERT INTO ItemTemplates VALUES (17811, 0, 27, '{""possibleEffects"": {""Array"": [{""rid"": 21}, {""rid"": 22}]}}');
                    INSERT INTO ItemTemplates VALUES (8593, 0, 27, '{""possibleEffects"": {""Array"": [{""rid"": 31}, {""rid"": 32}]}}');
                    INSERT INTO ItemTemplates VALUES (12588, 0, 28, '{""possibleEffects"": {""Array"": [{""rid"": 41}, {""rid"": 42}]}}');
                    INSERT INTO ItemEffects VALUES (11, 197, 47, 5, 2);
                    INSERT INTO ItemEffects VALUES (21, 197, 4391, 1, 0);
                    INSERT INTO ItemEffects VALUES (22, 811, 0, 0, 3);
                    INSERT INTO ItemEffects VALUES (31, 205, 2, 0, 0);
                    INSERT INTO ItemEffects VALUES (32, 149, 0, 0, 2913);
                    INSERT INTO ItemEffects VALUES (41, 2833, 0, 0, 60);
                    INSERT INTO ItemEffects VALUES (42, 146, 0, 0, 204);
                    INSERT INTO MonsterTemplates VALUES (47, 0, '{279}', '{}');
                    INSERT INTO MonsterTemplates VALUES (4391, 0, '{561|||95}', '{}');";
                cmd.ExecuteNonQuery();
            }
            ServiceTransformations.Vider();
            ServiceTransformations.Chaine = () => _connexion;
            ServiceTransformations.Maintenant = () => _heure;
            ServiceTransformations.CombatsParDefaut = () => 1;
            ServiceTransformations.OsDeLApparence = a => a == 2913 ? 1234 : 0;
            ServiceTransformations.LookDeLApparence = _ => null;
            new MagasinTransformations(_connexion).CreerTable();
        }

        public void Dispose()
        {
            ServiceTransformations.Vider();
            ServiceTransformations.Chaine = () => DatabaseManager.WorldConnectionString;
            ServiceTransformations.Maintenant = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            ServiceTransformations.CombatsParDefaut = () => 1;
            ServiceTransformations.OsDeLApparence = Cosmetics.AppearanceBones;
            ServiceTransformations.LookDeLApparence = Cosmetics.AppearanceLook;
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private static ContexteUsage Usage(int gid) => new(null, null, new Equipment.Item { Uid = 1, Template = gid });

        private static readonly byte[] Normal = Pb.New().Var(2, 3).Var(3, 1).Packed(6, new long[] { 10 }).Build();

        [Fact]
        public void La_potion_1722_prevoit_l_abraknyde_du_modele_et_pas_la_valeur_du_sac()
        {
            // En sac, l'objet n'a gardé que [197, 2, 0, 0] : le monstre se lit sur le modèle.
            var p = EffetsTransformation.PrevoirMonstre(1722, new Equipment.ItemEffect(197, 2, 0, 0));
            Assert.Equal(47, p.Montant);
            Assert.Equal(0, EffetsTransformation.PrevoirMonstre(0, new Equipment.ItemEffect(197, 2, 999, 0)).Montant);
        }

        [Fact]
        public void Transforme_sauvegarde_et_finit_apres_un_combat()
        {
            var c = Usage(1722);
            ServiceTransformations.Poser(c, 500, s => s with { Monstre = 47 });

            ServiceTransformations.Vider();                       // relu en base
            var e = ServiceTransformations.Etat(500)!;
            Assert.Equal(47, e.Monstre);
            Assert.Equal(1, e.Combats);

            var aspect = ServiceTransformations.AspectPour(500, Normal)!;
            Assert.Equal(279, ProtoMessage.Parse(aspect).Fields.First(f => f.FieldNumber == 3).VarIntValue);
            Assert.Null(ServiceTransformations.AspectPour(501, Normal));

            ServiceTransformations.UnCombatDeMoins(500);
            Assert.Null(ServiceTransformations.Etat(500));
            Assert.Null(ServiceTransformations.AspectPour(500, Normal));
            ServiceTransformations.Vider();
            Assert.Null(ServiceTransformations.Etat(500));
        }

        [Fact]
        public void Trois_combats_pour_17811()
        {
            ServiceTransformations.Poser(Usage(17811), 500, s => s with { Monstre = 4391 });
            ServiceTransformations.UnCombatDeMoins(500);
            ServiceTransformations.UnCombatDeMoins(500);
            Assert.Equal(1, ServiceTransformations.Etat(500)!.Combats);
            ServiceTransformations.UnCombatDeMoins(500);
            Assert.Null(ServiceTransformations.Etat(500));
        }

        [Fact]
        public void Les_effets_d_un_meme_usage_s_ajoutent_et_une_nouvelle_potion_remplace()
        {
            var c = Usage(8593);
            ServiceTransformations.Poser(c, 500, s => s with { Restrictions = "2" });
            ServiceTransformations.Poser(c, 500, s => s with { Apparence = 2913 });
            var e = ServiceTransformations.Etat(500)!;
            Assert.Equal(2913, e.Apparence);
            Assert.Equal("2", e.Restrictions);
            Assert.Equal(1234, ProtoMessage.Parse(ServiceTransformations.AspectPour(500, Normal)!).Fields.First(f => f.FieldNumber == 3).VarIntValue);

            ServiceTransformations.Poser(Usage(1722), 500, s => s with { Monstre = 47 });
            var f = ServiceTransformations.Etat(500)!;
            Assert.Equal(47, f.Monstre);
            Assert.Equal(0, f.Apparence);
            Assert.Equal("", f.Restrictions);
        }

        [Fact]
        public void Les_paroles_durent_jusqu_a_l_echeance()
        {
            ServiceTransformations.Poser(Usage(12588), 500, s => s with { Paroles = 204 });
            Assert.Equal("Hmmmmmm", ServiceTransformations.Paroles(500, "Bonjour"));
            Assert.Null(ServiceTransformations.AspectPour(500, Normal));        // rien ne se voit
            ServiceTransformations.UnCombatDeMoins(500);                        // sans limite de combats
            Assert.NotNull(ServiceTransformations.Etat(500));

            _heure += 60 * 60;
            Assert.Equal("Bonjour", ServiceTransformations.Paroles(500, "Bonjour"));
            Assert.Null(ServiceTransformations.Etat(500));
        }

        [Fact]
        public void Le_205_seul_ne_sert_pas()
        {
            Assert.Equal(1, EffetsTransformation.Prevoir205(8593).Montant);
            Assert.Equal(0, EffetsTransformation.Prevoir205(9999).Montant);
            // Apparence 2913 inconnue (absente du catalogue) : 205 ne fait pas partir la potion à lui seul.
            ServiceTransformations.OsDeLApparence = _ => 0;
            Assert.Equal(0, EffetsTransformation.Prevoir205(8593).Montant);
        }

        [Theory]
        [InlineData(2913, 8593, 357)]
        [InlineData(654, 0, 276)]
        public async Task Le_catalogue_permet_de_poser_l_aspect_entier(int apparence, int objet, int os)
        {
            ServiceTransformations.OsDeLApparence = Cosmetics.AppearanceBones;
            ServiceTransformations.LookDeLApparence = Cosmetics.AppearanceLook;
            var effet = new Equipment.ItemEffect(149, apparence, 0, 0);
            var traitement = new EffetsTransformation().Effets().Single(e => e.Effet == 149);
            var etat = new EtatUsage(1, 0, new Dictionary<int, int>(), 0, Modele: objet);
            var prevision = traitement.Prevoir(effet, etat, UsageObjets.TirageAuHasard);
            Assert.Equal(apparence, prevision.Montant);

            var session = GameSession.SinSocket();
            session.State.CharacterId = 500;
            var usage = new ContexteUsage(session, null, new Equipment.Item { Uid = 1, Template = objet });
            await traitement.Appliquer(usage, effet, prevision.Montant);
            var aspect = ProtoMessage.Parse(ServiceTransformations.AspectPour(500, Normal)!).Fields;
            Assert.Equal(os, aspect.Single(f => f.FieldNumber == 3).VarIntValue);
            Assert.DoesNotContain(aspect, f => f.FieldNumber == 6);
        }

        [Fact]
        public void Les_effets_sont_declares_a_l_usage()
        {
            var effets = new EffetsTransformation().Effets().Select(e => e.Effet).ToList();
            Assert.Equal(new[] { 197, 149, 146, 205 }, effets);
        }
    }
}
