using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Alterations;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Alterations
{
    /// <summary>Les altérations (étape D1b-286) : catalogue, magasin, expiration, messages, effets, plafond, commande.</summary>
    [Collection("Altérations")]
    public sealed class AlterationsTests : IDisposable
    {
        // Un numéro que nul autre test n'emploie (D1b-270w) : la fin d'un combat de monstres, dans n'importe quelle
        // classe, décompte les altérations de ses joueurs dans ce magasin branché ici (4242 en était un).
        private const long Perso = 928_604_242;
        private readonly string _dossier;
        private readonly MagasinAlterations _magasin;
        private long _maintenant = 1_800_000_000_000;
        private readonly List<(long Perso, string Op, byte[] Corps)> _envois = new();
        private bool _enJeu = true;
        private string _plafonds = ServiceAlterations.PlafondsDefaut;
        private bool _actif = true;

        public AlterationsTests()
        {
            _dossier = Path.Combine(Path.GetTempPath(), "alterations-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dossier);
            _magasin = MagasinAlterations.Creer($"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False");
            ServiceAlterations.PourLesTests(_magasin, () => _maintenant,
                p => _enJeu ? (op, corps) => { lock (_envois) _envois.Add((p, op, corps)); return Task.CompletedTask; } : null,
                cle => cle == ServiceAlterations.CleActif ? _actif : true,
                cle => cle == ServiceAlterations.ClePlafonds ? _plafonds : "");
            EffetsAlterations.Meta = id => id switch
            {
                118 => (10, 1),   // force
                115 => (18, 1),   // critique
                124 => (12, 1),   // sagesse
                125 => (11, 1),   // vitalité
                169 => (23, -1),  // -PM
                _ => (0, 0),
            };
        }

        public void Dispose()
        {
            EffetsAlterations.Meta = Astresang.Server.DatabaseManager.EffectMeta;
            try { Directory.Delete(_dossier, true); } catch { }
        }

        private List<string> Ops() { lock (_envois) return _envois.Select(e => e.Op).ToList(); }

        // ─── Catalogue ──────────────────────────────────────────────────────────

        [Fact]
        public void Le_catalogue_a_les_520_alterations_et_49_categories_du_client()
        {
            Assert.Equal(520, CatalogueAlterations.Nombre);
            Assert.Equal(49, CatalogueAlterations.NombreCategories);
            var oracle = CatalogueAlterations.De(859)!;
            Assert.Equal(66, oracle.Categorie);
            Assert.Contains(new EffetAlteration(2867, 120, 0, 150), oracle.Effets);
            Assert.Equal(17, CatalogueAlterations.Parent(66));
            Assert.Null(CatalogueAlterations.De(1));
        }

        [Theory]
        [InlineData(427, SorteDuree.Heure, 60)]       // perlequin : Expiration 60 min
        [InlineData(799, SorteDuree.Combats, 30)]     // caramel : 30 combats
        [InlineData(72, SorteDuree.Victoires, 1)]
        [InlineData(71, SorteDuree.Defaites, 1)]
        [InlineData(816, SorteDuree.Heure, 60)]       // D1b-287 : sans effet de durée, celle du bonus d'XP (60 min)
        [InlineData(129, SorteDuree.Heure, 60)]       // chiquette : XP x200 % (60 min)
        [InlineData(885, SorteDuree.Permanente, 0)]   // ni durée ni bonus limité
        public void La_duree_par_defaut_vient_des_effets_du_client(int id, SorteDuree sorte, long valeur)
            => Assert.Equal((sorte, valeur), CatalogueAlterations.DureeParDefaut(CatalogueAlterations.De(id)!));

        // ─── Magasin, messages, expiration ──────────────────────────────────────

        [Fact]
        public void Donner_ecrit_en_base_et_envoie_lzs_avec_l_heure_de_fin()
        {
            var r = ServiceAlterations.Donner(Perso, 427);
            Assert.True(r.Ok);
            var enBase = _magasin.Lire(Perso).Single();
            Assert.Equal(427, enBase.Alteration);
            Assert.Equal(SorteDuree.Heure, enBase.Sorte);
            Assert.Equal(_maintenant + 60 * 60_000L, enBase.Valeur);
            Assert.Equal(new[] { "lzs" }, Ops());

            // f1 { f1 début, f2 427, f3 effet 118 (pas l'expiration), f4 2, f5 fin }
            var lzv = Proto.Champs(Proto.Champs(_envois[0].Corps).Single(c => c.Champ == 1).Octets!);
            Assert.Equal(_maintenant, lzv.Single(c => c.Champ == 1).Valeur);
            Assert.Equal(427, lzv.Single(c => c.Champ == 2).Valeur);
            Assert.Equal(2, lzv.Single(c => c.Champ == 4).Valeur);
            Assert.Equal(_maintenant + 3_600_000, lzv.Single(c => c.Champ == 5).Valeur);
            var effets = lzv.Where(c => c.Champ == 3).Select(c => Proto.Champs(c.Octets!)).ToList();
            Assert.Single(effets);
            Assert.Equal(118, effets[0].Single(c => c.Champ == 11).Valeur);
        }

        [Fact]
        public void Une_alteration_inconnue_ou_coupee_est_refusee()
        {
            Assert.Equal("inconnue", ServiceAlterations.Donner(Perso, 1).Raison);
            _actif = false;
            Assert.Equal("coupees", ServiceAlterations.Donner(Perso, 427).Raison);
            Assert.Empty(_magasin.Lire(Perso));
        }

        [Fact]
        public void L_heure_passee_retire_l_alteration_avec_lzo()
        {
            ServiceAlterations.Donner(Perso, 427, SorteDuree.Heure, 2);
            _maintenant += 60_000;
            Assert.Single(ServiceAlterations.De(Perso));
            _maintenant += 60_000;
            Assert.Empty(ServiceAlterations.De(Perso));
            Assert.Empty(_magasin.Lire(Perso));
            Assert.Equal(new[] { "lzs", "lzo" }, Ops());
        }

        [Fact]
        public void Les_combats_victoires_et_defaites_se_decomptent()
        {
            ServiceAlterations.Donner(Perso, 799, SorteDuree.Combats, 2);
            ServiceAlterations.Donner(Perso, 72, SorteDuree.Victoires, 1);
            ServiceAlterations.Donner(Perso, 71, SorteDuree.Defaites, 1);
            _envois.Clear();

            ServiceAlterations.FinDeCombat(Perso, gagne: false);   // combats 1, défaite finie
            Assert.Equal(1, _magasin.Lire(Perso).Single(a => a.Alteration == 799).Valeur);
            Assert.DoesNotContain(_magasin.Lire(Perso), a => a.Alteration == 71);
            Assert.Equal(new[] { "lzs", "lzo" }, Ops());

            ServiceAlterations.FinDeCombat(Perso, gagne: true);    // combats 0, victoire finie
            Assert.Empty(_magasin.Lire(Perso));
        }

        [Fact]
        public void Le_plafond_de_la_categorie_fait_partir_la_plus_ancienne()
        {
            ServiceAlterations.Donner(Perso, 426);   // perlequin vanille (catégorie 40)
            _maintenant += 1000;
            var r = ServiceAlterations.Donner(Perso, 427);   // perlequin reinette, même catégorie
            Assert.Equal(426, Assert.Single(r.Remplacees).Alteration);
            Assert.Equal(427, Assert.Single(_magasin.Lire(Perso)).Alteration);

            _plafonds = "40:2";
            ServiceAlterations.Donner(Perso, 428);
            Assert.Equal(2, _magasin.Lire(Perso).Count);

            ServiceAlterations.Donner(Perso, 816);   // autre catégorie, sans plafond
            Assert.Equal(3, _magasin.Lire(Perso).Count);
        }

        [Fact]
        public void Le_magasin_garde_les_alterations_hors_ligne_et_les_relit()
        {
            _enJeu = false;
            ServiceAlterations.Donner(Perso, 799);
            Assert.Empty(_envois);
            ServiceAlterations.PourLesTests(_magasin, () => _maintenant, _ => null);   // mémoire vidée : relue en base
            var a = Assert.Single(ServiceAlterations.De(Perso));
            Assert.Equal((SorteDuree.Combats, 30L), (a.Sorte, a.Valeur));
        }

        [Fact]
        public void Le_malus_des_sanctions_passe_par_le_magasin_sans_plafond_ni_decompte()
        {
            ServiceAlterations.Malus(Perso, 94, 10);
            var a = Assert.Single(_magasin.Lire(Perso));
            Assert.Equal((SorteDuree.Victoires, 10L, ServiceAlterations.SourceMalus), (a.Sorte, a.Valeur, a.Source));
            ServiceAlterations.FinDeCombat(Perso, true);
            Assert.Equal(10, _magasin.Lire(Perso).Single().Valeur);
            Assert.Empty(ServiceAlterations.AvecEffets(Perso));
            ServiceAlterations.Malus(Perso, 94, 9);
            Assert.Equal(a.Debut, _magasin.Lire(Perso).Single().Debut);   // même icône, même début
            ServiceAlterations.Malus(Perso, 94, 0);
            Assert.Empty(_magasin.Lire(Perso));
            Assert.Equal("lzo", Ops().Last());
        }

        [Fact]
        public void La_liste_lzp_porte_toutes_les_alterations()
        {
            ServiceAlterations.Donner(Perso, 427);
            ServiceAlterations.Donner(Perso, 816);
            var lzp = Proto.Champs(ProtocoleAlterations.CorpsListe(ServiceAlterations.De(Perso)));
            Assert.Equal(2, lzp.Count(c => c.Champ == 1));
        }

        // ─── Effets ─────────────────────────────────────────────────────────────

        [Fact]
        public void Le_bonus_d_xp_compte_pendant_ses_minutes()
        {
            ServiceAlterations.Donner(Perso, 816);   // Expérience x200 % pendant 60 min
            Assert.Equal(100m, EffetsAlterations.Bonus(GainTaux.Xp, Perso, 0));   // D1b-287 : x200 % = +100 %
            Assert.Equal(0m, EffetsAlterations.Bonus(GainTaux.Butin, Perso, 0));
            _maintenant += 61 * 60_000L;
            Assert.Equal(0m, EffetsAlterations.Bonus(GainTaux.Xp, Perso, 0));
        }

        [Fact]
        public void La_source_des_taux_est_dans_la_couche_personnelle()
        {
            ServiceAlterations.Donner(Perso, 860);   // oracle : butin x150 %
            var s = EffetsAlterations.Source();
            Assert.Equal(CoucheTaux.Personnel, s.Couche);
            Assert.Equal(50m, s.Valeur(GainTaux.Butin, new ContexteTaux { Personnage = Perso }));   // D1b-287 : x150 % = +50 %
            Assert.Equal(0m, s.Valeur(GainTaux.Butin, new ContexteTaux { Personnage = Perso + 1 }));
        }

        [Fact]
        public void Les_caracteristiques_restent_contre_des_monstres_et_sont_reprises_contre_des_joueurs()
        {
            // D1b-287 : le combattant les reçoit de la fiche (GetEquipBonus) ; le début du combat ne les ajoute plus.
            ServiceAlterations.Donner(Perso, 427);   // +50 force
            ServiceAlterations.Donner(Perso, 428);   // +150 vitalité (plafond 40 : 427 part)
            _plafonds = "";
            ServiceAlterations.Donner(Perso, 427);
            Assert.Equal(50, EffetsAlterations.PourLaFiche(Perso, 10));
            Assert.Equal(150, EffetsAlterations.PourLaFiche(Perso, 11));

            var joueur = new Fighter { Id = Perso, IsMonster = false, TeamId = 0, Strength = 150, Vitality = 160, Initiative = 400 };
            joueur.MaxHP = 650; joueur.CurrentHP = 650;
            var monstre = new Fighter { Id = -1, IsMonster = true, TeamId = 1 };
            var combat = new FightInstance(1, 1);
            combat.Azul.Add(joueur); combat.Rojo.Add(monstre);
            EffetsAlterations.AuDebut(combat);
            Assert.Equal((150, 650, 160, 400), (joueur.Strength, joueur.MaxHP, joueur.Vitality, joueur.Initiative));

            var j2 = new Fighter { Id = Perso, IsMonster = false, TeamId = 0, Strength = 150, Vitality = 160, Initiative = 400 };
            j2.MaxHP = 650; j2.CurrentHP = 650;
            var adversaire = new Fighter { Id = 77, IsMonster = false, TeamId = 1 };
            var pvp = new FightInstance(2, 1);
            pvp.Azul.Add(j2); pvp.Rojo.Add(adversaire);
            Assert.True(EffetsAlterations.ContreDesJoueurs(pvp));
            EffetsAlterations.AuDebut(pvp);
            Assert.Equal((100, 500, 10, 350), (j2.Strength, j2.MaxHP, j2.Vitality, j2.Initiative));
        }

        [Fact]
        public void La_fin_d_un_combat_contre_des_monstres_decompte_les_gagnants()
        {
            ServiceAlterations.Donner(Perso, 72, SorteDuree.Victoires, 2);
            var combat = new FightInstance(3, 1);
            combat.Azul.Add(new Fighter { Id = Perso, IsMonster = false, TeamId = 0 });
            combat.Rojo.Add(new Fighter { Id = -1, IsMonster = true, TeamId = 1 });
            EffetsAlterations.AuFin(combat, azulGana: true);
            Assert.Equal(1, _magasin.Lire(Perso).Single().Valeur);
            EffetsAlterations.AuFin(combat, azulGana: false);
            Assert.Equal(1, _magasin.Lire(Perso).Single().Valeur);
        }

        [Fact]
        public void Les_caracteristiques_somment_avec_leur_signe()
        {
            var a = new[] { new AlterationPosee(Perso, 427, 0, SorteDuree.Permanente, 0, "staff"),
                            new AlterationPosee(Perso, 799, 0, SorteDuree.Combats, 3, "staff") };
            var c = EffetsAlterations.Caracteristiques(a);
            Assert.Equal(50, c[10]);
            Assert.Equal(20, c[12]);   // sagesse du caramel
        }

        // ─── Commande ───────────────────────────────────────────────────────────

        [Fact]
        public void La_commande_donne_liste_et_retire()
        {
            Assert.Contains("donnée", CommandeAlteration.Lignes(Perso, "donner 799 3 victoires")[0]);
            Assert.Equal((SorteDuree.Victoires, 3L), (_magasin.Lire(Perso)[0].Sorte, _magasin.Lire(Perso)[0].Valeur));
            Assert.Contains("1 altération", CommandeAlteration.Lignes(Perso, "liste")[0]);
            Assert.Contains("retirée", CommandeAlteration.Lignes(Perso, "retirer 799")[0]);
            Assert.Contains("n'existe pas", CommandeAlteration.Lignes(Perso, "donner 1")[0]);
            Assert.Contains("Syntaxe", CommandeAlteration.Lignes(Perso, "donner 799 3 lunes")[0]);
            Assert.Contains("859", CommandeAlteration.Lignes(Perso, "voir 859")[0]);
        }

        [Theory]
        [InlineData("39:1;40:2", 40, 2)]
        [InlineData("39:1;40:2", 66, 0)]
        [InlineData("x;40:a;41:3", 41, 3)]
        public void Les_plafonds_se_lisent(string texte, int categorie, int attendu)
            => Assert.Equal(attendu, ServiceAlterations.LirePlafonds(texte).GetValueOrDefault(categorie));

        [Fact]
        public void L_expiration_suit_la_regle_du_client()
        {
            Assert.False(new AlterationPosee(1, 1, 0, SorteDuree.Permanente, 0, "").Expiree(long.MaxValue));
            Assert.True(new AlterationPosee(1, 1, 0, SorteDuree.Heure, 1500, "").Expiree(600));
            Assert.False(new AlterationPosee(1, 1, 0, SorteDuree.Heure, 1500, "").Expiree(400));
            Assert.True(new AlterationPosee(1, 1, 0, SorteDuree.Combats, 0, "").Expiree(0));
        }

        /// <summary>Un lecteur de protobuf minimal pour les tests.</summary>
        private static class Proto
        {
            internal sealed record Ch(int Champ, long Valeur, byte[]? Octets);

            internal static List<Ch> Champs(byte[] b)
            {
                var l = new List<Ch>();
                int i = 0;
                while (i < b.Length)
                {
                    long cle = Varint(b, ref i);
                    int champ = (int)(cle >> 3), type = (int)(cle & 7);
                    if (type == 0) l.Add(new Ch(champ, Varint(b, ref i), null));
                    else if (type == 2)
                    {
                        int n = (int)Varint(b, ref i);
                        l.Add(new Ch(champ, 0, b.Skip(i).Take(n).ToArray()));
                        i += n;
                    }
                    else throw new InvalidOperationException("type " + type);
                }
                return l;
            }

            private static long Varint(byte[] b, ref int i)
            {
                long v = 0; int s = 0;
                while (true) { byte x = b[i++]; v |= (long)(x & 0x7f) << s; if ((x & 0x80) == 0) return v; s += 7; }
            }
        }
    }
}
