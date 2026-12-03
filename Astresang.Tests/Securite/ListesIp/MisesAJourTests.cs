using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Astresang.Server.Securite.ListesIp;
using Xunit;
using Module = Astresang.Server.Securite.ListesIp.ListesIp;

namespace Astresang.Tests.Securite.ListesIp;

public sealed class MisesAJourTests
{
    internal static ReglagesListesIp Reglages => new()
    {
        AdresseVille="https://essai.invalid/ville-{AAAA-MM}.mmdb.gz", AdresseAsn="https://essai.invalid/asn-{AAAA-MM}.mmdb.gz",
        AdresseVpnIpv4="https://essai.invalid/vpn-ipv4.txt", AdresseVpnIpv6="https://essai.invalid/vpn-ipv6.txt",
        AdresseHebergeursIpv4="https://essai.invalid/hebergeurs-ipv4.txt", AdresseHebergeursIpv6="https://essai.invalid/hebergeurs-ipv6.txt",
        AdresseAsnHebergeurs="https://essai.invalid/asn-hebergeurs.csv",
        MinimumVpnIpv4=1,MinimumVpnIpv6=1,MinimumHebergeursIpv4=1,MinimumHebergeursIpv6=1,MinimumAsnHebergeurs=1
    };
    internal static HttpResponseMessage ReponseNormale(HttpRequestMessage requete)
    {
        string chemin = requete.RequestUri!.AbsolutePath;
        byte[] contenu;
        if (chemin.EndsWith(".mmdb.gz"))
        {
            var donnees = chemin.StartsWith("/ville") ? BaseEssai.Ville("Après") : BaseEssai.Asn();
            contenu = Compresser(BaseEssai.Creer(("1.1.1.0/24",donnees),("8.8.8.0/24",donnees)));
        }
        else contenu = Encoding.UTF8.GetBytes(chemin.EndsWith(".csv") ? "ASN,Entity\n16276,Essai\n" : chemin.Contains("ipv6") ? "2001:4860::/32\n" : "8.8.8.0/24\n");
        return new(HttpStatusCode.OK) { Content = new ByteArrayContent(contenu) };
    }
    internal static byte[] Compresser(byte[] contenu)
    {
        using var s = new MemoryStream(); using (var gz = new GZipStream(s,CompressionLevel.Fastest,true)) gz.Write(contenu); return s.ToArray();
    }

