using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.World.Quests;

namespace Astresang.Server.Ajouts.Almanax
{
    /// <summary>
    /// L'Almanax (étape D1b-36) : le jour du calendrier lu dans les données du client, la quête
    /// d'offrande donnée par Théodoran Ax et rendue une fois par jour, le bonus du jour dans le
    /// registre des taux. Le jour change à minuit, heure française. Voir <c>docs/almanax.md</c>.
    /// </summary>
    internal static class ServiceAlmanax
    {
        internal const string Module = "Almanax";
        internal const string CleBonus = "almanax.bonus";
        internal const string CleOffrande = "almanax.offrande";
        /// <summary>
        /// Étape D1b-235 : jour du calendrier imposé par <c>.almanax-essai</c> (staff, droit quetes.modifier) pour jouer
        /// une offrande d'un autre jour ; null = le vrai jour. En mémoire seulement : un redémarrage le remet à null.
        /// </summary>
        internal static int? JourEssai { get; set; }
        internal const string CleTypesXp = "almanax.types_xp";
        internal const string CleTypesButin = "almanax.types_butin";
        internal const string CleTypesXpMetier = "almanax.types_xp_metier";
        internal const string CleTypesDefis = "almanax.types_defis";

        /// <summary>Le nom de la source des « challenges augmentés » dans la couche des défis (étape D1b-135b).</summary>
        internal const string SourceDefis = "almanax_defis";

        /// <summary>L'heure qu'il est (les tests la remplacent).</summary>
        internal static Func<DateTime> MaintenantUtc { get; set; } = () => DateTime.UtcNow;

        internal static IMondeAlmanax Monde { get; set; } = new MondeAlmanaxBase();

        /// <summary>Le jour du calendrier (heure française) d'un instant UTC.</summary>
        internal static DateTime JourDe(DateTime utc) => Horaires.Horaires.EnFrance(utc).Date;

        internal static DateTime Aujourdhui => JourDe(MaintenantUtc());

        private static DateTime _jourEnCache = DateTime.MinValue;
        private static JourAlmanax? _entreeEnCache;

        /// <summary>L'entrée du calendrier d'aujourd'hui (gardée tant que le jour ne change pas).</summary>
        internal static JourAlmanax? EntreeDuJour(DateTime? jour = null)
        {
            if (jour == null && JourEssai is int essai) return CalendrierAlmanax.ParIdentifiant(essai);   // D1b-235
            var d = (jour ?? Aujourdhui).Date;
            if (jour == null && d == _jourEnCache) return _entreeEnCache;
            var e = CalendrierAlmanax.Jour(d);
            if (jour == null) (_jourEnCache, _entreeEnCache) = (d, e);
            return e;
        }

        /// <summary>Branché au démarrage : le critère « Ad », une offrande par jour, le bonus du jour.</summary>
        internal static void Demarrer()
        {
            MagasinAlmanax.Actuel.CreerTables();

            QuestCriterion.AlmanaxToday = () =>
                !ReglagesServeur.Booleen(CleOffrande) ? null
                : JourEssai ?? EntreeDuJour()?.Id;
            QuestLog.RepeatAllowed = RepetitionPermise;
            QuestLog.QuestCompleted -= QueteTerminee;
            QuestLog.QuestCompleted += QueteTerminee;

            RegistreTaux.Actuel.Inscrire(new SourceTaux(BonusDuJour.Source, CoucheTaux.Personnel, (gain, c) =>
                !c.EnAreneDAmes && c.LesReglages.Booleen(CleBonus)
                    ? BonusDuJour.Pourcent(EntreeDuJour(c.Maintenant.HasValue ? JourDe(c.Maintenant.Value.ToUniversalTime()) : null),
                                           gain, c, Monde, g => TypesDe(g, c.LesReglages))
                    : 0m));

            // « Les bonus apportés par les challenges réussis sont augmentés de N % » (type 17 du
            // client, 49 jours sur 376) : dans la couche des défis, une part en plus de ce qu'ils
            // donnent déjà, avec les mêmes conditions que les autres bonus (étape D1b-135b).
            RegistreTaux.Actuel.Inscrire(new SourceTaux(SourceDefis, CoucheTaux.Defis, (gain, c) =>
            {
                if (c.EnAreneDAmes || !c.LesReglages.Booleen(CleBonus)) return 0m;
                decimal enPlus = BonusDuJour.DefisAugmentes(
                    EntreeDuJour(c.Maintenant.HasValue ? JourDe(c.Maintenant.Value.ToUniversalTime()) : null),
                    gain, c, Monde, BonusDuJour.LireTypes(c.LesReglages.Valeur(CleTypesDefis)));
                // Une ligne par monstre (l'XP) : le butin se calcule objet par objet et noierait le journal.
                if (enPlus > 0m && gain == GainTaux.Xp)
                    Program.LogDebug($"[Almanax] Challenges augmentés : monstre {c.Monstre}, défis +{c.DefisXp} % " +
                                     $"et +{enPlus:0.##} % de plus (XP ; le butin suit la même règle).");
                return enPlus;
            }));

            var e = EntreeDuJour();
            Console.WriteLine($"[Almanax] Jour {Aujourdhui:dd/MM/yyyy} : entrée {e?.Id.ToString() ?? "aucune"}, " +
                              $"quête {e?.Quete ?? 0}, {e?.Bonus.Length ?? 0} bonus.");
        }

