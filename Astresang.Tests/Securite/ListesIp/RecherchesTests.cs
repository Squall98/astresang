using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Astresang.Server.Securite.ListesIp;
using MaxMind.Db;
using Xunit;
using Xunit.Abstractions;
using Module = Astresang.Server.Securite.ListesIp.ListesIp;

namespace Astresang.Tests.Securite.ListesIp;

public sealed class RecherchesTests(ITestOutputHelper sortie)
{
    [Fact]
    public void EcrivainEstReluParMaxMind()
    {
        using var d = new DossierEssai();
        d.Base("essai.mmdb",("1.1.1.0/24",BaseEssai.Ville()),("2001:4860::/32",BaseEssai.Ville("Lyon")));
        using var lecteur = new Reader(d.Fichier("essai.mmdb"),FileAccessMode.MemoryMapped);
        Assert.NotNull(lecteur.Find<Dictionary<string,object>>(IPAddress.Parse("1.1.1.1")));
        Assert.NotNull(lecteur.Find<Dictionary<string,object>>(IPAddress.Parse("2001:4860::1")));
        Assert.Null(lecteur.Find<Dictionary<string,object>>(IPAddress.Parse("8.8.8.8")));
    }

    [Theory]
    [InlineData("vpn-ipv4.txt","8.8.8.0/24","8.8.8.8",true,false)]
    [InlineData("vpn-ipv6.txt","2001:4860::/32","2001:4860::8888",true,false)]
    [InlineData("hebergeurs-ipv4.txt","8.8.8.8","8.8.8.8",false,true)]
    [InlineData("hebergeurs-ipv6.txt","2001:4860::/32","2001:4860::8888",false,true)]
    [InlineData("vpn-ipv4.txt","8.8.8.0/24","::ffff:8.8.8.8",true,false)]
    public void ClassificationParPlage(string nom,string reseau,string ip,bool vpn,bool hebergeur)
    {
        using var d = new DossierEssai(); d.Texte(nom,reseau);
        using var listes = Module.Charger(d.Chemin); var resultat = listes.Chercher(ip);
        Assert.Equal(vpn,resultat.Vpn); Assert.Equal(hebergeur,resultat.Hebergeur);
        Assert.Single(resultat.Raisons);
        if (ip.StartsWith("::ffff:")) Assert.Equal("8.8.8.8",resultat.Ip);
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("2001:4860::8888")]
    [InlineData("::ffff:8.8.8.8")]
    public void GeographieEtAsn(string ip)
    {
        using var d = new DossierEssai();
        d.Base("dbip-city-lite.mmdb",("8.8.8.0/24",BaseEssai.Ville()),("2001:4860::/32",BaseEssai.Ville()));
        d.Base("dbip-asn-lite.mmdb",("8.8.8.0/24",BaseEssai.Asn()),("2001:4860::/32",BaseEssai.Asn()));
        d.Texte("asn-hebergeurs.csv","ASN,Entity\n\"16276\",\"Société, hébergeur\"\nincorrect,Autre\n");
        using var listes = Module.Charger(d.Chemin); var r = listes.Chercher(ip);
        Assert.Equal("FR",r.CodePays); Assert.Equal("France",r.Pays); Assert.Equal("Paris",r.Ville);
        Assert.Equal("Île-de-France",r.Region); Assert.Equal(48.85,r.Latitude); Assert.Equal(2.35,r.Longitude);
        Assert.Equal(16276,r.Asn); Assert.Equal("Opérateur d'essai",r.Operateur); Assert.True(r.Hebergeur);
        Assert.Contains("AS hébergeur 16276",r.Raisons);
    }

    [Fact]
    public void NomAnglaisEnRepliEtChampsAbsents()
    {
        using var d = new DossierEssai();
        var pays = BaseEssai.Carte(("names",BaseEssai.Carte(("en","United States"))));
        d.Base("dbip-city-lite.mmdb",("8.8.8.8",BaseEssai.Carte(("country",pays))));
        using var listes = Module.Charger(d.Chemin);
        var r = listes.Chercher("8.8.8.8"); Assert.Equal("United States",r.Pays); Assert.Null(r.Ville); Assert.Null(r.Asn);
    }

