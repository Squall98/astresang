using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Combat
{
    internal sealed class AreneDAmes : IDeclareEffetsUsage, IDeclareReglages
    {
        internal const string CleActive = "arene_ames.active";
        internal const string CleRetour = "arene_ames.retour_defaite";
        internal const string CleBonus = "arene_ames.bonus_groupe";
        internal const string CleProgression = "arene_ames.progression_quetes";
        internal const string Fichier = "fights/arenes-ames.json";

        private sealed record Catalogue(int EffetLiberation, int EffetMonstre, int EffetBonusCapture, Dictionary<long, long> Salles);
        private static readonly Lazy<Catalogue> Donnees = new(LireCatalogue);
        private static readonly Lazy<HashSet<int>> ModelesLiberables = new(LireModeles);
        internal static int EffetLiberation => Donnees.Value.EffetLiberation;
        internal static int EffetMonstre => Donnees.Value.EffetMonstre;
        internal static int EffetBonusCapture => Donnees.Value.EffetBonusCapture;
        internal static IReadOnlyDictionary<long, long> Salles => Donnees.Value.Salles;

        internal static bool EstModeleLiberable(int modele) => ModelesLiberables.Value.Contains(modele);

        /// <summary>
        /// Étape D1b-305 : à l'usage, aussi les gemmes spirituelles et vieilles pierres (623/628 du client) auxquelles
        /// datos/objets_supposes.json donne un 4057 et leurs 4058 (le sac et l'envoi au jeu restent comme avant).
        /// </summary>
        internal static bool EstLiberableALUsage(int modele)
            => EstModeleLiberable(modele) || ObjetsSupposes.Libere(modele, EffetLiberation);

        private static Catalogue LireCatalogue()
        {
            try
            {
                var catalogue = JsonSerializer.Deserialize<Catalogue>(File.ReadAllText(Paths.ContentFile(Fichier)),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (catalogue is { EffetLiberation: > 0, EffetMonstre: > 0, EffetBonusCapture: < -2, Salles: not null }
                    && catalogue.EffetLiberation != catalogue.EffetMonstre)
                    return catalogue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Program.LogDebug($"[Arène des âmes] Lecture de {Fichier} impossible : {ex.Message}");
            }
            // Les effets restent reconnus, mais aucune salle non vérifiée ne peut consommer une pierre.
            return new Catalogue(4057, 4058, -3, new Dictionary<long, long>());
        }

        private static HashSet<int> LireModeles()
        {
            var modeles = new HashSet<int>();
            try
            {
                using var cx = new SqliteConnection(DatabaseManager.WorldConnectionString);
                cx.Open();
                using var q = cx.CreateCommand();
                q.CommandText = """
                    SELECT DISTINCT t.Id FROM ItemTemplates t, json_each(t.Data, '$.possibleEffects.Array') p
                    JOIN ItemEffects e ON e.Rid = json_extract(p.value, '$.rid')
                    WHERE e.EffectId = $effet;
                    """;
                q.Parameters.AddWithValue("$effet", EffetLiberation);
                using var lu = q.ExecuteReader();
                while (lu.Read()) modeles.Add(lu.GetInt32(0));
            }
            catch (SqliteException ex)
            {
                Program.LogDebug($"[Arène des âmes] Modèles des pierres illisibles : {ex.Message}");
            }
            return modeles;
        }

        /// <summary>Rend les dés et le groupe aux anciennes pierres, dont le sac ne gardait pas ces données.</summary>
        internal static IEnumerable<Equipment.ItemEffect> PourEnvoi(int modele, IEnumerable<Equipment.ItemEffect> effets)
        {
            if (!EstModeleLiberable(modele) || ItemUseHandler.EffetsDuModele(modele) is not { } modeleEffets)
                return effets;
            return modeleEffets.Concat(effets.Where(e => e.Effect != EffetLiberation && e.Effect != EffetMonstre));
        }

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(EffetLiberation, "libère une âme en arène",
                (_, _, _) => new Prevision(1), Appliquer)
            {
                Preparer = Preparer,
                // D1b-181b : la pierre part seulement une fois le combat installé (voir Appliquer).
                RetireLuiMeme = true,
            };
        }

        private static MessageJeu? Preparer(ContexteUsage usage, IReadOnlyList<Equipment.ItemEffect> effets)
        {
            if (!ReglagesServeur.Booleen(CleActive) || !EstLiberableALUsage(usage.Objet.Template)
                || effets.Count(e => e.Effect == EffetLiberation) != 1
                || FightHandler.PreparerAreneDAmes(effets) is not FightInstance combat)
                return MessageJeu.PasLesConditions;

            combat.BonusGroupeArene = BonusEnregistre(usage.Objet.Effects);
            usage.CombatPrepare = combat;
            return null;
        }

        internal static int? BonusEnregistre(IReadOnlyList<Equipment.ItemEffect> effets)
        {
            foreach (var effet in effets)
                if (effet.Effect == EffetBonusCapture && effet.Value is >= -100 and <= 1000)
                    return (int)effet.Value;
            return null;
        }

        /// <summary>Les effets du modèle et le bonus du groupe au moment de la capture.</summary>
        internal static string? EffetsCaptures(int modele, int bonus)
        {
            var effets = ItemUseHandler.EffetsDuModele(modele);
            if (effets == null || !effets.Any(e => e.Effect == EffetLiberation)) return null;
            // Un effet interne négatif suit la pierre lors des transferts et reste absent du protocole.
            return Forgemagic.Serialize(effets.Append(new Equipment.ItemEffect(EffetBonusCapture, bonus, 0, 0)));
        }

        internal static string? EffetsSansBonus(int modele)
            => ItemUseHandler.EffetsDuModele(modele) is { } effets ? Forgemagic.Serialize(effets) : null;

        /// <summary>
        /// D1b-181b (relecture D1b-192, M2) : le combat s'installe d'abord, la pierre est retirée ensuite. Si
        /// l'installation ou le retrait échoue, l'installation est défaite et la pierre reste : aucune trame
        /// n'est encore partie à ce moment-là.
        /// </summary>
        private static Task Appliquer(ContexteUsage usage, Equipment.ItemEffect _, long __)
        {
            var combat = usage.CombatPrepare!;
            var joueur = SessionContext.State;
            var avant = (joueur.MapId, joueur.CellId, joueur.RoleplayMapId, joueur.RoleplayCellId, joueur.CurrentFightMobId);
            List<GameSession> groupe;
            try
            {
                groupe = FightHandler.InstallerAreneDAmes(combat);
                bool retire = usage.RetraitDiffere is not { } r
                              || DatabaseManager.DestroyCharacterItem(r.Personnage, r.Uid, r.Quantite);
                if (!retire) throw new InvalidOperationException("pierre non retirée");
            }
            catch (Exception ex)
            {
                FightHandler.DefaireAreneDAmes(combat, joueur, avant);
                Program.LogDebug($"[Arène des âmes] Combat #{combat.FightId} non lancé, la pierre reste : {ex.Message}");
                return Task.CompletedTask;
            }
            if (usage.RetraitDiffere != null) usage.Retire = true;
            Console.WriteLine($"[Arène des âmes] Pierre {usage.Objet.Template} libérée : combat #{combat.FightId} sur la carte {combat.MapId}, "
                              + $"{combat.Rojo.Count} monstre(s).");
            usage.ApresUsage = () => FightHandler.EntrerDansAreneDAmesAsync(usage.Stream, combat, groupe);
            return Task.CompletedTask;
        }

        /// <summary>Les effets 4058 donnent le modèle en Value et le grade en DiceNum, dans l'ordre du modèle.</summary>
        internal static List<MobSpawnManager.MobMember>? LireGroupe(IReadOnlyList<Equipment.ItemEffect> effets)
        {
            var membres = new List<MobSpawnManager.MobMember>();
            foreach (var effet in effets)
            {
                if (effet.Effect != EffetMonstre) continue;
                if (effet.Value is <= 0 or > int.MaxValue
                    || effet.DiceNum is <= 0 or > MobSpawnManager.MobMember.MaxWrittenGrades)
                    return null;

                int id = (int)effet.Value;
                int indice = (int)effet.DiceNum - 1;
                var monstre = MobSpawnManager.GetMonsterData(id);
                if (monstre == null || indice >= monstre.Grades.Count) return null;
                membres.Add(new MobSpawnManager.MobMember
                {
                    Monster = monstre, GradeIndex = indice, Level = monstre.Grades[indice].Level,
                });
            }
            return membres.Count == 0 ? null : membres;
        }

        public IEnumerable<Reglage> Declarer()
        {
            const string module = "Arène des âmes";
            yield return Reglage.OuiNon(CleActive, module, "Libération des pierres d’âme pleines dans les salles d’arène.", true);
            yield return Reglage.UnParmi(CleRetour, module, "Retour après une défaite en arène (supposé).",
                "sur_place", "sur_place", "sauvegarde", "depart");
            yield return Reglage.Nombre(CleBonus, module, "Bonus ou malus d’XP et de butin des pierres sans valeur connue (supposé).",
                0, -100, 1000);
            yield return Reglage.OuiNon(CleProgression, module,
                "Autoriser les objectifs de quête de victoire en arène (supposé).", false);
        }
    }
}
