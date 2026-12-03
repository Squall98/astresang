using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Astresang.Server.Comptes.Pin
{
    /// <summary>
    /// Les phrases du PIN (étape DP-29, sorties du code par DP-45) : messages au jeu et au site, les trois emails
    /// (cahier 10.5 : PIN oublié, gel du PIN, alerte de changement) et l'alerte du staff. Lues dans
    /// <c>datos\comptes\textes_pin.json</c>, une langue par objet, une phrase par clé, relu quand il change. Ce qui manque
    /// (fichier, langue, clé) prend la phrase de repli de cette langue ci-dessous, puis le français (même modèle que
    /// <c>TextesRestrictions</c>). Jamais le PIN, jamais une IP complète dans un email [S1.15].
    /// </summary>
    public static class TextesPin
    {
        public const string Fichier = "textes_pin.json";

        // Les genres d'email (boîte de test, historique des envois).
        public const string Oublie = "pin-oublie";
        public const string Gele = "pin-gele";
        public const string Change = "pin-change";

        // Ce que lit le joueur (jeu et site). {0} et {1} : les longueurs ; {0} : les essais qui restent.
        public const string Forme = "pin.forme";
        public const string TousPareils = "pin.tous_pareils";
        public const string Suite = "pin.suite";
        public const string Confirmation = "pin.confirmation";
        public const string Existe = "pin.existe";
        public const string PasDePin = "pin.pas_de_pin";
        public const string Vide = "pin.vide";
        public const string AChoisir = "pin.a_choisir";
        public const string Toujours = "pin.toujours_suppression";
        public const string Entrer = "pin.entrer";
        public const string Indisponible = "pin.indisponible";
        public const string FauxUn = "pin.faux_un";
        public const string FauxPlusieurs = "pin.faux_plusieurs";
        public const string Session = "pin.session";
        public const string EmailManquant = "pin.email_manquant";
        public const string TropDEmails = "pin.trop_d_emails";

        // Les emails. {0} … : voir la note du fichier.
        public const string OublieSujet = "email.oublie.sujet";
        public const string OublieTexte = "email.oublie.texte";
        public const string GeleSujet = "email.gele.sujet";
        public const string GeleTexte = "email.gele.texte";
        public const string ChangeSujet = "email.change.sujet";
        public const string ChangeTexte = "email.change.texte";
        public const string ChangeDepuisSite = "email.change.depuis_site";
        public const string ChangeParLien = "email.change.par_lien";
        public const string Signature = "email.signature";
        public const string LieuInconnu = "email.lieu_inconnu";
        public const string FormatDate = "email.format_date";

        // Le staff. {0} minutes, {1} PIN faux, {2} compte, {3} « (login) », {4} date, {5} heure, {6} IP, {7} « , lieu ».
        public const string AlerteStaff = "staff.alerte_gel";
        public const string IpInconnue = "staff.ip_inconnue";

        private static readonly Dictionary<string, Dictionary<string, string>> Repli = new(StringComparer.OrdinalIgnoreCase)
        {
            ["fr"] = new(StringComparer.Ordinal)
            {
                [Forme] = "Le code PIN : de {0} à {1} chiffres.",
                [TousPareils] = "Ce code PIN est trop simple : évitez les chiffres tous pareils.",
                [Suite] = "Ce code PIN est trop simple : évitez les suites comme 1234.",
                [Confirmation] = "Les deux codes PIN ne sont pas pareils.",
                [Existe] = "Ce compte a déjà un code PIN.",
                [PasDePin] = "Ce compte n'a pas encore de code PIN.",
                [Vide] = "Entrez votre code PIN.",
                [AChoisir] = "Choisissez votre code PIN : il protège vos échanges, vos ventes et vos objets.",
                [Toujours] = "Supprimer un personnage demande toujours le code PIN.",
                [Entrer] = "Entrez votre code PIN.",
                [Indisponible] = "Cette action n'est pas disponible pour le moment. Réessayez plus tard.",
                [FauxUn] = "Code PIN faux. Encore 1 essai.",
                [FauxPlusieurs] = "Code PIN faux. Encore {0} essais.",
                [Session] = "Session expirée.",
                [EmailManquant] = "Ajoutez d'abord une adresse email à votre compte.",
                [TropDEmails] = "Trop d'emails demandés. Réessayez dans une heure.",

                [OublieSujet] = "Choisir un nouveau code PIN",
                [OublieTexte] = "Pour choisir un nouveau code PIN, ouvrez ce lien (valable {1} min, une seule fois) :\n{0}\n\nSi vous n'avez rien demandé, ignorez cet email : votre PIN ne change pas.",
                [GeleSujet] = "Plusieurs codes PIN faux sur votre compte",
                [GeleTexte] = "{0} codes PIN faux ont été saisis sur votre compte, le {1} ({2}).\nPar sécurité, les échanges, l'HDV, le mode marchand et les autres actions à risque sont bloqués pendant {3} min. Le jeu reste jouable.\n\nC'est vous ? Débloquez tout de suite et choisissez un nouveau PIN (lien valable {4} h) :\n{5}\n\nCe n'est pas vous ? Quelqu'un connaît votre mot de passe. Protégez votre compte :\n{6}",
                [ChangeSujet] = "Votre code PIN a changé",
                [ChangeTexte] = "Le code PIN de votre compte a été changé le {0} ({1}).\n\nCe n'est pas vous ? Protégez votre compte :\n{2}",
                [ChangeDepuisSite] = "depuis votre espace joueur",
                [ChangeParLien] = "par le lien envoyé par email",
                [Signature] = "\n\nL'équipe ne vous demandera jamais votre mot de passe, votre PIN ni un code.\nAstresang",
                [LieuInconnu] = "lieu inconnu",
                [FormatDate] = "dd/MM/yyyy 'à' HH'h'mm 'UTC'",

                [AlerteStaff] = "🔐 PIN gelé {0} min après {1} PIN faux : compte {2}{3}, le {4} à {5} UTC, IP {6}{7}.",
                [IpInconnue] = "inconnue",
            },
            ["en"] = new(StringComparer.Ordinal)
            {
                [Forme] = "PIN code: {0} to {1} digits.",
                [TousPareils] = "This PIN is too simple: avoid repeating the same digit.",
                [Suite] = "This PIN is too simple: avoid sequences like 1234.",
                [Confirmation] = "The two PIN codes do not match.",
                [Existe] = "This account already has a PIN code.",
                [PasDePin] = "This account has no PIN code yet.",
                [Vide] = "Enter your PIN code.",
                [AChoisir] = "Choose your PIN code: it protects your trades, sales and items.",
                [Toujours] = "Deleting a character always requires the PIN code.",
                [Entrer] = "Enter your PIN code.",
                [Indisponible] = "This action is not available right now. Please try again later.",
                [FauxUn] = "Wrong PIN code. 1 attempt left.",
                [FauxPlusieurs] = "Wrong PIN code. {0} attempts left.",
                [Session] = "Session expired.",
            },
            ["es"] = new(StringComparer.Ordinal)
            {
                [Forme] = "Código PIN: de {0} a {1} cifras.",
                [TousPareils] = "Este código PIN es demasiado simple: evita repetir la misma cifra.",
                [Suite] = "Este código PIN es demasiado simple: evita secuencias como 1234.",
                [Confirmation] = "Los dos códigos PIN no coinciden.",
                [Existe] = "Esta cuenta ya tiene un código PIN.",
                [PasDePin] = "Esta cuenta aún no tiene código PIN.",
                [Vide] = "Introduce tu código PIN.",
                [AChoisir] = "Elige tu código PIN: protege tus intercambios, tus ventas y tus objetos.",
                [Toujours] = "Eliminar un personaje siempre requiere el código PIN.",
                [Entrer] = "Introduce tu código PIN.",
                [Indisponible] = "Esta acción no está disponible en este momento. Inténtalo más tarde.",
                [FauxUn] = "Código PIN erróneo. Queda 1 intento.",
                [FauxPlusieurs] = "Código PIN erróneo. Quedan {0} intentos.",
                [Session] = "Sesión caducada.",
            },
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos\comptes</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes en français).</summary>
        internal static IEnumerable<string> Cles => Repli["fr"].Keys;

        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            string? modele = DuFichier(l, cle) ?? DuRepli(l, cle) ?? DuFichier("fr", cle) ?? DuRepli("fr", cle);
            if (modele == null) return cle;
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        // ─── Les emails (en français, comme les autres emails des comptes) ──────────────────

        private static string Quand(DateTime d)
        {
            string format = Get("fr", FormatDate);
            try { return d.ToUniversalTime().ToString(format, CultureInfo.InvariantCulture); }
            catch (FormatException) { return d.ToUniversalTime().ToString("dd/MM/yyyy HH:mm 'UTC'", CultureInfo.InvariantCulture); }
        }

        private static string Lieu(string? ville, string? pays)
        {
            string l = string.Join(", ", new[] { ville, pays }.Where(s => !string.IsNullOrWhiteSpace(s)));
            return l.Length == 0 ? Get("fr", LieuInconnu) : l;
        }

        public static (string Sujet, string Texte) PourOublie(string lien, int minutes)
            => (Get("fr", OublieSujet), Get("fr", OublieTexte, lien, minutes) + Get("fr", Signature));

        public static (string Sujet, string Texte) PourGele(DateTime quand, int essais, int minutes, string? ville, string? pays,
                                                            string lienDebloquer, int heuresLien, string lienPasMoi)
            => (Get("fr", GeleSujet),
                Get("fr", GeleTexte, essais, Quand(quand), Lieu(ville, pays), minutes, heuresLien, lienDebloquer, lienPasMoi) + Get("fr", Signature));

        public static (string Sujet, string Texte) PourChange(DateTime quand, string comment, string lienPasMoi)
            => (Get("fr", ChangeSujet), Get("fr", ChangeTexte, Quand(quand), comment, lienPasMoi) + Get("fr", Signature));

        // ─── Le fichier ──────────────────────────────────────────────────────────────────────

        private static string? DuRepli(string langue, string cle)
            => Repli.TryGetValue(langue, out var phrases) && phrases.TryGetValue(cle, out var p) ? p : null;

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
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(System.IO.Path.Combine("comptes", Fichier));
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
