using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Transformations
{
    /// <summary>
    /// Les potions de transformation (étape D1b-288) : l'usage (197, 149, 146, 205), l'état sauvegardé,
    /// l'apparence de remplacement dans <see cref="BreedLookTable.BuildLook"/>, la fin après N combats
    /// (<see cref="FightEvents.Acaba"/>) ou à l'échéance, et le chat réécrit (146).
    /// Journal : lignes « [Transformations] … ».
    /// </summary>
    public static class ServiceTransformations
    {
        public const string Module = "Transformations";
        public const string CleCombatsParDefaut = "transformations.combats_par_defaut";

        /// <summary>La base du monde ; remplacée dans les tests.</summary>
        internal static Func<string> Chaine { get; set; } = () => DatabaseManager.WorldConnectionString;

        /// <summary>L'heure (secondes Unix) ; remplacée dans les tests.</summary>
        internal static Func<long> Maintenant { get; set; } = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        /// <summary>Les os d'une apparence (149) ; remplacés dans les tests.</summary>
        internal static Func<int, int> OsDeLApparence { get; set; } = Cosmetics.AppearanceBones;

        /// <summary>L'aspect entier d'une apparence (149), ou null (D1b-288b) ; remplacé dans les tests.</summary>
        internal static Func<int, string?> LookDeLApparence { get; set; } = Cosmetics.AppearanceLook;

        internal static Func<int> CombatsParDefaut { get; set; } = () =>
        {
            try { return (int)Math.Max(1, ReglagesServeur.Entier(CleCombatsParDefaut)); }
            catch (Exception) { return 1; }
        };

        private static readonly ConcurrentDictionary<long, EtatTransformation?> Cache = new();
        private static readonly ConcurrentDictionary<int, List<LigneModele>> Modeles = new();
        private static readonly ConcurrentDictionary<int, string?> Monstres = new();
        private static readonly ConditionalWeakTable<ContexteUsage, Boite> EnCours = new();
        private static readonly ConditionalWeakTable<FightInstance, HashSet<long>> Comptes = new();
        private static readonly ConcurrentDictionary<int, bool> ParlersInconnusNotes = new();
        private static int _branche;

        private sealed class Boite
        {
            public EtatTransformation Etat = null!;
            public bool Rafraichir;
        }

        private static MagasinTransformations Magasin() => new(Chaine());

        // ─── Démarrage ─────────────────────────────────────────────────────────────────────────

        internal static void Demarrer()
        {
            Magasin().CreerTable();
            Brancher();
            Console.WriteLine("[Transformations] Module prêt : potions 197, apparences 149, paroles 146, fin après N combats (811) ou à l'échéance (2833).");
        }

        /// <summary>Branche l'apparence de remplacement et la fin de combat (une seule fois).</summary>
        internal static void Brancher()
        {
            BreedLookTable.Remplacement = AspectPour;
            if (System.Threading.Interlocked.Exchange(ref _branche, 1) == 1) return;
            FightEvents.Acaba += (combat, _) => CombatFini(combat, combat.Todos.Concat(combat.Muertos));
            FightEvents.Abandona += (combat, quien, _) => CombatFini(combat, new[] { quien });
        }

        /// <summary>Oublie tout ce qui est en mémoire (tests).</summary>
        internal static void Vider()
        {
            Cache.Clear();
            Modeles.Clear();
            Monstres.Clear();
            ParlersInconnusNotes.Clear();
        }

        // ─── L'état ────────────────────────────────────────────────────────────────────────────

        /// <summary>L'état d'un personnage, sans l'échéance (lu une fois puis gardé en mémoire).</summary>
        public static EtatTransformation? Etat(long personnage)
        {
            if (personnage <= 0) return null;
            if (Cache.TryGetValue(personnage, out var connu)) return connu;
            try
            {
                var lu = Magasin().Lire(personnage);
                Cache[personnage] = lu;
                return lu;
            }
            catch (SqliteException ex)
            {
                Console.WriteLine($"[Transformations] État de {personnage} illisible ({ex.SqliteErrorCode}) : apparence normale.");
                return null;
            }
        }

        /// <summary>L'état encore valable : une échéance passée y met fin (et le note).</summary>
        public static EtatTransformation? EtatValable(long personnage)
        {
            var e = Etat(personnage);
            if (e == null) return null;
            if (e.Expiree(Maintenant()))
            {
                Terminer(personnage, "échéance atteinte");
                return null;
            }
            return e;
        }

        internal static void Enregistrer(EtatTransformation e)
        {
            Magasin().Ecrire(e);
            Cache[e.Personnage] = e;
        }

        /// <summary>Met fin à la transformation d'un personnage.</summary>
        public static void Terminer(long personnage, string pourquoi)
        {
            var avant = Etat(personnage);
            try { Magasin().Effacer(personnage); }
            catch (SqliteException ex)
            {
                Console.WriteLine($"[Transformations] Fin de {personnage} non écrite ({ex.SqliteErrorCode}).");
            }
            Cache[personnage] = null;
            if (avant != null)
                Console.WriteLine($"[Transformations] Fin de la transformation de {Nom(personnage)} ({pourquoi}) : " +
                                  $"{avant.Decrire()}. Apparence normale rendue.");
        }

        // ─── L'apparence ───────────────────────────────────────────────────────────────────────

        /// <summary>Le crochet de BuildLook : null = aspect normal.</summary>
        internal static byte[]? AspectPour(long personnage, byte[] normal)
        {
            var e = EtatValable(personnage);
            if (e == null || (e.Monstre <= 0 && e.Apparence <= 0)) return null;
            return AspectTransformation.Appliquer(e, normal, LookDuMonstre, OsDeLApparence, LookDeLApparence);
        }

        internal static string? LookDuMonstre(int monstre) => Monstres.GetOrAdd(monstre, m =>
        {
            try
            {
                using var c = new SqliteConnection(Chaine());
                c.Open();
                return MagasinTransformations.LookDuMonstre(c, m);
            }
            catch (SqliteException) { return null; }
        });

        internal static List<LigneModele> LignesDuModele(int gid) => Modeles.GetOrAdd(gid, g =>
        {
            try
            {
                using var c = new SqliteConnection(Chaine());
                c.Open();
                return MagasinTransformations.LignesDuModele(c, g);
            }
            catch (Exception) { return new List<LigneModele>(); }
        });

        // ─── Les paroles ───────────────────────────────────────────────────────────────────────

        /// <summary>Le chat de ce personnage, réécrit par son parler (146) s'il en a un.</summary>
        public static string Paroles(long personnage, string texte)
        {
            try
            {
                var e = EtatValable(personnage);
                if (e == null || e.Paroles <= 0) return texte;
                if (!ParolesTransformees.Connu(e.Paroles))
                {
                    if (ParlersInconnusNotes.TryAdd(e.Paroles, true))
                        Console.WriteLine($"[Transformations] Parler {e.Paroles} inconnu : le chat reste tel quel.");
                    return texte;
                }
                return ParolesTransformees.Reecrire(e.Paroles, texte);
            }
            catch (Exception) { return texte; }
        }

        // ─── Les combats ───────────────────────────────────────────────────────────────────────

        /// <summary>Un combat fini pour ces combattants : un combat de moins (une fois par combat et par personnage).</summary>
        internal static void CombatFini(FightInstance combat, IEnumerable<Fighter> qui)
        {
            var deja = Comptes.GetOrCreateValue(combat);
            foreach (var f in qui)
            {
                if (f == null || f.IsMonster || f.Id <= 0) continue;
                lock (deja) { if (!deja.Add(f.Id)) continue; }
                UnCombatDeMoins(f.Id);
            }
        }

        /// <summary>Un combat de moins pour ce personnage ; au dernier, la transformation finit.</summary>
        public static void UnCombatDeMoins(long personnage)
        {
            try
            {
                var e = EtatValable(personnage);
                if (e == null || !e.ALimiteDeCombats) return;
                var apres = ReglesTransformation.ApresCombat(e);
                if (apres == null)
                {
                    Terminer(personnage, $"après {CombatsDeDepart(e)} combat(s)");
                    return;
                }
                Enregistrer(apres);
                Console.WriteLine($"[Transformations] {Nom(personnage)} : un combat de moins, {apres.Combats} combat(s) restant(s).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Transformations] Combat non décompté pour {personnage} : {ex.Message}");
            }
        }

        private static int CombatsDeDepart(EtatTransformation e)
        {
            var l = LignesDuModele(e.Objet).FirstOrDefault(x => x.Effet == ReglesTransformation.CombatsRestants);
            int n = l.Effet == ReglesTransformation.CombatsRestants ? ReglesTransformation.Nombre(l) : 0;
            return n > 0 ? n : CombatsParDefaut();
        }

        // ─── L'usage ───────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Pose un effet de l'objet utilisé. Le premier effet d'un usage repart d'un état neuf (une nouvelle potion
        /// remplace la transformation en cours) ; les suivants du même usage s'y ajoutent.
        /// </summary>
        internal static EtatTransformation Poser(ContexteUsage c, long personnage, Func<EtatTransformation, EtatTransformation> poser)
        {
            var boite = EnCours.GetValue(c, _ => new Boite
            {
                Etat = ReglesTransformation.Nouveau(personnage, c.Objet.Template, LignesDuModele(c.Objet.Template),
                                                    Maintenant(), CombatsParDefaut()),
            });
            boite.Etat = poser(boite.Etat);
            Enregistrer(boite.Etat);
            if (!boite.Rafraichir)
            {
                boite.Rafraichir = true;
                var avant = c.ApresUsage;
                c.ApresUsage = async () =>
                {
                    if (avant != null) await avant();
                    await AnnoncerAsync(c, personnage);
                };
            }
            return boite.Etat;
        }

        private static async Task AnnoncerAsync(ContexteUsage c, long personnage)
        {
            var e = Etat(personnage);
            if (e != null)
                Console.WriteLine($"[Transformations] {Nom(personnage)} utilise l'objet {e.Objet} et se transforme : {e.Decrire()}.");
            if (c.Stream == null) return;
            try
            {
                var etat = SessionContext.State;
                var perso = DatabaseManager.GetCharacterById(personnage);
                if (perso == null || etat.IsInFight) return;
                long compte = c.Session?.AccountId ?? SessionContext.Current.AccountId;
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(c.Stream, ConnectionProtocol.Push(Op.Jsn,
                    ConnectionProtocol.BuildActorRefreshed(perso, etat.CellId, etat.Orientation, compte)));
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(c.Stream, ConnectionProtocol.Push(Op.Lxc,
                    ConnectionProtocol.BuildLookChanged(perso)));
                await WardrobeHandler.DiffuserAspectAsync(compte);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Transformations] Nouvelle apparence non envoyée : {ex.Message}");
            }
        }

        internal static long PersonnageDe(ContexteUsage c)
            => c.Session?.State.CharacterId is long id and > 0 ? id : SessionContext.State.CharacterId;

        private static string Nom(long personnage)
        {
            try { return DatabaseManager.GetCharacterById(personnage)?.Name ?? personnage.ToString(); }
            catch (Exception) { return personnage.ToString(); }
        }
    }

    /// <summary>Les effets d'usage des potions de transformation (étape D1b-288).</summary>
    internal sealed class EffetsTransformation : IDeclareEffetsUsage
    {
        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(ReglesTransformation.SeTransformeEn, "transforme en monstre (hors combat, dure N combats)",
                (e, etat, _) => PrevoirMonstre(etat.Modele, e), AppliquerMonstre);
            yield return new EffetUsage(ReglesTransformation.ChangeApparence, "change l'apparence (hors combat, dure N combats)",
                (e, _, _) => PrevoirApparence(e), AppliquerApparence);
            yield return new EffetUsage(ReglesTransformation.ChangeParoles, "change les paroles (hors combat, dure N combats)",
                (e, _, _) => e.Value > 0 ? new Prevision(e.Value) : Prevision.Rien(MessageJeu.PasLesConditions), AppliquerParoles);
            yield return new EffetUsage(ReglesTransformation.Effet205, "effet 205 d'une transformation (noté, sens inconnu)",
                (e, etat, _) => Prevoir205(etat.Modele), Appliquer205);
        }

        internal static Prevision PrevoirMonstre(int modele, Equipment.ItemEffect e)
        {
            int monstre = modele > 0
                ? ReglesTransformation.MonstreDe(ServiceTransformations.LignesDuModele(modele))
                : (int)e.DiceNum;
            if (monstre <= 0 || AspectTransformation.DuMonstre(ServiceTransformations.LookDuMonstre(monstre)) == null)
                return Prevision.Rien(MessageJeu.PasLesConditions);
            return new Prevision(monstre);
        }

        internal static Prevision PrevoirApparence(Equipment.ItemEffect e)
        {
            int apparence = (int)e.Value;
            return apparence > 0 && (ServiceTransformations.OsDeLApparence(apparence) > 0
                || AspectTransformation.DuMonstre(ServiceTransformations.LookDeLApparence(apparence)) != null)
                ? new Prevision(apparence)
                : Prevision.Rien(MessageJeu.PasLesConditions);
        }

        /// <summary>
        /// 205 seul ne transforme rien : il accompagne un 197, 149 ou 146 du même modèle QUI SERT (sinon une potion
        /// dont l'apparence est inconnue partirait pour ses seules valeurs 205, sans rien changer).
        /// </summary>
        internal static Prevision Prevoir205(int modele)
        {
            var lignes = ServiceTransformations.LignesDuModele(modele);
            bool accompagne = lignes.Any(l => l.Effet switch
            {
                ReglesTransformation.SeTransformeEn => PrevoirMonstre(modele, new Equipment.ItemEffect(l.Effet, l.Value, l.DiceNum, l.DiceSide)).Montant > 0,
                ReglesTransformation.ChangeApparence => PrevoirApparence(new Equipment.ItemEffect(l.Effet, l.Value, l.DiceNum, l.DiceSide)).Montant > 0,
                ReglesTransformation.ChangeParoles => l.Value > 0,
                _ => false,
            });
            return accompagne ? new Prevision(1) : Prevision.Rien();
        }

        private static Task AppliquerMonstre(ContexteUsage c, Equipment.ItemEffect e, long montant)
        {
            long perso = ServiceTransformations.PersonnageDe(c);
            ServiceTransformations.Poser(c, perso, s => s with { Monstre = (int)montant, Apparence = 0 });
            return Task.CompletedTask;
        }

        private static Task AppliquerApparence(ContexteUsage c, Equipment.ItemEffect e, long montant)
        {
            long perso = ServiceTransformations.PersonnageDe(c);
            ServiceTransformations.Poser(c, perso, s => s.Monstre > 0 ? s : s with { Apparence = (int)montant });
            return Task.CompletedTask;
        }

        private static Task AppliquerParoles(ContexteUsage c, Equipment.ItemEffect e, long montant)
        {
            long perso = ServiceTransformations.PersonnageDe(c);
            ServiceTransformations.Poser(c, perso, s => s with { Paroles = (int)montant });
            return Task.CompletedTask;
        }

        private static Task Appliquer205(ContexteUsage c, Equipment.ItemEffect e, long montant)
        {
            long perso = ServiceTransformations.PersonnageDe(c);
            string valeurs = ReglesTransformation.Restrictions(ServiceTransformations.LignesDuModele(c.Objet.Template));
            ServiceTransformations.Poser(c, perso, s => s with { Restrictions = valeurs });
            return Task.CompletedTask;
        }
    }

    /// <summary>Le module : après la base (il crée sa table).</summary>
    internal sealed class ModuleTransformations : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage(ServiceTransformations.Module,
                "les potions de transformation : apparence de monstre hors combat, paroles changées, fin après N combats",
                ServiceTransformations.Demarrer) { Apres = new[] { "Database" } };
        }
    }

    internal sealed class ReglagesTransformations : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(ServiceTransformations.CleCombatsParDefaut, ServiceTransformations.Module,
                "Potion de transformation sans durée (ni 811 ni 2833) : nombre de combats avant la fin (valeur supposée : 1, " +
                "la magie cesse au premier combat).", 1, min: 1, max: 1000);
        }
    }
}
