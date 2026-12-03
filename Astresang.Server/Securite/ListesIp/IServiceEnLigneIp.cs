using System.Net;
namespace Astresang.Server.Securite.ListesIp;

/// <summary>Point d'extension sans fournisseur imposé ; aucun appel tant que le réglage est éteint.</summary>
public interface IServiceEnLigneIp
{
    Task<InfosIp?> ChercherAsync(IPAddress ip, CancellationToken ct);
}