    [Theory]
    [InlineData("127.1.2.3")][InlineData("10.0.0.1")][InlineData("172.16.0.1")][InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")][InlineData("169.254.1.1")][InlineData("100.64.0.1")][InlineData("100.127.255.255")]
    [InlineData("::1")][InlineData("::")][InlineData("fc00::1")][InlineData("fdff::1")][InlineData("fe80::1")]
    [InlineData("::ffff:10.1.2.3")]
    public async Task PriveeNeChercheRien(string ip)
    {
        using var d = new DossierEssai(); d.Texte("vpn-ipv4.txt","0.0.0.0/0"); d.Texte("vpn-ipv6.txt","::/0");
        d.Reglages(new { ServiceEnLigneActif = true });
        using var listes = Module.Charger(d.Chemin); var service = new ServiceEssai(); listes.ServiceEnLigne = service;
        var r = await listes.ChercherAvecServiceAsync(IPAddress.Parse(ip));
        Assert.True(r.Privee); Assert.False(r.Vpn); Assert.False(r.Hebergeur); Assert.Null(r.Pays); Assert.Empty(r.Raisons); Assert.Equal(0,service.Appels);
    }

    [Theory]
    [InlineData("100.63.255.255")][InlineData("100.128.0.0")][InlineData("172.32.0.1")][InlineData("8.8.8.8")][InlineData("2001:4860::1")]
    public void Publique(string ip)
    { using var d = new DossierEssai(); using var listes = Module.Charger(d.Chemin); Assert.False(listes.Chercher(ip).Privee); }

    [Fact]
    public void SourcesAbsentesEtAbimeesEtReglagesInvalides()
    {
        using var d = new DossierEssai();
        d.Texte("dbip-city-lite.mmdb","base cassée"); d.Texte("vpn-ipv4.txt","invalide\n8.8.8.0/24\n"); d.Texte("reglages-listes-ip.json","{");
        using var listes = Module.Charger(d.Chemin);
        Assert.False(listes.Etat.Sources.Single(s=>s.Nom=="dbip-city-lite.mmdb").Chargee);
        Assert.False(listes.Etat.Sources.Single(s=>s.Nom=="dbip-asn-lite.mmdb").Chargee);
        Assert.Equal(1,listes.Etat.Sources.Single(s=>s.Nom=="vpn-ipv4.txt").LignesInvalides);
        Assert.NotNull(listes.Etat.Sources.Single(s=>s.Nom=="reglages-listes-ip.json").Erreur);
        Assert.True(listes.Chercher("8.8.8.8").Vpn); Assert.False(listes.Chercher("1.1.1.1").Vpn);
        Assert.Throws<ArgumentException>(()=>listes.Chercher("pas une IP"));
    }

    [Fact]
    public void TableFusionBornesEtInvalides()
    {
        var table = new TablePlages(new[] { "", "# commentaire", "8.8.8.128/25", "8.8.8.0/24", "8.8.9.0/24 # suite", "8.8.8.1", "::ffff:8.8.8.0/120", "2001:4860::/126", "2001:4860::2/127", "invalide", "8.8.8.8/33", "::/129", "::ffff:8.8.8.8/80", "::/1/2" });
        Assert.Equal(2,table.NombrePlages); Assert.Equal(5,table.LignesInvalides);
        foreach (string ip in new[] { "8.8.8.0","8.8.9.255","::ffff:8.8.8.8","2001:4860::","2001:4860::3" }) Assert.True(table.Contient(IPAddress.Parse(ip)));
        foreach (string ip in new[] { "8.8.7.255","8.8.10.0","2001:4860::4" }) Assert.False(table.Contient(IPAddress.Parse(ip)));
        Assert.True(new TablePlages(new[] { "0.0.0.0/0","::/0" }).Contient(IPAddress.Parse("ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff")));
        Assert.True(new TablePlages(new[] { "255.255.255.255","255.255.255.254/31" }).Contient(IPAddress.Parse("255.255.255.255")));
    }

    [Fact]
    public async Task RechargementsParallelesAvecRemplacementDesBases()
    {
        using var d = new DossierEssai();
        d.Base("dbip-city-lite.mmdb",("8.8.8.0/24",BaseEssai.Ville("Avant")));
        using var listes = Module.Charger(d.Chemin);
        var depart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lectures = Enumerable.Range(0,8).Select(_=>Task.Run(async () =>
        {
            await depart.Task;
            for(int n=0;n<2000;n++) Assert.Contains(listes.Chercher("8.8.8.8").Ville,new[] { "Avant","Après" });
        })).ToArray();
        depart.SetResult();
        for (int n=0;n<10;n++)
        {
            d.Base("nouveau.mmdb",("8.8.8.0/24",BaseEssai.Ville("Après")));
            File.Move(d.Fichier("nouveau.mmdb"),d.Fichier("dbip-city-lite.mmdb"),true);
            listes.Recharger();
        }
        await Task.WhenAll(lectures);
        Assert.Equal("Après",listes.Chercher("8.8.8.8").Ville);
        Assert.Single(Directory.GetFiles(d.Fichier("lecteurs")));
        listes.Dispose(); Assert.Empty(Directory.GetFiles(d.Fichier("lecteurs")));
        Assert.Throws<ObjectDisposedException>(()=>listes.Chercher("8.8.8.8"));
        Assert.Throws<ObjectDisposedException>(()=>listes.Recharger());
    }

    [Theory]
    [InlineData(false,false,false)]
    [InlineData(true,false,false)]
    [InlineData(true,true,false)]
    [InlineData(true,false,true)]
    public async Task ServiceOptionnel(bool actif,bool erreur,bool delai)
    {
        using var d = new DossierEssai();
        d.Reglages(new { ServiceEnLigneActif = actif, DelaiServiceMs = delai ? 30 : int.MaxValue });
        d.Texte("vpn-ipv4.txt", "8.8.8.8");
        using var listes = Module.Charger(d.Chemin);
        var service = new ServiceEssai { Erreur=erreur, Retard=delai }; listes.ServiceEnLigne = service;
        // Le service en retard ne répond jamais : seul le délai de 30 ms peut rendre la main, donc obtenir
        // un résultat le prouve. Pas de chronomètre : sur un PC chargé, il mesurerait le PC, pas le code.
        // Le minutage ci-dessous sert seulement à faire échouer le test au lieu de le laisser bloqué.
        var r = await listes.ChercherAvecServiceAsync(IPAddress.Parse("8.8.8.8")).WaitAsync(TimeSpan.FromMinutes(2));
        Assert.True(r.Vpn); Assert.Equal(actif?1:0,service.Appels);
        Assert.Equal(actif && !erreur && !delai,r.Hebergeur);
        Assert.Equal(actif && !erreur && !delai,r.Raisons.Contains("service en ligne"));
    }

    [Fact]
    public async Task AnnulationDuDemandeurEstPropagee()
    {
        using var d = new DossierEssai(); d.Reglages(new { ServiceEnLigneActif=true }); using var listes = Module.Charger(d.Chemin);
        listes.ServiceEnLigne = new ServiceEssai { Retard=true }; using var ct = new CancellationTokenSource(); ct.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>listes.ChercherAvecServiceAsync(IPAddress.Parse("8.8.8.8"),ct.Token));
    }

