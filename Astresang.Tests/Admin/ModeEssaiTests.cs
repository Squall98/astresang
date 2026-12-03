using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Staff;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Le mode essai du staff (étape D1a-83) : refusé réglage coupé (par défaut, et en production) et hors staff ;
    /// PV et dégâts changés seulement pour le personnage qui l'a mis ; retour à la normale par la commande inverse
    /// ou la sortie du monde.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class ModeEssaiTests : IDisposable
    {
        private const long CompteStaff = 501, CompteJoueur = 502;
        private const long PersoStaff = 9001, PersoJoueur = 9002;

        private readonly ServiceReglages _reglages;

        public ModeEssaiTests()
        {
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            ModeEssai.Vider();
            ModeEssai.StaffEssai = c => c == CompteStaff;
        }

        public void Dispose()
        {
            ModeEssai.Vider();
            ModeEssai.StaffEssai = null;
            ReglagesServeur.Remplacer(null);
        }

        private void Ouvrir(bool oui = true)
            => Assert.True(_reglages.Changer(ReglagesModeEssai.Ouvert, oui ? "true" : "false", "test").Ok);

        private static Fighter Joueur(long id, int team = 0, int cell = 300) => new()
        {
            Id = id, Name = "P" + id, TeamId = team, CellId = cell, MaxHP = 2000, CurrentHP = 2000, Level = 200,
            MaxMP = 6, CurrentMP = 6, IsMonster = false,
        };

        private static Fighter Boss(long id = -1, int cell = 301) => new()
        {
            Id = id, Name = "Boss", TeamId = 1, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 200,
            MaxMP = 6, CurrentMP = 6, IsMonster = true,
        };

        private static SpellEffect Feu(int de) => new() { EffectId = 99, EffectUid = 1, DiceNum = de, TargetMask = "A", Triggers = "I" };

        private static (List<string> Dits, ContexteCommande C) Contexte(long compte, long perso, string args)
        {
            var dits = new List<string>();
            return (dits, new ContexteCommande(null!, ".essai", args, compte, perso, "fr", t => { dits.Add(t); return Task.CompletedTask; }));
        }

        // ─── Les garde-fous ─────────────────────────────────────────────────

        [Fact]
        public void Le_reglage_est_coupe_par_defaut()
            => Assert.False(ModeEssai.Ouvert);

        [Fact]
        public async Task Reglage_coupe_la_commande_est_refusee_meme_au_staff()
        {
            var (dits, c) = Contexte(CompteStaff, PersoStaff, "oui");
            await ModuleModeEssai.EssaiAsync(c);

            Assert.False(ModeEssai.Actif(PersoStaff));
            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.RefusCoupe), Assert.Single(dits));
            var f = Joueur(PersoStaff);
            Assert.False(ModeEssai.Appliquer(f));
            Assert.Equal(2000, f.MaxHP);
            Assert.Equal(100, f.DamageDealtPercent);
        }

        [Fact]
        public async Task Hors_staff_la_commande_est_refusee()
        {
            Ouvrir();
            var (dits, c) = Contexte(CompteJoueur, PersoJoueur, "oui");
            await ModuleModeEssai.EssaiAsync(c);

            Assert.False(ModeEssai.Actif(PersoJoueur));
            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.RefusPasStaff), Assert.Single(dits));
            Assert.Equal(ModeEssai.Refus.PasStaff, ModeEssai.Mettre(0, PersoJoueur, true));
        }

        [Fact]
        public void En_production_le_reglage_ne_peut_pas_s_ouvrir()
        {
            var prod = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Production);
            Assert.False(prod.Changer(ReglagesModeEssai.Ouvert, "true", "test").Ok);
            Assert.False(prod.Booleen(ReglagesModeEssai.Ouvert));
        }

        [Fact]
        public void La_commande_est_inscrite_avec_le_droit_du_staff()
        {
            var c = RegistreCommandesJeu.Trouver(".essai");
            Assert.NotNull(c);
            Assert.Equal(ModuleModeEssai.Droit, c!.Droit);
            foreach (string alias in new[] { ".prueba", ".testmode", ".modeessai" })
                Assert.Same(c, RegistreCommandesJeu.Trouver(alias));
        }

        // ─── Ce qui change, et pour qui ─────────────────────────────────────

        [Fact]
        public async Task Le_staff_en_mode_essai_a_les_pv_et_les_degats_du_reglage_et_personne_d_autre()
        {
            Ouvrir();
            var (dits, c) = Contexte(CompteStaff, PersoStaff, "oui");
            await ModuleModeEssai.EssaiAsync(c);
            Assert.True(ModeEssai.Actif(PersoStaff));
            Assert.Contains("100000", Assert.Single(dits));

            var moi = Joueur(PersoStaff);
            var autre = Joueur(PersoJoueur);
            var boss = Boss();
            Assert.True(ModeEssai.Appliquer(moi));
            Assert.False(ModeEssai.Appliquer(autre));
            Assert.False(ModeEssai.Appliquer(boss));

            Assert.Equal((int)ReglagesModeEssai.PvDeDepart, moi.MaxHP);
            Assert.Equal((int)ReglagesModeEssai.PvDeDepart, moi.CurrentHP);
            Assert.Equal((int)ReglagesModeEssai.DegatsDeDepart, moi.DamageDealtPercent);
            Assert.Equal((2000, 2000, 100), (autre.MaxHP, autre.CurrentHP, autre.DamageDealtPercent));
            Assert.Equal((1000, 1000, 100), (boss.MaxHP, boss.CurrentHP, boss.DamageDealtPercent));
            Assert.True(ModeEssai.Renforce(PersoStaff));
            Assert.False(ModeEssai.Renforce(PersoJoueur));
        }

        [Fact]
        public void Les_valeurs_viennent_du_reglage()
        {
            Ouvrir();
            Assert.True(_reglages.Changer(ReglagesModeEssai.Pv, "250000", "test").Ok);
            Assert.True(_reglages.Changer(ReglagesModeEssai.DegatsPourcent, "0", "test").Ok);
            Assert.Equal(ModeEssai.Refus.Aucun, ModeEssai.Mettre(CompteStaff, PersoStaff, true));

            var moi = Joueur(PersoStaff);
            ModeEssai.Appliquer(moi);
            Assert.Equal((250000, 250000, 0), (moi.MaxHP, moi.CurrentHP, moi.DamageDealtPercent));
        }

        [Fact]
        public async Task En_combat_il_encaisse_sans_mourir_et_frappe_peu_les_autres_frappent_normalement()
        {
            Ouvrir();
            Assert.True(_reglages.Changer(ReglagesModeEssai.DegatsPourcent, "10", "test").Ok);
            ModeEssai.Mettre(CompteStaff, PersoStaff, true);

            var fight = new FightInstance(1, 1);
            var boss = Boss();
            var moi = Joueur(PersoStaff, cell: 302);
            var autre = Joueur(PersoJoueur, cell: 303);
            fight.AddOpponent(boss); fight.AddPlayer(moi); fight.AddPlayer(autre);
            ModeEssai.Appliquer(moi);
            ModeEssai.Appliquer(autre);

            // Le boss frappe les deux joueurs pareil : le joueur en mode essai a bien plus de vie.
            await FightHandler.UnGolpeAsync(null, fight, boss, 161, Feu(1500), 2, moi, 1500, 0, false);
            await FightHandler.UnGolpeAsync(null, fight, boss, 161, Feu(1500), 2, autre, 1500, 0, false);
            Assert.True(moi.IsAlive);
            Assert.Equal(100000 - 1500, moi.CurrentHP);
            Assert.Equal(500, autre.CurrentHP);

            // Le joueur en mode essai fait 10 % de ses dégâts ; l'autre, tous.
            await FightHandler.UnGolpeAsync(null, fight, moi, 161, Feu(50), 2, boss, 50, 0, false);
            Assert.Equal(995, boss.CurrentHP);
            await FightHandler.UnGolpeAsync(null, fight, autre, 161, Feu(50), 2, boss, 50, 0, false);
            Assert.Equal(945, boss.CurrentHP);
        }

        // ─── Le retour à la normale ─────────────────────────────────────────

        [Fact]
        public async Task La_commande_inverse_rend_le_personnage_normal()
        {
            Ouvrir();
            ModeEssai.Mettre(CompteStaff, PersoStaff, true);
            Assert.True(ModeEssai.Appliquer(Joueur(PersoStaff)));

            var (dits, c) = Contexte(CompteStaff, PersoStaff, "non");
            await ModuleModeEssai.EssaiAsync(c);
            Assert.False(ModeEssai.Actif(PersoStaff));
            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.Desactive), dits[0]);

            var f = Joueur(PersoStaff);
            Assert.False(ModeEssai.Appliquer(f));
            Assert.Equal((2000, 2000, 100), (f.MaxHP, f.CurrentHP, f.DamageDealtPercent));
            Assert.False(ModeEssai.Renforce(PersoStaff));
        }

        [Fact]
        public async Task Sans_mot_la_commande_bascule()
        {
            Ouvrir();
            await ModuleModeEssai.EssaiAsync(Contexte(CompteStaff, PersoStaff, "").C);
            Assert.True(ModeEssai.Actif(PersoStaff));
            await ModuleModeEssai.EssaiAsync(Contexte(CompteStaff, PersoStaff, "").C);
            Assert.False(ModeEssai.Actif(PersoStaff));
        }

        [Fact]
        public void La_sortie_du_monde_ou_le_reglage_coupe_ensuite_rendent_les_combats_normaux()
        {
            Ouvrir();
            ModeEssai.Mettre(CompteStaff, PersoStaff, true);
            Ouvrir(false);
            var f = Joueur(PersoStaff);
            Assert.False(ModeEssai.Appliquer(f));
            Assert.Equal(2000, f.MaxHP);

            Ouvrir();
            ModeEssai.Oublier(PersoStaff);   // ce que fait la sortie du monde (ModuleModeEssai)
            Assert.False(ModeEssai.Actif(PersoStaff));
            Assert.False(ModeEssai.Appliquer(Joueur(PersoStaff)));
        }

        // ─── Les textes ─────────────────────────────────────────────────────

        [Fact]
        public void Le_fichier_de_textes_a_chaque_cle_en_trois_langues()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(d!.FullName, "datos", TextesModeEssai.Fichier)));
            foreach (string langue in new[] { "fr", "es", "en" })
            {
                var l = doc.RootElement.GetProperty(langue);
                foreach (string cle in TextesModeEssai.Cles)
                {
                    if (langue != "fr" && cle is TextesModeEssai.Nom or TextesModeEssai.Alias
                            or TextesModeEssai.LancerNom or TextesModeEssai.LancerAlias or TextesModeEssai.LancerMotsMoi
                            or TextesModeEssai.PlacerNom or TextesModeEssai.PlacerAlias)
                        continue;   // les noms et les mots : du français
                    Assert.True(l.TryGetProperty(cle, out _), $"{langue} : il manque {cle}");
                }
            }
        }
    }
}
