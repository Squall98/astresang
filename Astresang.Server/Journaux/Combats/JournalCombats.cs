using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Astresang.Server.Handlers;
using Astresang.World.Fights;

namespace Astresang.Server.Journaux.Combats
{
    /// <summary>
    /// Le journal des combats (cahier 5.8, S5.68, S9.20) : chaque combat, solo ou à plusieurs, noté
    /// dans <c>bases\combats.db</c> avec de quoi le relire coup par coup.
    /// </summary>
    /// <remarks>
    /// Il écoute le bus du combat (<see cref="FightEvents"/>) et rien d'autre : il ne touche à rien
    /// dans le combat, il regarde.
    ///
    /// Ce qu'il note :
    ///   - <c>debut</c> : les règles, la carte, l'ordre de jeu ; chaque combattant avec sa case de
    ///     départ et sa fiche (PV, PA, PM, caractéristiques, résistances, sorts) ;
    ///   - <c>tour</c> / <c>fin_tour</c> : à qui c'est, avec ses PV, PA, PM et sa case ;
    ///   - <c>deplacement</c> : le chemin entier, case par case, et les PM payés ;
    ///   - <c>sort</c> : quel sort (0 = l'arme), quel grade, quelle case, sur qui, critique ou non,
    ///     les PA payés ;
    ///   - <c>effets</c> : ce que l'action d'avant a changé chez chacun (PV, case, PA, PM,
    ///     bouclier, mort) — pris en comparant l'état de tous les combattants avant l'action
    ///     suivante, ce qui attrape aussi les poussées, les glyphes et les poisons sans brancher
    ///     le moteur des effets ;
    ///   - <c>arrivee</c> / <c>depart</c> : une invocation qui apparaît, quelqu'un qui disparaît ;
    ///   - <c>abandon</c> : quelqu'un abandonne (avant, ça s'écrivait comme une mort) ;
    ///     <c>staff_gagne</c> : le staff fait gagner un camp ; <c>annule</c> : le staff annule, le
    ///     combat se ferme sans gagnant ;
    ///   - <c>fin</c> : le camp gagnant ; <c>gains</c> : l'XP et les kamas de chacun.
    ///
    /// La ligne <c>debut</c> porte aussi la graine du hasard du combat et la photo complète de son
    /// état (<see cref="PhotoCombat"/>) : de quoi le rejouer pour de vrai sur le banc
    /// (<see cref="BancRejeu"/>, étape D1a-16), le moteur retirant les mêmes dés.
    /// </remarks>
    public static class JournalCombats
    {
        private static readonly object Verrou = new object();
        private static MagasinCombats? _magasin;
        private static EcrivainCombats? _ecrivain;
        private static long _prochain;

        private static readonly ConditionalWeakTable<FightInstance, Suivi> Suivis = new ConditionalWeakTable<FightInstance, Suivi>();

        /// <summary>Les combats en cours, par numéro du journal (pour « .garder » sans numéro).</summary>
        private static readonly ConcurrentDictionary<long, WeakReference<FightInstance>> EnCours =
            new ConcurrentDictionary<long, WeakReference<FightInstance>>();

        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public static MagasinCombats? Magasin => _magasin;
        public static EcrivainCombats? Ecrivain => _ecrivain;
        public static bool Branche => _magasin != null;

        /// <summary>Ouvre la base et écoute le bus. Une seule fois ; un second appel remplace le premier.</summary>
        public static void Brancher(MagasinCombats magasin, EcrivainCombats ecrivain)
        {
            magasin.Preparer();
            lock (Verrou)
            {
                Debrancher();
                _magasin = magasin;
                _ecrivain = ecrivain;
                _prochain = magasin.ProchainNumero();

                FightEvents.Empieza += AlEmpezar;
                FightEvents.EmpiezaTurno += AlEmpezarTurno;
                FightEvents.AcabaTurno += AlAcabarTurno;
                FightEvents.Camina += AlCaminar;
                FightEvents.Lanza += AlLanzar;
                FightEvents.Acaba += AlAcabar;
                FightEvents.AlRepartir += AlRepartir;
                FightEvents.Abandona += AlAbandonar;
                FightEvents.GanaElStaff += AlGanarElStaff;
                FightEvents.Anula += AlAnular;
            }
        }