        /// <summary>Les types de bonus du client qui touchent ce gain (réglages).</summary>
        internal static ISet<int> TypesDe(GainTaux gain, ServiceReglages reglages) => gain switch
        {
            GainTaux.Xp => BonusDuJour.LireTypes(reglages.Valeur(CleTypesXp)),
            GainTaux.Butin => BonusDuJour.LireTypes(reglages.Valeur(CleTypesButin)),
            GainTaux.XpMetier => BonusDuJour.LireTypes(reglages.Valeur(CleTypesXpMetier)),
            _ => new HashSet<int>(),
        };

        /// <summary>
        /// Une quête d'offrande déjà rendue se reprend un autre jour seulement (repeatType 3 du client :
        /// une fois par jour). Les autres quêtes répétables ne changent pas.
        /// </summary>
        internal static bool RepetitionPermise(int quete)
            => RepetitionPermise(quete, SessionContext.State.CharacterId, Aujourdhui, MagasinAlmanax.Actuel);

        internal static bool RepetitionPermise(int quete, long personnage, DateTime jour, MagasinAlmanax magasin)
        {
            if (!CalendrierAlmanax.Quetes.Contains(quete)) return true;
            try
            {
                return !magasin.DejaCeJour(personnage, jour);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Almanax] Offrandes illisibles ({ex.Message}) : la quête {quete} n'est pas redonnée.");
                return false;
            }
        }

        private static void QueteTerminee(int quete)
        {
            if (!CalendrierAlmanax.Quetes.Contains(quete)) return;
            long personnage = SessionContext.State.CharacterId;
            if (personnage == 0) return;
            try
            {
                MagasinAlmanax.Actuel.Noter(personnage, quete, Aujourdhui);
                Console.WriteLine($"[Almanax] Offrande {quete} rendue par le personnage {personnage} le {Aujourdhui:dd/MM/yyyy}.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Almanax] Offrande {quete} non notée : {ex.Message}");
            }
        }

