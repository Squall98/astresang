using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;

namespace AstresangFix.Astresang
{
    internal static class TransportSignalement
    {
        internal static HttpClient Creer(TimeSpan delai)
            => new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = delai };
    }

    /// <summary>
    /// Astresang (étape DL-05) : la partie des boutons « Signaler » qui ne touche pas au jeu, compilée aussi dans les
    /// tests (<c>Astresang.Tests\Launcher\SignalerJoueurTests.cs</c>) : réglages servis par le canal, lieu d'après
    /// l'endroit où le menu du joueur a été construit, corps envoyé au serveur, réponse lue. Les patchs sont dans
    /// <c>Signaler.cs</c>.
    /// </summary>
    public static class PaquetSignaler
    {
        public const string Chat = "chat";
        public const string Monde = "monde";
        public const string Combat = "combat";

        /// <summary>Longueur gardée de la description (le serveur coupe aussi à 2 000).</summary>
        public const int RaisonMax = 2000;

        /// <summary>
        /// Le lieu d'après les types des paramètres du constructeur du menu du joueur (<c>PlayerMenuMaker</c>) :
        /// un lien de joueur (<c>PlayerHyperlinkTextWrapper</c>) = clic sur un pseudo du chat ; une entité de la carte
        /// (<c>Entity</c>) = joueur croisé dans le monde ; tout autre (combattant, fenêtre de fin de combat) = combat.
        /// Le serveur range un « combat » sans combat commun avec la cible en « monde ».
        /// </summary>
        public static string LieuDuConstructeur(IEnumerable<string> typesDesParametres)
        {
            var noms = (typesDesParametres ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrEmpty(n)).ToList();
            if (noms.Any(n => n.IndexOf("Hyperlink", StringComparison.OrdinalIgnoreCase) >= 0)) return Chat;
            if (noms.Any(n => n == "Entity")) return Monde;
            return Combat;
        }

        /// <summary>
        /// Le lieu d'un menu de joueur, d'après ce qu'il porte (DL-21, lu dans le client) : la fenêtre de fin de combat ou
        /// un combattant = combat ; un lien du chat = chat ; sinon le joueur croisé dans le monde.
        /// <see cref="LieuDuConstructeur"/> ne sert plus au mod.
        /// </summary>
        public static string Lieu(bool lienDuChat, bool combattant, bool finDeCombat)
            => finDeCombat ? Combat : lienDuChat ? Chat : combattant ? Combat : Monde;

        /// <summary>La description telle qu'elle part : sans espaces autour, coupée à <see cref="RaisonMax"/>.</summary>
        public static string Raison(string texte)
        {
            string t = (texte ?? "").Trim();
            return t.Length <= RaisonMax ? t : t.Substring(0, RaisonMax);
        }

        /// <summary>Le corps de <c>POST /api/lanceur/v1/signalements</c>. Le numéro du personnage part en texte (exact) ;
        /// langue vide : celle de la session du joueur, vue par le serveur.</summary>
        public static string Corps(string cleJeu, long cible, string lieu, string raison, string langue)
            => JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["cleJeu"] = cleJeu ?? "",
                ["cible"] = cible.ToString(CultureInfo.InvariantCulture),
                ["lieu"] = lieu ?? Monde,
                ["raison"] = Raison(raison),
                // Vide : le serveur prend la langue de la session du joueur.
                ["langue"] = string.IsNullOrWhiteSpace(langue) ? "" : langue.Trim().ToLowerInvariant(),
            });

        /// <summary>Ce que le serveur a répondu : accepté ou non, le motif stable, la phrase pour le joueur, le numéro.</summary>
        public sealed class Reponse
        {
            public bool Bien;
            public string Code = "";
            public string Message = "";
            public long Id;
            public string Lieu = "";
        }

        public static Reponse LireReponse(string json)
        {
            var r = new Reponse();
            if (string.IsNullOrWhiteSpace(json)) return r;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var e = doc.RootElement;
                if (e.ValueKind != JsonValueKind.Object) return r;
                r.Bien = e.TryGetProperty("bien", out var b) && b.ValueKind == JsonValueKind.True;
                r.Code = e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
                r.Message = e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
                r.Lieu = e.TryGetProperty("lieu", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() ?? "" : "";
                if (e.TryGetProperty("id", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt64(out long id)) r.Id = id;
            }
            catch (Exception) { }
            return r;
        }
    }

    /// <summary>Les réglages des boutons « Signaler », servis par le canal du mod (sujet <c>signaler-joueur</c>).</summary>
    public sealed class ReglagesSignalerJoueur
    {
        public const string Sujet = "signaler-joueur";

        public bool Actif = true;
        public string Route = "/api/lanceur/v1/signalements";
        public bool CacherCategories = true;
        /// <summary>Vrai si ces valeurs viennent du serveur (faux : valeurs de repli).</summary>
        public bool DuServeur;

        /// <summary>Lit le JSON du sujet ; un champ absent ou faux garde sa valeur de repli.</summary>
        public static ReglagesSignalerJoueur Lire(string json)
        {
            var r = new ReglagesSignalerJoueur();
            if (string.IsNullOrWhiteSpace(json)) return r;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var e = doc.RootElement;
                if (e.ValueKind != JsonValueKind.Object) return r;
                r.DuServeur = true;
                if (e.TryGetProperty("actif", out var a) && (a.ValueKind == JsonValueKind.True || a.ValueKind == JsonValueKind.False)) r.Actif = a.GetBoolean();
                if (e.TryGetProperty("cacherCategories", out var c) && (c.ValueKind == JsonValueKind.True || c.ValueKind == JsonValueKind.False)) r.CacherCategories = c.GetBoolean();
                if (e.TryGetProperty("route", out var ro) && ro.ValueKind == JsonValueKind.String && (ro.GetString() ?? "").StartsWith("/", StringComparison.Ordinal)) r.Route = ro.GetString();
            }
            catch (Exception) { r.DuServeur = false; }
            return r;
        }
    }
}