        public static void Debrancher()
        {
            lock (Verrou)
            {
                FightEvents.Empieza -= AlEmpezar;
                FightEvents.EmpiezaTurno -= AlEmpezarTurno;
                FightEvents.AcabaTurno -= AlAcabarTurno;
                FightEvents.Camina -= AlCaminar;
                FightEvents.Lanza -= AlLanzar;
                FightEvents.Acaba -= AlAcabar;
                FightEvents.AlRepartir -= AlRepartir;
                FightEvents.Abandona -= AlAbandonar;
                FightEvents.GanaElStaff -= AlGanarElStaff;
                FightEvents.Anula -= AlAnular;
                _magasin = null;
                _ecrivain = null;
                EnCours.Clear();
            }
        }

        /// <summary>Le numéro du journal d'un combat (0 s'il n'est pas suivi).</summary>
        public static long NumeroDe(FightInstance fight)
            => Suivis.TryGetValue(fight, out var s) ? s.Numero : 0;

        /// <summary>Le combat en cours où joue ce personnage, ou 0.</summary>
        public static long CombatEnCoursDe(long personnage)
        {
            foreach (var (numero, faible) in EnCours)
            {
                if (!faible.TryGetTarget(out var fight))
                {
                    EnCours.TryRemove(numero, out _);
                    continue;
                }
                if (fight.Todos.Any(f => f.Id == personnage)) return numero;
            }
            return 0;
        }

        // ─── Ce qu'on garde de chaque combat ────────────────────────────────────

        private sealed class Suivi
        {
            public long Numero;
            public int N;
            public long DernierActeur;
            public readonly Dictionary<long, Etat> Dernier = new Dictionary<long, Etat>();
            public bool Fini;
        }

        private readonly record struct Etat(int Case, int Pv, int PvMax, int Pa, int Pm, int Bouclier, bool Vivant)
        {
            public static Etat De(Fighter f) => new Etat(f.CellId, f.CurrentHP, f.MaxHP, f.CurrentAP, f.CurrentMP,
                                                         f.PuntosDeEscudo, f.IsAlive);
        }

        // ─── Les sucesos ────────────────────────────────────────────────────────

        private static void AlEmpezar(FightInstance fight)
        {
            var magasin = _magasin;
            if (magasin == null) return;

            var suivi = new Suivi { Numero = System.Threading.Interlocked.Increment(ref _prochain) - 1 };
            Suivis.AddOrUpdate(fight, suivi);
            EnCours[suivi.Numero] = new WeakReference<FightInstance>(fight);

            var combattants = Combattants(fight).Select(Fiche).ToList();
            string genre = GenreDe(fight.Reglas);
            bool aPlusieurs = genre == "defi" || genre == "kolizeum";
            var personnages = combattants.Where(c => c.Personnage != 0).Select(c => c.Personnage).ToList();
            DateTime debut = DateTime.UtcNow;

            List<Evenement> lignes;
            lock (suivi)
            {
                foreach (var f in Combattants(fight)) suivi.Dernier[f.Id] = Etat.De(f);
                lignes = new List<Evenement>
                {
                    Ligne(suivi, fight, "debut", 0, new
                    {
                        regles = fight.Reglas?.Nombre,
                        carte = fight.MapId,
                        arene = fight.ArenaMapId,
                        carteDuMonde = fight.RoleplayMapId,
                        ordre = fight.TurnOrder.Select(f => f.Id).ToArray(),
                        cases = Combattants(fight).ToDictionary(f => f.Id.ToString(), f => f.CellId),
                        graine = fight.Dado.Semilla,
                        vagues = Vagues(fight),
                        photo = PhotoCombat.Prendre(fight),
                    }),
                };
            }

            long numero = suivi.Numero;
            Deposer(() =>
            {
                magasin.Ouvrir(numero, fight.FightId, genre, aPlusieurs, fight.MapId, fight.RoleplayMapId, debut,
                               combattants, personnages);
                magasin.Ajouter(numero, lignes);
            });
        }

