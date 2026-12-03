using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Astresang.Server.Comptes.Pin
{
    /// <summary>
    /// Le PIN tapé dans la fenêtre de suppression d'un personnage (correctif DL-14 après la recette DL-17).
    /// </summary>
    /// <remarks>
    /// <para>Pourquoi : à l'écran des personnages, la fenêtre des codes de maison (<c>kia</c>) n'existe pas. Le client ne
    /// s'abonne à <c>kia</c> que dans son gestionnaire des maisons (<c>eqx.Enable</c>, actif seulement dans le monde :
    /// <c>developpement\D1b-37-…\essais\rea\eqx2.c</c>), donc le message envoyé (vu dans le journal du trafic de DL-17)
    /// tombait dans le vide, et l'avis <c>lqn</c> aussi.</para>
    /// <para>Ce qui marche à cet écran : la fenêtre de confirmation de la suppression elle-même. Son message <c>kvn</c> a
    /// trois champs (nom, question secrète, réponse demandée : <c>datos/protocolo_3.6.10.10.proto</c>) et le client les
    /// passe tous à la fenêtre (<c>ecv.drx</c>, REA dans <c>DL-17\essais\corr-pin\rea\</c>). Avec f3 vrai, la fenêtre
    /// montre la question (« tapez votre code PIN ») et un champ de réponse ; la confirmation <c>kvu</c> rend alors
    /// <c>f2 = qg.?(string.Format(&lt;forme&gt;, id, réponse))</c> (<c>ecw.vtn</c>) : une empreinte de 32 caractères
    /// hexadécimaux, pas la réponse.</para>
    /// <para>Un PIN n'a que quelques chiffres : le serveur retrouve celui qui donne cette empreinte en les essayant tous
    /// (4 à 6 chiffres par défaut : 1,1 million d'empreintes, moins d'une seconde), puis le vérifie par
    /// <see cref="CodePin.Verifier"/> comme n'importe quel PIN (essais comptés, gel). La forme exacte (texte formé par le
    /// client et hachage) n'a pas pu être relue (chaîne chiffrée du client) : elle est dans
    /// <c>datos/comptes/pin_suppression.json</c>, plusieurs formes essayées dans l'ordre ; la première qui colle est
    /// gardée en tête pour la suite.</para>
    /// </remarks>
    public static class EmpreinteSuppression
    {
        public const string Fichier = "pin_suppression.json";

        /// <summary>Le repli si le fichier manque : MD5 en hexadécimal, de « id~réponse », puis de la réponse seule, puis de « idréponse ».</summary>
        private static readonly string[] FormesRepli = { "{0}~{1}", "{1}", "{0}{1}" };
        private const string HachageRepli = "md5";
        private const int ChiffresMaxRepli = 7;

        internal static string? CheminForce { get; set; }

        private static readonly object Verrou = new();
        private static string? _formeConnue;

        public sealed record Reglage(string Hachage, IReadOnlyList<string> Formes, int ChiffresMax);

        /// <summary>Les réglages du fichier (relu à chaque appel : petit), sinon le repli.</summary>
        public static Reglage Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(System.IO.Path.Combine("comptes", Fichier));
                if (System.IO.File.Exists(chemin))
                {
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin),
                        new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    var r = doc.RootElement;
                    var formes = new List<string>();
                    if (r.TryGetProperty("formes", out var f) && f.ValueKind == JsonValueKind.Array)
                        foreach (var x in f.EnumerateArray()) if (x.GetString() is { Length: > 0 } s) formes.Add(s);
                    string hachage = r.TryGetProperty("hachage", out var h) && h.GetString() is { Length: > 0 } hs ? hs : HachageRepli;
                    int max = r.TryGetProperty("chiffres_max", out var m) && m.TryGetInt32(out int mi) ? mi : ChiffresMaxRepli;
                    return new Reglage(hachage, formes.Count > 0 ? formes : FormesRepli, Math.Clamp(max, 1, 8));
                }
            }
            catch (Exception ex) when (ex is JsonException or System.IO.IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[PIN] {Fichier} illisible ({ex.Message}) : formes de repli.");
            }
            return new Reglage(HachageRepli, FormesRepli, ChiffresMaxRepli);
        }

        /// <summary>L'empreinte que le client enverrait pour cette réponse (pour les tests et l'essai).</summary>
        public static string Calculer(string hachage, string forme, long personnage, string reponse)
        {
            byte[] texte = Encoding.UTF8.GetBytes(string.Format(CultureInfo.InvariantCulture, forme, personnage, reponse));
            return Convert.ToHexStringLower(Hacher(hachage, texte));
        }

        /// <summary>
        /// Le PIN (que des chiffres, de <paramref name="min"/> à <paramref name="max"/>) qui donne cette empreinte pour ce
        /// personnage, ou null. Ne dit jamais l'empreinte ni le PIN au journal.
        /// </summary>
        public static string? Trouver(long personnage, string? empreinte, int min, int max)
        {
            if (string.IsNullOrWhiteSpace(empreinte)) return null;
            string cherche = empreinte.Trim().ToLowerInvariant();
            var r = Lire();
            int haut = Math.Min(max, r.ChiffresMax);
            if (min < 1 || haut < min) return null;

            var formes = new List<string>(r.Formes);
            lock (Verrou)
                if (_formeConnue != null && formes.Remove(_formeConnue)) formes.Insert(0, _formeConnue);

            // Vu en jeu (DL-17b) : une fenêtre rouverte par le serveur renvoie kvu sans le numéro du personnage ; le
            // client forme alors son texte avec 0. Les deux sont essayés.
            foreach (long id in personnage != 0 ? new[] { personnage, 0L } : new[] { 0L })
                foreach (string forme in formes)
                {
                    string? pin = Chercher(r.Hachage, forme, id, cherche, min, haut);
                    if (pin == null) continue;
                    lock (Verrou)
                    {
                        if (_formeConnue != forme) Console.WriteLine($"[PIN] Empreinte de suppression : forme « {forme} » ({r.Hachage}), numéro {(id == 0 ? "0" : "du personnage")}.");
                        _formeConnue = forme;
                    }
                    return pin;
                }
            return null;
        }

        private static string? Chercher(string hachage, string forme, long personnage, string cherche, int min, int max)
        {
            int trou = forme.IndexOf("{1}", StringComparison.Ordinal);
            if (trou < 0) return null;
            string avant = string.Format(CultureInfo.InvariantCulture, forme[..trou], personnage);
            string apres = string.Format(CultureInfo.InvariantCulture, forme[(trou + 3)..], personnage);
            byte[] voulu;
            try { voulu = Convert.FromHexString(cherche); }
            catch (FormatException) { return null; }

            byte[] tete = Encoding.UTF8.GetBytes(avant), queue = Encoding.UTF8.GetBytes(apres);
            HachageSpan hacher = Fonction(hachage);
            Span<byte> sortie = stackalloc byte[64];
            for (int n = min; n <= max; n++)
            {
                var tampon = new byte[tete.Length + n + queue.Length];
                tete.CopyTo(tampon, 0);
                queue.CopyTo(tampon, tete.Length + n);
                long fin = (long)Math.Pow(10, n);
                for (long v = 0; v < fin; v++)
                {
                    long reste = v;
                    for (int i = n - 1; i >= 0; i--) { tampon[tete.Length + i] = (byte)('0' + reste % 10); reste /= 10; }
                    int lus = hacher(tampon, sortie);
                    if (lus == voulu.Length && sortie[..lus].SequenceEqual(voulu))
                        return Encoding.ASCII.GetString(tampon, tete.Length, n);
                }
            }
            return null;
        }

        private static byte[] Hacher(string hachage, byte[] texte) => hachage.ToLowerInvariant() switch
        {
            "sha1" => SHA1.HashData(texte),
            "sha256" => SHA256.HashData(texte),
            _ => MD5.HashData(texte),
        };

        private delegate int HachageSpan(ReadOnlySpan<byte> texte, Span<byte> sortie);

        private static HachageSpan Fonction(string hachage) => hachage.ToLowerInvariant() switch
        {
            "sha1" => SHA1.HashData,
            "sha256" => SHA256.HashData,
            _ => MD5.HashData,
        };

        /// <summary>Pour les tests.</summary>
        internal static void Vider() { lock (Verrou) _formeConnue = null; CheminForce = null; }
    }
}
