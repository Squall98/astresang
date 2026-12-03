using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Astresang.Server.Comptes
{
    /// <summary>Un email prêt à partir.</summary>
    public sealed record EmailSortant(long Compte, string Genre, string Destinataire, string Sujet, string Texte);

    /// <summary>
    /// Qui envoie. Pendant le debug, rien ne part : la boîte de test du panel garde tout [S7.10]. Le vrai
    /// service se branche à la mise en ligne, par une autre implémentation, sans toucher au reste [S7.9].
    /// </summary>
    public interface IEnvoiEmails
    {
        void Envoyer(EmailSortant email);
    }

    /// <summary>La boîte de test : l'email reste dans <c>auth.db</c>, le panel la lit (<c>GET /admin/v1/emails</c>).</summary>
    public sealed class BoiteDeTest : IEnvoiEmails
    {
        private readonly MagasinComptes _magasin;
        private readonly Func<DateTime> _maintenant;

        public BoiteDeTest(MagasinComptes magasin, Func<DateTime>? horloge = null)
        {
            _magasin = magasin;
            _maintenant = horloge ?? (() => DateTime.UtcNow);
        }

        public void Envoyer(EmailSortant e) => _magasin.AjouterEmail(e.Compte, _maintenant(), e.Genre, e.Destinataire, e.Sujet, e.Texte);
    }

    /// <summary>
    /// Les textes des emails, en français (les autres langues viendront avec le site), dans <c>datos/textes_emails.json</c>
    /// (lot D1b-224b, « rien en dur »). Jamais une IP
    /// complète [S1.15], jamais le mot de passe, jamais un nom hors du pseudo du joueur.
    /// </summary>
    public static class TextesEmails
    {
        public const string Verification = "verification";
        public const string DejaInscrit = "deja-inscrit";
        public const string CodeConnexion = "code-connexion";
        public const string AlerteNouveauPc = "alerte-nouveau-pc";
        public const string MotDePasseOublie = "mot-de-passe-oublie";
        public const string MotDePasseChange = "mot-de-passe-change";
        public const string NouvelleAdresse = "nouvelle-adresse";
        public const string AdresseChangee = "adresse-changee";
        public const string DeuxFa = "2fa";
        public const string CodesFaux = "codes-faux";
        public const string PasMoi = "pas-moi";
        public const string ActionGrave = "action-grave";

        public const string Fichier = "textes_emails.json";

        /// <summary>Les textes d'avant le fichier (lot D1b-224b) : repli quand une clé manque.</summary>
        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            ["signature"] = "\n\nL'équipe ne vous demandera jamais votre mot de passe, votre PIN ni un code.\nAstresang",
            ["lieu_inconnu"] = "lieu inconnu",
            ["appareil_inconnu"] = "appareil inconnu",
            ["heure_de_paris"] = "heure de Paris",
            ["verification.sujet"] = "Vérifiez votre adresse",
            ["verification.texte"] = "Bonjour {pseudo},\n\nPour activer votre compte, ouvrez ce lien (valable {heures} h) :\n{lien}\n\nSi vous n'avez rien demandé, ignorez cet email : le compte restera inactif.",
            ["deja-inscrit.sujet"] = "Vous avez déjà un compte",
            ["deja-inscrit.texte"] = "Quelqu'un a voulu créer un compte avec cette adresse, qui en a déjà un. Si c'est vous et que vous avez oublié votre mot de passe :\n{lien}\n\nSinon, ignorez cet email.",
            ["code-connexion.sujet"] = "Votre code de connexion",
            ["code-connexion.texte"] = "Une connexion est demandée depuis un nouvel appareil ou un nouvel endroit.\n\nVotre code : {code} (valable {minutes} min, 3 essais)\n\nDate : {quand}\nLieu approximatif : {lieu}\nAppareil : {appareil}\n\nCe n'est pas vous ? Protégez votre compte :\n{lien}",
            ["alerte-nouveau-pc.sujet"] = "Connexion depuis un nouvel appareil",
            ["alerte-nouveau-pc.texte"] = "Votre compte vient d'être ouvert depuis un nouvel appareil.\n\nDate : {quand}\nLieu approximatif : {lieu}\nAppareil : {appareil}\n\nCe n'est pas vous ? Protégez votre compte :\n{lien}",
            ["mot-de-passe-oublie.sujet"] = "Changer votre mot de passe",
            ["mot-de-passe-oublie.texte"] = "Pour choisir un nouveau mot de passe, ouvrez ce lien (valable {minutes} min, une seule fois) :\n{lien}\n\nSi vous n'avez rien demandé, ignorez cet email.",
            ["mot-de-passe-change.sujet"] = "Votre mot de passe a changé",
            ["mot-de-passe-change.texte"] = "Le mot de passe de votre compte a été changé le {quand}. Vos autres connexions ont été coupées.{delai}\n\nCe n'est pas vous ? Protégez votre compte :\n{lien}",
            ["mot-de-passe-change.delai"] = "\nPar sécurité, ni échange ni HDV pendant {heures} h.",
            ["nouvelle-adresse.sujet"] = "Confirmez votre nouvelle adresse",
            ["nouvelle-adresse.texte"] = "Pour utiliser cette adresse sur votre compte, ouvrez ce lien (valable {heures} h) :\n{lien}\n\nSi vous n'avez rien demandé, ignorez cet email.",
            ["adresse-changee.sujet"] = "L'adresse de votre compte a changé",
            ["adresse-changee.texte"] = "L'adresse de votre compte a été remplacée par {nouvelle} le {quand}.\n\nCe n'est pas vous ? Annulez ce changement (lien valable {jours} jours) :\n{lien}",
            ["2fa.sujet"] = "Double authentification de votre compte",
            ["2fa.texte"] = "La double authentification de votre compte a été {quoi} le {quand}.\n\nCe n'est pas vous ? Protégez votre compte :\n{lien}",
            ["action-grave.sujet"] = "Action très grave depuis un appareil inhabituel",
            ["action-grave.texte"] = "Le compte du fondateur vient de faire une action très grave ({action}) le {quand}, depuis un appareil inhabituel : {appareil}, {ville} {pays}.\n\nCe n'est pas vous ? Protégez votre compte :\n{lien}",
            ["codes-faux.sujet"] = "Plusieurs codes faux sur votre compte",
            ["codes-faux.texte"] = "Trois codes faux ont été saisis pour entrer sur votre compte, le {quand} ({lieu}).\nPar sécurité, les échanges, l'HDV et les actions à risque sont bloqués pendant {minutes} min. Le jeu reste jouable.\n\nCe n'est pas vous ? Quelqu'un connaît peut-être votre mot de passe. Protégez votre compte :\n{lien}",
            ["pas-moi.sujet"] = "Votre compte est verrouillé",
            ["pas-moi.texte"] = "Vous avez signalé une connexion qui n'est pas la vôtre. Toutes les connexions sont coupées et le compte est verrouillé.\n\nPour le débloquer, choisissez un nouveau mot de passe (lien valable {minutes} min) :\n{lien}\n\nSi le lien a expiré, utilisez « Mot de passe oublié » sur le site.",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, string>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : un autre fichier que celui de <c>datos</c>.</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Le modèle de cette clé : le fichier (français), sinon le repli, sinon la clé.</summary>
        public static string Modele(string cle)
        {
            var lus = Lire();
            if (lus != null && lus.TryGetValue(cle, out var v) && !string.IsNullOrWhiteSpace(v)) return v;
            return Repli.TryGetValue(cle, out var r) ? r : cle;
        }

        /// <summary>Le modèle du repli seul (pour les tests : le fichier doit dire la même chose).</summary>
        internal static string? ModeleDuRepli(string cle) => Repli.TryGetValue(cle, out var r) ? r : null;

        internal static IEnumerable<string> ClesDuRepli => Repli.Keys;

        /// <summary>Remplace chaque <c>{nom}</c> du modèle par sa valeur ; un nom inconnu reste tel quel.</summary>
        public static string Remplir(string modele, params (string Nom, object? Valeur)[] valeurs)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (nom, valeur) in valeurs) d[nom] = Convert.ToString(valeur, CultureInfo.InvariantCulture) ?? "";
            return Regex.Replace(modele, @"\{([a-z_]+)\}", m => d.TryGetValue(m.Groups[1].Value, out var s) ? s : m.Value);
        }

        private static (string Sujet, string Texte) Email(string genre, params (string Nom, object? Valeur)[] valeurs)
            => (Remplir(Modele(genre + ".sujet"), valeurs), Remplir(Modele(genre + ".texte"), valeurs) + Modele("signature"));

        private static Dictionary<string, string>? Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                if (!System.IO.File.Exists(chemin)) return null;
                var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lus != null && _chemin == chemin && _date == date) return _lus;
                    var lus = new Dictionary<string, string>(StringComparer.Ordinal);
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    if (doc.RootElement.TryGetProperty("fr", out var fr) && fr.ValueKind == JsonValueKind.Object)
                        foreach (var p in fr.EnumerateObject())
                            if (p.Value.ValueKind == JsonValueKind.String) lus[p.Name] = p.Value.GetString() ?? "";
                    (_lus, _chemin, _date) = (lus, chemin, date);
                    return lus;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// L'heure dite au joueur (étape D1b-183) : celle du fuseau des joueurs (réglage des événements, Paris par défaut,
        /// heure d'été comprise), comme à l'entrée en jeu et sur la page des événements ; plus en UTC.
        /// </summary>
        internal static string Quand(DateTime d)
        {
            TimeZoneInfo fuseau = Admin.Evenements.ServiceEvenements.Fuseau();
            DateTime ici = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(d.ToUniversalTime(), DateTimeKind.Utc), fuseau);
            return ici.ToString("dd/MM/yyyy 'à' HH'h'mm", CultureInfo.InvariantCulture) + $" ({NomDuFuseau(fuseau)})";
        }

        private static string NomDuFuseau(TimeZoneInfo fuseau)
            => fuseau.Id is "Europe/Paris" or "Romance Standard Time" ? Modele("heure_de_paris") : fuseau.Id;

        private static string Lieu(string? ville, string? pays)
        {
            string l = string.Join(", ", new[] { ville, pays }.Where(s => !string.IsNullOrWhiteSpace(s)));
            return l.Length == 0 ? Modele("lieu_inconnu") : l;
        }

        private static string Appareil(string? nom) => string.IsNullOrWhiteSpace(nom) ? Modele("appareil_inconnu") : nom;

        public static (string Sujet, string Texte) PourVerification(string pseudo, string lien, int heures)
            => Email(Verification, ("pseudo", pseudo), ("lien", lien), ("heures", heures));

        public static (string Sujet, string Texte) PourDejaInscrit(string lienOubli)
            => Email(DejaInscrit, ("lien", lienOubli));

        public static (string Sujet, string Texte) PourCode(string code, int minutes, DateTime quand, string? ville, string? pays, string? appareil, string lienPasMoi)
            => Email(CodeConnexion, ("code", code), ("minutes", minutes), ("quand", Quand(quand)), ("lieu", Lieu(ville, pays)),
                     ("appareil", Appareil(appareil)), ("lien", lienPasMoi));

        public static (string Sujet, string Texte) PourNouveauPc(DateTime quand, string? ville, string? pays, string? appareil, string lienPasMoi)
            => Email(AlerteNouveauPc, ("quand", Quand(quand)), ("lieu", Lieu(ville, pays)), ("appareil", Appareil(appareil)), ("lien", lienPasMoi));

        public static (string Sujet, string Texte) PourMotDePasseOublie(string lien, int minutes)
            => Email(MotDePasseOublie, ("lien", lien), ("minutes", minutes));

        public static (string Sujet, string Texte) PourMotDePasseChange(DateTime quand, bool delai, int heures, string lienPasMoi)
            => Email(MotDePasseChange, ("quand", Quand(quand)), ("lien", lienPasMoi),
                     ("delai", delai ? Remplir(Modele(MotDePasseChange + ".delai"), ("heures", heures)) : ""));

        public static (string Sujet, string Texte) PourNouvelleAdresse(string lien, int heures)
            => Email(NouvelleAdresse, ("lien", lien), ("heures", heures));

        public static (string Sujet, string Texte) PourAdresseChangee(string nouvelle, DateTime quand, string lienAnnuler, int jours)
            => Email(AdresseChangee, ("nouvelle", nouvelle), ("quand", Quand(quand)), ("lien", lienAnnuler), ("jours", jours));

        public static (string Sujet, string Texte) PourDeuxFa(string quoi, DateTime quand, string lienPasMoi)
            => Email(DeuxFa, ("quoi", quoi), ("quand", Quand(quand)), ("lien", lienPasMoi));

        public static (string Sujet, string Texte) PourActionGrave(string action, DateTime quand, string? ville, string? pays, string appareil, string lienPasMoi)
            => Email(ActionGrave, ("action", action), ("quand", Quand(quand)), ("appareil", appareil), ("ville", ville), ("pays", pays), ("lien", lienPasMoi));

        public static (string Sujet, string Texte) PourCodesFaux(DateTime quand, int minutes, string? ville, string? pays, string lienPasMoi)
            => Email(CodesFaux, ("quand", Quand(quand)), ("lieu", Lieu(ville, pays)), ("minutes", minutes), ("lien", lienPasMoi));

        public static (string Sujet, string Texte) PourPasMoi(string lien, int minutes)
            => Email(PasMoi, ("lien", lien), ("minutes", minutes));
    }
}