    [Fact]
    public async Task ServiceCompleteSansEcraserLaGeographieLocale()
    {
        using var d = new DossierEssai(); d.Reglages(new { ServiceEnLigneActif=true });
        d.Base("dbip-city-lite.mmdb",("8.8.8.8",BaseEssai.Ville()));
        using var listes = Module.Charger(d.Chemin);
        Assert.Equal("Paris",(await listes.ChercherAvecServiceAsync(IPAddress.Parse("8.8.8.8"))).Ville);
        listes.ServiceEnLigne = new ServiceEssai();
        var r = await listes.ChercherAvecServiceAsync(IPAddress.Parse("8.8.8.8"));
        Assert.Equal("Paris",r.Ville); Assert.True(r.Hebergeur); Assert.Contains("service en ligne",r.Raisons);
        Assert.Equal("Ville distante",(await listes.ChercherAvecServiceAsync(IPAddress.Parse("1.1.1.1"))).Ville);
    }

    [Fact]
    public void TypesNumeriquesInattendusNeCassentPasUneRecherche()
    {
        using var d = new DossierEssai();
        d.Base("dbip-asn-lite.mmdb",("8.8.8.8",BaseEssai.Carte(("autonomous_system_number",ulong.MaxValue))));
        d.Base("dbip-city-lite.mmdb",("8.8.8.8",BaseEssai.Carte(("location",BaseEssai.Carte(("latitude","invalide"))))));
        using var listes = Module.Charger(d.Chemin); var r = listes.Chercher("8.8.8.8");
        Assert.Null(r.Asn); Assert.Null(r.Latitude);
    }

