using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace Astresang.Launcher.Distribution
{
    /// <summary>Les motifs d'arrêt d'une mise à jour (codes stables : l'écran met sa phrase dessus).</summary>
    public static class MotifsDistribution
    {
        public const string NonConfiguree = "non-configuree";
        public const string AdresseInterdite = "adresse-interdite";
        public const string Injoignable = "injoignable";
        public const string Liste = "liste";
        public const string PaquetAbsent = "paquet-absent";
        public const string JeuOuvert = "jeu-ouvert";
        public const string Place = "place";
        public const string Telechargement = "telechargement";
        public const string Empreinte = "empreinte";
        public const string Disque = "disque";
        public const string Bascule = "bascule";
        public const string VersionMinimale = "version-minimale";
        public const string JeuIntrouvable = "jeu-introuvable";
        public const string AucunPack = "aucun-pack";
        public const string Annule = "annule";
    }

    /// <summary>Une mise à jour arrêtée. <see cref="Detail"/> est une donnée (chemin, adresse), jamais une phrase.</summary>
    public sealed class DistributionException : Exception
    {
        public DistributionException(string motif, string detail = "", Exception? inner = null)
            : base(detail.Length == 0 ? motif : motif + " : " + detail, inner)
        {
            Motif = motif;
            Detail = detail;
        }

        public string Motif { get; }
        public string Detail { get; }

        /// <summary>Pour <see cref="MotifsDistribution.Place"/> : octets demandés et libres.</summary>
        public long Besoin { get; init; }
        public long Libre { get; init; }

        /// <summary>
        /// Pour <see cref="MotifsDistribution.Telechargement"/> et <see cref="MotifsDistribution.Empreinte"/> (DL-08b) : chaque
        /// fichier resté manquant après toutes les reprises, avec sa cause. <see cref="Detail"/> est le premier.
        /// </summary>
        public IReadOnlyList<EchecFichier> Echecs { get; init; } = Array.Empty<EchecFichier>();
    }

    /// <summary>
    /// Un essai de téléchargement raté (DL-08b) : le fichier, la cause (<see cref="CausesTelechargement"/>, une clé de
    /// texte, jamais une phrase), l'essai et la passe, et le message technique pour le journal seulement.
    /// </summary>
    public sealed record EchecFichier(string Chemin, string Cause, int Essai, int Passe, string Technique, int CodeHttp = 0);

    /// <summary>
    /// Les causes d'un essai raté (DL-08b) : clés des phrases <c>maj.cause.*</c> de <c>textes-installation.fr.json</c>.
    /// Lues dans l'exception (code Windows du socket ou du fichier, code HTTP), jamais dans son texte.
    /// </summary>
    public static class CausesTelechargement
    {
        public const string ConnexionRefusee = "connexion-refusee";
        public const string Coupure = "coupure";
        public const string Delai = "delai";
        public const string Http = "http";
        public const string Empreinte = "empreinte";
        public const string Incomplet = "incomplet";
        public const string FichierVerrouille = "fichier-verrouille";
        public const string DisquePlein = "disque-plein";
        public const string Acces = "acces";
        public const string Autre = "autre";

        private const int PartageViole = unchecked((int)0x80070020);   // ERROR_SHARING_VIOLATION
        private const int VerrouViole = unchecked((int)0x80070021);    // ERROR_LOCK_VIOLATION
        private const int DisqueSature = unchecked((int)0x80070070);   // ERROR_DISK_FULL
        private const int DisqueSature2 = unchecked((int)0x80070027);  // ERROR_HANDLE_DISK_FULL

        public static string De(Exception e)
        {
            for (Exception? x = e; x != null; x = x.InnerException)
            {
                switch (x)
                {
                    case DistributionException d when d.Motif == MotifsDistribution.Empreinte: return Empreinte;
                    case DistributionException d when d.Motif == MotifsDistribution.Telechargement && d.InnerException == null: return Incomplet;
                    case System.Net.Sockets.SocketException so:
                        return so.SocketErrorCode switch
                        {
                            System.Net.Sockets.SocketError.ConnectionRefused => ConnexionRefusee,
                            System.Net.Sockets.SocketError.TimedOut => Delai,
                            _ => Coupure,
                        };
                    case HttpRequestException h when h.StatusCode != null: return Http;
                    case OperationCanceledException: return Delai;
                    case TimeoutException: return Delai;
                    case UnauthorizedAccessException: return Acces;
                    case IOException io when io.HResult is PartageViole or VerrouViole: return FichierVerrouille;
                    case IOException io when io.HResult is DisqueSature or DisqueSature2: return DisquePlein;
                    case FichierIncompletException: return Incomplet;
                }
            }
            return e is IOException or HttpRequestException ? Coupure : Autre;
        }

        /// <summary>Le code HTTP d'un refus du dépôt (404, 416, 503…), ou 0.</summary>
        public static int CodeHttp(Exception e)
        {
            for (Exception? x = e; x != null; x = x.InnerException)
                if (x is HttpRequestException { StatusCode: { } c }) return (int)c;
            return 0;
        }
    }

    /// <summary>Le serveur a fermé la réponse avant la fin du fichier (DL-08b : une cause à part, « incomplet »).</summary>
    public sealed class FichierIncompletException : IOException
    {
        public FichierIncompletException(string chemin) : base("incomplet : " + chemin) { }
    }

    /// <summary>
    /// Le dépôt de publication vu du launcher : une ou plusieurs adresses (principale puis secours) où se lisent
    /// <c>paquets.json</c>, les listes et les objets rangés par empreinte. Chaque adresse passe d'abord par
    /// <see cref="ExigerAdresse"/> : jamais http(s) vers un domaine interdit (Ankama), jamais un autre protocole.
    /// </summary>
    public sealed class SourceDepot
    {
        private readonly HttpClient _http;
        private readonly IReadOnlyList<string> _interdites;
        private List<Uri> _bases;

        public SourceDepot(IEnumerable<string> adresses, HttpClient http, IReadOnlyList<string> interdites)
        {
            _http = http;
            _interdites = interdites;
            _bases = Valider(adresses);
            if (_bases.Count == 0) throw new DistributionException(MotifsDistribution.NonConfiguree, "adresses");
        }

        public IReadOnlyList<Uri> Bases => _bases;

        /// <summary>Les adresses de la liste signée remplacent celles de départ (si elle en donne).</summary>
        public void Remplacer(IEnumerable<string> adresses)
        {
            var nouvelles = Valider(adresses);
            if (nouvelles.Count > 0) _bases = nouvelles;
        }

        private List<Uri> Valider(IEnumerable<string> adresses)
        {
            var sortie = new List<Uri>();
            foreach (string a in adresses ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(a)) continue;
                var u = ExigerAdresse(a.Trim().TrimEnd('/') + "/", _interdites);
                Astresang.Launcher.Reseau.SortiesDuLanceur.Garde.Autoriser(u.Host); // nos dépôts (configurés ou liste signée) : garde des sorties (D1b-145)
                sortie.Add(u);
            }
            return sortie;
        }

        /// <summary>L'adresse si elle est permise ; sinon <see cref="MotifsDistribution.AdresseInterdite"/>.</summary>
        public static Uri ExigerAdresse(string adresse, IReadOnlyList<string> interdites)
        {
            if (!Uri.TryCreate(adresse, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new DistributionException(MotifsDistribution.AdresseInterdite, "protocole");
            foreach (string mot in interdites)
                if (mot.Length > 0 && uri.Host.Contains(mot, StringComparison.OrdinalIgnoreCase))
                    throw new DistributionException(MotifsDistribution.AdresseInterdite, uri.Host);
            return uri;
        }

        /// <summary>Un petit fichier du dépôt (liste, signature), essayé sur chaque adresse dans l'ordre.</summary>
        public async Task<byte[]> LireAsync(string chemin, TimeSpan delai, CancellationToken cancel)
        {
            Exception? derniere = null;
            foreach (Uri b in _bases)
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                cts.CancelAfter(delai);
                try
                {
                    using var r = await _http.GetAsync(new Uri(b, chemin), cts.Token).ConfigureAwait(false);
                    if (!r.IsSuccessStatusCode) { derniere = new HttpRequestException(((int)r.StatusCode).ToString(), null, r.StatusCode); continue; }
                    return await r.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !cancel.IsCancellationRequested))
                {
                    derniere = e;
                }
            }
            throw new DistributionException(MotifsDistribution.Injoignable, chemin, derniere);
        }

        /// <summary>
        /// Ouvre un objet à partir de l'octet <paramref name="debut"/> (requête <c>Range</c>). <c>Reprise</c> est faux
        /// si le serveur renvoie tout le fichier : l'appelant repart alors de zéro.
        /// </summary>
        public async Task<(HttpResponseMessage Reponse, bool Reprise)> OuvrirAsync(string chemin, long debut, CancellationToken cancel)
        {
            Exception? derniere = null;
            foreach (Uri b in _bases)
            {
                var demande = new HttpRequestMessage(HttpMethod.Get, new Uri(b, chemin));
                if (debut > 0) demande.Headers.Range = new RangeHeaderValue(debut, null);
                HttpResponseMessage? r = null;
                try
                {
                    r = await _http.SendAsync(demande, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
                    if (r.StatusCode == HttpStatusCode.PartialContent && debut > 0) return (r, true);
                    if (r.StatusCode == HttpStatusCode.OK) return (r, false);
                    derniere = new HttpRequestException(((int)r.StatusCode).ToString(), null, r.StatusCode);
                    r.Dispose();
                }
                catch (Exception e) when (e is HttpRequestException or IOException)
                {
                    r?.Dispose();
                    derniere = e;
                }
            }
            throw new DistributionException(MotifsDistribution.Injoignable, chemin, derniere);
        }
    }
}
