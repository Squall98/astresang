using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.Etoiles
{
    /// <summary>
    /// Les étoiles des groupes de monstres (étape D1b-35) : un groupe que personne ne bat gagne un
    /// bonus d'XP et de butin avec le temps, comme l'ancien jeu officiel (+2 % par heure, une étoile
    /// tous les 20 %, 10 étoiles et +200 % au plus en 100 h ; règle retirée par Ankama en 2.51,
    /// gardée ici). Réglable dans le panel (module « Monstres »).
    /// </summary>
    /// <remarks>
    /// <para>Le client 3.6 n'a plus de champ pour l'âge d'un groupe : le message du groupe (lit :
    /// alignement, monstres, variantes, texte, partage du butin) et l'infobulle (lootShare, malus,
    /// vagues) n'en ont pas ; « ageBonus » n'existe plus que pour les ressources. Les étoiles se
    /// disent donc dans le chat : au début du combat, et par <c>.etoiles</c> sur la carte.</para>
    /// <para>Le bonus est figé au début du combat (<see cref="FightEvents.Empieza"/>), pour chaque
    /// combattant, lu par la source « etoiles » de la couche Monstre du registre des taux (donc
    /// aussi par <c>.taux</c> pendant le combat), et oublié au partage (<see cref="FightEvents.AlRepartir"/>).
    /// Un groupe battu disparaît et son remplaçant naît à zéro ; un combat perdu ne lui retire rien
    /// (comme l'officiel).</para>
    /// </remarks>
    public static class EtoilesGroupes
    {
        public const string CleActif = "etoiles.actif";
        public const string CleParHeure = "etoiles.pourcent_par_heure";
        public const string ClePlafond = "etoiles.plafond";
        public const string CleDonjons = "etoiles.donjons";
        public const string CleAgeDepart = "etoiles.age_au_demarrage";

        /// <summary>Une étoile tous les 20 % de bonus, comme l'officiel.</summary>
        public const int PourcentParEtoile = 20;

        /// <summary>Le nom de la source au registre des taux.</summary>
        public const string NomSource = "etoiles";

        /// <summary>Le bonus figé au début du combat, par combattant.</summary>
        private static readonly ConcurrentDictionary<long, int> BonusDuCombat = new();

        private static int _abonne;

        /// <summary>Le bonus d'un groupe de cet âge, en pour cent (entier, plafonné).</summary>
        public static int BonusPourAge(TimeSpan age, ServiceReglages? reglages = null)
        {
            var r = reglages ?? ReglagesServeur.Actuel;
            if (!r.Booleen(CleActif) || age <= TimeSpan.Zero) return 0;
            long parHeure = r.Entier(CleParHeure);
            long plafond = r.Entier(ClePlafond);
            if (parHeure <= 0 || plafond <= 0) return 0;
            double brut = Math.Floor(age.TotalHours) * parHeure;
            return (int)Math.Min(plafond, brut);
        }

        /// <summary>Le bonus d'un groupe maintenant.</summary>
        public static int BonusDe(MobSpawnManager.MobGroup groupe, DateTime? maintenant = null, ServiceReglages? reglages = null)
            => BonusPourAge((maintenant ?? DateTime.UtcNow) - groupe.NeLe, reglages);

        /// <summary>Le nombre d'étoiles d'un bonus : une tous les 20 %, en dessous.</summary>
        public static int EtoilesDe(int bonus) => Math.Max(0, bonus) / PourcentParEtoile;

        /// <summary>
        /// Donne aux groupes déjà là au démarrage un âge au hasard entre zéro et le plafond
        /// (le monde ne naît pas tout neuf à chaque redémarrage). Réglage <c>etoiles.age_au_demarrage</c>.
        /// </summary>
        public static void VieillirAuDemarrage(IEnumerable<MobSpawnManager.MobGroup> groupes, Random? hasard = null,
                                               DateTime? maintenant = null, ServiceReglages? reglages = null)
        {
            var r = reglages ?? ReglagesServeur.Actuel;
            if (!r.Booleen(CleActif) || !r.Booleen(CleAgeDepart)) return;
            long parHeure = r.Entier(CleParHeure);
            long plafond = r.Entier(ClePlafond);
            if (parHeure <= 0 || plafond <= 0) return;
            double heuresMax = (double)plafond / parHeure;
            var h = hasard ?? Random.Shared;
            var t = maintenant ?? DateTime.UtcNow;
            foreach (var g in groupes.ToList())
                g.NeLe = t - TimeSpan.FromHours(h.NextDouble() * heuresMax);
        }

        /// <summary>
        /// Si ce combat compte les étoiles : contre un groupe du monde, qui part quand on le bat,
        /// hors salle de donjon (sauf réglage).
        /// </summary>
        internal static bool Compte(FightInstance combat, bool estUneSalle, ServiceReglages? reglages = null)
        {
            var r = reglages ?? ReglagesServeur.Actuel;
            if (!r.Booleen(CleActif)) return false;
            if (!combat.Reglas.ReparteBotin || !combat.Reglas.BorraElGrupoAlGanar) return false;
            if (estUneSalle && !r.Booleen(CleDonjons)) return false;
            return true;
        }

        /// <summary>Fige le bonus d'un groupe pour ceux qui le combattent. Rend le bonus figé.</summary>
        internal static int Figer(IEnumerable<long> combattants, MobSpawnManager.MobGroup groupe, DateTime? maintenant = null,
                                  ServiceReglages? reglages = null)
        {
            int bonus = BonusDe(groupe, maintenant, reglages);
            foreach (long id in combattants)
            {
                if (bonus > 0) BonusDuCombat[id] = bonus;
                else BonusDuCombat.TryRemove(id, out _);
            }
            return bonus;
        }

        /// <summary>Le bonus d'étoiles du combat en cours de ce personnage (0 hors combat).</summary>
        public static int BonusEnCours(long personnage) => BonusDuCombat.TryGetValue(personnage, out int b) ? b : 0;

        internal static void Oublier(long personnage) => BonusDuCombat.TryRemove(personnage, out _);

        /// <summary>La source de la couche Monstre : XP et butin, comme l'officiel.</summary>
        public static SourceTaux Source() => new(NomSource, CoucheTaux.Monstre, (gain, c) =>
            !c.EnAreneDAmes && gain is GainTaux.Xp or GainTaux.Butin ? BonusEnCours(c.Personnage) : 0m);

        /// <summary>
        /// Une étoile vide : la même étoile en gris. « ☆ » n'est pas dans la police du chat (INV-101, étape D1b-132).
        /// </summary>
        public const string EtoileVide = "<color=#5c5c5c>★</color>";

        /// <summary>Les étoiles en texte, pleines puis grises (sur le plafond).</summary>
        public static string Dessin(int bonus, ServiceReglages? reglages = null)
        {
            var r = reglages ?? ReglagesServeur.Actuel;
            int max = Math.Max(1, (int)(r.Entier(ClePlafond) / PourcentParEtoile));
            int n = Math.Min(max, EtoilesDe(bonus));
            return new string('★', n) + string.Concat(Enumerable.Repeat(EtoileVide, max - n));
        }

        /// <summary>Branche le module : la source au registre, le début et le partage des combats.</summary>
        public static void Abonner()
        {
            if (System.Threading.Interlocked.Exchange(ref _abonne, 1) == 1) return;
            RegistreTaux.Actuel.Inscrire(Source());
            FightEvents.Empieza += AuDebut;
            FightEvents.AlRepartir += r => Oublier(r.Personaje);
            FightEvents.Anula += f => { foreach (var x in f.Todos) Oublier(x.Id); };
        }

        private static void AuDebut(FightInstance combat)
        {
            var groupe = MobSpawnManager.GetMobGroupById(combat.DefenderLeaderId);
            if (groupe == null) return;
            if (!Compte(combat, DungeonManager.IsRoom(combat.RoleplayMapId))) return;

            var joueurs = combat.Azul.Where(f => !f.EsInvocado && !f.EsIlusion).Select(f => f.Id).ToList();
            int bonus = Figer(joueurs, groupe);
            Program.LogDebug($"[Etoiles] Combat {combat.FightId} contre le groupe #{groupe.MobId} : " +
                             $"{EtoilesDe(bonus)} étoile(s), +{bonus} % d'XP et de butin.");
            if (bonus <= 0) return;

            foreach (long id in joueurs)
            {
                var session = SessionRegistry.FindByCharacter(id);
                if (session == null) continue;
                string texte = TextesEtoiles.Get(session.State.Language, "combat", Dessin(bonus), EtoilesDe(bonus), bonus);
                _ = session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
            }
        }

        /// <summary>Les lignes de <c>.etoiles</c> : les groupes de la carte et leurs étoiles.</summary>
        internal static List<string> LignesCarte(IReadOnlyList<MobSpawnManager.MobGroup> groupes, string? langue,
                                                 bool salle, DateTime? maintenant = null, ServiceReglages? reglages = null)
        {
            var r = reglages ?? ReglagesServeur.Actuel;
            var lignes = new List<string>();
            if (!r.Booleen(CleActif)) { lignes.Add(TextesEtoiles.Get(langue, "eteint")); return lignes; }
            if (salle && !r.Booleen(CleDonjons)) { lignes.Add(TextesEtoiles.Get(langue, "donjon")); return lignes; }
            var vivants = groupes.Where(g => g.Members.Count > 0).ToList();
            if (vivants.Count == 0) { lignes.Add(TextesEtoiles.Get(langue, "aucun")); return lignes; }

            lignes.Add(TextesEtoiles.Get(langue, "titre", vivants.Count));
            foreach (var g in vivants.OrderByDescending(g => BonusDe(g, maintenant, r)))
            {
                int bonus = BonusDe(g, maintenant, r);
                int niveau = g.Members.Sum(m => m.Level);
                lignes.Add(TextesEtoiles.Get(langue, "groupe", g.Members.Count, niveau, Dessin(bonus, r), bonus, g.CellId));
            }
            return lignes;
        }
    }

    /// <summary>Les réglages des étoiles, dans le panel (module « Monstres »).</summary>
    internal sealed class ReglagesEtoiles : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(EtoilesGroupes.CleActif, "Monstres",
                "Étoiles des groupes : un groupe que personne ne bat gagne un bonus d'XP et de butin avec le temps " +
                "(une étoile tous les 20 %). Non : plus d'étoiles (départ, comme Dofus 3, D1b-237).", false);
            yield return Reglage.Nombre(EtoilesGroupes.CleParHeure, "Monstres",
                "Étoiles des groupes : bonus gagné par heure sans combat, en % (officiel : 2).", 2, 0, 100);
            yield return Reglage.Nombre(EtoilesGroupes.ClePlafond, "Monstres",
                "Étoiles des groupes : bonus le plus haut, en % (officiel : 200, soit 10 étoiles).", 200, 0, 1000);
            yield return Reglage.OuiNon(EtoilesGroupes.CleDonjons, "Monstres",
                "Étoiles des groupes aussi dans les salles de donjon.", false);
            yield return Reglage.OuiNon(EtoilesGroupes.CleAgeDepart, "Monstres",
                "Étoiles des groupes : au démarrage du serveur, chaque groupe reçoit un âge au hasard (sinon tous repartent de zéro).",
                true);
        }
    }

    /// <summary>Le module, au démarrage.</summary>
    internal sealed class ModuleEtoiles : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Etoiles",
                "les étoiles des groupes de monstres : bonus d'XP et de butin d'un groupe que personne ne bat",
                EtoilesGroupes.Abonner) { Apres = new[] { "Database" } };
        }
    }

    /// <summary><c>.etoiles</c> : les groupes de la carte et leurs étoiles.</summary>
    internal sealed class CommandesEtoiles : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".etoiles", ".etoiles", [".stars", ".estrellas"], CommandHandler.CategorieJoueurs, ".etoiles",
                    "Les groupes de monstres de la carte et leurs étoiles : bonus d'XP et de butin gagné par un groupe que personne ne bat.",
                    false, ""),
                null, TraiterAsync);
        }

        private static async Task TraiterAsync(ContexteCommande c)
        {
            var session = SessionRegistry.FindByCharacter(c.Personnage);
            long carte = session?.State.RoleplayMapId is long r && r != 0 ? r : session?.MapId ?? 0;
            var lignes = EtoilesGroupes.LignesCarte(MobSpawnManager.GetMobsForMap(carte), c.Langue,
                                                    DungeonManager.IsRoom(carte));
            await c.Repondre(string.Join("\n", lignes));
        }
    }

    /// <summary>Les textes des étoiles, dans les trois langues du serveur (premier jet, à valider).</summary>
    public static class TextesEtoiles
    {
        private static readonly Dictionary<string, string> Fr = new()
        {
            ["combat"] = "<color=#ffd75e>{0}</color> Ce groupe a {1} étoile(s) : <b>+{2} %</b> d'XP et de butin dans ce combat.",
            ["titre"] = "<color=#7fd4ff><b>Groupes de monstres de la carte ({0})</b></color>",
            ["groupe"] = "   {0} monstre(s), niveau {1} : <color=#ffd75e>{2}</color> +{3} % (case {4})",
            ["aucun"] = "Aucun groupe de monstres sur cette carte.",
            ["eteint"] = "Les étoiles des groupes sont désactivées sur ce serveur.",
            ["donjon"] = "Pas d'étoiles dans les salles de donjon.",
        };

        private static readonly Dictionary<string, string> Es = new()
        {
            ["combat"] = "<color=#ffd75e>{0}</color> Este grupo tiene {1} estrella(s): <b>+{2} %</b> de experiencia y botín en este combate.",
            ["titre"] = "<color=#7fd4ff><b>Grupos de monstruos del mapa ({0})</b></color>",
            ["groupe"] = "   {0} monstruo(s), nivel {1}: <color=#ffd75e>{2}</color> +{3} % (casilla {4})",
            ["aucun"] = "No hay grupos de monstruos en este mapa.",
            ["eteint"] = "Las estrellas de los grupos están desactivadas en este servidor.",
            ["donjon"] = "No hay estrellas en las salas de mazmorra.",
        };

        private static readonly Dictionary<string, string> En = new()
        {
            ["combat"] = "<color=#ffd75e>{0}</color> This group has {1} star(s): <b>+{2}%</b> XP and loot in this fight.",
            ["titre"] = "<color=#7fd4ff><b>Monster groups on this map ({0})</b></color>",
            ["groupe"] = "   {0} monster(s), level {1}: <color=#ffd75e>{2}</color> +{3}% (cell {4})",
            ["aucun"] = "No monster group on this map.",
            ["eteint"] = "Group stars are turned off on this server.",
            ["donjon"] = "No stars in dungeon rooms.",
        };

        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            var cat = (langue ?? "").Trim().ToLowerInvariant() switch { "es" => Es, "en" => En, _ => Fr };
            string format = cat.TryGetValue(cle, out string? f) ? f : Fr[cle];
            return valeurs.Length == 0 ? format : string.Format(CultureInfo.InvariantCulture, format, valeurs);
        }
    }
}
