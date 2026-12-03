using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Staff;
using Astresang.Server.Handlers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Le coup critique forcé du mode essai (étape D1a-87) : réglage <c>essai.critique_force</c> coupé par défaut et
    /// refusé en production ; quand il est ouvert, tout sort du personnage d'un staff en mode essai sort en critique
    /// (même à 0 % de chance), et seulement lui : ni un autre joueur, ni un monstre, ni hors mode essai, ni réglage
    /// <c>essai.ouvert</c> coupé.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class CritiqueForceTests : IDisposable
    {
        private const long CompteStaff = 601, CompteJoueur = 602;
        private const long PersoStaff = 9101, PersoJoueur = 9102;
        private const int Sort = 12907;   // Arsenic, le sort du cas t6-effets-005

        private readonly ServiceReglages _reglages;

        public CritiqueForceTests()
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

        private void Changer(string cle, bool oui) => Assert.True(_reglages.Changer(cle, oui ? "true" : "false", "test").Ok);

        private void ToutOuvrir()
        {
            Changer(ReglagesModeEssai.Ouvert, true);
            Changer(ReglagesModeEssai.CritiqueForce, true);
        }

        private static Fighter Joueur(long id) => new()
        {
            Id = id, Name = "P" + id, TeamId = 0, CellId = 300, MaxHP = 2000, CurrentHP = 2000, Level = 200, IsMonster = false,
        };

        private static Fighter Monstre(long id) => new()
        {
            Id = id, Name = "M" + id, TeamId = 1, CellId = 301, MaxHP = 1000, CurrentHP = 1000, Level = 200, IsMonster = true,
        };

        private static (List<string> Dits, ContexteCommande C) Contexte(long compte, long perso, string args)
        {
            var dits = new List<string>();
            return (dits, new ContexteCommande(null!, ".essai", args, compte, perso, "fr", t => { dits.Add(t); return Task.CompletedTask; }));
        }

        // ─── Les garde-fous ─────────────────────────────────────────────────

        [Fact]
        public void Le_reglage_est_coupe_par_defaut()
        {
            Assert.False(_reglages.Booleen(ReglagesModeEssai.CritiqueForce));
            Changer(ReglagesModeEssai.Ouvert, true);
            Assert.Equal(ModeEssai.Refus.Aucun, ModeEssai.Mettre(CompteStaff, PersoStaff, true));
            Assert.False(ModeEssai.CritiqueForce(Joueur(PersoStaff)));
            Assert.False(FightHandler.SaleCritico(Joueur(PersoStaff), Sort, 0));
        }

        [Fact]
        public void En_production_le_reglage_ne_peut_pas_s_ouvrir()
        {
            var prod = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Production);
            Assert.False(prod.Changer(ReglagesModeEssai.CritiqueForce, "true", "test").Ok);
            Assert.False(prod.Booleen(ReglagesModeEssai.CritiqueForce));
        }

        [Fact]
        public void Reglage_essai_ouvert_coupe_aucun_critique_force_meme_si_critique_force_est_ouvert()
        {
            ToutOuvrir();
            ModeEssai.Mettre(CompteStaff, PersoStaff, true);
            Changer(ReglagesModeEssai.Ouvert, false);
            Assert.False(ModeEssai.CritiqueForce(Joueur(PersoStaff)));
            Assert.False(FightHandler.SaleCritico(Joueur(PersoStaff), Sort, 0));
        }

        [Fact]
        public void Hors_mode_essai_aucun_critique_force()
        {
            ToutOuvrir();
            Assert.False(ModeEssai.Actif(PersoStaff));
            Assert.False(FightHandler.SaleCritico(Joueur(PersoStaff), Sort, 0));

            ModeEssai.Mettre(CompteStaff, PersoStaff, true);
            ModeEssai.Mettre(CompteStaff, PersoStaff, false);   // « .essai non »
            Assert.False(FightHandler.SaleCritico(Joueur(PersoStaff), Sort, 0));

            ModeEssai.Mettre(CompteStaff, PersoStaff, true);
            ModeEssai.Oublier(PersoStaff);                      // sortie du monde
            Assert.False(FightHandler.SaleCritico(Joueur(PersoStaff), Sort, 0));
        }

        [Fact]
        public void Un_compte_qui_n_est_plus_du_staff_ne_force_plus_rien()
        {
            ToutOuvrir();
            ModeEssai.Mettre(CompteStaff, PersoStaff, true);
            ModeEssai.StaffEssai = _ => false;
            Assert.False(FightHandler.SaleCritico(Joueur(PersoStaff), Sort, 0));
        }

        // ─── Ce qui change, et pour qui ─────────────────────────────────────

        [Fact]
        public void En_mode_essai_tout_sort_du_personnage_sort_en_critique_meme_a_zero_pour_cent()
        {
            ToutOuvrir();
            Assert.Equal(ModeEssai.Refus.Aucun, ModeEssai.Mettre(CompteStaff, PersoStaff, true));
            var moi = Joueur(PersoStaff);
            Assert.True(ModeEssai.CritiqueForce(moi));
            for (int i = 0; i < 50; i++)
                Assert.True(FightHandler.SaleCritico(moi, Sort, 0));
            Assert.True(FightHandler.SaleCritico(moi, Sort, -20));   // des malus de critique n'y changent rien
            Assert.True(FightHandler.SaleCritico(moi, Sort, 100));
        }

        [Fact]
        public void Seulement_lui_ni_un_autre_joueur_ni_un_monstre_ni_une_invocation()
        {
            ToutOuvrir();
            ModeEssai.Mettre(CompteStaff, PersoStaff, true);
            Assert.Equal(ModeEssai.Refus.PasStaff, ModeEssai.Mettre(CompteJoueur, PersoJoueur, true));

            Assert.False(FightHandler.SaleCritico(Joueur(PersoJoueur), Sort, 0));
            Assert.False(FightHandler.SaleCritico(Monstre(-1), Sort, 0));
            // Un monstre (ou une invocation du personnage) qui porterait le même numéro : pas lui.
            Assert.False(FightHandler.SaleCritico(Monstre(PersoStaff), Sort, 0));
            // Les règles normales restent pour les autres : 100 % sort, 0 % ne sort pas.
            Assert.True(FightHandler.SaleCritico(Joueur(PersoJoueur), Sort, 100));
        }

        [Fact]
        public void Couper_le_reglage_vaut_tout_de_suite_meme_en_plein_combat()
        {
            ToutOuvrir();
            ModeEssai.Mettre(CompteStaff, PersoStaff, true);
            var moi = Joueur(PersoStaff);
            Assert.True(FightHandler.SaleCritico(moi, Sort, 0));
            Changer(ReglagesModeEssai.CritiqueForce, false);
            Assert.False(FightHandler.SaleCritico(moi, Sort, 0));
        }

        [Fact]
        public async Task La_commande_essai_previent_du_critique_force_seulement_s_il_est_ouvert()
        {
            Changer(ReglagesModeEssai.Ouvert, true);
            var (dits, c) = Contexte(CompteStaff, PersoStaff, "oui");
            await ModuleModeEssai.EssaiAsync(c);
            Assert.DoesNotContain(TextesModeEssai.GetEn("fr", TextesModeEssai.Critique), dits);

            Changer(ReglagesModeEssai.CritiqueForce, true);
            var (dits2, c2) = Contexte(CompteStaff, PersoStaff, "oui");
            await ModuleModeEssai.EssaiAsync(c2);
            Assert.Contains(TextesModeEssai.GetEn("fr", TextesModeEssai.Critique), dits2);
        }
    }
}
