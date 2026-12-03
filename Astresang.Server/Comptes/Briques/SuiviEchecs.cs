using System.Net;
using System.Net.Sockets;

namespace Astresang.Server.Comptes.Briques;

public sealed record PalierEchecs(int Seuil, TimeSpan Attente);
public sealed record ReglagesEchecs
{
    public int SeuilCaptcha { get; init; } = 3;
    public TimeSpan Fenetre { get; init; } = TimeSpan.FromHours(1);
    public int MaxEntrees { get; init; } = 100_000;
    public IReadOnlyList<PalierEchecs> Paliers { get; init; } = new[]
    {
        new PalierEchecs(5, TimeSpan.FromMinutes(1)), new PalierEchecs(10, TimeSpan.FromMinutes(5)),
        new PalierEchecs(15, TimeSpan.FromMinutes(30))
    };
}
public sealed record EtatEchecs(bool CaptchaRequis, TimeSpan AttenteRestante, int Echecs);

/// <summary>Compteurs bornés et atomiques ; un verrou protège ensemble les clés compte et IP [A4, A3, A5].
/// Une réussite efface le compte et retire un échec à l'IP, sans blanchir les attaques d'autres comptes.
/// L'expiration ou l'éviction finit de libérer une IP partagée. État local au processus uniquement.</summary>
public sealed class SuiviEchecs
{
    private sealed record Entree(int Nombre, DateTimeOffset DernierEchec, DateTimeOffset BloqueJusqua);
    private readonly object verrou = new();
    // L'ordre d'insertion reflète le dernier échec : purge et éviction en tête, sans tri global à chaque appel.
    private readonly Dictionary<string, LinkedListNode<(string Cle, Entree Valeur)>> entrees = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Cle, Entree Valeur)> ordre = new();
    private readonly ReglagesEchecs reglages;
    private readonly PalierEchecs[] paliers;
    private readonly TimeProvider horloge;
    public SuiviEchecs(ReglagesEchecs? reglages = null, TimeProvider? horloge = null)
    {
        this.reglages = reglages ?? new();
        this.horloge = horloge ?? TimeProvider.System;
        if (this.reglages.SeuilCaptcha < 1 || this.reglages.MaxEntrees < 1 || this.reglages.Fenetre <= TimeSpan.Zero ||
            // Une attente plus longue que la fenêtre serait oubliée avant sa fin (relecture Claude).
            this.reglages.Paliers.Any(p => p.Seuil < 1 || p.Attente < TimeSpan.Zero || p.Attente > this.reglages.Fenetre)) throw new ArgumentException("Réglages d'échecs invalides.");
        paliers = this.reglages.Paliers.OrderBy(p => p.Seuil).ToArray();
    }

    public int NombreEntrees { get { lock (verrou) { Purger(horloge.GetUtcNow()); return entrees.Count; } } }
    private static string? CleCompte(string? compte) => string.IsNullOrWhiteSpace(compte) ? null : "c:" + compte.Trim().ToLowerInvariant();
    private static string? CleIp(string? ip)
    {
        if (!IPAddress.TryParse(ip, out IPAddress? adresse)) return null;
        if (adresse.IsIPv4MappedToIPv6) adresse = adresse.MapToIPv4();
        if (adresse.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] octets = adresse.GetAddressBytes();
            Array.Clear(octets, 8, 8);
            adresse = new IPAddress(octets);
        }
        return "i:" + adresse;
    }
    private void Retirer(string cle)
    {
        if (entrees.Remove(cle, out var noeud)) ordre.Remove(noeud);
    }
    private void Purger(DateTimeOffset maintenant)
    {
        while (ordre.First is { } premier && maintenant - premier.Value.Valeur.DernierEchec >= reglages.Fenetre)
            Retirer(premier.Value.Cle);
    }
    private void Noter(string? cle, DateTimeOffset maintenant)
    {
        if (cle is null) return;
        int nombre = entrees.TryGetValue(cle, out var noeud) ? (int)Math.Min(int.MaxValue, (long)noeud.Value.Valeur.Nombre + 1) : 1;
        TimeSpan attente = TimeSpan.Zero;
        foreach (var palier in paliers) if (nombre >= palier.Seuil) attente = palier.Attente;
        Retirer(cle);
        entrees[cle] = ordre.AddLast((cle, new Entree(nombre, maintenant, maintenant + attente)));
        while (entrees.Count > reglages.MaxEntrees) Retirer(ordre.First!.Value.Cle);
    }
    public void NoterEchec(string? compte, string? ip)
    {
        lock (verrou)
        {
            DateTimeOffset maintenant = horloge.GetUtcNow();
            Purger(maintenant);
            Noter(CleCompte(compte), maintenant);
            Noter(CleIp(ip), maintenant);
        }
    }
    public void NoterReussite(string? compte, string? ip)
    {
        lock (verrou)
        {
            Purger(horloge.GetUtcNow());
            string? compteCle = CleCompte(compte);
            if (compteCle is not null) Retirer(compteCle);
            string? ipCle = CleIp(ip);
            if (ipCle is not null && entrees.TryGetValue(ipCle, out var noeud))
            {
                int nombre = noeud.Value.Valeur.Nombre - 1;
                if (nombre <= 0) Retirer(ipCle);
                else noeud.Value = (ipCle, noeud.Value.Valeur with { Nombre = nombre,
                    BloqueJusqua = paliers.Any(p => nombre >= p.Seuil) ? noeud.Value.Valeur.BloqueJusqua : DateTimeOffset.MinValue });
            }
        }
    }
    public EtatEchecs Consulter(string? compte, string? ip)
    {
        lock (verrou)
        {
            DateTimeOffset maintenant = horloge.GetUtcNow();
            Purger(maintenant);
            int nombre = 0;
            TimeSpan attente = TimeSpan.Zero;
            foreach (string? cle in new[] { CleCompte(compte), CleIp(ip) })
            {
                if (cle is null || !entrees.TryGetValue(cle, out var noeud)) continue;
                nombre = Math.Max(nombre, noeud.Value.Valeur.Nombre);
                TimeSpan restante = noeud.Value.Valeur.BloqueJusqua - maintenant;
                if (restante > attente) attente = restante;
            }
            return new(nombre >= reglages.SeuilCaptcha, attente, nombre);
        }
    }
}

/// <summary>Contrat uniquement : le fournisseur sera choisi ultérieurement [S7.13].</summary>
public interface IVerificateurCaptcha
{
    Task<bool> VerifierAsync(string jeton, string? ip, CancellationToken ct);
}
