using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Admin.ProfilPublic
{
    /// <summary>
    /// Les routes du site pour les classements et le profil public (étape D4-13), appelées par <c>Comptes\RoutesSite</c>
    /// (une ligne), derrière la clé de service du site :
    /// <list type="bullet">
    /// <item><c>GET classements/niveau</c>, <c>GET classements/guildes</c> : sans session ; ni comptes de test ni staff (S7.4, S2.11) ;</item>
    /// <item><c>GET profil/public/{nom}</c> (<c>?comme=inconnu</c> pour le propriétaire) : session facultative, qui dit la relation
    /// du visiteur (propriétaire, ami, guilde, inconnu) ; un bloc caché ne part pas ;</item>
    /// <item><c>GET profil/miens</c> et <c>POST profil/confidentialite</c> <c>{personnage, bloc, audience}</c> : avec session.</item>
    /// </list>
    /// Détail : <c>docs\api-comptes.md</c> (§ Profil public).
    /// </summary>
    public static class RoutesProfil
    {
        public static bool Concerne(string chemin) =>
            chemin.StartsWith("classements/", StringComparison.Ordinal) || chemin == "profil" || chemin.StartsWith("profil/", StringComparison.Ordinal);

        private static ReponseAdmin Ferme() => ReponseAdmin.Erreur(503, "profil", TextesProfil.Fr(TextesProfil.Ferme));
        private static ReponseAdmin Absente() => ReponseAdmin.Erreur(404, "route", TextesProfil.Fr(TextesProfil.RouteAbsente));

        /// <param name="compteVisiteur">Le compte de la session du site, 0 sans session.</param>
        public static ReponseAdmin Repondre(string methode, string chemin, string requete, string corps, long compteVisiteur)
        {
            if (!ServiceProfil.Ouvert() || ServiceProfil.Magasin is not { } m) return Ferme();

            if (chemin == "classements/niveau" || chemin == "classements/guildes")
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                int taille = ServiceProfil.Taille();
                int max = Math.Clamp(Nombre(requete, "max", taille), 1, taille);
                return chemin == "classements/niveau"
                    ? ReponseAdmin.Bien(new { genre = "niveau", lignes = m.ClassementNiveau(max, ServiceProfil.Defaut) })
                    : ReponseAdmin.Bien(new { genre = "guildes", lignes = m.ClassementGuildes(max) });
            }

            if (chemin.StartsWith("profil/public/", StringComparison.Ordinal))
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                string nom = Uri.UnescapeDataString(chemin["profil/public/".Length..]);
                bool commeInconnu = Champ(requete, "comme") == "inconnu";
                var vue = ServiceProfil.Vue(m, nom, compteVisiteur, commeInconnu);
                return vue == null ? ReponseAdmin.Erreur(404, "joueur", TextesProfil.Fr(TextesProfil.Introuvable)) : ReponseAdmin.Bien(vue);
            }

            if (chemin == "profil/miens" || chemin == "profil/confidentialite")
            {
                if (compteVisiteur <= 0) return ReponseAdmin.Erreur(401, "session", TextesProfil.Fr(TextesProfil.Session));
                if (chemin == "profil/miens")
                    return methode == "GET" ? ReponseAdmin.Bien(ServiceProfil.Miens(m, compteVisiteur)) : ApiAdmin.MauvaiseMethode();
                if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                long personnage = ApiAdmin.Nombre(corps, "personnage");
                string bloc = ApiAdmin.Texte(corps, "bloc"), audience = ApiAdmin.Texte(corps, "audience");
                if (!BlocsProfil.Connu(bloc) || !Audiences.Connue(audience))
                    return ReponseAdmin.Erreur(400, "demande", TextesProfil.Fr(TextesProfil.Demande));
                if (!m.Changer(compteVisiteur, personnage, bloc, audience))
                    return ReponseAdmin.Erreur(404, "joueur", TextesProfil.Fr(TextesProfil.PasLeTien));
                Console.WriteLine($"[Profil] Compte {compteVisiteur} : bloc « {bloc} » du personnage {personnage} visible par « {audience} ».");
                return ReponseAdmin.Bien(new { bien = true, personnage, bloc, audience });
            }

            return Absente();
        }

        internal static string Champ(string requete, string nom)
        {
            foreach (var morceau in (requete ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int egal = morceau.IndexOf('=');
                string cle = Uri.UnescapeDataString(egal < 0 ? morceau : morceau[..egal]);
                if (cle == nom) return egal < 0 ? "" : Uri.UnescapeDataString(morceau[(egal + 1)..].Replace('+', ' '));
            }
            return "";
        }

        private static int Nombre(string requete, string nom, int repli) =>
            int.TryParse(Champ(requete, nom), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : repli;
    }

    /// <summary>
    /// Les phrases des routes du profil : <c>datos\textes_profil.json</c> (<c>{"fr": {clé: phrase}}</c>), relu s'il change ; ce qui
    /// manque prend la phrase de repli ci-dessous.
    /// </summary>
    public static class TextesProfil
    {
        public const string Fichier = "textes_profil.json";

        public const string Ferme = "erreur.ferme";
        public const string RouteAbsente = "erreur.route_absente";
        public const string Introuvable = "erreur.introuvable";
        public const string Session = "erreur.session";
        public const string Demande = "erreur.demande";
        public const string PasLeTien = "erreur.pas_le_tien";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [Ferme] = "Les classements et les profils ne sont pas ouverts pour l'instant.",
            [RouteAbsente] = "Cette route n'existe pas.",
            [Introuvable] = "Aucun profil public à ce nom.",
            [Session] = "Session absente ou expirée.",
            [Demande] = "Ce réglage n'existe pas.",
            [PasLeTien] = "Ce personnage n'est pas sur votre compte.",
        };

        internal static string? CheminForce { get; set; }

        private static readonly object Verrou = new();
        private static (Dictionary<string, string>? Lus, string? Chemin, DateTime Date) _cache;

        public static string Fr(string cle)
        {
            var lus = Lire();
            if (lus != null && lus.TryGetValue(cle, out var p) && !string.IsNullOrWhiteSpace(p)) return p;
            return Repli.TryGetValue(cle, out var r) ? r : cle;
        }

        private static Dictionary<string, string>? Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                if (!System.IO.File.Exists(chemin)) return null;
                var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_cache.Lus != null && _cache.Chemin == chemin && _cache.Date == date) return _cache.Lus;
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    var lus = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (doc.RootElement.TryGetProperty("fr", out var fr) && fr.ValueKind == JsonValueKind.Object)
                        foreach (var x in fr.EnumerateObject())
                            if (x.Value.ValueKind == JsonValueKind.String) lus[x.Name] = x.Value.GetString()!;
                    _cache = (lus, chemin, date);
                    return lus;
                }
            }
            catch (Exception) { return null; }
        }
    }
}