        private static void AlEmpezarTurno(FightInstance fight, Fighter quien)
            => Noter(fight, quien, (suivi, lignes) =>
            {
                lignes.Add(Ligne(suivi, fight, "tour", quien.Id, new
                {
                    pv = quien.CurrentHP, pa = quien.CurrentAP, pm = quien.CurrentMP, @case = quien.CellId,
                }));
                suivi.Dernier[quien.Id] = Etat.De(quien);
            }, ignorer: new[] { "pa", "pm" });

        private static void AlAcabarTurno(FightInstance fight, Fighter quien)
            => Noter(fight, quien, (suivi, lignes) =>
                lignes.Add(Ligne(suivi, fight, "fin_tour", quien.Id, new
                {
                    pv = quien.CurrentHP, pa = quien.CurrentAP, pm = quien.CurrentMP, @case = quien.CellId,
                })));

        /// <remarks>
        /// D1b-84 : les PM d'avant la marche sont ceux qu'il a maintenant plus les pas faits. Un sort
        /// qui vient de lui en donner (le CouRRRrrrage du Commandant Rhoarim, +1 PM par allié) se note
        /// donc en effet de ce sort, et la marche dit ce qu'elle a coûté (« 3 PM, reste 9 » et non
        /// « -4 PM, reste 9 »). Seul un gain se reprend ainsi : une perte en route (placage) reste
        /// dans la ligne de la marche, comme avant.
        /// </remarks>
        private static void AlCaminar(FightInstance fight, Fighter quien, IReadOnlyList<int> camino)
            => Noter(fight, quien, (suivi, lignes) =>
            {
                suivi.Dernier.TryGetValue(quien.Id, out var avant);
                lignes.Add(Ligne(suivi, fight, "deplacement", quien.Id, new
                {
                    chemin = camino.ToArray(),
                    de = camino.Count > 0 ? camino[0] : avant.Case,
                    a = quien.CellId,
                    pm = new[] { avant.Pm, quien.CurrentMP },
                }));
                suivi.Dernier[quien.Id] = Etat.De(quien);
            }, ignorer: new[] { "case", "pm" }, pmAvantLeGeste: quien.CurrentMP + PasFaits(quien, camino));

        /// <summary>Les pas vraiment faits : aucun quand il n'a pas bougé (marche coupée net par un placage).</summary>
        internal static int PasFaits(Fighter quien, IReadOnlyList<int> camino)
            => camino.Count > 1 && quien.CellId == camino[camino.Count - 1] ? camino.Count - 1 : 0;

        private static void AlLanzar(FightInstance fight, Fighter quien, Lanzamiento l)
            => Noter(fight, quien, (suivi, lignes) =>
            {
                suivi.Dernier.TryGetValue(quien.Id, out var avant);
                // Un sort que personne n'a lancé a son propre genre : un rejeu ne doit pas le relancer.
                object quoi = l.Apuntada is int visee
                    ? new { sort = l.Hechizo, grade = l.Grado, @case = l.Casilla, visee, cible = l.Objetivo, critique = l.Critico,
                            pa = new[] { avant.Pa, quien.CurrentAP }, depuis = quien.CellId }
                    : new { sort = l.Hechizo, grade = l.Grado, @case = l.Casilla, cible = l.Objetivo, critique = l.Critico,
                            pa = new[] { avant.Pa, quien.CurrentAP }, depuis = quien.CellId };
                lignes.Add(Ligne(suivi, fight, string.IsNullOrEmpty(l.Origen) ? "sort" : l.Origen, quien.Id, quoi));
                suivi.Dernier[quien.Id] = Etat.De(quien);
            }, ignorer: new[] { "pa" });

