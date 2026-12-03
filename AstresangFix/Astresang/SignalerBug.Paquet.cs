using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using AstresangJournal.Noyau;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape DL-04) : le paquet de « Signaler un bug », sans Unity ni MelonLoader (compilé aussi dans
    /// les tests, <c>Astresang.Tests\Mod\SignalerBugPaquetTests.cs</c>). La partie qui touche le jeu (touche,
    /// capture, envoi, navigateur) est dans <c>SignalerBug.cs</c>.
    /// </summary>
    /// <remarks>
    /// Le journal vient du mod AstresangJournal (<c>UserData\Journal\session-*.log</c>, déjà nettoyé à l'écriture) :
    /// on prend les N dernières lignes de la session en cours et on les <b>nettoie encore</b> avec le même
    /// <see cref="Nettoyage"/> (nom d'utilisateur Windows, nom du PC, hash du Zaap, jetons, adresses IP publiques,
    /// courriels) : rien de personnel ne part, même d'un journal d'avant ce nettoyage. Le résumé (format 2,
    /// D1a-37) part tel quel : le serveur n'en garde que les compteurs (réseau, gels, erreurs, lancement).
    /// </remarks>
    public static class PaquetBug
    {
        public const string PrefixeSession = "session-";
        public const string ResumeCourant = "derniere-session.json";

        /// <summary>
        /// DP-49 : le fichier où le client écrit sa vraie version (ligne <c>Version=3.6.10.11</c>), relatif au dossier du jeu.
        /// <c>Application.version</c> d'Unity, lui, dit toujours « 3.0.0.0 » : c'est ce qu'affichaient les signalements.
        /// Le mod du journal (AstresangJournal) lit déjà ce même fichier.
        /// </summary>
        public static readonly string FichierVersion = Path.Combine("Dofus_Data", "StreamingAssets", "version");
        public const string ClefVersion = "Version=";

        /// <summary>La version écrite dans <see cref="FichierVersion"/> du dossier du jeu, ou null si illisible.</summary>
        public static string VersionDuFichier(string dossierJeu)
        {
            try
            {
                if (string.IsNullOrEmpty(dossierJeu)) return null;
                string f = Path.Combine(dossierJeu, FichierVersion);
                if (!File.Exists(f)) return null;
                foreach (string l in File.ReadAllLines(f))
                    if (l.StartsWith(ClefVersion, StringComparison.Ordinal))
                    {
                        string v = l.Substring(ClefVersion.Length).Trim();
                        return v.Length > 0 ? v : null;
                    }
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>
        /// La version du client à envoyer, de la plus sûre à la moins sûre : le fichier de version du jeu, celle notée
        /// par le journal dans le résumé (<c>versions.client</c>), et seulement en dernier <c>Application.version</c>.
        /// </summary>
        public static string ChoisirVersionClient(string duFichier, string duResume, string dUnity)
        {
            foreach (string v in new[] { duFichier, duResume, dUnity })
                if (!string.IsNullOrWhiteSpace(v) && v != "?") return v.Trim();
            return null;
        }

        /// <summary>Ce que le mod envoie : <see cref="ChoisirVersionClient"/> avec le fichier du dossier du jeu et le résumé.</summary>
        public static string VersionClient(string dossierJeu, string resume, string dUnity) =>
            ChoisirVersionClient(VersionDuFichier(dossierJeu), DansResume(resume, "versions", "client"), dUnity);

        /// <summary>Le journal de la session la plus récente (par son nom, horodaté), ou null.</summary>
        public static string DernierJournal(string dossier)
        {
            try
            {
                if (string.IsNullOrEmpty(dossier) || !Directory.Exists(dossier)) return null;
                return Directory.GetFiles(dossier, PrefixeSession + "*.log")
                    .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal)
                    .LastOrDefault();
            }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// Les <paramref name="combien"/> dernières lignes d'un fichier que le journal est peut-être en train
        /// d'écrire (ouvert en partage), lues depuis la fin (un journal de 5 Mo n'est pas relu en entier).
        /// </summary>
        public static List<string> DernieresLignes(string chemin, int combien)
        {
            var lignes = new List<string>();
            if (combien <= 0 || string.IsNullOrEmpty(chemin) || !File.Exists(chemin)) return lignes;
            try
            {
                using var f = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                // Assez pour N lignes longues ; au pire on relit plus loin.
                long bloc = Math.Max(64 * 1024, (long)combien * 400);
                while (true)
                {
                    long debut = Math.Max(0, f.Length - bloc);
                    f.Seek(debut, SeekOrigin.Begin);
                    var octets = new byte[f.Length - debut];
                    int lus = 0;
                    while (lus < octets.Length)
                    {
                        int n = f.Read(octets, lus, octets.Length - lus);
                        if (n <= 0) break;
                        lus += n;
                    }
                    string texte = Encoding.UTF8.GetString(octets, 0, lus);
                    var toutes = texte.Replace("\r\n", "\n").Split('\n').ToList();
                    if (toutes.Count > 0 && toutes[toutes.Count - 1].Length == 0) toutes.RemoveAt(toutes.Count - 1);
                    // La première ligne d'un bloc pris au milieu est coupée : on la laisse.
                    if (debut > 0 && toutes.Count > 0) toutes.RemoveAt(0);
                    if (toutes.Count >= combien || debut == 0)
                    {
                        lignes.AddRange(toutes.Skip(Math.Max(0, toutes.Count - combien)));
                        return lignes;
                    }
                    bloc *= 2;
                }
            }
            catch (Exception) { return lignes; }
        }

        /// <summary>
        /// Le résumé de cette session (format 2) : <c>derniere-session.json</c> s'il parle d'elle, sinon
        /// <c>&lt;session&gt;.json</c> ; null si aucun n'est lisible.
        /// </summary>
        public static string Resume(string dossier, string cheminJournal)
        {
            try
            {
                if (string.IsNullOrEmpty(dossier) || string.IsNullOrEmpty(cheminJournal)) return null;
                string session = Path.GetFileNameWithoutExtension(cheminJournal);
                foreach (string candidat in new[] { Path.Combine(dossier, ResumeCourant), Path.Combine(dossier, session + ".json") })
                {
                    if (!File.Exists(candidat)) continue;
                    string json;
                    using (var f = new FileStream(candidat, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(f, Encoding.UTF8))
                        json = r.ReadToEnd();
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                    if (doc.RootElement.TryGetProperty("session", out var s) && s.ValueKind == JsonValueKind.String && s.GetString() == session)
                        return json;
                }
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>Une valeur du résumé (texte ou nombre), ou null.</summary>
        public static string DansResume(string resume, string champ, string sousChamp = null)
        {
            if (string.IsNullOrEmpty(resume)) return null;
            try
            {
                using var doc = JsonDocument.Parse(resume);
                var e = doc.RootElement;
                if (!e.TryGetProperty(champ, out e)) return null;
                if (sousChamp != null && (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(sousChamp, out e))) return null;
                return e.ValueKind == JsonValueKind.String ? e.GetString()
                     : e.ValueKind == JsonValueKind.Number ? e.GetRawText() : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Ce que le mod sait au moment de la touche.</summary>
        public sealed class Infos
        {
            public string CleJeu;
            public long Carte;
            public string VersionClient;
            public string VersionMod;
            public DateTime Heure;
            public string Langue;
            public string Resolution;
            public string Scene;
            public byte[] Capture;
            public IList<string> Journal;
            public string Resume;
        }

        /// <summary>
        /// Le corps de <c>POST /api/lanceur/v1/bugs/brouillon</c> : tout texte venu du jeu passe par
        /// <paramref name="nettoyage"/> ; la capture part en base64 sans préfixe si elle n'est pas trop grande.
        /// </summary>
        public static string Corps(Infos i, Nettoyage nettoyage, long captureMaxOctets)
        {
            if (i == null) throw new ArgumentNullException(nameof(i));
            string N(string t) => nettoyage == null ? (t ?? "") : nettoyage.Nettoyer(t ?? "");
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                w.WriteStartObject();
                w.WriteString("source", "jeu");
                w.WriteString("cleJeu", i.CleJeu ?? "");
                if (i.Carte > 0) w.WriteNumber("carte", i.Carte);
                // Les versions ne passent pas par le nettoyage : « 3.6.10.11 » y serait pris pour une adresse IP.
                w.WriteString("versionClient", Version(i.VersionClient));
                w.WriteString("versionMod", Version(i.VersionMod));
                w.WriteString("heureJeu", (i.Heure == default ? DateTime.UtcNow : i.Heure.ToUniversalTime()).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                if (!string.IsNullOrEmpty(i.Langue)) w.WriteString("langue", N(i.Langue));
                if (!string.IsNullOrEmpty(i.Resolution)) w.WriteString("resolution", N(i.Resolution));
                if (!string.IsNullOrEmpty(i.Scene)) w.WriteString("scene", N(i.Scene));
                if (i.Capture != null && i.Capture.Length > 0 && i.Capture.LongLength <= captureMaxOctets)
                    w.WriteString("capture", Convert.ToBase64String(i.Capture));
                var journal = new StringBuilder();
                if (i.Journal != null)
                    foreach (string l in i.Journal) journal.Append(N(l)).Append('\n');
                w.WriteString("journal", journal.ToString());
                if (!string.IsNullOrEmpty(i.Resume))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(N(i.Resume));
                        w.WritePropertyName("resume");
                        doc.RootElement.WriteTo(w);
                    }
                    catch (Exception) { /* résumé illisible : il ne part pas */ }
                }
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        /// <summary>Une version : chiffres, lettres, points, tirets et « + » seulement (rien d'autre ne peut s'y glisser).</summary>
        public static string Version(string v)
        {
            if (string.IsNullOrEmpty(v)) return "";
            var sb = new StringBuilder();
            foreach (char c in v)
                if (sb.Length < 40 && (char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '+' || c == '_')) sb.Append(c);
            return sb.ToString();
        }

        /// <summary>
        /// L'adresse que le mod accepte d'ouvrir : http(s), sans identifiant, sans requête ni ancre, finissant par
        /// <c>/bugs/brouillon/&lt;clé&gt;</c> (l'adresse ne porte que la clé du brouillon).
        /// </summary>
        public static bool AdresseOuvrable(string adresse)
        {
            if (!Uri.TryCreate(adresse ?? "", UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return false;
            if (uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0) return false;
            const string Marque = "/bugs/brouillon/";
            int i = uri.AbsolutePath.LastIndexOf(Marque, StringComparison.Ordinal);
            if (i < 0) return false;
            string cle = uri.AbsolutePath.Substring(i + Marque.Length);
            return cle.Length >= 16 && cle.IndexOf('/') < 0;
        }

        /// <summary>Les captures du dossier au-delà des <paramref name="garder"/> plus récentes (à effacer par le jeu).</summary>
        public static List<string> CapturesEnTrop(string dossier, string motif, int garder)
        {
            try
            {
                if (!Directory.Exists(dossier)) return new List<string>();
                var toutes = Directory.GetFiles(dossier, motif).OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToList();
                return toutes.Take(Math.Max(0, toutes.Count - Math.Max(1, garder))).ToList();
            }
            catch (Exception) { return new List<string>(); }
        }
    }

    /// <summary>Les réglages de la touche, servis par le serveur (canal du mod, sujet <c>signaler-bug</c>) ; repli ici.</summary>
    public sealed class ReglagesSignaler
    {
        public const string Sujet = "signaler-bug";

        public bool Actif = true;
        public string Touche = "Ctrl+F12";
        public string Route = "/api/lanceur/v1/bugs/brouillon";
        public int LignesJournal = 300;
        public long CaptureMaxOctets = 8L * 1024 * 1024;
        public int CapturesGardees = 5;
        public int SecondesCapture = 5;
        /// <summary>Vrai si ces valeurs viennent du serveur (faux : valeurs de repli).</summary>
        public bool DuServeur;

        /// <summary>Lit le JSON du sujet ; un champ absent ou faux garde sa valeur de repli.</summary>
        public static ReglagesSignaler Lire(string json)
        {
            var r = new ReglagesSignaler();
            if (string.IsNullOrWhiteSpace(json)) return r;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var e = doc.RootElement;
                if (e.ValueKind != JsonValueKind.Object) return r;
                r.DuServeur = true;
                if (e.TryGetProperty("actif", out var a) && (a.ValueKind == JsonValueKind.True || a.ValueKind == JsonValueKind.False)) r.Actif = a.GetBoolean();
                if (e.TryGetProperty("touche", out var t) && t.ValueKind == JsonValueKind.String && Astresang.Touche.Essayer(t.GetString(), out _)) r.Touche = t.GetString().Trim();
                if (e.TryGetProperty("route", out var ro) && ro.ValueKind == JsonValueKind.String && (ro.GetString() ?? "").StartsWith("/", StringComparison.Ordinal)) r.Route = ro.GetString();
                r.LignesJournal = (int)Entier(e, "lignesJournal", r.LignesJournal, 1, 5000);
                r.CaptureMaxOctets = Entier(e, "captureMaxOctets", r.CaptureMaxOctets, 1024, 64L * 1024 * 1024);
                r.CapturesGardees = (int)Entier(e, "capturesGardees", r.CapturesGardees, 1, 50);
                r.SecondesCapture = (int)Entier(e, "secondesCapture", r.SecondesCapture, 1, 60);
            }
            catch (Exception) { r.DuServeur = false; }
            return r;
        }

        private static long Entier(JsonElement e, string champ, long defaut, long min, long max)
            => e.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) && n >= min && n <= max ? n : defaut;
    }

    /// <summary>Une touche écrite « Ctrl+F12 », « Alt+Maj+B », « F10 » : modificateurs, puis le nom d'une touche du jeu.</summary>
    public sealed class Touche
    {
        public bool Ctrl, Alt, Maj;
        /// <summary>Le nom de la touche dans <c>UnityEngine.InputSystem.Key</c> (F12, B, Digit1, Pause…).</summary>
        public string Nom = "";

        public static bool Essayer(string texte, out Touche touche)
        {
            touche = null;
            if (string.IsNullOrWhiteSpace(texte)) return false;
            var t = new Touche();
            var morceaux = texte.Split('+').Select(m => m.Trim()).ToList();
            if (morceaux.Any(m => m.Length == 0)) return false;
            for (int i = 0; i < morceaux.Count - 1; i++)
            {
                switch (morceaux[i].ToLowerInvariant())
                {
                    case "ctrl": case "control": case "ctl": t.Ctrl = true; break;
                    case "alt": t.Alt = true; break;
                    case "maj": case "shift": t.Maj = true; break;
                    default: return false;
                }
            }
            string nom = morceaux[morceaux.Count - 1];
            if (nom.Length == 1 && char.IsDigit(nom[0])) nom = "Digit" + nom;
            if (nom.Length == 1 && char.IsLetter(nom[0])) nom = nom.ToUpperInvariant();
            foreach (char c in nom) if (!char.IsLetterOrDigit(c)) return false;
            if (nom.Length > 20) return false;
            t.Nom = nom;
            touche = t;
            return true;
        }

        public override string ToString()
            => (Ctrl ? "Ctrl+" : "") + (Alt ? "Alt+" : "") + (Maj ? "Maj+" : "") + Nom;
    }
}
