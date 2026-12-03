using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Les quêtes vues et débloquées par le staff (étape DP-13b, Altérya PJ-OUTILS-41 et 42) : où en
    /// est un joueur, lui donner une quête, passer l'étape où il bloque, la remettre à zéro. Depuis la
    /// console du panel, sur le joueur choisi.
    /// </summary>
    internal sealed class CommandesQuetes : IDeclareCommandes
    {
        public const string CategorieQuetes = "Quêtes";

        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".quete", ".quete", [".quête", ".quest"], CategorieQuetes,
                    ".quete [n°] | donner <n°> | finir <n°> | zero <n°>",
                    "Sans rien : les quêtes en cours. Un n° : où en est la quête. « donner » la commence, « finir » valide l'étape en cours (avec ses gains), « zero » l'efface du journal (elle peut être reprise).",
                    true, ""),
                "quetes.modifier", QueteAsync);
        }

        private static string Nom(int quete, string langue)
        {
            string nom = Ajouts.ZonesQuetes.GardeZones.NomDeQuete(quete, langue);
            return nom.Length > 0 ? $"« {nom} » (n° {quete})" : $"quête {quete}";
        }

        internal static async Task QueteAsync(ContexteCommande c)
        {
            var mots = CommandesSurPlace.Mots(c.Arguments);
            var journal = Quests.Log;
            var livre = Quests.Book;
            if (journal == null || livre == null || !Quests.Ready)
            {
                await c.Repondre("Les quêtes ne sont pas chargées sur ce serveur.");
                return;
            }

            if (mots.Length == 0)
            {
                var encours = journal.Doing().ToList();
                if (encours.Count == 0) { await c.Repondre($"{GameState.CharacterName} n'a aucune quête en cours."); return; }
                await c.Repondre($"{encours.Count} quête(s) en cours pour {GameState.CharacterName} :");
                foreach (var q in encours.Take(30)) await c.Repondre($"{Nom(q.QuestId, c.Langue)}, étape {q.StepId}");
                return;
            }

            string quoi = mots.Length >= 2 ? mots[0].ToLowerInvariant() : "voir";
            string chiffre = mots.Length >= 2 ? mots[1] : mots[0];
            if (!CommandesSurPlace.Entier(chiffre, out int quete) || livre.Of(quete) == null)
            {
                await c.Repondre($"Usage : .quete [n°] | donner <n°> | finir <n°> | zero <n°>. « {chiffre} » n'est pas une quête du jeu.");
                return;
            }

            var run = journal.Run(quete);
            switch (quoi)
            {
                case "voir":
                {
                    if (run == null) { await c.Repondre($"{Nom(quete, c.Langue)} : pas commencée par {GameState.CharacterName}."); return; }
                    if (run.Finished) { await c.Repondre($"{Nom(quete, c.Langue)} : terminée par {GameState.CharacterName}."); return; }
                    var etape = livre.Step(run.StepId);
                    int total = etape?.Objectives.Count ?? 0;
                    int faits = etape?.Objectives.Count(o => run.Done.Contains(o.Id)) ?? 0;
                    await c.Repondre($"{Nom(quete, c.Langue)} : en cours, étape {run.StepId}, {faits} objectif(s) sur {total} faits.");
                    return;
                }
                case "donner" or "commencer" or "start":
                {
                    if (!await CommandesSurPlace.PasEnCombat(c)) return;
                    if (run != null) { await c.Repondre($"{Nom(quete, c.Langue)} est déjà {(run.Finished ? "terminée" : "en cours")}. Pour la refaire : .quete zero {quete}."); return; }
                    bool ok = c.Stream != null && await Quests.StartAsync(c.Stream, quete);
                    await c.Repondre(ok ? $"{Nom(quete, c.Langue)} donnée à {GameState.CharacterName}."
                                        : $"{Nom(quete, c.Langue)} n'a pas pu être donnée (ses conditions ne sont pas remplies).");
                    return;
                }
                case "finir" or "etape" or "étape" or "valider":
                {
                    if (!await CommandesSurPlace.PasEnCombat(c)) return;
                    if (run == null || run.Finished) { await c.Repondre($"{Nom(quete, c.Langue)} n'est pas en cours."); return; }
                    int avant = run.StepId;
                    if (c.Stream != null) await Quests.FinishStepAsync(c.Stream, quete);
                    var apres = journal.Run(quete);
                    await c.Repondre(apres == null ? "Rien n'a bougé."
                        : apres.Finished ? $"{Nom(quete, c.Langue)} : étape {avant} validée, quête terminée."
                        : apres.StepId != avant ? $"{Nom(quete, c.Langue)} : étape {avant} validée, maintenant l'étape {apres.StepId}."
                        : $"{Nom(quete, c.Langue)} : l'étape {avant} n'a pas pu être validée.");
                    return;
                }
                case "zero" or "zéro" or "reset" or "oublier":
                {
                    if (!await CommandesSurPlace.PasEnCombat(c)) return;
                    if (run == null) { await c.Repondre($"{Nom(quete, c.Langue)} n'est pas dans le journal de {GameState.CharacterName}."); return; }
                    long perso = GameState.CharacterId;
                    Effacer(perso, quete);
                    Quests.LoadFrom(perso);
                    if (c.Stream != null)
                    {
                        await Quests.SendJournalAsync(c.Stream);
                        await Quests.SendMarksAsync(c.Stream, GameState.MapId);
                    }
                    Console.WriteLine($"[SurPlace] {CommandesSurPlace.Qui(c)} remet à zéro la quête {quete} du personnage {perso}.");
                    await c.Repondre($"{Nom(quete, c.Langue)} effacée du journal de {GameState.CharacterName} : elle peut être reprise.");
                    return;
                }
                default:
                    await c.Repondre("Usage : .quete [n°] | donner <n°> | finir <n°> | zero <n°>.");
                    return;
            }
        }

        /// <summary>Retire la quête du journal du personnage, dans la base (la mémoire se recharge derrière).</summary>
        internal static int Effacer(long personnage, int quete)
        {
            using var cx = new SqliteConnection(DatabaseManager.WorldConnectionString);
            cx.Open();
            using var q = cx.CreateCommand();
            q.CommandText = "DELETE FROM CharacterQuests WHERE CharacterId = $c AND QuestId = $q;";
            q.Parameters.AddWithValue("$c", personnage);
            q.Parameters.AddWithValue("$q", quete);
            return q.ExecuteNonQuery();
        }
    }
}
