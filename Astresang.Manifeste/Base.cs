using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Astresang.Manifeste
{
    /// <summary>
    /// Une liste refusée. <see cref="Motif"/> est stable (le launcher et l'outil mettent leur propre
    /// phrase dessus, dans leur langue) ; <see cref="Detail"/> est une donnée (un chemin, un nom de
    /// paquet), jamais une phrase à montrer telle quelle.
    /// </summary>
    public sealed class ManifesteException : Exception
    {
        public string Motif { get; }
        public string Detail { get; }

        public ManifesteException(string motif, string detail = "")
            : base(detail.Length == 0 ? motif : motif + " : " + detail)
        {
            Motif = motif;
            Detail = detail;
        }
    }

    /// <summary>Les motifs de refus (codes stables).</summary>
    public static class Motifs
    {
        public const string Signature = "signature";
        public const string Rejeu = "rejeu";
        public const string DateFuture = "date-future";
        public const string Format = "format";
        public const string Empreinte = "empreinte";
        public const string Chemin = "chemin";
        public const string Lien = "lien";
        public const string Doublon = "doublon";
        public const string Cle = "cle";
        public const string Taille = "taille";
    }

    /// <summary>L'empreinte SHA-256 en hexadécimal minuscule : c'est elle qui fait foi [S8.2].</summary>
    public static class Empreinte
    {
        public static string DeOctets(ReadOnlySpan<byte> octets) => Convert.ToHexStringLower(SHA256.HashData(octets));

        public static string DeFichier(string chemin)
        {
            using var flux = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            return Convert.ToHexStringLower(SHA256.HashData(flux));
        }

        public static bool EstValide(string? empreinte)
        {
            if (empreinte is not { Length: 64 }) return false;
            foreach (char c in empreinte)
                if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
            return true;
        }
    }

    /// <summary>Les réglages de lecture (valeurs de repli ; l'appelant les prend dans son JSON).</summary>
    public sealed record OptionsManifeste
    {
        /// <summary>Le format le plus récent que ce code sait lire.</summary>
        public int FormatMax { get; init; } = 1;

        /// <summary>Une liste fabriquée « dans le futur » au-delà de cette marge est refusée (horloge du PC).</summary>
        public TimeSpan ToleranceFutur { get; init; } = TimeSpan.FromMinutes(10);

        /// <summary>Longueur maximale d'un chemin relatif dans une liste.</summary>
        public int LongueurMaxChemin { get; init; } = 240;
    }

    /// <summary>Le rangement d'un dépôt de publication (le même en local et sur l'hébergement).</summary>
    public static class Depot
    {
        public const string Paquets = "paquets.json";
        public const string ExtensionSignature = ".sig";
        public const string DossierListes = "listes";
        public const string DossierObjets = "objets";
        public const string DossierHistorique = "historique";

        /// <summary>Un fichier rangé par empreinte : <c>objets/ab/abcd…</c>.</summary>
        public static string CheminObjet(string empreinte)
        {
            if (!Empreinte.EstValide(empreinte)) throw new ManifesteException(Motifs.Empreinte, empreinte);
            return $"{DossierObjets}/{empreinte[..2]}/{empreinte}";
        }

        /// <summary>Une liste de paquet, rangée elle aussi par son empreinte.</summary>
        public static string CheminListe(string empreinte)
        {
            if (!Empreinte.EstValide(empreinte)) throw new ManifesteException(Motifs.Empreinte, empreinte);
            return $"{DossierListes}/{empreinte}.json";
        }

        /// <summary>La copie signée d'une liste des paquets déjà publiée (pour « revenir »).</summary>
        public static string CheminHistorique(long serie) => $"{DossierHistorique}/{serie:D8}.json";
    }

    /// <summary>La façon unique d'écrire et de lire le JSON des listes.</summary>
    public static class Json
    {
        public static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
        };

        public static byte[] Ecrire<T>(T valeur) => JsonSerializer.SerializeToUtf8Bytes(valeur, Options);

        public static T Lire<T>(ReadOnlySpan<byte> octets) where T : class
        {
            try
            {
                return JsonSerializer.Deserialize<T>(octets, Options) ?? throw new ManifesteException(Motifs.Format, typeof(T).Name);
            }
            catch (JsonException e)
            {
                throw new ManifesteException(Motifs.Format, e.Path ?? typeof(T).Name);
            }
        }
    }
}
