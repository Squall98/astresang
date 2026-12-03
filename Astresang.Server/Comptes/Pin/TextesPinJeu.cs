using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Comptes.Pin
{
    /// <summary>
    /// Les phrases du code PIN en jeu (étape DL-14) : ce que la fenêtre du PIN ajoute aux messages du PIN lui-même
    /// (<see cref="TextesPin"/>). Lues dans <c>datos\comptes\textes_pin_jeu.json</c> (une langue par objet), relu quand il
    /// change ; ce qui manque prend la phrase de repli ci-dessous, puis le français.
    /// </summary>
    public static class TextesPinJeu
    {
        public const string Fichier = "textes_pin_jeu.json";

        public const string Accepte = "jeu.accepte";
        public const string AccepteRefaire = "jeu.accepte_refaire";
        public const string Cree = "jeu.cree";
        public const string Confirmer = "jeu.confirmer";
        public const string Expire = "jeu.expire";
        public const string SuppressionSansPin = "jeu.suppression_sans_pin";
        public const string SansFenetre = "jeu.sans_fenetre";
        // Correctif DL-17 : le PIN dans la fenêtre de suppression d'un personnage (sa « question secrète »).
        public const string SuppressionQuestion = "jeu.suppression_question";
        public const string SuppressionChoisir = "jeu.suppression_choisir";
        public const string SuppressionConfirmer = "jeu.suppression_confirmer";
        public const string SuppressionIllisible = "jeu.suppression_illisible";
        public const string Proposition = "jeu.proposition";
        // D1b-215 (DV.169) : le PIN obligatoire à l'entrée en jeu.
        public const string ObligatoireChoisir = "jeu.obligatoire_choisir";
        public const string ObligatoireEntrer = "jeu.obligatoire_entrer";
        public const string ObligatoireRetenu = "jeu.obligatoire_retenu";
        public const string ObligatoireGele = "jeu.obligatoire_gele";

        private static readonly Dictionary<string, Dictionary<string, string>> Repli = new(StringComparer.OrdinalIgnoreCase)
        {
            ["fr"] = new(StringComparer.Ordinal)
            {
                [ObligatoireChoisir] = "Pour jouer, choisissez maintenant votre code PIN ({0} à {1} chiffres) : il protège votre compte, vos échanges, vos ventes et vos objets.",
                [ObligatoireEntrer] = "Pour jouer, tapez votre code PIN (demandé à chaque entrée en jeu depuis une nouvelle connexion).",
                [ObligatoireRetenu] = "Tapez d'abord votre code PIN : vous ne pouvez pas jouer sans lui.",
                [ObligatoireGele] = "Vous ne pouvez pas jouer pour le moment :",
                [Proposition] = "Votre compte n'a pas encore de code PIN : choisissez-le maintenant, il protégera vos échanges, vos ventes et vos objets. Fermez la fenêtre pour le faire plus tard.",
                [Accepte] = "Code PIN accepté.",
                [AccepteRefaire] = "Code PIN accepté : vous pouvez refaire votre action.",
                [Cree] = "Code PIN enregistré : il protège maintenant vos échanges, vos ventes et vos objets.",
                [Confirmer] = "Retapez votre nouveau code PIN pour le confirmer.",
                [Expire] = "La fenêtre du code PIN a expiré : refaites votre action.",
                [SuppressionSansPin] = "Supprimer un personnage demande toujours le code PIN : cliquez de nouveau sur la corbeille.",
                [SansFenetre] = "Le code PIN ne peut pas être demandé ici : action refusée.",
                [SuppressionQuestion] = "Pour supprimer ce personnage, tapez votre code PIN.",
                [SuppressionChoisir] = "Vous n'avez pas encore de code PIN : choisissez-en un ({0} à {1} chiffres) et tapez-le ici.",
                [SuppressionConfirmer] = "Retapez le même code PIN pour le confirmer.",
                [SuppressionIllisible] = "Tapez seulement les chiffres de votre code PIN.",
            },
            ["en"] = new(StringComparer.Ordinal)
            {
                [ObligatoireChoisir] = "To play, choose your PIN now ({0} to {1} digits): it protects your account, your trades, your sales and your items.",
                [ObligatoireEntrer] = "To play, type your PIN (asked each time you enter the game from a new connection).",
                [ObligatoireRetenu] = "Type your PIN first: you cannot play without it.",
                [ObligatoireGele] = "You cannot play for now:",
                [Proposition] = "Your account has no PIN yet: choose it now, it will protect your trades, your sales and your items. Close the window to do it later.",
                [Accepte] = "PIN accepted.",
                [AccepteRefaire] = "PIN accepted: you can do your action again.",
                [Cree] = "PIN saved: it now protects your trades, your sales and your items.",
                [Confirmer] = "Type your new PIN again to confirm it.",
                [Expire] = "The PIN window has expired: do your action again.",
                [SuppressionSansPin] = "Deleting a character always asks for the PIN: click the bin again.",
                [SansFenetre] = "The PIN cannot be asked here: action refused.",
                [SuppressionQuestion] = "To delete this character, type your PIN.",
                [SuppressionChoisir] = "You have no PIN yet: choose one ({0} to {1} digits) and type it here.",
                [SuppressionConfirmer] = "Type the same PIN again to confirm it.",
                [SuppressionIllisible] = "Type only the digits of your PIN.",
            },
            ["es"] = new(StringComparer.Ordinal)
            {
                [ObligatoireChoisir] = "Para jugar, elige ahora tu código PIN (de {0} a {1} cifras): protege tu cuenta, tus intercambios, tus ventas y tus objetos.",
                [ObligatoireEntrer] = "Para jugar, escribe tu código PIN (se pide en cada entrada al juego desde una conexión nueva).",
                [ObligatoireRetenu] = "Escribe primero tu código PIN: no puedes jugar sin él.",
                [ObligatoireGele] = "No puedes jugar por ahora:",
                [Proposition] = "Tu cuenta aún no tiene código PIN: elígelo ahora, protegerá tus intercambios, tus ventas y tus objetos. Cierra la ventana para hacerlo más tarde.",
                [Accepte] = "Código PIN aceptado.",
                [AccepteRefaire] = "Código PIN aceptado: puedes repetir tu acción.",
                [Cree] = "Código PIN guardado: ahora protege tus intercambios, tus ventas y tus objetos.",
                [Confirmer] = "Vuelve a escribir tu nuevo código PIN para confirmarlo.",
                [Expire] = "La ventana del código PIN ha caducado: repite tu acción.",
                [SuppressionSansPin] = "Borrar un personaje siempre pide el código PIN: vuelve a pulsar la papelera.",
                [SansFenetre] = "El código PIN no se puede pedir aquí: acción rechazada.",
                [SuppressionQuestion] = "Para borrar este personaje, escribe tu código PIN.",
                [SuppressionChoisir] = "Aún no tienes código PIN: elige uno (de {0} a {1} cifras) y escríbelo aquí.",
                [SuppressionConfirmer] = "Vuelve a escribir el mismo código PIN para confirmarlo.",
                [SuppressionIllisible] = "Escribe solo las cifras de tu código PIN.",
            },
        };

        /// <summary>Pour les tests : un autre fichier.</summary>
        internal static string? CheminForce { get; set; }

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        public static string Get(string? langue, string cle, params object[] args)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            string modele = DuFichier(l, cle) ?? DuRepli(l, cle) ?? DuFichier("fr", cle) ?? DuRepli("fr", cle) ?? cle;
            if (args.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, args); }
            catch (FormatException) { return modele; }
        }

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