        private static void AlAcabar(FightInstance fight, bool azulGana)
        {
            var magasin = _magasin;
            if (magasin == null || !Suivis.TryGetValue(fight, out var suivi)) return;

            List<Evenement> lignes = new List<Evenement>();
            int rondes = fight.RoundNumber;
            lock (suivi)
            {
                if (suivi.Fini) return;
                suivi.Fini = true;
                Constater(suivi, fight, lignes, 0, null);
                lignes.Add(Ligne(suivi, fight, "fin", 0, new { gagnant = azulGana ? "bleu" : "rouge", rondes }));
            }
            EnCours.TryRemove(suivi.Numero, out _);

            long numero = suivi.Numero;
            DateTime fin = DateTime.UtcNow;
            Deposer(() =>
            {
                magasin.Ajouter(numero, lignes);
                magasin.Fermer(numero, fin, azulGana ? "bleu" : "rouge", rondes);
            });
        }

        private static void AlAbandonar(FightInstance fight, Fighter quien, bool dehors)
            => Noter(fight, quien, (suivi, lignes) =>
                lignes.Add(Ligne(suivi, fight, "abandon", quien.Id, new { dehors })));

        private static void AlGanarElStaff(FightInstance fight, int ganador)
        {
            var magasin = _magasin;
            if (magasin == null || !Suivis.TryGetValue(fight, out var suivi)) return;

            var lignes = new List<Evenement>();
            lock (suivi)
            {
                if (suivi.Fini) return;
                Constater(suivi, fight, lignes, 0, null);
                lignes.Add(Ligne(suivi, fight, "staff_gagne", 0, new { camp = ganador == FightInstance.Rojos ? "rouge" : "bleu" }));
            }
            long numero = suivi.Numero;
            Deposer(() => magasin.Ajouter(numero, lignes));
        }

        /// <summary>Annulé par le staff : le combat se ferme sans gagnant, il n'est plus « pas fini ».</summary>
        private static void AlAnular(FightInstance fight)
        {
            var magasin = _magasin;
            if (magasin == null || !Suivis.TryGetValue(fight, out var suivi)) return;

            var lignes = new List<Evenement>();
            int rondes = fight.RoundNumber;
            lock (suivi)
            {
                if (suivi.Fini) return;
                suivi.Fini = true;
                Constater(suivi, fight, lignes, 0, null);
                lignes.Add(Ligne(suivi, fight, "annule", 0, new { rondes }));
            }
            EnCours.TryRemove(suivi.Numero, out _);

            long numero = suivi.Numero;
            DateTime fin = DateTime.UtcNow;
            Deposer(() =>
            {
                magasin.Ajouter(numero, lignes);
                magasin.Fermer(numero, fin, Annule, rondes);
            });
        }

        /// <summary>Ce qu'on écrit à la place du camp gagnant quand le staff annule un combat.</summary>
        public const string Annule = "annule";

        /// <summary>Où en sont les vagues d'un donjon à vagues, ou null : ça ne vit pas dans le combat.</summary>
        private static object? Vagues(FightInstance fight)
        {
            var enCours = Managers.Vagues.De(fight.FightId);
            return enCours == null
                ? null
                : new
                {
                    // Un combat de quête n'a pas de salle qui dise ses vagues : il les nomme (D1a-35).
                    quete = enCours.Donjon.Quete?.Cle,
                    joueurs = enCours.Joueurs,
                    prochaine = enCours.Prochaine,
                    proteges = enCours.Proteges.Select(p => new[] { p.Key, p.Value }).ToArray(),
                };
        }

        private static void AlRepartir(Reparto r)
        {
            var magasin = _magasin;
            if (magasin == null || r.Combate == null || !Suivis.TryGetValue(r.Combate, out var suivi)) return;

            Evenement ligne;
            lock (suivi)
            {
                ligne = Ligne(suivi, r.Combate, "gains", r.Personaje, new
                {
                    personnage = r.Personaje,
                    gagne = r.Gano,
                    xp = r.Experiencia,
                    kamas = r.Kamas,
                    xpMoteur = r.ExperienciaDelMotor,
                    kamasMoteur = r.KamasDelMotor,
                });
            }
            long numero = suivi.Numero;
            Deposer(() => magasin.Ajouter(numero, new[] { ligne }));
        }

