using System;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Astresang.Launcher.Socle
{
    /// <summary>
    /// Ce que le serveur a dit au launcher (étape D1b-224, L1 et L3) : ses liens (site, voter, Discord, mot de passe
    /// oublié) et le nom du monde, lus dans la vitrine (<c>GET /api/lanceur/vitrine</c>). Ils ne servent que quand
    /// <c>reglages-lanceur.json</c> n'a pas de valeur (<see cref="ReglagesLanceur.Lien"/>). Rien n'est écrit sur le disque.
    /// </summary>
    public static class LiensAppris
    {
        private static readonly ConcurrentDictionary<string, string> _liens = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Le nom du monde dit par le serveur, ou vide.</summary>
        public static string Monde { get; private set; } = "";

        /// <summary>Le lien appris pour ce nom (<c>site</c>, <c>voter</c>, <c>discord</c>, <c>mot_de_passe_oublie</c>), ou vide.</summary>
        public static string Lien(string nom) => _liens.TryGetValue(nom, out string? v) ? v : "";

        /// <summary>
        /// Retient le corps de la vitrine : <c>{ monde, liens: { site, voter, discord, motDePasseOublie } }</c>.
        /// Vrai si quelque chose a changé (l'accueil refait alors ses boutons).
        /// </summary>
        public static bool Retenir(JsonElement vitrine)
        {
            if (vitrine.ValueKind != JsonValueKind.Object) return false;
            bool change = false;
            if (vitrine.TryGetProperty("monde", out var m) && m.ValueKind == JsonValueKind.String)
            {
                string monde = (m.GetString() ?? "").Trim();
                if (monde != Monde) { Monde = monde; change = true; }
            }
            if (vitrine.TryGetProperty("liens", out var liens) && liens.ValueKind == JsonValueKind.Object)
            {
                change |= Poser("site", liens, "site");
                change |= Poser("voter", liens, "voter");
                change |= Poser("discord", liens, "discord");
                change |= Poser("mot_de_passe_oublie", liens, "motDePasseOublie");
            }
            return change;
        }

        private static bool Poser(string nom, JsonElement liens, string champ)
        {
            string v = liens.TryGetProperty(champ, out var e) && e.ValueKind == JsonValueKind.String ? (e.GetString() ?? "").Trim() : "";
            if (v.Length > 0 && !LienSur(v)) v = "";
            if (v == Lien(nom)) return false;
            if (v.Length == 0) _liens.TryRemove(nom, out _); else _liens[nom] = v;
            return true;
        }

        private static bool LienSur(string adresse)
            => Uri.TryCreate(adresse, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);

        /// <summary>Pour les tests : tout oublier.</summary>
        public static void Vider()
        {
            _liens.Clear();
            Monde = "";
        }
    }
}
