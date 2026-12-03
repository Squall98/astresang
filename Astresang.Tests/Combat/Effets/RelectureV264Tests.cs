using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-120 : la relecture de la V264 (trois régressions signalées et un point à vérifier). Les
    /// sorts d'essai sont des lignes écrites ici, mises dans le cache des sorts : aucun nombre du catalogue
    /// n'entre dans les attendus.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class RelectureV264Tests : IDisposable
    {
        private const int SortDuPiege = 990101, SortQuiActive = 990102, SortEnGroupes = 990103, SortDuGlyphe = 990104,
                          SortDeLaPhase = 990105, SortQuiRetire = 990106;
        private const int SansEffet = 666;
        private const int Visee = 300;
        private const string Cercle = "C", Point = "P";

        private readonly List<(int, int)> _poses = new();

        // ─── outils ──────────────────────────────────────────────────────────────

        private static FieldInfo Champ(string nom)
            => typeof(SpellEffects).GetField(nom, BindingFlags.NonPublic | BindingFlags.Static)!;

        private void PoserLeSort(int sort, params SpellEffect[] lignes)
        {
            lock (Champ("_candado").GetValue(null)!)
            {
                ((IDictionary)Champ("_cache").GetValue(null)!)[(sort, 1)] = lignes.ToList();
                ((IDictionary)Champ("_criticos").GetValue(null)!)[(sort, 1)] = new List<SpellEffect>();
            }
            _poses.Add((sort, 1));
        }

        public void Dispose()
        {
            lock (Champ("_candado").GetValue(null)!)
            {
                foreach (var cle in _poses)
                {
                    ((IDictionary)Champ("_cache").GetValue(null)!).Remove(cle);
                    ((IDictionary)Champ("_criticos").GetValue(null)!).Remove(cle);
                }
            }
        }

        private static int _uid = 990000;

        private static SpellEffect Ligne(int effet, int de = 0, int cote = 0, int valeur = 0, string masque = "a,A",
                                         string zone = Point, int taille = 1, int duree = 0, int delai = 0) => new()
        {
            EffectId = effet, EffectUid = ++_uid, DiceNum = de, DiceSide = cote, Value = valeur, TargetMask = masque,
            Triggers = "I", Forma = zone[0], Tamano = taille, Duration = duree, Delay = delai, Dispellable = 1,
        };

        private static SpellEffect Degats(int combien, string zone = Point, int taille = 1, string masque = "A")
            => Ligne(EffectSupport.FixedNeutralDamage, combien, masque: masque, zone: zone, taille: taille);

        private static Fighter Combattant(long id, int team, int cell, int hp = 5000) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = hp, CurrentHP = hp, Level = 100,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1,
        };

        private static int CaseA(int depuis, int distance, int saut = 0)
            => Enumerable.Range(0, 560).Where(c => MapGeometry.Distance(depuis, c) == distance).Skip(saut).First();

        private static Task ParOrdre(FightInstance fight, Fighter lanceur, int sort, Fighter cible,
                                     params SpellEffect[] lignes)
        {
            var methode = typeof(FightHandler).GetMethod("LanzarPorOrdenAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var parametres = methode.GetParameters();
            var valeurs = parametres.Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
            void Mettre(string nom, object valeur) => valeurs[Array.FindIndex(parametres, p => p.Name == nom)] = valeur;
            Mettre("fight", fight);
            Mettre("caster", lanceur);
            Mettre("hechizo", sort);
            Mettre("grado", 1);
            Mettre("objetivo", cible);
            Mettre("celda", cible.CellId);
            Mettre("disparador", EffectEngine.AlLanzar);
            Mettre("filas", lignes);
            return (Task)methode.Invoke(null, valeurs)!;
        }

        // ─── 1. un piège activé explose une fois ─────────────────────────────────

        private static Task Activer(FightInstance fight, Fighter poseur)
            => FightHandler.AplicarEfectosAsync(null, fight, poseur, SortQuiActive, 1, poseur, EffectEngine.AlLanzar,
                                                poseur.CellId, tirada: new[] { Ligne(EffectSupport.TriggerTraps, masque: "C") });

        private static Glifo Piege(FightInstance fight, Fighter poseur, params int[] cases)
        {
            var piege = fight.Poner(new Glifo(poseur.Id, cases, SortDuPiege, 1, 0, -1, "a,A", Disparo.AlPisar));
            piege.Tipo = 400;
            piege.Centro = Visee;
            return piege;
        }

        private static (FightInstance Fight, Fighter Poseur) CombatDePiege()
        {
            var fight = new FightInstance(1, 1);
            var poseur = Combattant(10, 0, CaseA(Visee, 9));
            fight.AddPlayer(poseur);
            return (fight, poseur);
        }

        [Fact]
        public async Task Mourir_sur_un_piege_avant_le_tacle_ouvre_un_seul_tour_suivant()
        {
            PoserLeSort(SortDuPiege, Degats(100));
            var (x, y) = MapGeometry.CellToPoint(Visee);
            int debut = MapGeometry.PointToCell(x, y);
            int piege = MapGeometry.PointToCell(x + 2, y);
            int fin = MapGeometry.PointToCell(x + 4, y);
            var fight = new FightInstance(990143, 1);
            var marcheur = Combattant(10, 0, debut, hp: 20);
            marcheur.Initiative = 500;
            var allie = Combattant(11, 0, MapGeometry.PointToCell(x - 2, y - 2));
            var ennemi = Combattant(-1, 1, MapGeometry.PointToCell(x + 2, y + 1));
            ennemi.Otras[Placaje.Bloqueo] = 10;
            fight.AddPlayer(marcheur);
            fight.AddPlayer(allie);
            fight.AddOpponent(ennemi);
            fight.Invocar(Combattant(-2, 0, MapGeometry.PointToCell(x - 2, y + 2)), marcheur);
            Piege(fight, ennemi, piege).Centro = piege;
            fight.StartFight();
            Assert.Same(marcheur, fight.CurrentFighter);
            Assert.True(fight.AtenderElTurnoUnaVez(fight.RoundNumber, fight.CurrentTurnIndex));
            int tour = fight.TurnSequence;

            var session = GameSession.SinSocket();
            session.State.CharacterId = marcheur.Id;
            FightHandler.RejeuInstaller(fight);
            try
            {
                using var contexte = SessionContext.Push(session);
                await FightHandler.WalkAsync(null!, BancRejeu.TrameDeMarche(fight.MapId, new[] { debut, fin }));
                Assert.False(marcheur.IsAlive);
                Assert.False(fight.Buscar(-2).IsAlive);
                Assert.Equal(FightState.Ongoing, fight.State);
                Assert.Same(ennemi, fight.CurrentFighter);
                Assert.Equal(1, fight.RoundNumber);
                Assert.Equal(tour + 1, fight.TurnSequence);
                Assert.True(fight.TurnAwaitingConfirmation);
            }
            finally { FightHandler.RejeuRetirer(fight); }
        }

        [Fact]
        public async Task Point1_un_piege_active_explose_une_fois_pour_toutes_ses_cibles()
        {
            PoserLeSort(SortDuPiege, Degats(100, Cercle, 4));
            var (fight, poseur) = CombatDePiege();
            var a = Combattant(-1, 1, CaseA(Visee, 1));
            var b = Combattant(-2, 1, CaseA(Visee, 1, saut: 1));
            fight.AddOpponent(a);
            fight.AddOpponent(b);
            Piege(fight, poseur, Visee, a.CellId, b.CellId);

            await Activer(fight, poseur);

            Assert.Equal((4900, 4900), (a.CurrentHP, b.CurrentHP));
        }

        [Fact]
        public async Task Point1_une_seconde_activation_ne_relance_pas_le_piege()
        {
            PoserLeSort(SortDuPiege, Degats(100, Cercle, 4));
            var (fight, poseur) = CombatDePiege();
            var cible = Combattant(-1, 1, Visee);
            fight.AddOpponent(cible);
            Piege(fight, poseur, Visee);

            await Activer(fight, poseur);
            await Activer(fight, poseur);

            Assert.Equal(4900, cible.CurrentHP);
            Assert.DoesNotContain(fight.Glifos, g => g.Tipo == 400);    // parti du plateau
        }

        [Fact]
        public async Task Point1_le_piege_active_part_de_son_centre()
        {
            PoserLeSort(SortDuPiege, Degats(100));                      // une seule case : celle du centre
            var (fight, poseur) = CombatDePiege();
            var auBord = Combattant(-1, 1, CaseA(Visee, 1));
            fight.AddOpponent(auBord);
            Piege(fight, poseur, Visee, auBord.CellId);

            await Activer(fight, poseur);

            Assert.Equal(5000, auBord.CurrentHP);
        }

        [Fact]
        public async Task Point1_un_piege_active_sans_personne_dessus_explose_aussi()
        {
            PoserLeSort(SortDuPiege, Degats(100, Cercle, 3));
            var (fight, poseur) = CombatDePiege();
            var aCote = Combattant(-1, 1, CaseA(Visee, 2));
            fight.AddOpponent(aCote);
            Piege(fight, poseur, Visee);

            await Activer(fight, poseur);

            Assert.Equal(4900, aCote.CurrentHP);
        }

        [Fact]
        public async Task Point1_famille_un_piege_qui_tue_est_consomme()
        {
            PoserLeSort(SortDuPiege, Degats(100, Cercle, 3));
            var (fight, poseur) = CombatDePiege();
            var victime = Combattant(-1, 1, Visee, hp: 50);
            var autre = Combattant(-2, 1, CaseA(Visee, 9, saut: 2));
            fight.AddOpponent(victime);
            fight.AddOpponent(autre);
            var piege = Piege(fight, poseur, Visee);

            // Le chemin ordinaire : on marche dessus.
            var methode = typeof(FightHandler).GetMethod("FireOneGlyphAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var parametres = methode.GetParameters();
            var valeurs = parametres.Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
            valeurs[1] = fight;
            valeurs[2] = piege;
            valeurs[3] = victime;
            valeurs[4] = true;
            await (Task)methode.Invoke(null, valeurs)!;

            Assert.False(victime.IsAlive);
            Assert.True(piege.Gastado, "le piège qui a tué reste armé sur le plateau");
        }

        // ─── 2. le 2973 lit tout le lancer ───────────────────────────────────────

        private static (FightInstance Fight, Fighter Lanceur, Fighter Cible) CombatDeSort(int ecart = 3)
        {
            var fight = new FightInstance(1, 1);
            var lanceur = Combattant(-1, 1, Visee);
            lanceur.CurrentHP = 500;
            var cible = Combattant(10, 0, CaseA(Visee, ecart));
            fight.AddOpponent(lanceur);
            fight.AddPlayer(cible);
            return (fight, lanceur, cible);
        }

        [Fact]
        public async Task Point2_le_soin_2973_compte_tous_les_groupes_de_degats()
        {
            var (fight, lanceur, cible) = CombatDeSort();

            await ParOrdre(fight, lanceur, SortEnGroupes, cible,
                Degats(100), Ligne(SansEffet), Degats(200), Ligne(EffectSupport.CasterSplashHeal, 50, masque: "C"));

            Assert.Equal(4700, cible.CurrentHP);
            Assert.Equal(650, lanceur.CurrentHP);
        }

        [Fact]
        public async Task Point2_un_glyphe_au_milieu_du_sort_n_efface_pas_et_n_ajoute_pas()
        {
            PoserLeSort(SortDuGlyphe, Degats(400));
            var (fight, lanceur, cible) = CombatDeSort();
            var glyphe = fight.Poner(new Glifo(lanceur.Id, new[] { cible.CellId }, SortDuGlyphe, 1, 0, -1, "a,A",
                                               Disparo.AlEmpezarElTurno));
            glyphe.Tipo = 401;

            await ParOrdre(fight, lanceur, SortEnGroupes, cible,
                Degats(100), Ligne(EffectEngine.ActivaLosGlifos, masque: "C"),
                Degats(20), Ligne(EffectSupport.CasterSplashHeal, 50, masque: "C"));

            Assert.Equal(4480, cible.CurrentHP);        // 100 et 20 du sort, 400 du glyphe
            Assert.Equal(560, lanceur.CurrentHP);       // la moitié des 120 du sort
        }

        // ─── 3. une esquive vaut pour tout le lancer ─────────────────────────────

        private static void DonnerLEsquive(FightInstance fight, Fighter qui, int chances, int pas)
            => qui.Buffs.Poner(new Buff
            {
                EffectId = EffectSupport.DodgeHit, Dado = chances, Cara = pas, Disparador = "D",
                Quien = qui.Id, CaducaEnRonda = -1,
            }, fight.SiguienteEmbrujo);

        private static (FightInstance Fight, Fighter Attaquant, Fighter Protege, Fighter Protecteur) CombatIntercepte()
        {
            var fight = new FightInstance(1, 1);
            var attaquant = Combattant(-1, 1, Visee);
            var protege = Combattant(10, 0, CaseA(Visee, 1));
            var protecteur = Combattant(11, 0, CaseA(Visee, 1, saut: 1));
            fight.AddOpponent(attaquant);
            fight.AddPlayer(protege);
            fight.AddPlayer(protecteur);
            protege.Buffs.Poner(new Buff
            {
                EffectId = Buffs.InterceptaLosDanos, Quien = protecteur.Id, Disparador = "D", CaducaEnRonda = -1,
            }, fight.SiguienteEmbrujo);
            return (fight, attaquant, protege, protecteur);
        }

        [Fact]
        public async Task Point3_l_intercepteur_qui_a_esquive_et_recule_esquive_tout_le_sort()
        {
            var (fight, attaquant, protege, protecteur) = CombatIntercepte();
            DonnerLEsquive(fight, protecteur, 100, 1);

            await ParOrdre(fight, attaquant, SortEnGroupes, protege, Degats(100), Degats(100));

            Assert.Equal((5000, 5000), (protege.CurrentHP, protecteur.CurrentHP));
            Assert.Equal(2, MapGeometry.Distance(attaquant.CellId, protecteur.CellId));
        }

        [Fact]
        public async Task Point3_l_intercepteur_ne_tire_l_esquive_qu_une_fois()
        {
            // Une graine dont les deux premiers tirages sont « esquive réussie », puis « ratée ».
            int graine = Enumerable.Range(1, 10000).First(g =>
            {
                var de = new DadoDeCombate(g);
                return de.Entre(0, 100) < 50 && de.Entre(0, 100) >= 50;
            });
            var (fight, attaquant, protege, protecteur) = CombatIntercepte();
            typeof(FightInstance).GetProperty(nameof(FightInstance.Dado))!.SetValue(fight, new DadoDeCombate(graine));
            DonnerLEsquive(fight, protecteur, 50, 0);

            await ParOrdre(fight, attaquant, SortEnGroupes, protege, Degats(100), Degats(100));

            Assert.Equal(5000, protecteur.CurrentHP);
        }

        [Fact]
        public async Task Point3_l_esquive_vaut_d_un_groupe_de_degats_au_suivant()
        {
            var (fight, attaquant, cible) = CombatDeSort(ecart: 1);
            DonnerLEsquive(fight, cible, 100, 1);

            await ParOrdre(fight, attaquant, SortEnGroupes, cible, Degats(100), Ligne(SansEffet), Degats(100));

            Assert.Equal(5000, cible.CurrentHP);
        }

        [Fact]
        public async Task Point3_un_autre_lancer_retire_l_esquive()
        {
            var (fight, attaquant, cible) = CombatDeSort(ecart: 1);
            DonnerLEsquive(fight, cible, 100, 1);

            await ParOrdre(fight, attaquant, SortEnGroupes, cible, Degats(100));
            await ParOrdre(fight, attaquant, SortEnGroupes, cible, Degats(100));

            Assert.Equal(4900, cible.CurrentHP);        // à deux cases, plus d'esquive
        }

        // ─── à vérifier : le 1406 retardé ────────────────────────────────────────

        [Fact]
        public async Task Point4_un_1406_retarde_retire_l_attitude_comme_l_immediat()
        {
            var fight = new FightInstance(1, 1);
            var monstre = Combattant(-1, 1, Visee);
            fight.AddOpponent(monstre);
            monstre.Buffs.PonerActitud(SortDeLaPhase);

            await FightHandler.AplicarEfectosAsync(null, fight, monstre, SortQuiRetire, 1, monstre, EffectEngine.AlLanzar,
                monstre.CellId, tirada: new[]
                {
                    Ligne(EffectSupport.RemoveRankEffects, cote: 1, valeur: SortDeLaPhase, masque: "C", delai: 2),
                });
            Assert.Contains(SortDeLaPhase, monstre.Buffs.Actitudes);

            EffectEngine.ActivateDuePending(fight, fight.RoundNumber + 2);

            Assert.DoesNotContain(SortDeLaPhase, monstre.Buffs.Actitudes);
        }

        [Fact]
        public async Task Point4_un_1406_retarde_fait_partir_le_declencheur_de_fin_d_etat()
        {
            const int etat = 99001;
            var fight = new FightInstance(1, 1);
            var monstre = Combattant(-1, 1, Visee);
            fight.AddOpponent(monstre);
            monstre.Buffs.PonerEstado(etat);
            monstre.Buffs.Poner(new Buff
            {
                EffectId = EffectSupport.AddState, Estado = etat, HechizoOrigen = SortDeLaPhase, NivelOrigen = 1,
                Quien = monstre.Id, CaducaEnRonda = -1,
            }, fight.SiguienteEmbrujo);
            await FightHandler.AplicarEfectosAsync(null, fight, monstre, SortQuiRetire, 1, monstre, EffectEngine.AlLanzar,
                monstre.CellId, tirada: new[]
                {
                    Ligne(EffectSupport.RemoveRankEffects, cote: 1, valeur: SortDeLaPhase, masque: "C", delai: 1),
                });

            var partis = new List<string>();
            void Salta(FightInstance f, Fighter qui, string quand) { if (f == fight) partis.Add(quand); }
            FightEvents.Salta += Salta;
            try
            {
                typeof(FightInstance).GetProperty(nameof(FightInstance.RoundNumber))!.SetValue(fight, fight.RoundNumber + 1);
                var echeances = typeof(FightHandler).GetMethod("ApplyDuePendingAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
                await (Task)echeances.Invoke(null, new object?[] { null, fight })!;
            }
            finally { FightEvents.Salta -= Salta; }

            Assert.False(monstre.Buffs.TieneEstado(etat));
            Assert.Contains(EffectEngine.AlQuitarseElEstado(etat), partis);
        }
    }
}
