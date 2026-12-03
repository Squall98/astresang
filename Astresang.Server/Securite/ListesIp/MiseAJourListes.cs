using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using MaxMind.Db;

namespace Astresang.Server.Securite.ListesIp;

public enum StatutMiseAJour { Telecharge, DejaAJour, Erreur }
public sealed record ResultatMiseAJour(string Nom, StatutMiseAJour Statut, long Taille, TimeSpan Duree, string? Erreur, bool Change = false);
public sealed record RapportMiseAJour(IReadOnlyList<ResultatMiseAJour> Sources)
{
    public bool AChange => Sources.Any(s => s.Change);
}

/// <summary>Ne publie qu'un fichier validé ; HttpClient appartient à l'appelant.</summary>
public sealed class MiseAJourListes
{
    private readonly string dossier;
    private readonly HttpClient client;
    private readonly ReglagesListesIp? reglages;
    private readonly SemaphoreSlim exclusif = new(1,1);
    public MiseAJourListes(string dossier, HttpClient client, ReglagesListesIp? reglages = null)
    { this.dossier = Path.GetFullPath(dossier); this.client = client; this.reglages = reglages; }

    public async Task<RapportMiseAJour> MettreAJourAsync(DateTime maintenant, CancellationToken ct = default)
    {
        await exclusif.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var r = reglages ?? ReglagesListesIp.Lire(dossier,out _);
            var sources = new[]
            {
                new Source("dbip-city-lite.mmdb",r.AdresseVille,0,true), new Source("dbip-asn-lite.mmdb",r.AdresseAsn,0,true),
                new Source("vpn-ipv4.txt",r.AdresseVpnIpv4,r.MinimumVpnIpv4), new Source("vpn-ipv6.txt",r.AdresseVpnIpv6,r.MinimumVpnIpv6),
                new Source("hebergeurs-ipv4.txt",r.AdresseHebergeursIpv4,r.MinimumHebergeursIpv4), new Source("hebergeurs-ipv6.txt",r.AdresseHebergeursIpv6,r.MinimumHebergeursIpv6),
                new Source("asn-hebergeurs.csv",r.AdresseAsnHebergeurs,r.MinimumAsnHebergeurs)
            };
            Directory.CreateDirectory(dossier);
            string travail = Path.Combine(dossier,"telechargement");
            string precedent = Path.Combine(dossier,"precedent");
            Directory.CreateDirectory(travail); Directory.CreateDirectory(precedent);
            string fichierVersions = Path.Combine(dossier,"versions.json");
            Dictionary<string,string> versions;
            try { versions = JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(fichierVersions)) ?? new(); }
            catch (Exception e) when (e is IOException or JsonException) { versions = new(); }
            var rapport = new List<ResultatMiseAJour>();
            foreach (var source in sources)
            {
                ct.ThrowIfCancellationRequested();
                var chrono = Stopwatch.StartNew();
                string destination = Path.Combine(dossier,source.Nom);
                string partiel = Path.Combine(travail,source.Nom+".part");
                bool change = false;
                long taille = 0;
                try
                {
                    DateTime mois = maintenant;
                    string version = source.Mmdb ? Mois(mois) : maintenant.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
                    if (source.Mmdb && versions.GetValueOrDefault(source.Nom) == version && File.Exists(destination))
                    { rapport.Add(new(source.Nom,StatutMiseAJour.DejaAJour,new FileInfo(destination).Length,chrono.Elapsed,null)); continue; }
                    bool disponible = await Telecharger(source,mois,partiel,ct).ConfigureAwait(false);
                    if (!disponible && source.Mmdb)
                    {
                        mois = maintenant.AddMonths(-1); version = Mois(mois);
                        if (versions.GetValueOrDefault(source.Nom) == version && File.Exists(destination))
                        { rapport.Add(new(source.Nom,StatutMiseAJour.DejaAJour,new FileInfo(destination).Length,chrono.Elapsed,null)); continue; }
                        disponible = await Telecharger(source,mois,partiel,ct).ConfigureAwait(false);
                    }
                    if (!disponible) throw new HttpRequestException("Source introuvable (404).");
                    taille = new FileInfo(partiel).Length;
                    Valider(source,partiel);
                    ct.ThrowIfCancellationRequested();
                    // Copie de l'ancien puis remplacement atomique du nom fixe, sans fenêtre d'absence.
                    if (File.Exists(destination)) File.Copy(destination,Path.Combine(precedent,source.Nom),true);
                    File.Move(partiel,destination,true);
                    change = true;
                    versions[source.Nom] = version;
                    string versionsPartielles = Path.Combine(travail,"versions.json.part");
                    await File.WriteAllTextAsync(versionsPartielles,JsonSerializer.Serialize(versions),CancellationToken.None).ConfigureAwait(false);
                    if (File.Exists(fichierVersions)) File.Copy(fichierVersions,Path.Combine(precedent,"versions.json"),true);
                    File.Move(versionsPartielles,fichierVersions,true);
                    rapport.Add(new(source.Nom,StatutMiseAJour.Telecharge,taille,chrono.Elapsed,null,true));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception e) when (e is not OutOfMemoryException)
                { rapport.Add(new(source.Nom,StatutMiseAJour.Erreur,taille,chrono.Elapsed,e.Message,change)); }
                finally
                {
                    // Seuls les fichiers temporaires créés par ce module sont effacés.
                    try { File.Delete(partiel); File.Delete(Path.Combine(travail,"versions.json.part")); }
                    catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
            return new(rapport.AsReadOnly());
        }
        finally { exclusif.Release(); }
    }

