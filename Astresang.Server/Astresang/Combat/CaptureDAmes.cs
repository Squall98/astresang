using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Combat
{
    /// <summary>
    /// La capture d'âme (étape D1b-120, DV.78) : une âme ne tombe pas comme un butin, elle se capture avec le
    /// sort et une pierre d'âme. Tout vient des données du client 3.6.10.11 :
    ///
    ///   la pierre   effet 705 « capture d'âme de niveau #3 au plus », #1 % de chances ; son effet 1175 pose
    ///               l'état 2768, que le sort 413 exige
    ///   le sort     413 pose l'état 2 « chercheur d'âmes » (2 tours), et le donne aux alliés éligibles
    ///   l'âme       champ « souls » de chaque monstre : l'objet et sa condition (salle du boss, quête)
    ///
    /// À la victoire, qui porte l'état et une pierre assez forte reçoit l'âme des monstres tombés, et la
    /// pierre part (les guides en comptent une par capture).
    /// </summary>
    internal static class CaptureDAmes
    {
        /// <summary>« Captura de almas de nivel #3 como máximo ».</summary>
        internal const int EffetDeCapture = 705;

        private const int CentPourCent = 100;

        internal readonly record struct Pierre(int Objet, int Chances, int NiveauMax);

        internal readonly record struct Ame(int Objet, string Condition);

        private static readonly Lazy<Dictionary<int, Pierre>> _pierres = new(LirePierres);
        private static readonly Lazy<Dictionary<int, List<Ame>>> _ames = new(LireAmes);

        internal static IReadOnlyDictionary<int, Pierre> Pierres => _pierres.Value;

        internal static IReadOnlyList<Ame> AmesDe(int monstre)
            => _ames.Value.TryGetValue(monstre, out var ames) ? ames : Array.Empty<Ame>();

        /// <summary>Le personnage cherche-t-il des âmes au moment où le combat finit ?</summary>
        internal static bool Cherche(Fighter? joueur)
            => joueur != null && joueur.IsAlive && ReglagesCaptureDAmes.Allumee()
               && joueur.Buffs.TieneEstado(ReglagesCaptureDAmes.EtatChercheur());

        /// <summary>
        /// Ce que ce combat lui fait capturer : la pierre qui sert et les âmes. Rien sans l'état, sans pierre
        /// portée assez forte, ou sans monstre tombé qui a une âme pour lui.
        /// </summary>
        /// <param name="portes">Les modèles des objets qu'il porte.</param>
        /// <param name="condition">La condition d'une âme, pour un monstre.</param>
        /// <param name="tirage">Un nombre de 0 à 100.</param>
        internal static (Pierre? Pierre, List<int> Ames) Capturer(
            Fighter? joueur, IEnumerable<Fighter> adversaires, IEnumerable<int> portes,
            Func<string, Fighter, bool> condition, Func<double> tirage)
        {
            var rien = ((Pierre?)null, new List<int>());
            if (!Cherche(joueur)) return rien;

            var siennes = portes.Where(Pierres.ContainsKey).Select(o => Pierres[o]).OrderBy(p => p.NiveauMax).ToList();
            if (siennes.Count == 0) return rien;

            var capturables = new List<(Fighter Monstre, int Objet)>();
            foreach (var monstre in adversaires)
            {
                if (!monstre.IsMonster || monstre.IsAlive || monstre.EsInvocado) continue;
                if (monstre.Level > siennes[^1].NiveauMax) continue;
                foreach (var ame in AmesDe(monstre.MonsterId))
                {
                    if (ame.Condition.Length > 0 && !condition(ame.Condition, monstre)) continue;
                    if (capturables.All(c => c.Objet != ame.Objet)) capturables.Add((monstre, ame.Objet));
                }
            }
            if (capturables.Count == 0) return rien;

            int niveau = capturables.Max(c => c.Monstre.Level);
            var pierre = siennes.First(p => p.NiveauMax >= niveau);
            if (pierre.Chances < CentPourCent && tirage() >= pierre.Chances) return rien;
            return (pierre, capturables.Select(c => c.Objet).ToList());
        }

        /// <summary>
        /// « Qo!N » d'une âme se lit « objectif N pas fait », comme dans les conditions de quête
        /// (QuestCriterion) : l'âme de la quête 1951 est écrite « Qo&gt;13679&amp;Qo!13680&amp;Qo&lt;13680 » et
        /// l'objectif 13680 est ouvert avec le reste de son étape — lue « pas ouvert » comme au butin, elle
        /// n'était jamais capturable.
        /// </summary>
        internal static string ConditionDUneAme(string condition) => ObjectifNie.Replace(condition, "Qo<$1");

        private static readonly Regex ObjectifNie = new(@"Qo!(\d+)", RegexOptions.CultureInvariant);

        private static Dictionary<int, Pierre> LirePierres()
        {
            var pierres = new Dictionary<int, Pierre>();
            try
            {
                using var connexion = new SqliteConnection(Astresang.Server.DatabaseManager.WorldConnectionString);
                connexion.Open();
                using var requete = connexion.CreateCommand();
                requete.CommandText =
                    "SELECT t.Id, e.DiceNum, e.Value FROM ItemTemplates t, " +
                    "json_each(t.Data, '$.possibleEffects.Array') p, ItemEffects e " +
                    "WHERE e.Rid = json_extract(p.value, '$.rid') AND e.EffectId = $effet;";
                requete.Parameters.AddWithValue("$effet", EffetDeCapture);
                using var lu = requete.ExecuteReader();
                while (lu.Read())
                    pierres[lu.GetInt32(0)] = new Pierre(lu.GetInt32(0), lu.GetInt32(1), lu.GetInt32(2));
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
            {
                Program.LogDebug($"[Capture d'âme] Pierres illisibles, aucune capture : {ex.Message}");
            }
            return pierres;
        }

        private static Dictionary<int, List<Ame>> LireAmes()
        {
            var ames = new Dictionary<int, List<Ame>>();
            try
            {
                using var connexion = new SqliteConnection(Astresang.Server.DatabaseManager.WorldConnectionString);
                connexion.Open();
                using var requete = connexion.CreateCommand();
                requete.CommandText = "SELECT Id, json_extract(Data, '$.souls.Array') FROM MonsterTemplates " +
                                      "WHERE json_array_length(Data, '$.souls.Array') > 0;";
                using var lu = requete.ExecuteReader();
                while (lu.Read())
                {
                    using var doc = JsonDocument.Parse(lu.GetString(1));
                    var siennes = new List<Ame>();
                    foreach (var ame in doc.RootElement.EnumerateArray())
                    {
                        string condition = ame.TryGetProperty("criterion", out var c) ? c.GetString() ?? "" : "";
                        if (ame.TryGetProperty("objectId", out var o) && o.TryGetInt32(out int objet) && objet > 0)
                            siennes.Add(new Ame(objet, ConditionDUneAme(condition)));
                    }
                    if (siennes.Count > 0) ames[lu.GetInt32(0)] = siennes;
                }
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException or JsonException)
            {
                Program.LogDebug($"[Capture d'âme] Âmes illisibles, aucune capture : {ex.Message}");
            }
            return ames;
        }
    }

    /// <summary>Les réglages de la capture d'âme.</summary>
    internal sealed class ReglagesCaptureDAmes : IDeclareReglages
    {
        internal const string CleActive = "capture_ames.active";
        internal const string CleEtat = "capture_ames.etat_chercheur";
        private const int EtatDuSort413 = 2;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(CleActive, "Combat",
                "Capture d'âme : le sort et une pierre d'âme donnent l'âme du gardien ou de l'archimonstre vaincu (DV.78).", true);
            yield return new Reglage(CleEtat, "Combat",
                "L'état « chercheur d'âmes » que pose le sort Capture d'âmes (413).",
                TypeReglage.Entier, EtatDuSort413.ToString(System.Globalization.CultureInfo.InvariantCulture))
            {
                Min = 1,
            };
        }

        internal static bool Allumee() => ReglagesServeur.Booleen(CleActive);

        internal static int EtatChercheur() => (int)ReglagesServeur.Entier(CleEtat);
    }
}
