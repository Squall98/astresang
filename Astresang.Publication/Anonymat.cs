using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using Astresang.Manifeste;
using Astresang.Server.Securite;

namespace Astresang.Publication
{
    /// <summary>
    /// Ce qu'on cherche dans les fichiers à publier [S7.39] : les noms interdits (lus au coffre, jamais
    /// écrits dans le projet), le nom d'utilisateur Windows, et les chemins de dossiers interdits (ceux
    /// des crochets du dépôt). Sans noms au coffre ou sans chemins : pas de publication.
    /// </summary>
    public sealed class ContexteAnonymat
    {
        public IReadOnlyList<string> Noms { get; }
        public IReadOnlyList<string> Chemins { get; }

        public ContexteAnonymat(IEnumerable<string> noms, IEnumerable<string> chemins)
        {
            Noms = noms.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Chemins = chemins.Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (Noms.Count == 0) throw new PublicationException("noms-absents");
            if (Chemins.Count == 0) throw new PublicationException("chemins-absents");
        }

        /// <summary>
        /// Les noms du coffre (une ligne par nom, <c>b64:</c> permis comme dans les crochets, <c>#</c> pour
        /// une remarque), plus le nom d'utilisateur Windows ; les chemins du fichier des crochets, plus le
        /// dossier de l'utilisateur.
        /// </summary>
        public static ContexteAnonymat Charger(ISourceSecrets coffre, ReglagesPublication r, string? fichierCheminsInterdits)
        {
            string? valeur;
            try { valeur = coffre.Lire(r.Coffre.SecretNoms); }
            catch (Exception e) { throw new PublicationException("coffre-illisible", e.GetType().Name); }
            if (string.IsNullOrWhiteSpace(valeur)) throw new PublicationException("noms-absents", r.Coffre.SecretNoms);

            var noms = LireNoms(valeur, r.Anonymat.LongueurMinNom);
            if (noms.Count == 0) throw new PublicationException("noms-absents", r.Coffre.SecretNoms);
            if (r.Anonymat.AjouterNomUtilisateur && Environment.UserName.Length >= r.Anonymat.LongueurMinNom)
                noms.Add(Environment.UserName);

            var chemins = new List<string>();
            if (fichierCheminsInterdits == null || !File.Exists(fichierCheminsInterdits))
                throw new PublicationException("chemins-absents", r.Anonymat.ReglagesAChercher);
            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(fichierCheminsInterdits)))
            {
                if (doc.RootElement.TryGetProperty("chemins_interdits", out JsonElement liste) && liste.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement e in liste.EnumerateArray())
                        if (e.GetString() is { Length: > 0 } c) chemins.Add(c);
            }
            if (chemins.Count == 0) throw new PublicationException("chemins-absents", fichierCheminsInterdits);
            if (r.Anonymat.AjouterDossierUtilisateur)
            {
                string profil = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (profil.Length > 0)
                {
                    chemins.Add(profil);
                    chemins.Add(profil.Replace('\\', '/'));
                }
            }
            return new ContexteAnonymat(noms, chemins);
        }

        internal static List<string> LireNoms(string valeur, int longueurMin)
        {
            var noms = new List<string>();
            foreach (string brut in valeur.Split('\n'))
            {
                string ligne = brut.Trim();
                if (ligne.Length == 0 || ligne.StartsWith('#')) continue;
                if (ligne.StartsWith("b64:", StringComparison.OrdinalIgnoreCase))
                {
                    try { ligne = Encoding.UTF8.GetString(Convert.FromBase64String(ligne[4..].Trim())).Trim(); }
                    catch (FormatException) { continue; }
                }
                if (ligne.Length >= longueurMin) noms.Add(ligne);
            }
            return noms;
        }

        /// <summary>Remonte depuis <paramref name="depart"/> jusqu'à trouver le fichier des crochets.</summary>
        public static string? ChercherVersLeHaut(string depart, string relatif)
        {
            for (DirectoryInfo? d = new(depart); d != null; d = d.Parent)
            {
                string essai = Path.Combine(d.FullName, relatif.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(essai)) return essai;
            }
            return null;
        }
    }

    /// <summary>Une trace trouvée. On ne dit jamais le nom lui-même : son numéro suffit.</summary>
    public sealed record Trace(string Fichier, string Type, int Numero, long Position, string Ou);

    /// <summary>
    /// Cherche les noms et chemins dans les octets (UTF-8 et UTF-16, sans casse pour les lettres simples),
    /// par morceaux, pour les gros fichiers du client aussi.
    /// </summary>
    public sealed class Detecteur
    {
        private readonly List<(byte[] Motif, string Type, int Numero)> _motifs = new();
        private readonly ContexteAnonymat _contexte;
        private readonly int _morceau;
        private readonly int _plusLong;

        public Detecteur(ContexteAnonymat contexte, int tailleMorceau = 8 << 20)
        {
            _contexte = contexte;
            _morceau = Math.Max(4096, tailleMorceau);
            for (int i = 0; i < contexte.Noms.Count; i++) Ajouter(contexte.Noms[i], "nom", i + 1);
            for (int i = 0; i < contexte.Chemins.Count; i++) Ajouter(contexte.Chemins[i], "chemin", i + 1);
            _plusLong = _motifs.Max(m => m.Motif.Length);
        }

        private void Ajouter(string texte, string type, int numero)
        {
            var formes = new HashSet<string>(StringComparer.Ordinal) { texte, texte.ToLowerInvariant(), texte.ToUpperInvariant() };
            var vus = new HashSet<string>(StringComparer.Ordinal);
            foreach (string f in formes)
                foreach (byte[] o in new[] { Encoding.UTF8.GetBytes(f), Encoding.Unicode.GetBytes(f) })
                {
                    Plier(o);
                    if (vus.Add(Convert.ToHexString(o))) _motifs.Add((o, type, numero));
                }
        }

        /// <summary>Majuscules simples (A-Z) en minuscules, sur place.</summary>
        private static void Plier(Span<byte> o)
        {
            for (int i = 0; i < o.Length; i++)
                if (o[i] is >= (byte)'A' and <= (byte)'Z') o[i] = (byte)(o[i] + 32);
        }

        public List<Trace> ChercherNom(string relatif)
        {
            var traces = new List<Trace>();
            for (int i = 0; i < _contexte.Noms.Count; i++)
                if (relatif.Contains(_contexte.Noms[i], StringComparison.OrdinalIgnoreCase))
                    traces.Add(new Trace(relatif, "nom", i + 1, -1, "nom-de-fichier"));
            return traces;
        }

        public List<Trace> ChercherContenu(string chemin, string relatif)
        {
            var trouves = new Dictionary<(string, int), long>();
            byte[] tampon = new byte[_morceau + _plusLong];
            using var flux = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            int garde = 0;            // octets repris du morceau précédent
            long debut = 0;           // position dans le fichier de tampon[0]
            while (true)
            {
                int lus = flux.ReadAtLeast(tampon.AsSpan(garde, _morceau), _morceau, throwOnEndOfStream: false);
                int n = garde + lus;
                if (n == 0) break;
                Span<byte> vue = tampon.AsSpan(0, n);
                Plier(vue.Slice(garde));
                foreach (var (motif, type, numero) in _motifs)
                {
                    if (trouves.ContainsKey((type, numero))) continue;
                    int i = vue.IndexOf(motif);
                    if (i >= 0) trouves[(type, numero)] = debut + i;
                }
                if (lus < _morceau) break;
                garde = Math.Min(_plusLong - 1, n);
                vue.Slice(n - garde, garde).CopyTo(tampon);
                debut += n - garde;
            }
            return trouves.Select(t => new Trace(relatif, t.Key.Item1, t.Key.Item2, t.Value, "contenu"))
                          .OrderBy(t => t.Position).ToList();
        }
    }

    /// <summary>Ce que le nettoyage a fait à un fichier (pour le rapport).</summary>
    public sealed record Retouche(string Fichier, string Quoi);

    /// <summary>
    /// Le nettoyage des traces cachées sur la copie (jamais sur l'original) [S7.39] : chemin du .pdb
    /// dans un .dll/.exe, textes et EXIF d'une image PNG, EXIF, XMP, IPTC et commentaires d'un JPEG.
    /// Ensuite, le contrôle cherche ce qui reste : s'il trouve, la publication est refusée.
    /// </summary>
    public static class Nettoyeurs
    {
        public static string? Nettoyer(string chemin, ReglagesAnonymat r)
        {
            string ext = Path.GetExtension(chemin).ToLowerInvariant();
            if (r.ExtensionsPe.Contains(ext)) return NettoyerPe(chemin, r);
            if (r.ExtensionsPng.Contains(ext)) return NettoyerPng(chemin);
            if (r.ExtensionsJpeg.Contains(ext)) return NettoyerJpeg(chemin);
            return null;
        }

        /// <summary>
        /// Le chemin du .pdb (entrée CodeView « RSDS ») devient un simple nom de fichier. Un fichier signé
        /// (Authenticode) n'est pas retouché, sa signature casserait : il n'est que contrôlé.
        /// </summary>
        public static string? NettoyerPe(string chemin, ReglagesAnonymat r)
        {
            var ecritures = new List<(long Position, int Taille, byte[] Nouveau)>();
            using (var flux = File.OpenRead(chemin))
            {
                PEReader pe;
                try { pe = new PEReader(flux, PEStreamOptions.LeaveOpen); _ = pe.PEHeaders; }
                catch (BadImageFormatException) { return null; }
                using (pe)
                {
                    if (pe.PEHeaders.PEHeader is not { } entete) return null;
                    if (entete.CertificateTableDirectory.Size > 0) return "signe-non-retouche";
                    foreach (DebugDirectoryEntry d in pe.ReadDebugDirectory())
                    {
                        if (d.Type == DebugDirectoryEntryType.EmbeddedPortablePdb && r.RefuserPdbEmbarque)
                            throw new PublicationException("pdb-embarque", Path.GetFileName(chemin));
                        if (d.Type != DebugDirectoryEntryType.CodeView || d.DataSize < 25) continue;
                        byte[] donnees = new byte[d.DataSize];
                        flux.Position = d.DataPointer;
                        flux.ReadExactly(donnees);
                        if (donnees[0] != 'R' || donnees[1] != 'S' || donnees[2] != 'D' || donnees[3] != 'S') continue;
                        int fin = Array.IndexOf(donnees, (byte)0, 24);
                        if (fin < 0) fin = donnees.Length;
                        string ancien = Encoding.UTF8.GetString(donnees, 24, fin - 24);
                        string nom = ancien.Replace('\\', '/');
                        nom = nom[(nom.LastIndexOf('/') + 1)..];
                        if (nom.Length == 0 || nom == ancien) continue;   // déjà un simple nom
                        byte[] neuf = new byte[d.DataSize - 24];
                        byte[] nomOctets = Encoding.UTF8.GetBytes(nom);
                        if (nomOctets.Length >= neuf.Length) nomOctets = Encoding.UTF8.GetBytes(r.NomPdbNeutre);
                        nomOctets.AsSpan(0, Math.Min(nomOctets.Length, neuf.Length - 1)).CopyTo(neuf);
                        ecritures.Add((d.DataPointer + 24, neuf.Length, neuf));
                    }
                }
            }
            if (ecritures.Count == 0) return null;
            using (var flux = new FileStream(chemin, FileMode.Open, FileAccess.Write))
            {
                foreach (var (position, _, neuf) in ecritures)
                {
                    flux.Position = position;
                    flux.Write(neuf);
                }
            }
            return "chemin-pdb";
        }

        private static readonly byte[] SignaturePng = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private static readonly HashSet<string> MorceauxPngRetires = new(StringComparer.Ordinal) { "tEXt", "zTXt", "iTXt", "eXIf", "tIME" };

        /// <summary>Retire les morceaux de texte (auteur, logiciel, commentaire), l'EXIF et la date d'un PNG.</summary>
        public static string? NettoyerPng(string chemin)
        {
            byte[] o = File.ReadAllBytes(chemin);
            if (o.Length < 8 || !o.AsSpan(0, 8).SequenceEqual(SignaturePng)) return null;
            using var sortie = new MemoryStream(o.Length);
            sortie.Write(SignaturePng);
            int p = 8, retires = 0;
            while (p + 12 <= o.Length)
            {
                int longueur = (int)BinaryPrimitives.ReadUInt32BigEndian(o.AsSpan(p));
                if (longueur < 0 || p + 12L + longueur > o.Length) return null;   // abîmé : on ne touche pas, le contrôle dira
                string type = Encoding.ASCII.GetString(o, p + 4, 4);
                int total = 12 + longueur;
                if (MorceauxPngRetires.Contains(type)) retires++;
                else sortie.Write(o, p, total);
                p += total;
                if (type == "IEND") break;
            }
            if (retires == 0) return null;
            File.WriteAllBytes(chemin, sortie.ToArray());
            return "png-textes";
        }

        /// <summary>Retire APP1 (EXIF, XMP), APP3 à APP13 (dont IPTC), APP15 et les commentaires d'un JPEG.</summary>
        public static string? NettoyerJpeg(string chemin)
        {
            byte[] o = File.ReadAllBytes(chemin);
            if (o.Length < 4 || o[0] != 0xFF || o[1] != 0xD8) return null;
            using var sortie = new MemoryStream(o.Length);
            sortie.Write(o, 0, 2);
            int p = 2, retires = 0;
            while (p + 4 <= o.Length)
            {
                if (o[p] != 0xFF) return null;
                byte marque = o[p + 1];
                if (marque == 0xD9 || marque == 0xDA)      // fin, ou début de l'image : le reste tel quel
                {
                    sortie.Write(o, p, o.Length - p);
                    p = o.Length;
                    break;
                }
                int longueur = BinaryPrimitives.ReadUInt16BigEndian(o.AsSpan(p + 2));
                if (longueur < 2 || p + 2 + longueur > o.Length) return null;
                bool retirer = marque == 0xE1 || (marque >= 0xE3 && marque <= 0xED) || marque == 0xEF || marque == 0xFE;
                if (retirer) retires++;
                else sortie.Write(o, p, 2 + longueur);
                p += 2 + longueur;
            }
            if (retires == 0) return null;
            File.WriteAllBytes(chemin, sortie.ToArray());
            return "jpeg-metadonnees";
        }
    }

    /// <summary>Le résultat du nettoyage d'un dossier.</summary>
    public sealed record RapportNettoyage(IReadOnlyList<Trace> Traces, IReadOnlyList<Retouche> Retouches, IReadOnlyList<string> Refuses,
                                          IReadOnlyList<string>? Exemptes = null)
    {
        public bool Propre => Traces.Count == 0 && Refuses.Count == 0;
    }

    /// <summary>Copie un dossier, nettoie la copie, puis cherche ce qui reste.</summary>
    public sealed class Nettoyage
    {
        private readonly ReglagesPublication _r;
        private readonly Detecteur _detecteur;

        private readonly Exemptions _exemptions;

        public Nettoyage(ReglagesPublication r, ContexteAnonymat contexte, Exemptions? exemptions = null)
        {
            _r = r;
            _detecteur = new Detecteur(contexte, r.Anonymat.TailleMorceauOctets);
            _exemptions = exemptions ?? Exemptions.Aucune;
        }

        /// <summary>Paquet intact : rien n'est retouché, mais un .pdb embarqué reste refusé (sauf exemption).</summary>
        private string? NettoyeursControle(string copie)
        {
            if (!_r.Anonymat.RefuserPdbEmbarque || !_r.Anonymat.ExtensionsPe.Contains(Path.GetExtension(copie).ToLowerInvariant())) return null;
            try
            {
                using var flux = File.OpenRead(copie);
                using var pe = new PEReader(flux);
                if (!pe.HasMetadata && pe.PEHeaders.PEHeader == null) return null;
                foreach (var d in pe.ReadDebugDirectory())
                    if (d.Type == DebugDirectoryEntryType.EmbeddedPortablePdb) throw new PublicationException("pdb-embarque", Path.GetFileName(copie));
            }
            catch (BadImageFormatException) { }
            return null;
        }

        public RapportNettoyage NettoyerDossier(string source, string sortie, bool intact = false)
        {
            var traces = new List<Trace>();
            var retouches = new List<Retouche>();
            var refuses = new List<string>();
            var exemptes = new List<string>();
            string racine = Path.GetFullPath(source);
            Directory.CreateDirectory(sortie);

            foreach (string fichier in Directory.EnumerateFiles(racine, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            {
                string relatif = Path.GetRelativePath(racine, fichier).Replace('\\', '/');
                var info = new FileInfo(fichier);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget != null) { refuses.Add("lien:" + relatif); continue; }
                if (!CheminSur.EstValide(relatif, out string raison, _r.Manifeste.LongueurMaxChemin)) { refuses.Add("chemin-" + raison + ":" + relatif); continue; }
                if (_r.Anonymat.ExtensionsRefusees.Contains(Path.GetExtension(fichier).ToLowerInvariant())) { refuses.Add("extension:" + relatif); continue; }

                traces.AddRange(_detecteur.ChercherNom(relatif));
                string copie = Path.Combine(sortie, relatif.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(copie)!);
                File.Copy(fichier, copie, overwrite: true);
                File.SetAttributes(copie, FileAttributes.Normal);

                // DL-11 : l'empreinte du fichier source n'est calculée que s'il y a quelque chose à exempter.
                string? empreinteSource = null;
                string Source() => empreinteSource ??= Empreinte.DeFichier(fichier);

                string? quoi;
                // DL-11 : un paquet de tiers (client de référence, MelonLoader) reste octet pour octet : retoucher
                // GameAssembly.dll ferait régénérer les assemblages de MelonLoader chez chaque joueur. Il est contrôlé seulement.
                // DL-11 : un paquet de tiers (client de référence, MelonLoader) reste octet pour octet : retoucher
                // GameAssembly.dll ferait régénérer les assemblages de MelonLoader chez chaque joueur. Contrôlé seulement.
                try { quoi = intact ? NettoyeursControle(copie) : Nettoyeurs.Nettoyer(copie, _r.Anonymat); }
                catch (PublicationException e)
                {
                    if (_exemptions.Nombre == 0 || !_exemptions.Couvre(Source(), e.Motif)) { refuses.Add(e.Motif + ":" + relatif); continue; }
                    exemptes.Add(e.Motif + ":" + relatif);   // fichier de tiers laissé tel quel (exemption validée)
                    quoi = null;
                }
                if (quoi != null) retouches.Add(new Retouche(relatif, quoi));
                foreach (Trace t in _detecteur.ChercherContenu(copie, relatif))
                {
                    if (_exemptions.Nombre > 0 && _exemptions.Couvre(Source(), t.Type, t.Numero)) exemptes.Add($"{t.Type}:{t.Numero}:{relatif}");
                    else traces.Add(t);
                }
            }

            // Un dossier (même vide) au nom interdit se voit aussi.
            foreach (string dossier in Directory.EnumerateDirectories(racine, "*", SearchOption.AllDirectories))
            {
                string relatif = Path.GetRelativePath(racine, dossier).Replace('\\', '/');
                foreach (Trace t in _detecteur.ChercherNom(relatif))
                    if (!traces.Any(x => x.Ou == "nom-de-fichier" && x.Numero == t.Numero && x.Fichier.StartsWith(relatif, StringComparison.OrdinalIgnoreCase)))
                        traces.Add(t);
            }
            return new RapportNettoyage(traces, retouches, refuses, exemptes);
        }
    }
}