    [Fact]
    public async Task TelechargeValideArchiveEtRemplacePendantLecture()
    {
        using var d = new DossierEssai();
        d.Base("dbip-city-lite.mmdb",("8.8.8.0/24",BaseEssai.Ville("Avant")));
        byte[] ancien = File.ReadAllBytes(d.Fichier("dbip-city-lite.mmdb")); d.Texte("vpn-ipv4.txt","9.9.9.0/24");
        using var listes = Module.Charger(d.Chemin);
        using var handler = new HttpEssai(ReponseNormale); using var client = new HttpClient(handler);
        var maj = new MiseAJourListes(d.Chemin,client,Reglages);
        var r = await maj.MettreAJourAsync(new(2026,10,25));
        Assert.True(r.AChange); Assert.Equal(7,r.Sources.Count); Assert.All(r.Sources,s=> { Assert.Equal(StatutMiseAJour.Telecharge,s.Statut); Assert.True(s.Taille>0); Assert.True(s.Duree>=TimeSpan.Zero); });
        Assert.Equal(ancien,File.ReadAllBytes(d.Fichier("precedent/dbip-city-lite.mmdb")));
        Assert.Equal("9.9.9.0/24",File.ReadAllText(d.Fichier("precedent/vpn-ipv4.txt")));
        Assert.Equal("Avant",listes.Chercher("8.8.8.8").Ville);
        listes.Recharger(); Assert.Equal("Après",listes.Chercher("8.8.8.8").Ville); Assert.True(listes.Chercher("8.8.8.8").Vpn);
        var versions = JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(d.Fichier("versions.json")))!;
        Assert.Equal("2026-10",versions["dbip-city-lite.mmdb"]);
        Assert.Empty(Directory.GetFiles(d.Fichier("telechargement")));
        // Le précédent du précédent peut être remplacé, comme demandé par la mission.
        await maj.MettreAJourAsync(new(2026,11,25));
        Assert.True(File.Exists(d.Fichier("precedent/versions.json")));
    }

    [Theory]
    [InlineData(2026,10,"2026-09")]
    [InlineData(2026,1,"2025-12")]
    public async Task MoisAbsentEssaiePrecedent(int annee,int mois,string attendu)
    {
        using var d = new DossierEssai();
        string courant=$"{annee:D4}-{mois:D2}";
        using var h = new HttpEssai(q => q.RequestUri!.AbsolutePath.Contains(courant) ? new(HttpStatusCode.NotFound) : ReponseNormale(q));
        using var client = new HttpClient(h);
        var r = await new MiseAJourListes(d.Chemin,client,Reglages).MettreAJourAsync(new(annee,mois,25));
        Assert.All(r.Sources,s=>Assert.Equal(StatutMiseAJour.Telecharge,s.Statut));
        Assert.Equal(9,h.Adresses.Count);
        Assert.Contains(attendu,File.ReadAllText(d.Fichier("versions.json")));
    }

    [Fact]
    public async Task DejaAJourNeTelechargePasLesBases()
    {
        using var d = new DossierEssai(); using var h = new HttpEssai(ReponseNormale); using var client = new HttpClient(h);
        var maj = new MiseAJourListes(d.Chemin,client,Reglages); await maj.MettreAJourAsync(new(2026,10,25));
        h.Adresses.Clear(); var r = await maj.MettreAJourAsync(new(2026,10,26));
        Assert.Equal(2,r.Sources.Count(s=>s.Statut==StatutMiseAJour.DejaAJour));
        Assert.Equal(5,h.Adresses.Count); Assert.DoesNotContain(h.Adresses,a=>a.Contains("mmdb"));
    }

    [Fact]
    public async Task MoisPrecedentDejaPresentNestPasRetelecharge()
    {
        using var d = new DossierEssai(); using var h = new HttpEssai(ReponseNormale); using var client = new HttpClient(h);
        var maj = new MiseAJourListes(d.Chemin,client,Reglages); await maj.MettreAJourAsync(new(2026,9,25));
        h.Adresses.Clear(); h.Repondre = q => q.RequestUri!.AbsolutePath.Contains("2026-10") ? new(HttpStatusCode.NotFound) : ReponseNormale(q);
        var r = await maj.MettreAJourAsync(new(2026,10,1));
        Assert.Equal(2,r.Sources.Count(s=>s.Statut==StatutMiseAJour.DejaAJour));
        Assert.Equal(7,h.Adresses.Count); Assert.DoesNotContain(h.Adresses,a=>a.Contains("2026-09"));
    }

    [Theory]
    [InlineData("texte")][InlineData("gzip")][InlineData("mmdb")][InlineData("sans-temoin")][InlineData("famille")][InlineData("csv")][InlineData("doublons")]
    public async Task ControleRateConserveAncien(string erreur)
    {
        using var d = new DossierEssai();
        string nom = erreur switch { "gzip" or "mmdb" or "sans-temoin" => "dbip-city-lite.mmdb", "csv" => "asn-hebergeurs.csv", _ => "vpn-ipv4.txt" };
        byte[] ancien = Encoding.UTF8.GetBytes("ancien inchangé"); File.WriteAllBytes(d.Fichier(nom),ancien);
        using var h = new HttpEssai(q =>
        {
            bool cible = nom.EndsWith("mmdb") ? q.RequestUri!.AbsolutePath.StartsWith("/ville") : q.RequestUri!.AbsolutePath.EndsWith(nom);
            if (!cible) return ReponseNormale(q);
            byte[] contenu = erreur switch
            {
                "gzip" => [1,2,3], "mmdb" => Compresser([1,2,3]),
                "sans-temoin" => Compresser(BaseEssai.Creer(("8.8.8.8",BaseEssai.Ville()))),
                "famille" => Encoding.UTF8.GetBytes("2001:4860::/32"),
                "doublons" => Encoding.UTF8.GetBytes("8.8.8.0/24\n8.8.8.0/24\n"),
                _ => Encoding.UTF8.GetBytes("invalide")
            };
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(contenu) };
        });
        using var client = new HttpClient(h);
        var reglages = erreur=="doublons" ? Reglages with { MinimumVpnIpv4=2 } : Reglages;
        var r = await new MiseAJourListes(d.Chemin,client,reglages).MettreAJourAsync(new(2026,10,25));
        Assert.Equal(StatutMiseAJour.Erreur,r.Sources.Single(s=>s.Nom==nom).Statut);
        Assert.Equal(ancien,File.ReadAllBytes(d.Fichier(nom))); Assert.False(File.Exists(d.Fichier("precedent/"+nom)));
        Assert.Empty(Directory.GetFiles(d.Fichier("telechargement")));
    }

    [Fact]
    public async Task ErreurHttpContinueLesAutresSources()
    {
        using var d = new DossierEssai(); using var h = new HttpEssai(q=>q.RequestUri!.AbsolutePath.StartsWith("/ville") ? new(HttpStatusCode.InternalServerError) : ReponseNormale(q));
        using var client = new HttpClient(h);
        var r = await new MiseAJourListes(d.Chemin,client,Reglages).MettreAJourAsync(new(2026,10,25));
        Assert.Equal(1,r.Sources.Count(s=>s.Statut==StatutMiseAJour.Erreur)); Assert.Equal(6,r.Sources.Count(s=>s.Change)); Assert.Equal(7,h.Adresses.Count);
    }

    [Fact]
    public async Task AnnulationNeRemplaceRien()
    {
        using var d = new DossierEssai(); d.Texte("dbip-city-lite.mmdb","ancien");
        using var ct = new CancellationTokenSource(); using var h = new HttpEssai(_=> { ct.Cancel(); throw new OperationCanceledException(ct.Token); }); using var client = new HttpClient(h);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>new MiseAJourListes(d.Chemin,client,Reglages).MettreAJourAsync(new(2026,10,25),ct.Token));
        Assert.Equal("ancien",File.ReadAllText(d.Fichier("dbip-city-lite.mmdb")));
    }

    [Fact]
    public async Task PlanificateurSurvitAUneExceptionEtRecharge()
    {
        using var d = new DossierEssai(); d.Texte("telechargement","obstacle de test"); d.Reglages(new { JoursEntreMisesAJour=2 });
        using var listes = Module.Charger(d.Chemin); using var h = new HttpEssai(ReponseNormale); using var client = new HttpClient(h);
        var lignes = new ConcurrentQueue<string>(); var recharge = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int attentes=0;
        using var p = new PlanificateurListesIp(listes,new(d.Chemin,client,Reglages),ligne=>
        {
            lignes.Enqueue(ligne); if (ligne.Contains("Instantané rechargé")) recharge.TrySetResult();
        },(delai,ct)=>
        {
            Assert.Equal(TimeSpan.FromDays(2),delai);
            if (Interlocked.Increment(ref attentes)==1) { File.Delete(d.Fichier("telechargement")); return Task.CompletedTask; }
            return Task.Delay(Timeout.Infinite,ct);
        });
        p.Demarrer(); p.Demarrer();
        await recharge.Task.WaitAsync(TimeSpan.FromSeconds(10));
        p.Arreter();
        Assert.Contains(lignes,l=>l.Contains("Erreur :")); Assert.All(lignes,l=>Assert.StartsWith("[ListesIp] ",l));
        Assert.True(listes.Chercher("8.8.8.8").Vpn); Assert.True(attentes>=2);
        p.Dispose(); Assert.Throws<ObjectDisposedException>(()=>p.Demarrer());
    }
}

internal sealed class HttpEssai(Func<HttpRequestMessage,HttpResponseMessage> repondre) : HttpMessageHandler
{
    public Func<HttpRequestMessage,HttpResponseMessage> Repondre = repondre;
    public ConcurrentQueue<string> Adresses { get; } = new();
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested(); Adresses.Enqueue(request.RequestUri!.AbsoluteUri);
        return Task.FromResult(Repondre(request));
    }
}