        // ─── La mécanique commune ───────────────────────────────────────────────

        /// <summary>
        /// Note ce que l'action d'avant a changé, puis l'action elle-même. <paramref name="ignorer"/> :
        /// ce que l'acteur vient de payer lui-même (PA d'un sort, case et PM d'une marche), qui est
        /// déjà dans la ligne de l'action et ne doit pas passer pour un effet de l'action d'avant.
        /// </summary>
        private static void Noter(FightInstance fight, Fighter quien,
                                  Action<Suivi, List<Evenement>> action, string[]? ignorer = null,
                                  int? pmAvantLeGeste = null)
        {
            var magasin = _magasin;
            if (magasin == null || quien == null || !Suivis.TryGetValue(fight, out var suivi)) return;

            var lignes = new List<Evenement>();
            lock (suivi)
            {
                if (suivi.Fini) return;
                Constater(suivi, fight, lignes, quien.Id, ignorer, pmAvantLeGeste);
                action(suivi, lignes);
                suivi.DernierActeur = quien.Id;
            }

            long numero = suivi.Numero;
            Deposer(() => magasin.Ajouter(numero, lignes));
        }

        /// <summary>
        /// Compare chaque combattant à ce qu'on avait noté, et met les différences dans une ligne
        /// « effets » rattachée au dernier acteur. Les nouveaux venus (invocations) ont leur fiche.
        /// </summary>
        private static void Constater(Suivi suivi, FightInstance fight, List<Evenement> lignes,
                                      long acteur, string[]? ignorer, int? pmAvantLeGeste = null)
        {
            var changements = new List<Dictionary<string, object>>();
            var vus = new HashSet<long>();

            foreach (var f in Combattants(fight))
            {
                vus.Add(f.Id);
                var maintenant = Etat.De(f);
                if (!suivi.Dernier.TryGetValue(f.Id, out var avant))
                {
                    var fiche = Fiche(f);
                    lignes.Add(Ligne(suivi, fight, "arrivee", f.Id, new
                    {
                        nom = fiche.Nom, equipe = fiche.Equipe, monstre = fiche.MonstreId, grade = fiche.Grade,
                        niveau = fiche.Niveau, @case = f.CellId, invocateur = f.Invocador,
                        fiche = JsonDocument.Parse(fiche.Fiche).RootElement,
                    }));
                    var magasin = _magasin;
                    long numero = suivi.Numero;
                    if (magasin != null) Deposer(() => magasin.AjouterCombattant(numero, fiche));
                    suivi.Dernier[f.Id] = maintenant;
                    continue;
                }

                if (avant == maintenant) continue;

                bool lui = f.Id == acteur && ignorer != null;
                var d = new Dictionary<string, object> { ["id"] = f.Id };
                if (avant.Pv != maintenant.Pv) d["pv"] = new[] { avant.Pv, maintenant.Pv };
                if (avant.PvMax != maintenant.PvMax) d["pvMax"] = new[] { avant.PvMax, maintenant.PvMax };
                if (avant.Case != maintenant.Case && !(lui && ignorer!.Contains("case"))) d["case"] = new[] { avant.Case, maintenant.Case };
                if (avant.Pa != maintenant.Pa && !(lui && ignorer!.Contains("pa"))) d["pa"] = new[] { avant.Pa, maintenant.Pa };
                if (avant.Pm != maintenant.Pm && !(lui && ignorer!.Contains("pm"))) d["pm"] = new[] { avant.Pm, maintenant.Pm };
                // Des PM gagnés avant le geste (par l'action d'avant) : un effet, pas un coût du geste.
                if (lui && ignorer!.Contains("pm") && pmAvantLeGeste is int pmAvant && pmAvant > avant.Pm)
                {
                    d["pm"] = new[] { avant.Pm, pmAvant };
                    avant = avant with { Pm = pmAvant };
                }
                if (avant.Bouclier != maintenant.Bouclier) d["bouclier"] = new[] { avant.Bouclier, maintenant.Bouclier };
                if (avant.Vivant && !maintenant.Vivant) d["mort"] = true;
                if (!avant.Vivant && maintenant.Vivant) d["revient"] = true;

                // Ce qui est ignoré ici reste à mettre à jour : l'action le note elle-même.
                if (d.Count > 1) changements.Add(d);
                if (!lui) suivi.Dernier[f.Id] = maintenant;
                else suivi.Dernier[f.Id] = new Etat(
                    ignorer!.Contains("case") ? avant.Case : maintenant.Case, maintenant.Pv, maintenant.PvMax,
                    ignorer.Contains("pa") ? avant.Pa : maintenant.Pa,
                    ignorer.Contains("pm") ? avant.Pm : maintenant.Pm, maintenant.Bouclier, maintenant.Vivant);
            }

            foreach (long parti in suivi.Dernier.Keys.Where(id => !vus.Contains(id)).ToList())
            {
                lignes.Add(Ligne(suivi, fight, "depart", parti, new { id = parti }));
                suivi.Dernier.Remove(parti);
            }

            if (changements.Count > 0)
                lignes.Add(Ligne(suivi, fight, "effets", suivi.DernierActeur, changements));
        }

