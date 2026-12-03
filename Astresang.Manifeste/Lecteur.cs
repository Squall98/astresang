namespace Astresang.Manifeste
{
    /// <summary>
    /// L'anti-rejeu par la série et la date de fabrication [11.5] : un tiers qui renvoie une ancienne
    /// liste, même bien signée, ne fait pas revenir le launcher en arrière. « Revenir » se fait en
    /// republiant l'ancien contenu sous une série neuve (voir l'outil de publication).
    /// </summary>
    public static class AntiRejeu
    {
        /// <summary>null si la liste peut être acceptée ; sinon le motif.</summary>
        public static string? Controler(ListePaquets nouvelle, EtatAccepte? dernier, DateTimeOffset maintenant, TimeSpan toleranceFutur)
        {
            if (nouvelle.FabriqueLe > maintenant + toleranceFutur) return Motifs.DateFuture;
            if (dernier == null) return null;
            if (nouvelle.Serie < dernier.Serie) return Motifs.Rejeu;
            if (nouvelle.FabriqueLe < dernier.FabriqueLe) return Motifs.Rejeu;
            if (nouvelle.Serie == dernier.Serie && nouvelle.FabriqueLe != dernier.FabriqueLe) return Motifs.Rejeu;
            return null;
        }

        public static EtatAccepte Etat(ListePaquets liste) => new(liste.Serie, liste.FabriqueLe);

        public static EtatAccepte? Charger(string chemin)
            => File.Exists(chemin) ? Json.Lire<EtatAccepte>(File.ReadAllBytes(chemin)) : null;

        /// <summary>Écrit l'état à côté puis renomme : jamais un fichier à moitié écrit.</summary>
        public static void Sauver(string chemin, EtatAccepte etat)
        {
            string tmp = chemin + ".tmp";
            File.WriteAllBytes(tmp, Json.Ecrire(etat));
            File.Move(tmp, chemin, overwrite: true);
        }
    }

    /// <summary>
    /// Ce que fait le launcher (DL-08) avant d'écrire quoi que ce soit : signature, anti-rejeu,
    /// empreinte de chaque liste, chemins de chaque fichier. Tout refus lève <see cref="ManifesteException"/>.
    /// </summary>
    public sealed class LecteurManifeste
    {
        private readonly Trousseau _trousseau;
        private readonly OptionsManifeste _options;

        public LecteurManifeste(Trousseau trousseau, OptionsManifeste? options = null)
        {
            _trousseau = trousseau;
            _options = options ?? new OptionsManifeste();
        }

        public ListePaquets LirePaquets(ReadOnlySpan<byte> json, ReadOnlySpan<byte> sig, EtatAccepte? dernier, DateTimeOffset maintenant)
        {
            _trousseau.Exiger(json, sig, Depot.Paquets);
            ListePaquets liste = Json.Lire<ListePaquets>(json);
            if (liste.Format < 1 || liste.Format > _options.FormatMax) throw new ManifesteException(Motifs.Format, liste.Format.ToString());

            string? refus = AntiRejeu.Controler(liste, dernier, maintenant, _options.ToleranceFutur);
            if (refus != null) throw new ManifesteException(refus, liste.Serie.ToString());

            if (liste.Relais is { } relais && !relais.EstValide()) throw new ManifesteException(Motifs.Format, "relais");

            var noms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (EntreePaquet p in liste.Paquets)
            {
                if (!CheminSur.EstValide(p.Nom, out _) || p.Nom.Contains('/')) throw new ManifesteException(Motifs.Chemin, "paquet : " + p.Nom);
                if (!noms.Add(p.Nom)) throw new ManifesteException(Motifs.Doublon, p.Nom);
                if (!Empreinte.EstValide(p.Empreinte)) throw new ManifesteException(Motifs.Empreinte, p.Nom);
                if (p.Liste != Depot.CheminListe(p.Empreinte)) throw new ManifesteException(Motifs.Chemin, p.Liste);
                if (p.Taille < 0 || p.Fichiers < 0) throw new ManifesteException(Motifs.Taille, p.Nom);
            }
            return liste;
        }

        /// <summary>
        /// La liste d'un paquet : ses octets doivent avoir l'empreinte annoncée par <c>paquets.json</c>
        /// (déjà signé). Sa propre signature, si on la donne, est vérifiée en plus.
        /// </summary>
        public ListeFichiers LireListe(EntreePaquet entree, ReadOnlySpan<byte> json, byte[]? sig = null)
        {
            if (Empreinte.DeOctets(json) != entree.Empreinte) throw new ManifesteException(Motifs.Empreinte, entree.Liste);
            if (sig != null) _trousseau.Exiger(json, sig, entree.Liste);

            ListeFichiers liste = Json.Lire<ListeFichiers>(json);
            if (liste.Format < 1 || liste.Format > _options.FormatMax) throw new ManifesteException(Motifs.Format, entree.Nom);
            if (!string.Equals(liste.Paquet, entree.Nom, StringComparison.Ordinal) || liste.Version != entree.Version)
                throw new ManifesteException(Motifs.Format, "paquet : " + entree.Nom);

            Valider(liste, _options.LongueurMaxChemin);
            return liste;
        }

        /// <summary>Chemins sûrs, sans doublon (sans casse), tailles et empreintes bien formées.</summary>
        public static void Valider(ListeFichiers liste, int longueurMax = 240)
        {
            var vus = new HashSet<string>(StringComparer.Ordinal);
            foreach (EntreeFichier f in liste.Fichiers)
            {
                CheminSur.Exiger(f.Chemin, longueurMax);
                if (!vus.Add(CheminSur.Cle(f.Chemin))) throw new ManifesteException(Motifs.Doublon, f.Chemin);
                if (f.Taille < 0) throw new ManifesteException(Motifs.Taille, f.Chemin);
                if (!Empreinte.EstValide(f.Empreinte)) throw new ManifesteException(Motifs.Empreinte, f.Chemin);
            }
            // Un dossier listé comme fichier ailleurs (« a » et « a/b ») : impossible sur le disque.
            foreach (string cle in vus)
            {
                int i = cle.LastIndexOf('/');
                while (i > 0)
                {
                    if (vus.Contains(cle[..i])) throw new ManifesteException(Motifs.Doublon, cle[..i]);
                    i = cle.LastIndexOf('/', i - 1);
                }
            }
            foreach (string s in liste.Supprimes)
            {
                CheminSur.Exiger(s, longueurMax);
                if (vus.Contains(CheminSur.Cle(s))) throw new ManifesteException(Motifs.Doublon, s);
            }
        }
    }

    /// <summary>Ce qu'il faut faire pour qu'un dossier d'installation suive une liste.</summary>
    public sealed record PlanInstallation(
        IReadOnlyList<EntreeFichier> ATelecharger,
        IReadOnlyList<EntreeFichier> Gardes,
        IReadOnlyList<string> ASupprimer)
    {
        public long OctetsATelecharger => ATelecharger.Sum(f => f.Taille);

        /// <summary>
        /// Fichier absent ou de taille différente : à télécharger ; même taille : empreinte recalculée.
        /// Seuls les fichiers de <see cref="ListeFichiers.Supprimes"/> présents sont à effacer, jamais un autre.
        /// </summary>
        public static PlanInstallation Calculer(string racine, ListeFichiers liste, int longueurMax = 240)
        {
            LecteurManifeste.Valider(liste, longueurMax);
            var telecharger = new List<EntreeFichier>();
            var gardes = new List<EntreeFichier>();
            foreach (EntreeFichier f in liste.Fichiers)
            {
                string chemin = CheminSur.Resoudre(racine, f.Chemin, longueurMax);
                var info = new FileInfo(chemin);
                if (Directory.Exists(chemin)) throw new ManifesteException(Motifs.Chemin, "dossier : " + f.Chemin);
                if (info.Exists && info.Length == f.Taille && Empreinte.DeFichier(chemin) == f.Empreinte) gardes.Add(f);
                else telecharger.Add(f);
            }

            var supprimer = new List<string>();
            foreach (string s in liste.Supprimes)
            {
                string chemin = CheminSur.Resoudre(racine, s, longueurMax);
                if (File.Exists(chemin)) supprimer.Add(chemin);
            }
            return new PlanInstallation(telecharger, gardes, supprimer);
        }
    }
}