        /// <summary>
        /// En parlant à celui qui donne l'offrande du jour (Théodoran Ax, au temple) : la quête du jour
        /// est donnée si elle peut l'être. Appelé par <c>NpcHandler</c> juste avant que les objectifs
        /// « parler à » et « ramener à » se cochent : l'offrande déjà dans le sac part dans la même
        /// conversation.
        /// </summary>
        internal static async Task AuDialogueAsync(NetworkStream stream, int pnj, long carte)
        {
            if (!ReglagesServeur.Booleen(CleOffrande)) return;
            var jour = EntreeDuJour();
            var book = Quests.Book;
            var log = Quests.Log;
            if (jour == null || book == null || log == null || jour.Quete == 0) return;

            var quete = book.Of(jour.Quete);
            if (quete == null || !DonneeIci(quete, pnj, carte)) return;
            if (!log.CanStart(jour.Quete, out _)) return;
            if (!await Quests.StartAsync(stream, jour.Quete)) return;

            var (objet, nombre) = Offrande(quete);
            string langue = SessionContext.State.Language;
            if (objet > 0)
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Lqn,
                    ConnectionProtocol.BuildNotice(TextesAlmanax.Get(langue, "quete_donnee", nombre, NomObjet(objet, langue)))));
            Console.WriteLine($"[Almanax] Quête {jour.Quete} donnée par le PNJ {pnj} (jour {jour.Id}).");
        }

        internal static bool DonneeIci(Quest quete, int pnj, long carte)
            => quete.Givers.Any(g => g.NpcId == pnj && (g.MapId == 0 || g.MapId == carte));

        /// <summary>L'objet et la quantité que demande l'offrande (l'objectif « ramener à »).</summary>
        internal static (int Objet, int Nombre) Offrande(Quest quete)
        {
            foreach (var etape in quete.Steps)
                foreach (var o in etape.Objectives)
                    if (o.ItemId > 0 && o.ConsumesItems) return (o.ItemId, o.ItemCount);
            return (0, 0);
        }

        internal static string NomObjet(int objet, string? langue)
        {
            try
            {
                using var c = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT NameId FROM ItemTemplates WHERE Id = $i;";
                q.Parameters.AddWithValue("$i", objet);
                if (q.ExecuteScalar() is long cle && cle > 0)
                {
                    string nom = TextesClient.Nom(cle, langue);
                    if (nom.Length > 0) return nom;
                }
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Almanax] Nom de l'objet {objet} illisible : {ex.Message}");
            }
            return "#" + objet;
        }

        /// <summary>Ce que dit <c>.almanax</c> (sans réseau : testé tel quel).</summary>
        internal static List<string> Lignes(string? langue, JourAlmanax? jour, DateTime date, bool dejaFaite,
                                            Func<long, string> texteClient, Func<int, string> nomObjet,
                                            QuestCatalogue? book, ServiceReglages reglages)
        {
            if (jour == null) return new() { TextesAlmanax.Get(langue, "inconnu") };
            var lignes = new List<string>
            {
                TextesAlmanax.Get(langue, "titre", date.ToString("dd/MM/yyyy"), texteClient(jour.NomId)),
            };
            string description = texteClient(jour.DescriptionId);
            if (description.Length > 0) lignes.Add(TextesAlmanax.Get(langue, "bonus", description));

            var appliques = new List<string>();
            foreach (var (gain, cle) in new[] { (GainTaux.Xp, "gain.xp"), (GainTaux.Butin, "gain.butin"), (GainTaux.XpMetier, "gain.xp_metier") })
            {
                var types = TypesDe(gain, reglages);
                foreach (var b in jour.Bonus.Where(b => types.Contains(b.Type)))
                    appliques.Add(TextesAlmanax.Get(langue, cle, b.Montant) + Condition(langue, b));
            }
            var typesDefis = BonusDuJour.LireTypes(reglages.Valeur(CleTypesDefis));
            foreach (var b in jour.Bonus.Where(b => typesDefis.Contains(b.Type)))
                appliques.Add(TextesAlmanax.Get(langue, "gain.defis", b.Montant) + Condition(langue, b));
            lignes.Add(appliques.Count > 0 && reglages.Booleen(CleBonus)
                ? TextesAlmanax.Get(langue, "applique", string.Join(", ", appliques))
                : TextesAlmanax.Get(langue, "applique_rien"));

            var quete = book?.Of(jour.Quete);
            if (quete != null)
            {
                var (objet, nombre) = Offrande(quete);
                if (objet > 0) lignes.Add(TextesAlmanax.Get(langue, "offrande", nombre, nomObjet(objet)));
            }
            lignes.Add(TextesAlmanax.Get(langue, dejaFaite ? "faite" : "a_faire"));
            return lignes;
        }

        private static string Condition(string? langue, BonusAlmanax b)
        {
            if (b.Criteres.Length == 0) return "";
            int t = b.Criteres[0].Type;
            string quoi = t switch
            {
                1 or 2 => "condition.lieu",
                3 or 4 => "condition.monstre",
                5 => "condition.metier",
                _ => "condition.autre",
            };
            return TextesAlmanax.Get(langue, "condition", TextesAlmanax.Get(langue, quoi));
        }
    }

    /// <summary>Le module, au démarrage (après la base : il crée sa table).</summary>
    internal sealed class ModuleAlmanax : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Almanax",
                "l'Almanax : jour du calendrier, offrande du jour chez Théodoran Ax, bonus du jour dans les taux",
                ServiceAlmanax.Demarrer) { Apres = new[] { "Database" } };
        }
    }

    /// <summary>Les réglages de l'Almanax.</summary>
    internal sealed class ReglagesAlmanax : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(ServiceAlmanax.CleOffrande, ServiceAlmanax.Module,
                "Almanax : l'offrande du jour se prend chez Théodoran Ax (une par jour et par personnage).", true);
            yield return Reglage.OuiNon(ServiceAlmanax.CleBonus, ServiceAlmanax.Module,
                "Almanax : le bonus du jour s'ajoute aux bonus personnels (XP, butin, XP des métiers).", true);
            yield return Reglage.Texte(ServiceAlmanax.CleTypesXp, ServiceAlmanax.Module,
                "Almanax : types de bonus du client qui augmentent l'XP (officiel : 1).", "1");
            yield return Reglage.Texte(ServiceAlmanax.CleTypesButin, ServiceAlmanax.Module,
                "Almanax : types de bonus du client qui augmentent le butin (officiel : 16).", "16");
            yield return Reglage.Texte(ServiceAlmanax.CleTypesXpMetier, ServiceAlmanax.Module,
                "Almanax : types de bonus du client qui augmentent l'XP des métiers (officiel : 2).", "2");
            yield return Reglage.Texte(ServiceAlmanax.CleTypesDefis, ServiceAlmanax.Module,
                "Almanax : types de bonus du client qui augmentent le bonus des défis réussis (officiel : 17).", "17");
        }
    }

    /// <summary><c>.almanax</c> : le jour, son bonus, ce que le serveur en applique, l'offrande.</summary>
    internal sealed class CommandesAlmanax : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".almanax", ".almanax", [".almanach"], CommandHandler.CategorieJoueurs, ".almanax",
                    "L'Almanax du jour : son bonus, ce que le serveur en applique, l'offrande à faire et si elle est faite.",
                    false, ""),
                null, TraiterAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".almanax-essai", ".almanax-essai", [], CommandesQuetes.CategorieQuetes, ".almanax-essai <jour du calendrier> | vrai",
                    "Essais (D1b-235) : l'offrande d'un autre jour du calendrier se prend chez Théodoran Ax, pour tout le serveur, jusqu'à « vrai » ou au redémarrage.",
                    true, ""),
                "quetes.modifier", EssaiAsync);
        }

        private static async Task EssaiAsync(ContexteCommande c)
        {
            var mot = (c.Arguments ?? "").Trim();
            if (int.TryParse(mot, out int jour) && jour > 0) ServiceAlmanax.JourEssai = jour;
            else if (mot == "vrai") ServiceAlmanax.JourEssai = null;
            Console.WriteLine($"[Almanax] Jour d'essai : {ServiceAlmanax.JourEssai?.ToString() ?? "le vrai jour"} (demandé par le staff).");
            await c.Repondre($"Almanax : jour {ServiceAlmanax.JourEssai?.ToString() ?? "réel"} pour l'offrande.");
        }

        private static async Task TraiterAsync(ContexteCommande c)
        {
            if (!ReglagesServeur.Booleen(ServiceAlmanax.CleOffrande) && !ReglagesServeur.Booleen(ServiceAlmanax.CleBonus))
            {
                await c.Repondre(TextesAlmanax.Get(c.Langue, "coupe"));
                return;
            }
            var jour = ServiceAlmanax.Aujourdhui;
            bool faite = false;
            try { faite = MagasinAlmanax.Actuel.DejaCeJour(c.Personnage, jour); } catch { /* table absente : pas faite */ }
            var lignes = ServiceAlmanax.Lignes(c.Langue, ServiceAlmanax.EntreeDuJour(), jour, faite,
                cle => TextesClient.Nom(cle, c.Langue), objet => ServiceAlmanax.NomObjet(objet, c.Langue),
                Quests.Book, ReglagesServeur.Actuel);
            await c.Repondre(string.Join("\n", lignes));
        }
    }
}