        /// <summary>Tous ceux du combat, morts compris (un mort reste un combattant du journal).</summary>
        private static IEnumerable<Fighter> Combattants(FightInstance fight)
            => fight.Todos.Concat(fight.Muertos).GroupBy(f => f.Id).Select(g => g.First());

        private static Evenement Ligne(Suivi suivi, FightInstance fight, string genre, long qui, object donnees)
            => new Evenement(suivi.N++, DateTime.UtcNow, fight.RoundNumber, genre, qui,
                             JsonSerializer.Serialize(donnees, Json));

        private static void Deposer(Action travail)
        {
            var e = _ecrivain;
            if (e != null) e.Deposer(travail);
        }

        internal static string GenreDe(FightRules? regles)
        {
            if (ReferenceEquals(regles, FightRules.Desafio)) return "defi";
            if (ReferenceEquals(regles, FightRules.Koliseo)) return "kolizeum";
            if (ReferenceEquals(regles, FightRules.Entrenamiento)) return "entrainement";
            if (ReferenceEquals(regles, FightRules.AreneDAmes)) return "arene_ames";
            if (ReferenceEquals(regles, FightRules.Percepteur)) return "percepteur";
            return "monstres";
        }

        /// <summary>La fiche d'un combattant : ce qu'il faut pour le remettre tel qu'il était.</summary>
        private static Combattant Fiche(Fighter f)
        {
            var sorts = f.SpellIds.Select(id => new[] { id, f.SpellGrades.TryGetValue(id, out int g) ? g : 0 }).ToList();
            if (f.HechizosDeInvocado != null)
                sorts.AddRange(f.HechizosDeInvocado.Select(h => new[] { h.Spell, h.Grade }));

            string fiche = JsonSerializer.Serialize(new
            {
                pv = f.CurrentHP, pvMax = f.MaxHP, pa = f.CurrentAP, pm = f.CurrentMP, initiative = f.Initiative,
                force = f.Strength, intelligence = f.Intelligence, chance = f.Chance, agilite = f.Agility,
                puissance = f.Power, vitalite = f.Vitality, critique = f.CriticalBonus, portee = f.Range,
                dommages = f.FlatDamage, dommagesCritiques = f.CriticalDamage, poussee = f.PushDamage,
                resistances = new { neutre = f.NeutralResPct, terre = f.EarthResPct, feu = f.FireResPct,
                                    eau = f.WaterResPct, air = f.AirResPct },
                sorts,
                invocateur = f.Invocador,
                look = f.Look,
            }, Json);

            bool personne = !f.IsMonster && !f.EsInvocado && f.Id > 0;
            return new Combattant(f.Id, f.Name ?? "", f.TeamId, f.IsMonster, f.MonsterId, f.GradeIndex, f.Level,
                                  personne ? f.Id : 0, f.CellId, fiche);
        }
    }
}
