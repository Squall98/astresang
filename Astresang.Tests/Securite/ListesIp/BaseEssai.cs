using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Astresang.Tests.Securite.ListesIp;

/// <summary>Écrivain MMDB minimal indépendant du lecteur testé : arbre 24 bits, données, métadonnées.</summary>
internal static class BaseEssai
{
    private sealed class Noeud { public object? Gauche, Droite; public int Numero; }
    internal static Dictionary<string,object> Carte(params (string Cle, object Valeur)[] valeurs) => valeurs.ToDictionary(p => p.Cle,p => p.Valeur);
    internal static Dictionary<string,object> Ville(string nom = "Paris") => Carte(
        ("country",Carte(("iso_code","FR"),("names",Carte(("fr","France"),("en","France EN"))))),
        ("subdivisions",new object[] { Carte(("names",Carte(("fr","Île-de-France")))) }),
        ("city",Carte(("names",Carte(("fr",nom),("en","Paris EN"))))),
        ("location",Carte(("latitude",48.85),("longitude",2.35))));
    internal static Dictionary<string,object> Asn(long asn = 16276) => Carte(("autonomous_system_number",(uint)asn),("autonomous_system_organization","Opérateur d'essai"));

    internal static byte[] Creer(params (string Reseau, Dictionary<string,object> Donnees)[] entrees)
    {
        var racine = new Noeud();
        foreach (var (reseau,donnees) in entrees)
        {
            var morceaux = reseau.Split('/');
            var ip = IPAddress.Parse(morceaux[0]);
            int prefixe = morceaux.Length == 2 ? int.Parse(morceaux[1]) : (ip.GetAddressBytes().Length == 4 ? 32 : 128);
            var octets = ip.GetAddressBytes();
            if (octets.Length == 4) { var v6 = new byte[16]; octets.CopyTo(v6,12); octets = v6; prefixe += 96; }
            var noeud = racine;
            for (int bit = 0; bit < prefixe; bit++)
            {
                bool droit = (octets[bit / 8] & (128 >> (bit % 8))) != 0;
                if (bit == prefixe-1) { if (droit) noeud.Droite = donnees; else noeud.Gauche = donnees; }
                else
                {
                    object? suivant = droit ? noeud.Droite : noeud.Gauche;
                    if (suivant == null) { suivant = new Noeud(); if (droit) noeud.Droite = suivant; else noeud.Gauche = suivant; }
                    noeud = (Noeud)suivant;
                }
            }
        }
        var noeuds = new List<Noeud>();
        void Numeroter(Noeud n) { n.Numero = noeuds.Count; noeuds.Add(n); if (n.Gauche is Noeud g) Numeroter(g); if (n.Droite is Noeud d) Numeroter(d); }
        Numeroter(racine);
        using var donneesFlux = new MemoryStream();
        var adresses = new Dictionary<object,int>(ReferenceEqualityComparer.Instance);
        int Adresse(object? objet)
        {
            if (objet == null) return noeuds.Count;
            if (objet is Noeud n) return n.Numero;
            if (!adresses.TryGetValue(objet,out int adresse))
            { adresse = noeuds.Count + 16 + (int)donneesFlux.Position; adresses.Add(objet,adresse); Ecrire(donneesFlux,objet); }
            return adresse;
        }
        using var sortie = new MemoryStream();
        foreach (var n in noeuds)
            foreach (int adresse in new[] { Adresse(n.Gauche),Adresse(n.Droite) })
            { sortie.WriteByte((byte)(adresse >> 16)); sortie.WriteByte((byte)(adresse >> 8)); sortie.WriteByte((byte)adresse); }
        sortie.Write(new byte[16]);
        donneesFlux.Position = 0; donneesFlux.CopyTo(sortie);
        sortie.Write(new byte[] { 0xab,0xcd,0xef }); sortie.Write(Encoding.ASCII.GetBytes("MaxMind.com"));
        Ecrire(sortie,Carte(("node_count",(uint)noeuds.Count),("record_size",(ushort)24),("ip_version",(ushort)6),
            ("database_type","Essai-DP05"),("languages",new object[] { "fr","en" }),
            ("binary_format_major_version",(ushort)2),("binary_format_minor_version",(ushort)0),
            ("build_epoch",(ulong)1792886400),("description",Carte(("fr","Base fabriquée hors ligne")))));
        return sortie.ToArray();
    }

    private static void Entete(Stream s,int type,int taille)
    {
        if (taille >= 285) throw new ArgumentOutOfRangeException(nameof(taille));
        s.WriteByte((byte)(((type < 8 ? type : 0) << 5) | (taille < 29 ? taille : 29)));
        if (type >= 8) s.WriteByte((byte)(type-7));
        if (taille >= 29) s.WriteByte((byte)(taille-29));
    }
    private static void Ecrire(Stream s,object valeur)
    {
        switch (valeur)
        {
            case Dictionary<string,object> d:
                Entete(s,7,d.Count); foreach (var p in d) { Ecrire(s,p.Key); Ecrire(s,p.Value); } break;
            case string texte:
                var octets = Encoding.UTF8.GetBytes(texte); Entete(s,2,octets.Length); s.Write(octets); break;
            case object[] tableau:
                Entete(s,11,tableau.Length); foreach (var objet in tableau) Ecrire(s,objet); break;
            case double reel:
                Entete(s,3,8); Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteDoubleBigEndian(b,reel); s.Write(b); break;
            case ushort n: Entete(s,5,2); s.WriteByte((byte)(n >> 8)); s.WriteByte((byte)n); break;
            case uint n: Entete(s,6,4); for (int i=3;i>=0;i--) s.WriteByte((byte)(n >> (8*i))); break;
            case ulong n: Entete(s,9,8); for (int i=7;i>=0;i--) s.WriteByte((byte)(n >> (8*i))); break;
            default: throw new ArgumentException("Type MMDB d'essai inconnu.");
        }
    }
}

internal sealed class DossierEssai : IDisposable
{
    public string Chemin { get; } = Path.Combine(Path.GetFullPath("."),"temporaires-tests",Guid.NewGuid().ToString("N"));
    public DossierEssai() => Directory.CreateDirectory(Chemin);
    public string Fichier(string nom) => Path.Combine(Chemin,nom);
    public void Texte(string nom,string contenu) => File.WriteAllText(Fichier(nom),contenu);
    public void Base(string nom,params (string,Dictionary<string,object>)[] lignes) => File.WriteAllBytes(Fichier(nom),BaseEssai.Creer(lignes));
    public void Reglages(object r) => Texte("reglages-listes-ip.json",JsonSerializer.Serialize(r));
    public void Dispose() => Directory.Delete(Chemin,true);
}
