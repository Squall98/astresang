using System.Collections;
using System.Net;
using MaxMind.Db;

namespace Astresang.Server.Securite.ListesIp;

/// <summary>Publication atomique d'instantanés ; les lecteurs actifs gardent leur ancienne version.</summary>
public sealed class ListesIp : IDisposable
{
    private readonly string dossier;
    private readonly object verrou = new(), verrouRechargement = new();
    private Instantane? courant;
    private IServiceEnLigneIp? service;
    public IServiceEnLigneIp? ServiceEnLigne { get => Volatile.Read(ref service); set => Volatile.Write(ref service,value); }
    public ReglagesListesIp Reglages { get { lock (verrou) return ExigerCourant().Reglages; } }
    public EtatListes Etat { get { lock (verrou) return ExigerCourant().Etat; } }

    private ListesIp(string dossier) { this.dossier = Path.GetFullPath(dossier); NettoyerCopiesOrphelines(this.dossier); courant = new Instantane(this.dossier); }

    /// <summary>
    /// Un arrêt brutal du serveur laisse ses copies de lecture (127 Mo chacune) dans « lecteurs » :
    /// au chargement suivant, on retire celles que plus personne n'a ouvertes. Une copie encore
    /// projetée en mémoire (autre instance) refuse l'effacement sous Windows et reste en place.
    /// </summary>
    private static void NettoyerCopiesOrphelines(string dossier)
    {
        string repertoire = Path.Combine(dossier,"lecteurs");
        if (!Directory.Exists(repertoire)) return;
        foreach (var copie in Directory.EnumerateFiles(repertoire,"*.mmdb"))
        {
            try { File.Delete(copie); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
    public static ListesIp Charger(string dossier) => new(dossier);
    private Instantane ExigerCourant() => courant ?? throw new ObjectDisposedException(nameof(ListesIp));

    public void Recharger()
    {
        lock (verrouRechargement)
        {
            lock (verrou) _ = ExigerCourant();
            var nouveau = new Instantane(dossier);
            Instantane ancien;
            lock (verrou)
            {
                ancien = Interlocked.Exchange(ref courant, nouveau)!;
                ancien.Retire = true;
                if (ancien.Utilisateurs != 0) return;
            }
            ancien.Dispose();
        }
    }

    private Instantane Acquerir() { lock (verrou) { var i = ExigerCourant(); i.Utilisateurs++; return i; } }
    private void Liberer(Instantane i)
    {
        bool detruire;
        lock (verrou) { i.Utilisateurs--; detruire = i.Retire && i.Utilisateurs == 0; }
        if (detruire) i.Dispose();
    }

    public InfosIp Chercher(string ip) => IPAddress.TryParse(ip,out var adresse) ? Chercher(adresse) : throw new ArgumentException("Adresse IP invalide.",nameof(ip));
    public InfosIp Chercher(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);
        var i = Acquerir();
        try { return ChercherLocal(i, Normaliser(ip)); }
        finally { Liberer(i); }
    }

    public async Task<InfosIp> ChercherAvecServiceAsync(IPAddress ip, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ip);
        ip = Normaliser(ip);
        var i = Acquerir();
        InfosIp local;
        ReglagesListesIp r;
        try { local = ChercherLocal(i,ip); r = i.Reglages; }
        finally { Liberer(i); }
        var branche = ServiceEnLigne;
        if (local.Privee || !r.ServiceEnLigneActif || branche == null) return local;
        ct.ThrowIfCancellationRequested();
        using var delai = CancellationTokenSource.CreateLinkedTokenSource(ct);
        delai.CancelAfter(r.DelaiServiceMs);
        try
        {
            // WaitAsync borne aussi un fournisseur qui ignore le jeton d'annulation.
            var tache = branche.ChercherAsync(ip,delai.Token);
            _ = tache.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            var distant = await tache.WaitAsync(delai.Token).ConfigureAwait(false);
            if (distant == null) return local;
            return local with
            {
                Vpn = local.Vpn || distant.Vpn, Hebergeur = local.Hebergeur || distant.Hebergeur,
                CodePays = local.CodePays ?? distant.CodePays, Pays = local.Pays ?? distant.Pays,
                Region = local.Region ?? distant.Region, Ville = local.Ville ?? distant.Ville,
                Latitude = local.Latitude ?? distant.Latitude, Longitude = local.Longitude ?? distant.Longitude,
                Asn = local.Asn ?? distant.Asn, Operateur = local.Operateur ?? distant.Operateur,
                Raisons = distant.Vpn || distant.Hebergeur ? Array.AsReadOnly(local.Raisons.Append("service en ligne").ToArray()) : local.Raisons
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return local; }
    }

    private static IPAddress Normaliser(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
    private static readonly TablePlages privees = new(new[] { "0.0.0.0/8", "10.0.0.0/8", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.168.0.0/16", "100.64.0.0/10", "::/128", "::1/128", "fc00::/7", "fe80::/10", "fec0::/10" });

    private static InfosIp ChercherLocal(Instantane i, IPAddress ip)
    {
        var resultat = new InfosIp { Ip = ip.ToString(), Privee = privees.Contient(ip) };
        if (resultat.Privee) return resultat;
        bool vpn = i.Vpn4.Contient(ip) || i.Vpn6.Contient(ip);
        bool hebergeur = i.Hebergeurs4.Contient(ip) || i.Hebergeurs6.Contient(ip);
        var raisons = new List<string>(3);
        if (vpn) raisons.Add("liste VPN X4B");
        if (hebergeur) raisons.Add("liste hébergeurs X4B");
        var ville = Lire(i.Ville,ip);
        var asn = Lire(i.Asn,ip);
        long? numero = Nombre(asn,"autonomous_system_number");
        if (numero.HasValue && i.AsnHebergeurs.Contains(numero.Value)) { hebergeur = true; raisons.Add($"AS hébergeur {numero.Value}"); }
        var pays = Carte(ville,"country");
        IDictionary? region = null;
        if (ville != null && ville.TryGetValue("subdivisions",out var subdivisions) && subdivisions is IList liste && liste.Count > 0) region = liste[0] as IDictionary;
        var position = Carte(ville,"location");
        return resultat with
        {
            Vpn = vpn, Hebergeur = hebergeur, CodePays = Texte(pays,"iso_code"), Pays = Nom(pays),
            Region = Nom(region), Ville = Nom(Carte(ville,"city")), Latitude = Reel(position,"latitude"), Longitude = Reel(position,"longitude"),
            Asn = numero, Operateur = Texte(asn,"autonomous_system_organization"), Raisons = raisons.AsReadOnly()
        };
    }

    private static Dictionary<string,object>? Lire(Reader? lecteur, IPAddress ip)
    {
        try { return lecteur?.Find<Dictionary<string,object>>(ip); }
        catch (InvalidDatabaseException) { return null; }
    }
    private static IDictionary? Carte(IDictionary? d,string cle) => d?[cle] as IDictionary;
    private static string? Texte(IDictionary? d,string cle) => d?[cle] as string;
    private static string? Nom(IDictionary? d) { var noms = Carte(d,"names"); return Texte(noms,"fr") ?? Texte(noms,"en"); }
    private static long? Nombre(IDictionary? d,string cle) => d?[cle] switch
    {
        uint n => n, ushort n => n, int n when n >= 0 => n,
        long n when n >= 0 && n <= uint.MaxValue => n,
        ulong n when n <= uint.MaxValue => (long)n, _ => null
    };
    private static double? Reel(IDictionary? d,string cle) => d?[cle] switch
    { double n when double.IsFinite(n) => n, float n when float.IsFinite(n) => n, _ => null };

    public void Dispose()
    {
        lock (verrouRechargement)
        {
            Instantane? ancien;
            lock (verrou)
            {
                ancien = Interlocked.Exchange(ref courant,null);
                if (ancien == null) return;
                ancien.Retire = true;
                if (ancien.Utilisateurs != 0) return;
            }
            ancien.Dispose();
        }
    }

    private sealed class Instantane : IDisposable
    {
        public int Utilisateurs;
        public bool Retire;
        public Reader? Ville, Asn;
        public readonly TablePlages Vpn4, Vpn6, Hebergeurs4, Hebergeurs6;
        public readonly HashSet<long> AsnHebergeurs;
        public readonly ReglagesListesIp Reglages;
        public readonly EtatListes Etat;
        private readonly List<string> copies = new();

        public Instantane(string dossier)
        {
            var etats = new List<EtatSource>();
            Reglages = ReglagesListesIp.Lire(dossier,out var erreur);
            string reglages = Path.Combine(dossier,"reglages-listes-ip.json");
            etats.Add(new("reglages-listes-ip.json",erreur == null,0,Date(reglages),erreur));
            Vpn4 = Table("vpn-ipv4.txt"); Vpn6 = Table("vpn-ipv6.txt");
            Hebergeurs4 = Table("hebergeurs-ipv4.txt"); Hebergeurs6 = Table("hebergeurs-ipv6.txt");
            AsnHebergeurs = ChargerSource("asn-hebergeurs.csv", chemin => { var h = LectureAsn.Lire(chemin,out int n); return (h,h.Count,n); },new HashSet<long>());
            Ville = Base("dbip-city-lite.mmdb"); Asn = Base("dbip-asn-lite.mmdb");
            Etat = new(etats.AsReadOnly());

            TablePlages Table(string nom) => ChargerSource(nom, chemin => { var t = new TablePlages(File.ReadLines(chemin)); return (t,t.NombrePlages,t.LignesInvalides); },new TablePlages(Array.Empty<string>()));
            Reader? Base(string nom) => ChargerSource<Reader?>(nom, chemin =>
            {
                // Le nom fixe n'est jamais projeté : l'actualisation peut donc le remplacer sous Windows.
                string repertoire = Path.Combine(dossier,"lecteurs");
                Directory.CreateDirectory(repertoire);
                string copie = Path.Combine(repertoire,Guid.NewGuid()+".mmdb");
                copies.Add(copie);
                File.Copy(chemin,copie);
                Reader? r = null;
                try
                {
                    r = new Reader(copie,FileAccessMode.MemoryMapped);
                    // Pas de comptage des réseaux pour une base .mmdb (NombrePlages = 0) : parcourir toutes
                    // les entrées (FindAll) prenait 83 s sur les vraies bases, et MaxMind.Db ne publie pas
                    // le nombre de nœuds. La validité est contrôlée à la mise à jour (MiseAJourListes.Valider).
                    return (r,0,0);
                }
                catch { r?.Dispose(); throw; }
            },null);

            T ChargerSource<T>(string nom, Func<string,(T Valeur,int Nombre,int Invalides)> charger, T vide)
            {
                string chemin = Path.Combine(dossier,nom);
                try
                {
                    if (!File.Exists(chemin)) throw new FileNotFoundException("Source absente.");
                    var valeur = charger(chemin);
                    etats.Add(new(nom,true,valeur.Nombre,Date(chemin),valeur.Invalides > 0 ? $"{valeur.Invalides} ligne(s) invalide(s) ignorée(s)." : null,valeur.Invalides));
                    return valeur.Valeur;
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                { etats.Add(new(nom,false,0,Date(chemin),e.Message)); return vide; }
            }
        }
        private static DateTime? Date(string fichier) => File.Exists(fichier) ? File.GetLastWriteTimeUtc(fichier) : null;
        public void Dispose()
        {
            Ville?.Dispose(); Asn?.Dispose();
            foreach (var copie in copies) { try { File.Delete(copie); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }
}