    private static string Mois(DateTime date) => date.ToString("yyyy-MM",CultureInfo.InvariantCulture);
    private sealed record Source(string Nom,string Adresse,int Minimum,bool Mmdb = false);

    private async Task<bool> Telecharger(Source source, DateTime mois, string fichier, CancellationToken ct)
    {
        var adresse = source.Adresse.Replace("{AAAA-MM}",Mois(mois),StringComparison.Ordinal);
        using var reponse = await client.GetAsync(adresse,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
        if (reponse.StatusCode == HttpStatusCode.NotFound) return false;
        reponse.EnsureSuccessStatusCode();
        await using var contenu = await reponse.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var sortie = new FileStream(fichier,FileMode.Create,FileAccess.Write,FileShare.None,81920,true);
        if (source.Mmdb)
        {
            await using var gzip = new GZipStream(contenu,CompressionMode.Decompress,leaveOpen:true);
            await gzip.CopyToAsync(sortie,ct).ConfigureAwait(false);
        }
        else await contenu.CopyToAsync(sortie,ct).ConfigureAwait(false);
        return true;
    }

    private static void Valider(Source source,string fichier)
    {
        if (source.Mmdb)
        {
            using var lecteur = new Reader(fichier,FileAccessMode.MemoryMapped);
            if (lecteur.Find<Dictionary<string,object>>(IPAddress.Parse("1.1.1.1")) is not { Count: > 0 })
                throw new InvalidDataException("La base ne répond pas pour 1.1.1.1.");
        }
        else
        {
            int nombre;
            if (source.Nom.EndsWith(".csv",StringComparison.Ordinal)) nombre = LectureAsn.Lire(fichier,out _).Count;
            else
            {
                // Un fichier v4 reçu à la place du v6 ne doit pas passer le seuil.
                var lignes = File.ReadLines(fichier).ToArray();
                var famille = source.Nom.Contains("ipv6",StringComparison.Ordinal) ? System.Net.Sockets.AddressFamily.InterNetworkV6 : System.Net.Sockets.AddressFamily.InterNetwork;
                var adaptees = lignes.Where(l => IPAddress.TryParse(l.Split('#',2)[0].Trim().Split('/')[0],out var ip) && ip.AddressFamily == famille && !ip.IsIPv4MappedToIPv6);
                // Les plages adjacentes restent des entrées valides ; les répétitions identiques ne comptent qu'une fois.
                nombre = new TablePlages(adaptees.Select(l => l.Split('#',2)[0].Trim()).Distinct(StringComparer.Ordinal)).PlagesValides;
            }
            if (nombre < source.Minimum) throw new InvalidDataException($"Seulement {nombre} plage(s)/AS, minimum {source.Minimum}.");
        }
    }
}
