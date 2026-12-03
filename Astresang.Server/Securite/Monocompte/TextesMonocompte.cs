using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Securite.Monocompte
{
    /// <summary>
    /// Les phrases du monocompte (DL-13) : <c>datos\textes_monocompte.json</c>, une langue par objet, relu quand il change.
    /// Ce qui manque prend le français du fichier, puis la phrase de repli ci-dessous (modèle de <c>TextesAppareils</c>).
    /// Le launcher met sa propre phrase sur le motif ; celle-ci sert au journal, au site et aux anciens clients.
    /// </summary>
    public static class TextesMonocompte
    {
        public const string Fichier = "textes_monocompte.json";

        public const string JoueurPc = "joueur.pc";
        public const string JoueurPcSansCode = "joueur.pc_sans_code";
        public const string JoueurIp = "joueur.ip";
        public const string JoueurIpSansCode = "joueur.ip_sans_code";
        public const string JoueurVpn = "joueur.vpn";
        public const string AlertePc = "alerte.pc";
        public const string AlerteIp = "alerte.ip";
        public const string AlerteVpn = "alerte.vpn";
        public const string FoyerCodes = "foyer.codes";
        public const string FoyerInconnu = "foyer.inconnu";
        public const string FoyerNote = "foyer.note";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [JoueurPc] = "Un autre compte est déjà en jeu sur ce PC : un seul compte en jeu par PC. Pour jouer à plusieurs à la maison, " +
                         "il faut un PC chacun et déclarer votre foyer au staff avec vos codes d'appareil. Le code de ce PC : {0} " +
                         "(launcher, Options, « Copier mon code d'appareil »).",
            [JoueurPcSansCode] = "Un autre compte est déjà en jeu sur ce PC : un seul compte en jeu par PC.",
            [JoueurIp] = "Un autre compte joue déjà depuis cette connexion internet : un seul compte en jeu par connexion. Vous êtes " +
                         "plusieurs à la maison, chacun sur son PC ? Déclarez votre foyer : donnez au staff le code d'appareil de chaque " +
                         "PC. Le code de ce PC : {0} (launcher, Options, « Copier mon code d'appareil »).",
            [JoueurIpSansCode] = "Un autre compte joue déjà depuis cette connexion internet : un seul compte en jeu par connexion. " +
                                 "Plusieurs à la maison ? Déclarez votre foyer au staff (launcher, Options, « Copier mon code d'appareil »).",
            [JoueurVpn] = "Les VPN et les hébergeurs ne sont pas acceptés en jeu : coupez-le et réessayez. Le staff peut faire une exception sur demande.",
            [AlertePc] = "Deuxième compte refusé sur le même PC : compte {0} (déjà en jeu : compte {1}), code d'appareil {2}.",
            [AlerteIp] = "Deuxième compte refusé sur la même IP : compte {0} (déjà en jeu : compte {1}), code d'appareil {2}.",
            [AlerteVpn] = "Ticket de jeu refusé depuis un VPN ou un hébergeur : compte {0} ({1}).",
            [FoyerCodes] = "Il faut au moins deux codes d'appareil différents : un par PC du foyer.",
            [FoyerInconnu] = "Code d'appareil inconnu : {0} (le joueur doit s'être connecté au moins une fois depuis ce PC).",
            [FoyerNote] = "Foyer n° {0} déclaré par {1} avec les codes d'appareil {2}.",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            string? modele = DuFichier(l, cle) ?? DuFichier("fr", cle);
            if (modele == null && !Repli.TryGetValue(cle, out modele)) return cle;
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        private static string? DuFichier(string langue, string cle)
        {
            var lus = Lire();
            return lus != null && lus.TryGetValue(langue, out var phrases) && phrases.TryGetValue(cle, out var phrase)
                   && !string.IsNullOrWhiteSpace(phrase) ? phrase : null;
        }

        private static Dictionary<string, Dictionary<string, string>>? Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                if (!System.IO.File.Exists(chemin)) return null;
                var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lus != null && _chemin == chemin && _date == date) return _lus;
                    var lus = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    foreach (var langue in doc.RootElement.EnumerateObject())
                    {
                        if (langue.Value.ValueKind != JsonValueKind.Object) continue;
                        var phrases = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var p in langue.Value.EnumerateObject())
                            if (p.Value.ValueKind == JsonValueKind.String) phrases[p.Name] = p.Value.GetString()!;
                        lus[langue.Name] = phrases;
                    }
                    (_lus, _chemin, _date) = (lus, chemin, date);
                    return lus;
                }
            }
            catch (Exception)
            {
                return null;   // un fichier abîmé ne coupe rien : les phrases de repli prennent le relais
            }
        }
    }
}
