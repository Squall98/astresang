using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Ligues;
using Astresang.Server.Ajouts.MissionsGuilde;
using Astresang.Server.Ajouts.Montures;
using Astresang.World.Achievements;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Succes
{
    /// <summary>
    /// Les compteurs des succès que tiennent les systèmes ajoutés à la V1 (étape D1b-297) : élevage (EB), missions de
    /// guilde (NC, NT), ligues du Kolizéum (lB). Ils vivent dans les tables de leur module ; les succès les lisent ici,
    /// un code d'un coup (une requête), et <see cref="SuiviSucces"/> les garde en mémoire jusqu'au signal suivant du
    /// système (<see cref="ServiceSucces.Signaler"/>). Rien n'est recopié dans la table des compteurs des succès : le
    /// module reste seul à les tenir, et un personnage d'avant l'étape voit ses naissances, missions et ligues comptées.
    /// </summary>
    /// <remarks>
    /// Les bribes de rêve (ET, EY, EW, EZ) et les épreuves (EJ) ne sont pas ici : DreamHandler les écrit déjà dans les
    /// compteurs des succès (étape D1b-283). Le rang d'ordre (Pr) et le niveau d'alignement (Pa) sont lus dans la session.
    /// </remarks>
    internal static class SourcesSucces
    {
        /// <summary>Lit tous les compteurs d'un code pour un personnage : clé → valeur.</summary>
        internal delegate IReadOnlyDictionary<int, long> Source(long personnage);

        private static readonly Dictionary<string, Source> _sources = new(StringComparer.Ordinal)
        {
            [AchievementCounters.Births] = Naissances,
            [AchievementCounters.GuildMissions] = Missions,
            [AchievementCounters.GuildTokens] = Guildatons,
            [AchievementCounters.League] = LiguesDuPersonnage,
        };

        /// <summary>Les codes tenus par un système.</summary>
        internal static IReadOnlyCollection<string> Codes => _sources.Keys;

        internal static bool Tient(string code) => _sources.ContainsKey(code);

        /// <summary>Remplace une source (tests).</summary>
        internal static void Remplacer(string code, Source source) => _sources[code] = source;

        /// <summary>Les compteurs d'un code ; vide si le système est coupé ou sa table illisible (le succès attend).</summary>
        internal static IReadOnlyDictionary<int, long> Lire(string code, long personnage)
        {
            if (!_sources.TryGetValue(code, out var source)) return Vide;
            try
            {
                return source(personnage);
            }
            catch (Exception ex)
            {
                PannesSucces.Noter($"compteurs {code} du personnage {personnage}", ex);
                return Vide;
            }
        }

        private static readonly IReadOnlyDictionary<int, long> Vide = new Dictionary<int, long>();

        // ─── Élevage : RidesCompteurs (D1b-294) ───────────────────────────────

        /// <summary>EB : <c>naissances</c> sous 0, <c>naissances.m&lt;modèle&gt;</c> sous le modèle.</summary>
        private static IReadOnlyDictionary<int, long> Naissances(long personnage)
        {
            var d = new Dictionary<int, long>();
            foreach (var (cle, valeur) in CompteursMontures.Tous(personnage))
            {
                if (cle == CompteursMontures.Naissances) d[AchievementCounters.Any] = valeur;
                else if (CompteursMontures.ModeleDe(cle) is int modele) d[modele] = valeur;
            }
            return d;
        }

        // ─── Missions de guilde (D1b-282) ─────────────────────────────────────

        /// <summary>NC : missions faites par supercatégorie (1 Donjon, 2 Régulation, 3 Anomalie, 4 Songes, 5 Contrat).</summary>
        private static IReadOnlyDictionary<int, long> Missions(long personnage)
            => CompteursMissionsGuilde.MissionsFaitesParSupercategorie(personnage).ToDictionary(x => x.Key, x => (long)x.Value);

        /// <summary>NT : guildatons remis au sac, toutes semaines (ceux encore à réclamer ne sont pas « obtenus »).</summary>
        private static IReadOnlyDictionary<int, long> Guildatons(long personnage)
            => new Dictionary<int, long> { [AchievementCounters.Any] = CompteursMissionsGuilde.GuildatonsRemis(personnage) };

        // ─── Ligues du Kolizéum (D1b-278, D1b-279) ────────────────────────────

        /// <summary>lB : les ligues où le personnage est, tous modes et toutes saisons (ligue → nombre de lignes).</summary>
        private static IReadOnlyDictionary<int, long> LiguesDuPersonnage(long personnage)
        {
            var d = new Dictionary<int, long>();
            using var connexion = new SqliteConnection(ServiceLigues.Chaine());
            connexion.Open();
            foreach (var (ligue, lignes) in MagasinLigues.Ligues(connexion, personnage)) d[ligue] = lignes;
            return d;
        }
    }
}
