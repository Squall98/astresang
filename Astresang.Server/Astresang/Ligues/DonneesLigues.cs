using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Ligues
{
    /// <summary>
    /// Les ligues et les saisons du Kolizéum, telles que le client 3.6.10.11 les décrit (étape D1b-278) :
    /// <c>ArenaLeaguesDataRoot</c> (26 ligues, de Bronze I à Légende) et <c>ArenaLeagueSeasonsDataRoot</c>
    /// (11 saisons). Extraites dans <c>datos/arena_leagues.json</c> par
    /// <c>developpement/D1b-278-…/essais/faire_ligues.py</c>.
    /// </summary>
    /// <remarks>
    /// Les bornes du client se chevauchent (Bronze I va jusqu'à 419, Bronze II commence à 370) : c'est une
    /// marge pour qu'une cote qui oscille ne fasse pas changer de ligue à chaque combat. Le client ne dit pas
    /// la règle exacte ; celle d'ici (<see cref="LigueApres"/>) est supposée : on garde sa ligue tant que la
    /// cote reste dans ses bornes ; en montant on prend la plus haute ligue dont le seuil est atteint, en
    /// descendant la plus basse dont le plafond couvre la cote.
    /// </remarks>
    internal sealed class DonneesLigues
    {
        internal const string Fichier = "arena_leagues.json";

        internal sealed record Ligue(int Id, string Nom, int Ornement, bool Derniere, int Min, int Max)
        {
            internal bool Contient(int cote) => cote >= Min && cote <= Max;
        }

        internal sealed record Saison(int Id, string Nom, DateTime Debut, DateTime Fin, int Drapeau);

        internal IReadOnlyList<Ligue> Ligues { get; }
        internal IReadOnlyList<Saison> Saisons { get; }

        internal DonneesLigues(IEnumerable<Ligue> ligues, IEnumerable<Saison> saisons)
        {
            Ligues = ligues.OrderBy(l => l.Min).ThenBy(l => l.Id).ToArray();
            Saisons = saisons.OrderBy(s => s.Debut).ToArray();
            if (Ligues.Count == 0) throw new InvalidDataException("Aucune ligue de Kolizéum.");
        }

        internal static DonneesLigues Lire(string chemin)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            var ligues = doc.RootElement.GetProperty("ligues").EnumerateArray().Select(l => new Ligue(
                l.GetProperty("id").GetInt32(), l.GetProperty("nom").GetString() ?? "",
                l.GetProperty("ornement").GetInt32(), l.GetProperty("derniere").GetBoolean(),
                l.GetProperty("min").GetInt32(), l.GetProperty("max").GetInt32()));
            var saisons = doc.RootElement.GetProperty("saisons").EnumerateArray().Select(s => new Saison(
                s.GetProperty("id").GetInt32(), s.GetProperty("nom").GetString() ?? "",
                Date(s.GetProperty("debut").GetString()), Date(s.GetProperty("fin").GetString()),
                s.GetProperty("drapeau").GetInt32()));
            return new DonneesLigues(ligues.ToList(), saisons.ToList());
        }

        private static DateTime Date(string? texte)
            => string.IsNullOrEmpty(texte) ? DateTime.MinValue
                : DateTime.Parse(texte, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

        internal Ligue? ParId(int id) => Ligues.FirstOrDefault(l => l.Id == id);

        /// <summary>La ligue d'une cote, en partant de <paramref name="actuelle"/> (null : première fois).</summary>
        internal Ligue LigueApres(Ligue? actuelle, int cote)
        {
            if (actuelle != null && actuelle.Contient(cote)) return actuelle;
            bool monte = actuelle != null && cote > actuelle.Max;
            if (monte)
                return Ligues.LastOrDefault(l => l.Min <= cote) ?? Ligues[0];
            // Première fois, ou descente : la plus basse ligue dont le plafond couvre la cote.
            return Ligues.FirstOrDefault(l => l.Max >= cote && l.Min <= cote)
                ?? Ligues.FirstOrDefault(l => l.Max >= cote)
                ?? Ligues[^1];
        }

        /// <summary>
        /// La saison en cours à cette date ; après la dernière saison connue du client, celle-ci continue
        /// (supposé : le serveur n'a pas d'autre calendrier). Avant la première : la première.
        /// </summary>
        internal Saison? SaisonA(DateTime maintenant)
        {
            if (Saisons.Count == 0) return null;
            return Saisons.FirstOrDefault(s => s.Debut <= maintenant && maintenant < s.Fin)
                ?? Saisons.LastOrDefault(s => s.Debut <= maintenant)
                ?? Saisons[0];
        }
    }
}
