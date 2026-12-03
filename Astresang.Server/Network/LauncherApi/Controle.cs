using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Admin.ModsDuJeu;

namespace Astresang.Server.Network
{
    /// <summary>
    /// Le contrôle du jeu, côté launcher (étape DP-30, pour DL-12) : route <b>versionnée</b>
    /// <c>/api/lanceur/v1/controle/…</c>, toujours avec le jeton du launcher sur ce PC (<c>jeton</c>, <c>appareil</c>).
    /// <list type="bullet">
    /// <item><c>listes</c> : les mods autorisés et les fichiers interdits, avec leur <c>revision</c> (le launcher les garde
    /// tant qu'elle ne change pas).</item>
    /// <item><c>mods</c> <c>{mods: [{nom, empreinte}], idioma}</c> : les DLL de <c>Mods\</c> et <c>Plugins\</c> ; réponse
    /// <c>{permis, inconnus, message}</c>. Refusé : le launcher ne lance pas le jeu et montre le message ; le serveur a
    /// déjà noté le signal « mod inconnu » sur la fiche [S8.22].</item>
    /// <item><c>signal</c> <c>{type, fichiers: [{nom, empreinte}]}</c> : <c>outil_detecte</c>, <c>fichier_interdit</c>,
    /// <c>fichier_modifie</c> ; réponse <c>{bien: true}</c> seulement : rien n'est dit au joueur [B6].</item>
    /// </list>
    /// Une version 2 se poserait à côté (<c>v2/controle/…</c>) sans casser un launcher déjà distribué. Rien
    /// d'automatique : ni gel, ni sanction, ni déconnexion.
    /// </summary>
    public static class ControleLauncher
    {
        public const string Version = "v1";
        public const string Prefixe = Version + "/controle/";

        /// <summary>Les versions que ce serveur sait servir (le launcher choisit la plus haute qu'il connaît).</summary>
        public static readonly string[] Versions = { Version };

        public static bool EstAMoi(string chemin) => chemin.StartsWith(Prefixe, StringComparison.Ordinal);

        /// <summary>Appelé par <see cref="LauncherApi"/> une fois le jeton du launcher vérifié pour ce PC.</summary>
        public static ControlApi.Respuesta Responder(string chemin, string cuerpo, string ip, long compte)
        {
            string route = chemin.Substring(Prefixe.Length).TrimEnd('/');
            JsonElement corps = Lire(cuerpo);
            switch (route)
            {
                case "listes":
                    return Listes();
                case "mods":
                {
                    if (ServiceControle.Magasin == null) return Absent();
                    var mods = Fichiers(corps, "mods");
                    var (verdict, message) = ServiceControle.VerifierMods(compte, mods, ip, Texte(corps, "idioma"));
                    return Bien(new
                    {
                        permis = verdict.Permis,
                        inconnus = verdict.Inconnus.Select(m => m.Nom).ToList(),
                        message,
                        revision = ListesControle.Actuelles().Revision,
                    });
                }
                case "signal":
                {
                    if (ServiceControle.Magasin == null) return Absent();
                    string type = Texte(corps, "type");
                    // Un mod inconnu passe par « mods » (le serveur juge lui-même) ; ici, seulement les signaux discrets.
                    if (!TypeSignal.PoseBadge(type))
                        return Erreur(400, "type", "Sorte de signal inconnue.");
                    var r = ServiceControle.Recevoir(compte, type, Fichiers(corps, "fichiers"), ip);
                    return r.Ok ? Bien(new { bien = true }) : Absent();
                }
            }
            return Erreur(404, "route", TextesConnexion.Get(null, TextesConnexion.Route));
        }

        private static ControlApi.Respuesta Listes()
        {
            var l = ListesControle.Actuelles();
            return Bien(new
            {
                version = Version,
                revision = l.Revision,
                modsAutorises = l.ModsAutorises.Select(e => new { nom = e.Nom, empreinte = e.Empreinte }).ToList(),
                fichiersInterdits = l.FichiersInterdits.Select(e => new { motif = e.Nom, empreinte = e.Empreinte }).ToList(),
            });
        }

        private static ControlApi.Respuesta Absent() => Erreur(503, "controle", TextesConnexion.Get(null, TextesConnexion.Service));

        private static List<FichierVu> Fichiers(JsonElement corps, string champ)
        {
            var r = new List<FichierVu>();
            if (corps.ValueKind != JsonValueKind.Object || !corps.TryGetProperty(champ, out var liste) || liste.ValueKind != JsonValueKind.Array)
                return r;
            foreach (var f in liste.EnumerateArray())
            {
                if (r.Count >= ServiceControle.TopeModsJuges) break;
                if (f.ValueKind == JsonValueKind.String) r.Add(new FichierVu(f.GetString() ?? "", ""));
                else if (f.ValueKind == JsonValueKind.Object) r.Add(new FichierVu(Texte(f, "nom"), Texte(f, "empreinte")));
            }
            return r;
        }

        private static JsonElement Lire(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
                return doc.RootElement.Clone();
            }
            catch (JsonException) { return default; }
        }

        private static string Texte(JsonElement e, string champ)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        private static ControlApi.Respuesta Bien(object corps) => new(200, JsonSerializer.Serialize(corps));

        private static ControlApi.Respuesta Erreur(int code, string motif, string message)
            => new(code, JsonSerializer.Serialize(new { code = motif, message }));
    }
}
