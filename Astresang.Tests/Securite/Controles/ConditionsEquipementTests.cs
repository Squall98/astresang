using System;
using System.Collections.Generic;
using Astresang.Server.Managers;
using Astresang.Server.Securite.Controles;
using Xunit;
using Carac = Astresang.Server.Network.ConnectionProtocol.Stat;

namespace Astresang.Tests.Securite.Controles
{
    /// <summary>
    /// Étape D1b-259 : les conditions d'équipement que le serveur laissait passer sans les lire (CM, CP, Pk, PZ, PJ,
    /// quêtes, camp, sexe, nom, droits du compte, Ankarton), et la place des compagnons (28).
    /// </summary>
    public class ConditionsEquipementTests
    {
        private static readonly Dictionary<int, long> Rien = new();

        private static bool Accepte(string criteres, int niveau = 200, IReadOnlyDictionary<int, long>? bonus = null,
                                    IReadOnlyCollection<int>? portes = null, ControleEquipement.Faits? faits = null)
            => ControleEquipement.Conditions(criteres,
                ControleEquipement.Lettres(niveau, 1, 0, 0, 0, 0, 0, 0, bonus ?? Rien, portes ?? Array.Empty<int>(),
                                           faits ?? new ControleEquipement.Faits())).Accepte;

        [Fact]
        public void PA_inferieurs_a_12_comptent_la_base_et_l_equipement()
        {
            Assert.True(Accepte("CP<12", bonus: new Dictionary<int, long> { [Carac.ActionPoints] = 4 }));    // 7 + 4 = 11
            Assert.False(Accepte("CP<12", bonus: new Dictionary<int, long> { [Carac.ActionPoints] = 5 }));   // 12
            Assert.True(Accepte("CP<12", niveau: 50, bonus: new Dictionary<int, long> { [Carac.ActionPoints] = 5 })); // 6 + 5
        }

        [Fact]
        public void PM_inferieurs_a_6()
        {
            Assert.True(Accepte("CM<6", bonus: new Dictionary<int, long> { [Carac.MovementPoints] = 2 }));
            Assert.False(Accepte("CM<6", bonus: new Dictionary<int, long> { [Carac.MovementPoints] = 3 }));
            Assert.False(Accepte("CP<12&CM<6&CW>99", bonus: new Dictionary<int, long> { [Carac.Wisdom] = 50 }));
        }

        [Fact]
        public void Trophee_refuse_a_partir_de_3_bonus_de_panoplie()
        {
            // Ankarton (505) : 27265, 27266, 27267, 27268 ; deux panoplies portées à 3 pièces = 4 bonus.
            Assert.True(Accepte("Pk<3", portes: new[] { 27265, 27266, 27267 }));          // 2 bonus
            Assert.False(Accepte("Pk<3", portes: new[] { 27265, 27266, 27267, 27268 }));  // 3 bonus
            Assert.True(Accepte("Pk<3"));
        }

        [Fact]
        public void Ankarton_seulement_avec_l_Ankarton()
        {
            Assert.True(Accepte("OS=505", portes: new[] { 27265, 27266 }));
            Assert.True(Accepte("OS=505"));
            Assert.False(Accepte("OS=505", portes: new[] { 27265, 766 }));
        }

        [Fact]
        public void Abonne_toujours_et_metier_au_niveau()
        {
            var faits = new ControleEquipement.Faits { NiveauMetier = m => m == 24 ? 41 : 10 };
            Assert.True(Accepte("PZ=1", faits: faits));
            Assert.True(Accepte("PJ>2,40|PJ>24,40", faits: faits));
            Assert.False(Accepte("PJ>2,40|PJ>36,40", faits: faits));
        }

        [Fact]
        public void Quete_camp_sexe_nom_kamas()
        {
            var faits = new ControleEquipement.Faits
            {
                Camp = 1, Sexe = 1, Nom = "Essai", Kamas = 100,
                QueteEnCours = q => q == 166, QueteFinie = q => q == 714,
            };
            Assert.True(Accepte("Qa=166", faits: faits));
            Assert.False(Accepte("Qa=167", faits: faits));
            Assert.True(Accepte("PS=1&Qf=714", faits: faits));
            Assert.False(Accepte("PS=0&Qf=714", faits: faits));
            Assert.True(Accepte("Ps=1&Pa>20", faits: faits));    // Pa inconnu : laisse passer
            Assert.False(Accepte("Ps=2&Pa>30", faits: faits));
            Assert.False(Accepte("PN~Silaisie&BI=1", faits: faits));
            Assert.False(Accepte("PK>49999", faits: faits));
        }

        [Fact]
        public void Objets_du_staff_refuses_aux_joueurs()
        {
            Assert.False(Accepte("PX=3|PX=5", faits: new ControleEquipement.Faits { Staff = false }));
            Assert.True(Accepte("PX=3|PX=5", faits: new ControleEquipement.Faits { Staff = true }));
        }

        [Fact]
        public void Ce_qui_reste_inconnu_laisse_passer()
        {
            Assert.True(Accepte("Sc=13"));
            Assert.True(Accepte("BI=1"));
        }

        [Fact]
        public void Le_compagnon_va_en_28_et_seulement_lui()
        {
            Assert.True(ControleEquipement.Poser(28, 169, 14961, Array.Empty<(int, int)>(), enCombat: false).Accepte);
            Assert.False(ControleEquipement.Poser(28, 16, 500, Array.Empty<(int, int)>(), enCombat: false).Accepte);
            Assert.False(ControleEquipement.Poser(6, 169, 14961, Array.Empty<(int, int)>(), enCombat: false).Accepte);
        }
    }
}
