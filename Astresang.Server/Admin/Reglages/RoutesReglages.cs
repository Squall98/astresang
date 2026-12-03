using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.ReglagesDuPanel
{
    /// <summary>
    /// Les routes de l'historique des réglages (étape DP-17) [3.7], à côté de <c>GET</c> et <c>PUT reglages</c> :
    /// <list type="bullet">
    /// <item><c>GET reglages/historique?combien=&amp;cle=</c> : les dernières lignes, la plus récente d'abord ;</item>
    /// <item><c>POST reglages/annuler</c> <c>{ligne}</c> : remet la valeur d'avant cette ligne ;</item>
    /// <item><c>POST reglages/retour</c> <c>{date}</c> : remet tous les réglages comme à cet instant (heure de Paris ou ISO) ;</item>
    /// <item><c>POST reglages/defaut</c> <c>{cle}</c> : remet la valeur de départ.</item>
    /// </list>
    /// Revenir en arrière n'efface rien : c'est une ligne de plus dans l'historique (socle D1a-11), et un geste
    /// au journal du staff. Tout avec « Régler le serveur ».
    /// </summary>
    internal sealed class RoutesReglages
    {
        private readonly ApiAdmin _api;

        public RoutesReglages(ApiAdmin api) => _api = api;

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (m.Length != 2) return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
            switch (m[1])
            {
                case "historique":
                    return methode == "GET" ? _api.Lecture(d, DroitsStaff.ServeurRegler, _ => Historique(d.Requete)) : ApiAdmin.MauvaiseMethode();
                case "annuler":
                    return methode == "POST" ? await AnnulerAsync(d) : ApiAdmin.MauvaiseMethode();
                case "retour":
                    return methode == "POST" ? await RetourAsync(d) : ApiAdmin.MauvaiseMethode();
                case "defaut":
                    return methode == "POST" ? await DefautAsync(d) : ApiAdmin.MauvaiseMethode();
                default:
                    return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
            }
        }

        private static Dictionary<string, string> Requete(string texte)
        {
            var valeurs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string morceau in (texte ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = morceau.Split('=', 2);
                if (kv.Length == 2) valeurs[kv[0]] = Uri.UnescapeDataString(kv[1].Replace('+', ' ')).Trim();
            }
            return valeurs;
        }

        private static ReponseAdmin Historique(string requete)
        {
            var q = Requete(requete);
            int combien = q.TryGetValue("combien", out var c) && int.TryParse(c, out int n) ? Math.Clamp(n, 1, 1000) : 200;
            string? cle = q.TryGetValue("cle", out var k) && k.Length > 0 ? k : null;
            var s = ReglagesServeur.Actuel;
            var libelles = s.Catalogue.ToDictionary(r => r.Cle, r => r.Libelle, StringComparer.Ordinal);
            return ReponseAdmin.Bien(new
            {
                garde = s.Garde,
                lignes = s.Historique(combien, cle).Select(l => new
                {
                    id = l.Id,
                    quand = l.QuandUtc,
                    cle = l.Cle,
                    libelle = libelles.TryGetValue(l.Cle, out var lib) ? lib : "",
                    existe = libelles.ContainsKey(l.Cle),
                    avant = l.Avant,
                    apres = l.Apres,
                    qui = l.Qui,
                    motif = l.Motif,
                }),
            });
        }

        private static ReponseAdmin Rendre(ResultatChangement r)
            => r.Ok ? ReponseAdmin.Bien(new { bien = true, r.Cle, r.Avant, r.Apres, r.AuRedemarrage, ligne = r.IdHistorique })
                    : ReponseAdmin.Erreur(400, "reglage", r.Erreur);

        private Task<ReponseAdmin> AnnulerAsync(DemandeAdmin d)
        {
            long ligne = ApiAdmin.Nombre(d.Corps, "ligne");
            if (ligne <= 0) return Task.FromResult(ReponseAdmin.Erreur(400, "ligne", "Quelle ligne de l'historique ?"));
            return _api.GesteAsync(d, DroitsStaff.ServeurRegler, "reglage.annule", ligne.ToString(CultureInfo.InvariantCulture), null,
                (compte, nom) => Task.FromResult(Rendre(ReglagesServeur.Actuel.Annuler(ligne, $"{nom} (compte {compte})"))));
        }

        private Task<ReponseAdmin> DefautAsync(DemandeAdmin d)
        {
            string cle = ApiAdmin.Texte(d.Corps, "cle").Trim();
            if (cle.Length == 0) return Task.FromResult(ReponseAdmin.Erreur(400, "cle-reglage", "Quel réglage ?"));
            string motif = ApiAdmin.Texte(d.Corps, "motif").Trim();
            return _api.GesteAsync(d, DroitsStaff.ServeurRegler, "reglage.defaut", cle, new { motif },
                (compte, nom) => Task.FromResult(Rendre(ReglagesServeur.Actuel.RemettreParDefaut(cle, $"{nom} (compte {compte})",
                    motif.Length > 0 ? motif : "valeur de départ remise"))));
        }

        private Task<ReponseAdmin> RetourAsync(DemandeAdmin d)
        {
            string texte = ApiAdmin.Texte(d.Corps, "date").Trim();
            if (!LireDate(texte, out DateTime utc))
                return Task.FromResult(ReponseAdmin.Erreur(400, "date", "Date illisible (attendu : 08/11/2026 14:30, ou ISO)."));
            if (utc > DateTime.UtcNow.AddMinutes(1))
                return Task.FromResult(ReponseAdmin.Erreur(400, "date", "Cette date est dans le futur."));

            return _api.GesteAsync(d, DroitsStaff.ServeurRegler, "reglage.retour", utc.ToString("o", CultureInfo.InvariantCulture), null, (compte, nom) =>
            {
                var resultats = ReglagesServeur.Actuel.RevenirA(utc, $"{nom} (compte {compte})");
                var refus = resultats.Where(r => !r.Ok).ToList();
                if (refus.Count > 0 && refus.Count == resultats.Count)
                    return Task.FromResult(ReponseAdmin.Erreur(400, "reglage", string.Join(" ; ", refus.Select(r => r.Erreur))));
                return Task.FromResult(ReponseAdmin.Bien(new
                {
                    bien = true,
                    changes = resultats.Where(r => r.Ok).Select(r => new { r.Cle, r.Avant, r.Apres, r.AuRedemarrage }),
                    refus = refus.Select(r => new { r.Cle, r.Erreur }),
                }));
            });
        }

        /// <summary>« 08/11/2026 14:30 » (heure de Paris, celle du panel), ou une date ISO avec son fuseau.</summary>
        internal static bool LireDate(string texte, out DateTime utc)
        {
            utc = default;
            if (string.IsNullOrWhiteSpace(texte)) return false;
            if (DateTimeOffset.TryParse(texte, CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso)
                && (texte.EndsWith("Z", StringComparison.OrdinalIgnoreCase) || texte.Contains('+') || texte.LastIndexOf('-') > 9))
            {
                utc = iso.UtcDateTime;
                return true;
            }
            string[] formats = { "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm" };
            if (!DateTime.TryParseExact(texte, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return false;
            utc = TimeZoneInfo.ConvertTimeToUtc(local, Paris());
            return true;
        }

        private static TimeZoneInfo Paris()
        {
            foreach (string id in new[] { "Europe/Paris", "Romance Standard Time" })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (Exception) { }
            }
            return TimeZoneInfo.Local;
        }
    }
}