    [Fact]
    public void VitesseEtAucuneAllocation()
    {
        var lignes = Enumerable.Range(0,50000).Select(n=>$"{(n*4u)>>24}.{((n*4u)>>16)&255}.{((n*4u)>>8)&255}.{(n*4u)&255}/32")
            .Concat(Enumerable.Range(0,10000).Select(n=>$"2001:db8::{n*4:x}/128"));
        var table = new TablePlages(lignes); Assert.Equal(60000,table.NombrePlages);
        var ips = new[] { IPAddress.Parse("0.1.0.0"),IPAddress.Parse("2001:db8::8000"),IPAddress.Parse("8.8.8.8"),IPAddress.Parse("::ffff:0.1.0.0") };
        for(int n=0;n<20000;n++) table.Contient(ips[n%4]);
        // Jusqu'à 5 mesures : une seule a déjà vu des octets, une fois sur une quinzaine de suites complètes.
        // Une vraie allocation dans Contient se répéterait 100000 fois à chaque mesure, donc aucune ne tomberait à 0.
        int trouves=0; long octets=-1; double moyenne=0; var chrono = new Stopwatch();
        for(int essai=0;essai<5 && octets!=0;essai++)
        {
            trouves=0; chrono.Reset(); long avant=GC.GetAllocatedBytesForCurrentThread(); chrono.Start();
            for(int n=0;n<100000;n++) if (table.Contient(ips[n%4])) trouves++;
            chrono.Stop(); octets=GC.GetAllocatedBytesForCurrentThread()-avant;
            moyenne = chrono.Elapsed.TotalMilliseconds/100000;
            sortie.WriteLine($"100000 recherches, 50000 plages v4 + 10000 v6 : {moyenne:F9} ms/recherche ; {octets} octets alloués.");
        }
        Assert.Equal(75000,trouves); Assert.Equal(0,octets); Assert.True(moyenne<1);
    }

    [Fact]
    public void ReglageHorsLimitesGardeLesDefautsSansPlanter()
    {
        // Ajouté par Claude à l'intégration : InvalidDataException n'est pas une IOException,
        // un intervalle à 0 faisait échouer Charger tout entier.
        using var d = new DossierEssai(); d.Reglages(new { JoursEntreMisesAJour = 0 }); d.Texte("vpn-ipv4.txt","8.8.8.8");
        using var listes = Module.Charger(d.Chemin);
        Assert.Equal(7,listes.Reglages.JoursEntreMisesAJour);
        Assert.Contains(listes.Etat.Sources,s => s.Nom=="reglages-listes-ip.json" && !s.Chargee);
        Assert.True(listes.Chercher("8.8.8.8").Vpn);
    }

    [Fact]
    public void CopieOrphelineRetireeAuChargement()
    {
        // Ajouté par Claude à l'intégration : copie laissée par un arrêt brutal.
        using var d = new DossierEssai(); Directory.CreateDirectory(d.Fichier("lecteurs"));
        string orpheline = Path.Combine(d.Fichier("lecteurs"),"ancienne.mmdb"); File.WriteAllText(orpheline,"x");
        using var listes = Module.Charger(d.Chemin);
        Assert.False(File.Exists(orpheline));
    }
}

internal sealed class ServiceEssai : IServiceEnLigneIp
{
    public int Appels;
    public bool Erreur, Retard;
    public Task<InfosIp?> ChercherAsync(IPAddress ip,CancellationToken ct)
    {
        Interlocked.Increment(ref Appels);
        if (Erreur) throw new IOException("Service indisponible");
        if (Retard) return new TaskCompletionSource<InfosIp?>().Task; // Fournisseur qui ignore volontairement ct.
        return Task.FromResult<InfosIp?>(new InfosIp { Hebergeur=true, Ville="Ville distante" });
    }
}
