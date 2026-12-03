using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Astresang.Server.Securite.ListesIp;

/// <summary>Intervalles fusionnés pour borner le coût des recherches, sans allocation.</summary>
public sealed class TablePlages
{
    private readonly (uint Debut, uint Fin)[] v4;
    private readonly (UInt128 Debut, UInt128 Fin)[] v6;
    public int LignesInvalides { get; }
    public int PlagesValides { get; }
    public int NombrePlages => v4.Length + v6.Length;

    public TablePlages(IEnumerable<string> lignes)
    {
        var quatre = new List<(uint, uint)>();
        var six = new List<(UInt128, UInt128)>();
        foreach (var brute in lignes)
        {
            var ligne = brute.Split('#', 2)[0].Trim();
            if (ligne.Length == 0) continue;
            var morceaux = ligne.Split('/');
            if (morceaux.Length > 2 || !IPAddress.TryParse(morceaux[0], out var ip)) { LignesInvalides++; continue; }
            int bits = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            int prefixe = bits;
            if (morceaux.Length == 2 && (!int.TryParse(morceaux[1], out prefixe) || prefixe < 0 || prefixe > bits)) { LignesInvalides++; continue; }
            if (ip.IsIPv4MappedToIPv6)
            {
                if (prefixe < 96) { LignesInvalides++; continue; }
                ip = ip.MapToIPv4(); prefixe -= 96; bits = 32;
            }
            var valeur = Valeur(ip);
            if (bits == 32)
            {
                uint masque = prefixe == 0 ? 0 : uint.MaxValue << (32 - prefixe);
                uint debut = (uint)valeur & masque;
                quatre.Add((debut, debut | ~masque));
            }
            else
            {
                UInt128 masque = prefixe == 0 ? 0 : UInt128.MaxValue << (128 - prefixe);
                var debut = valeur & masque;
                six.Add((debut, debut | ~masque));
            }
            PlagesValides++;
        }
        v4 = Fusionner(quatre, uint.MaxValue, (a,b) => a.CompareTo(b), a => a + 1);
        v6 = Fusionner(six, UInt128.MaxValue, (a,b) => a.CompareTo(b), a => a + 1);
    }

    private static (T Debut, T Fin)[] Fusionner<T>(List<(T Debut, T Fin)> plages, T maximum, Comparison<T> comparer, Func<T,T> suivant)
    {
        plages.Sort((a,b) => comparer(a.Debut,b.Debut));
        var resultat = new List<(T Debut,T Fin)>();
        foreach (var plage in plages)
        {
            if (resultat.Count == 0) { resultat.Add(plage); continue; }
            var dernier = resultat[^1];
            if (comparer(plage.Debut, dernier.Fin) <= 0 || (comparer(dernier.Fin, maximum) != 0 && comparer(plage.Debut, suivant(dernier.Fin)) <= 0))
                resultat[^1] = (dernier.Debut, comparer(plage.Fin,dernier.Fin) > 0 ? plage.Fin : dernier.Fin);
            else resultat.Add(plage);
        }
        return resultat.ToArray();
    }

    internal static UInt128 Valeur(IPAddress ip)
    {
        Span<byte> octets = stackalloc byte[16];
        ip.TryWriteBytes(octets, out int longueur);
        return longueur == 4 ? BinaryPrimitives.ReadUInt32BigEndian(octets) : BinaryPrimitives.ReadUInt128BigEndian(octets);
    }

    public bool Contient(IPAddress ip)
    {
        // Les 12 octets du préfixe mappé ne participent pas à la recherche v4.
        bool quatre = ip.AddressFamily == AddressFamily.InterNetwork || ip.IsIPv4MappedToIPv6;
        var valeur = Valeur(ip);
        if (quatre)
        {
            uint cle = (uint)(valeur & uint.MaxValue);
            int gauche = 0, droite = v4.Length - 1;
            while (gauche <= droite) { int milieu = gauche + ((droite-gauche) >> 1); var p = v4[milieu]; if (cle < p.Debut) droite = milieu-1; else if (cle > p.Fin) gauche = milieu+1; else return true; }
        }
        else
        {
            int gauche = 0, droite = v6.Length-1;
            while (gauche <= droite) { int milieu = gauche + ((droite-gauche) >> 1); var p = v6[milieu]; if (valeur < p.Debut) droite = milieu-1; else if (valeur > p.Fin) gauche = milieu+1; else return true; }
        }
        return false;
    }
}
