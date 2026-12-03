#nullable enable annotations

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Astresang.Core.Securite;

/// <summary>Nettoie une copie des données, au point où elles entrent dans un journal.</summary>
public static class MasquageJournal
{
    private const string Masque = "***";
    private const string NomsSecrets =
        "cle|key|cleJeu|cleDuJeu|gameKey|apiKey|cleApi|clave|password|passwd|pwd|contrasena|contraseña|pass|motDePasse|" +
        "token|jeton|gameToken|launcherToken|accessToken|refreshToken|sessionToken|authToken|ticket|gameTicket|" +
        "secreto|secret|hash|zaapHash|gameSession|sessionId|sessionKey|verificateur|appareil|defi|demande|captcha|" +
        "pin|codePin|code|codes|code2fa|codeAppareil|codeRecuperation|recoveryCode|authorization|proxyAuthorization|cookie|cookies|setCookie|" +
        "xAstresangKey|xAstresangCle|xAstresangSecret|xAstresangStaff|xAstresangSecret|xAstresangControl|email|eMailAddress|courriel|adresseEmail|correo|" +
        "ip|clientIp|remoteIp|adresse|adresseIp|xForwardedFor|forwarded";

    private static readonly HashSet<string> Champs = new(NomsSecrets.Split('|'), StringComparer.OrdinalIgnoreCase);
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Entetes = "(?:proxy[-_]?authorization|authorization|set[-_]?cookie|cookies?|x[-_]?astresang[-_]?(?:key|cle|secret|staff)|x[-_]?astresang[-_]?(?:secret|control))";
    private static readonly Regex Entete = new(@"(?<![\w-])(" + Entetes + @"[ \t]*[:=][ \t]*)[^\r\n]*", Options);
    private static readonly Regex ChampTexte = new(
        @"(?<![\w-])(?<nom>[a-z][\w-]*)(?<fin>""?\s*[:=]\s*)(?<valeur>""(?:\\.|[^""\\])*""|'[^']*'|[^\s,;&)""']+)", Options);
    private static readonly Regex Argument = new(
        @"(--(?:hash|token|password|ticket|key|apikey|pin|clejeu)(?:,\s*|\s+|=))(""[^""]*""|[^\s,]+)", Options);
    private static readonly Regex Porteur = new(@"\b(bearer|basic)\s+[A-Za-z0-9\-._~+/=]+", Options);
    private static readonly Regex ParametresUrl = new(@"(https?://)[^\s<>""']+", Options);
    private static readonly Regex Courriel = new(@"[\p{L}\p{N}.!#$%&'*+/=?^_`{|}~-]+@[\p{L}\p{N}.-]+\.[\p{L}\p{N}-]+", Options);
    private static readonly Regex Adresse = new(
        @"\[[0-9a-f:.]+(?:%[\w.-]+)?\]|(?<![\w:])(?:[0-9a-f]{0,4}:){2,}[0-9a-f:.]*(?:%[\w.-]+)?|(?<![\w.])(?:\d{1,3}\.){3}\d{1,3}(?![\w]|\.\d)", Options);
    private static readonly Regex AvantVersion = new(
        @"(version|ver\.?|v|build|release|cliente)\b[^\d\r\n]{0,12}$", Options);

    /// <summary>Ne conserve aucun caractère de la valeur, y compris pour les codes courts.</summary>
    public static string Valeur(string? valeur, string masque = Masque) =>
        string.IsNullOrEmpty(valeur) ? "" : masque;

    private static bool ChampSensible(string nom) =>
        Champs.Contains(nom.Replace("-", "").Replace("_", ""));

    public static string Texte(string? texte, string masque = Masque, string? masqueIp = null, string? masqueCourriel = null)
    {
        if (string.IsNullOrEmpty(texte)) return "";
        texte = Entete.Replace(texte, m => m.Groups[1].Value + Valeur(m.Value, masque));
        texte = Argument.Replace(texte, m => m.Groups[1].Value + Valeur(m.Groups[2].Value, masque));
        texte = ParametresUrl.Replace(texte, m =>
        {
            string url = m.Value;
            int debut = m.Groups[1].Length;
            int chemin = url.IndexOfAny(new[] { '/', '?', '#' }, debut);
            int arobase = url.IndexOf('@', debut);
            if (arobase >= 0 && (chemin < 0 || arobase < chemin))
                url = url.Substring(0, debut) + Valeur(url.Substring(debut, arobase - debut), masque) + url.Substring(arobase + 1);
            int parametres = url.IndexOfAny(new[] { '?', '#' });
            return parametres < 0 ? url : url.Substring(0, parametres) + Valeur(url.Substring(parametres), masque);
        });
        texte = Porteur.Replace(texte, m => m.Groups[1].Value + " " + Valeur(m.Value, masque));
        texte = ChampTexte.Replace(texte, m =>
        {
            string nom = m.Groups["nom"].Value;
            if (!ChampSensible(nom)) return m.Value;
            string fin = m.Groups["fin"].Value;
            string valeur = Valeur(m.Groups["valeur"].Value, masque);
            return nom + fin + (fin.StartsWith('"') ? "\"" + valeur + "\"" : valeur);
        });
        texte = Courriel.Replace(texte, m => Valeur(m.Value, masqueCourriel ?? masque));
        return Adresse.Replace(texte, m =>
        {
            string adresse = m.Value.Trim('[', ']').TrimEnd('.');
            if (!IPAddress.TryParse(adresse, out _)) return m.Value;
            int fin = m.Index + m.Length;
            if (!adresse.Contains(':')
                && ((fin < texte.Length && texte[fin] == '\\')
                    || AvantVersion.IsMatch(texte.Substring(Math.Max(0, m.Index - 24), Math.Min(24, m.Index)))))
                return m.Value;
            return Valeur(adresse, masqueIp ?? masque);
        });
    }

    /// <summary>Les données invalides restent opaques. Les objets et tableaux sont traités à toute profondeur.</summary>
    public static string Json(string? corps, bool requete = false)
    {
        if (string.IsNullOrEmpty(corps)) return "";
        try
        {
            using var document = JsonDocument.Parse(corps);
            if (requete && document.RootElement.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                return Valeur(corps);

            var sortie = new ArrayBufferWriter<byte>();
            using var redacteur = new Utf8JsonWriter(sortie);
            Ecrire(redacteur, document.RootElement, requete);
            redacteur.Flush();
            return Encoding.UTF8.GetString(sortie.WrittenSpan);
        }
        catch (JsonException)
        {
            return Valeur(corps);
        }
    }

    private static void Ecrire(Utf8JsonWriter sortie, JsonElement valeur, bool requete)
    {
        switch (valeur.ValueKind)
        {
            case JsonValueKind.Object:
                sortie.WriteStartObject();
                foreach (var champ in valeur.EnumerateObject())
                {
                    sortie.WritePropertyName(Texte(champ.Name));
                    if (ChampSensible(champ.Name) || (requete && champ.Name.Equals("code", StringComparison.OrdinalIgnoreCase)))
                        sortie.WriteStringValue(Valeur(champ.Value.GetRawText()));
                    else
                        Ecrire(sortie, champ.Value, requete);
                }
                sortie.WriteEndObject();
                break;
            case JsonValueKind.Array:
                sortie.WriteStartArray();
                foreach (var element in valeur.EnumerateArray()) Ecrire(sortie, element, requete);
                sortie.WriteEndArray();
                break;
            case JsonValueKind.String:
                sortie.WriteStringValue(Texte(valeur.GetString()));
                break;
            default:
                valeur.WriteTo(sortie);
                break;
        }
    }
}
