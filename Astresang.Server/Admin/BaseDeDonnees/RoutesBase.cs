using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.BaseDeDonnees
{
    /// <summary>
    /// Les routes <c>/admin/v1/base/…</c> (étape DP-17) [V.9], pour le fondateur seul :
    /// <list type="bullet">
    /// <item><c>GET base</c> : les bases, l'interrupteur d'écriture, le profil (« Lire la base de données ») ;</item>
    /// <item><c>GET base/tables?base=</c> : les tables d'une base et leurs colonnes ;</item>
    /// <item><c>POST base/requete</c> <c>{base, sql, ecrire}</c> : lire (« Lire la base de données »), ou écrire
    /// (« Écrire dans la base », interrupteur allumé, jamais en production). Chaque requête est un geste noté au
    /// journal du staff, avec son texte.</item>
    /// </list>
    /// Les droits « base.lire » et « base.ecrire » sont au fondateur seul dans la matrice (un administrateur est
    /// refusé, et ce refus est noté) ; ce sont des actions très graves : la 2FA est redemandée.
    /// </summary>
    internal sealed class RoutesBase
    {
        public const string DroitLire = "base.lire";
        public const string DroitEcrire = "base.ecrire";

        private readonly ApiAdmin _api;

        public RoutesBase(ApiAdmin api) => _api = api;

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (m.Length == 1)
                return methode == "GET" ? _api.Lecture(d, DroitLire, _ => Lire()) : ApiAdmin.MauvaiseMethode();
            if (m.Length == 2 && m[1] == "tables")
                return methode == "GET" ? _api.Lecture(d, DroitLire, _ => Tables(d.Requete)) : ApiAdmin.MauvaiseMethode();
            if (m.Length == 2 && m[1] == "requete")
                return methode == "POST" ? await RequeteAsync(d) : ApiAdmin.MauvaiseMethode();
            return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
        }

        private static bool EcritureAllumee()
        {
            try { return ReglagesServeur.Booleen(ReglagesBase.Ecriture); } catch (Exception) { return false; }
        }

        private static bool Production => ReglagesServeur.Actuel.Profil == Profil.Production;

        private static ReponseAdmin Lire() => ReponseAdmin.Bien(new
        {
            profil = ReglagesServeur.Actuel.Profil.ToString(),
            ecriture = EcritureAllumee() && !Production,
            maxLignes = ServiceBase.MaxLignes,
            bases = ServiceBase.Bases().Select(b => new { nom = b.Nom, octets = b.Octets, inscriptible = b.Inscriptible }),
        });

        private static ReponseAdmin Tables(string requete)
        {
            string nom = "";
            foreach (string morceau in (requete ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
                if (morceau.StartsWith("base=", StringComparison.Ordinal)) nom = Uri.UnescapeDataString(morceau[5..]);
            var b = ServiceBase.Trouver(nom);
            if (b == null) return ReponseAdmin.Erreur(404, "base", "Cette base n'existe pas.");
            return ReponseAdmin.Bien(new { nom = b.Nom, tables = ServiceBase.Tables(b) });
        }

        private Task<ReponseAdmin> RequeteAsync(DemandeAdmin d)
        {
            string nom = ApiAdmin.Texte(d.Corps, "base").Trim();
            string sql = ApiAdmin.Texte(d.Corps, "sql");
            bool ecrire = ApiAdmin.Booleen(d.Corps, "ecrire");
            var b = ServiceBase.Trouver(nom);
            string apercu = sql.Length > 500 ? sql[..500] + "…" : sql;

            // Le droit d'abord, même pour une base inconnue : un refus de droit se note.
            return _api.GesteAsync(d, ecrire ? DroitEcrire : DroitLire, ecrire ? "base.ecriture" : "base.lecture", nom, new { sql = apercu }, (_, _) =>
            {
                if (b == null) return Task.FromResult(ReponseAdmin.Erreur(404, "base", "Cette base n'existe pas."));
                if (ServiceBase.Refus(sql) is { } refus) return Task.FromResult(ReponseAdmin.Erreur(400, "sql", refus));
                if (ecrire && Production)
                    return Task.FromResult(ReponseAdmin.Erreur(403, "production", "En production, la base se lit seulement depuis le panel."));
                if (ecrire && !EcritureAllumee())
                    return Task.FromResult(ReponseAdmin.Erreur(403, "interrupteur",
                        "L'écriture est coupée : allume-la d'abord dans « Écriture de la base » (réglage base.ecriture)."));

                var r = ServiceBase.Lancer(b, sql, ecrire, ecrire ? Sauvegarder : null);
                return Task.FromResult(r.Ok
                    ? ReponseAdmin.Bien(new
                    {
                        bien = true, colonnes = r.Colonnes, lignes = r.Lignes, coupe = r.Coupe, modifiees = r.Modifiees,
                        millisecondes = r.Millisecondes, sauvegarde = r.Sauvegarde,
                    })
                    : ReponseAdmin.Erreur(400, "sql", r.Erreur));
            });
        }

        /// <summary>Une copie vérifiée de la base avant d'écrire : la seule façon sûre de revenir en arrière.</summary>
        private static string Sauvegarder(string chemin)
        {
            int garder;
            try { garder = (int)ReglagesServeur.Entier(ReglagesBase.SauvegardesGardees); } catch (Exception) { garder = 30; }
            var r = DatabaseBackups.Create(new[] { chemin }, Path.Combine(Paths.DatabaseBackupsDir, "panel-sql"), Math.Max(1, garder));
            return Path.GetFileName(r.Directory);
        }
    }
}
