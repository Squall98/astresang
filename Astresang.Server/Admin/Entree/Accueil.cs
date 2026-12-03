using System;
using System.Globalization;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.Entree
{
    /// <summary>
    /// Ce que le joueur lit en entrant en jeu (étape DP-32) [3.7, A13] :
    /// <list type="bullet">
    /// <item>le message d'accueil du panel, à la place de celui du jeu officiel (l'info 89 du bloc capturé, qui
    /// renvoie vers le site d'Ankama) ;</item>
    /// <item>« Dernière connexion : hier à 21 h 04, Lyon », à la place de l'info 193/152 du jeu, qui montrait
    /// l'adresse IP. La connexion précédente est celle du COMPTE (n'importe lequel de ses personnages), pour qu'un
    /// joueur voie qu'un autre est entré chez lui ; la ville vient des listes d'IP (DP-05), l'IP n'est jamais montrée.</item>
    /// </list>
    /// Les deux partent en texte libre (lqn, ligne <see cref="InfoMessages.FreeText"/>) : le jeu n'a pas de phrase
    /// à lui pour ça. Appelé par <c>Network/WorldEntry</c> en reconstruisant le bloc d'entrée.
    /// </summary>
    public static class Accueil
    {
        /// <summary>Le message d'accueil réglé dans le panel, ou vide (rien à montrer).</summary>
        public static string Message()
        {
            try { return ReglagesServeur.Valeur(ReglagesEntree.Message).Trim(); }
            catch (Exception) { return ReglagesEntree.MessageDeDepart; }
        }

        /// <summary>Faut-il rappeler la connexion précédente ?</summary>
        public static bool DerniereConnexionMontree()
        {
            try { return ReglagesServeur.Booleen(ReglagesEntree.DerniereConnexion); }
            catch (Exception) { return true; }
        }

        /// <summary>Pour les tests et le jeu : la ville d'une adresse IP (null = inconnue). Branché par le module des comptes.</summary>
        public static Func<string, string?>? VilleDe;

        /// <summary>L'heure de Paris : celle du serveur et des joueurs (« hier à 21 h 04 »).</summary>
        private static readonly TimeZoneInfo Paris = TrouverParis();

        private static TimeZoneInfo TrouverParis()
        {
            foreach (string id in new[] { "Europe/Paris", "Romance Standard Time" })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (Exception) { }
            }
            return TimeZoneInfo.Local;
        }

        /// <summary>
        /// La phrase, sans rien lire : « Dernière connexion : hier à 21 h 04, Lyon. » ; sans ville connue,
        /// « Dernière connexion : hier à 21 h 04. ». Les jours proches en mots (aujourd'hui, hier), sinon la date.
        /// </summary>
        public static string TexteDerniereConnexion(DateTimeOffset quand, string? ville, DateTimeOffset maintenant)
        {
            var q = TimeZoneInfo.ConvertTime(quand, Paris);
            var m = TimeZoneInfo.ConvertTime(maintenant, Paris);
            int jours = (m.Date - q.Date).Days;
            string jour = jours switch
            {
                0 => "aujourd'hui",
                1 => "hier",
                _ when q.Year == m.Year => "le " + q.ToString("dd/MM", CultureInfo.InvariantCulture),
                _ => "le " + q.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            };
            string heure = $"{q.Hour} h {q.Minute:D2}";
            string lieu = string.IsNullOrWhiteSpace(ville) ? "" : ", " + ville.Trim();
            return $"Dernière connexion : {jour} à {heure}{lieu}.";
        }

        /// <summary>La phrase pour la visite précédente lue à l'entrée (la ville est cherchée ici).</summary>
        public static string TexteDerniereConnexion(DatabaseManager.LastVisit visite)
        {
            string? ville = null;
            if (!string.IsNullOrWhiteSpace(visite.Ip) && VilleDe is { } chercher)
            {
                try { ville = chercher(visite.Ip); } catch (Exception) { ville = null; }
            }
            return TexteDerniereConnexion(visite.When, ville, DateTimeOffset.Now);
        }

        /// <summary>
        /// La dernière entrée en jeu du compte, sur n'importe lequel de ses personnages, lue AVANT que celle
        /// d'aujourd'hui l'écrase (même ordre que <see cref="DatabaseManager.ReadLastVisit"/>). Null : jamais
        /// entré, ou base illisible (on se rabat alors sur le personnage).
        /// </summary>
        public static DatabaseManager.LastVisit? VisitePrecedente(long compte, string? baseMonde = null)
        {
            if (compte <= 0) return null;
            try
            {
                using var connexion = new SqliteConnection(baseMonde ?? DatabaseManager.WorldConnectionString);
                connexion.Open();
                using var q = connexion.CreateCommand();
                q.CommandText = "SELECT LastConnection, LastIp FROM Characters WHERE AccountId = $c " +
                                "AND LastConnection IS NOT NULL AND LastConnection <> '';";
                q.Parameters.AddWithValue("$c", compte);
                using var r = q.ExecuteReader();
                DatabaseManager.LastVisit? meilleure = null;
                while (r.Read())
                {
                    if (!DateTimeOffset.TryParse(r.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.None, out var quand)) continue;
                    if (meilleure != null && quand <= meilleure.When) continue;
                    meilleure = new DatabaseManager.LastVisit { When = quand, Ip = r.IsDBNull(1) ? "" : r.GetString(1) };
                }
                return meilleure;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Entrée] Dernière connexion du compte {compte} illisible : {ex.Message}");
                return null;
            }
        }
    }
}
