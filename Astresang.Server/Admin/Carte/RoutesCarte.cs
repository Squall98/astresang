using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Admin.Carte
{
    /// <summary>
    /// La carte du monde et le plan tactique du panel (étape DP-25, cahier 5.1 et 5.4, S2.2 : téléporter « sans avoir le
    /// jeu lancé »). Deux lectures, sous la fiche du personnage (droit « joueurs.consulter ») :
    ///
    ///   GET personnages/{id}/plan?carte=      le plan tactique d'une carte (par défaut celle du personnage) : ses 560
    ///                                         cases (marche, combat, ligne de vue), sa position, ses voisines
    ///   GET personnages/{id}/monde?monde=     les cartes d'un monde, une par coordonnées (par défaut le monde du
    ///                                         personnage), pour cliquer sur la carte du monde
    ///
    /// La téléportation elle-même reste <c>POST personnages/{id}/deplacer {carte, cellule}</c> (DP-12) : droit, rang,
    /// 2FA, journal du staff, en jeu ou déconnecté. Textes et réglages : <c>content/admin/carte.json</c>.
    /// </summary>
    internal static class RoutesCarte
    {
        /// <summary>Les cases d'une carte (14 × 40, comme le client).</summary>
        public const int CasesParCarte = 560;

        public static ReponseAdmin Repondre(string quoi, string requete, (long Carte, int Cellule) position)
            => quoi == "plan" ? Plan(requete, position) : Monde(requete, position);

        public static ReponseAdmin Plan(string requete, (long Carte, int Cellule) position)
        {
            long carte = long.TryParse(Requete(requete, "carte"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long c) && c > 0
                ? c : position.Carte;
            if (!SourceCarte.Cartes().TryGetValue(carte, out var info))
                return ReponseAdmin.Erreur(404, "carte-inconnue", TextesCarte.Actuels.Texte("carte-inconnue",
                    "La carte {0} n'existe pas dans le monde.", carte));

            var voisines = SourceCarte.Voisines(carte);
            return ReponseAdmin.Bien(new
            {
                carte,
                x = info.X,
                y = info.Y,
                zone = info.Zone,
                nomZone = SourceCarte.NomZone(info.Zone),
                exterieur = info.Exterieur,
                monde = info.Monde,
                cases = CasesParCarte,
                ici = position.Carte == carte ? position.Cellule : (int?)null,
                marche = SourceCarte.Marche(carte).Where(Valide).OrderBy(x => x),
                combat = SourceCarte.Combat(carte).Where(Valide).OrderBy(x => x),
                opaques = SourceCarte.Opaques(carte).Where(Valide).OrderBy(x => x),
                voisines = new { haut = voisines[0], droite = voisines[1], bas = voisines[2], gauche = voisines[3] },
            });
        }

        public static ReponseAdmin Monde(string requete, (long Carte, int Cellule) position)
        {
            var toutes = SourceCarte.Cartes();
            toutes.TryGetValue(position.Carte, out var ici);
            int monde = int.TryParse(Requete(requete, "monde"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) && m > 0
                ? m : ici?.Monde is > 0 ? ici.Monde : TextesCarte.Actuels.MondeParDefaut;

            var cartes = SourceCarte.UneParCoordonnees(monde);
            if (cartes.Count == 0)
                return ReponseAdmin.Erreur(404, "monde-inconnu", TextesCarte.Actuels.Texte("monde-inconnu",
                    "Le monde {0} n'a aucune carte connue.", monde));

            var zones = cartes.Select(c => c.Zone).Distinct().Where(z => z > 0)
                .ToDictionary(z => z.ToString(CultureInfo.InvariantCulture), SourceCarte.NomZone);
            return ReponseAdmin.Bien(new
            {
                monde,
                ici = ici == null ? null : new { carte = ici.Id, x = ici.X, y = ici.Y, monde = ici.Monde },
                // [x, y, carte, zone] : compact, un monde a des milliers de cartes.
                cartes = cartes.Select(c => new long[] { c.X, c.Y, c.Id, c.Zone }),
                zones,
            });
        }

        private static bool Valide(int cellule) => cellule >= 0 && cellule < CasesParCarte;

        private static string Requete(string requete, string nom)
        {
            foreach (string morceau in (requete ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = morceau.Split('=', 2);
                if (kv.Length == 2 && kv[0] == nom) return Uri.UnescapeDataString(kv[1].Replace('+', ' '));
            }
            return "";
        }
    }

    /// <summary>
    /// Textes et réglages des routes de la carte : <c>content/admin/carte.json</c>. Un fichier absent ou abîmé, une clé
    /// absente : la phrase de repli écrite à l'appel.
    /// </summary>
    internal sealed class TextesCarte
    {
        public const string Fichier = "admin/carte.json";
        private const int MondeParDefautRepli = 1;

        private readonly Dictionary<string, string> _textes;

        public int MondeParDefaut { get; }

        public TextesCarte(Dictionary<string, string> textes, int mondeParDefaut)
        {
            _textes = textes;
            MondeParDefaut = mondeParDefaut > 0 ? mondeParDefaut : MondeParDefautRepli;
        }

        private static readonly Lazy<TextesCarte> Lu = new(() => Lire(Paths.ContentFile(Fichier)));

        /// <summary>Ceux du fichier ; les tests mettent les leurs.</summary>
        internal static TextesCarte? Remplaces { get; set; }

        public static TextesCarte Actuels => Remplaces ?? Lu.Value;

        public static TextesCarte Lire(string chemin)
        {
            try
            {
                return File.Exists(chemin) ? Depuis(File.ReadAllText(chemin)) : new(new(), MondeParDefautRepli);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                return new(new(), MondeParDefautRepli);
            }
        }

        public static TextesCarte Depuis(string json)
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var t = new Dictionary<string, string>(StringComparer.Ordinal);
            if (doc.RootElement.TryGetProperty("textes", out var tx) && tx.ValueKind == JsonValueKind.Object)
                foreach (var p in tx.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.String) t[p.Name] = p.Value.GetString()!;
            int monde = doc.RootElement.TryGetProperty("reglages", out var r) && r.ValueKind == JsonValueKind.Object
                        && r.TryGetProperty("monde_par_defaut", out var m) && m.TryGetInt32(out int n) ? n : MondeParDefautRepli;
            return new(t, monde);
        }

        public string Texte(string cle, string repli, params object[] valeurs)
        {
            string modele = _textes.TryGetValue(cle, out var p) && !string.IsNullOrWhiteSpace(p) ? p : repli;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }
    }
}
