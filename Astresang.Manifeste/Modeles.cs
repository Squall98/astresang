namespace Astresang.Manifeste
{
    /// <summary>
    /// <c>paquets.json</c> : la liste des paquets (client, HD, 4K, chargeur de mods, mod, launcher),
    /// signée par <c>paquets.json.sig</c> [S8.2]. C'est le seul fichier que le launcher lit en premier :
    /// tout le reste se vérifie par les empreintes qu'il donne.
    /// </summary>
    public sealed record ListePaquets
    {
        public int Format { get; init; } = 1;

        /// <summary>Numéro de publication, toujours croissant (anti-rejeu, avec <see cref="FabriqueLe"/>).</summary>
        public long Serie { get; init; }

        /// <summary>Date de fabrication (UTC) : un launcher refuse une liste plus ancienne que la dernière acceptée.</summary>
        public DateTimeOffset FabriqueLe { get; init; }

        /// <summary>Adresses de téléchargement, principale puis secours [S8.4] : modifiables sans refaire le launcher.</summary>
        public List<string> Adresses { get; init; } = new();

        /// <summary>Rempli par « revenir » : la série dont le contenu a été republié.</summary>
        public long? RevenuDe { get; init; }

        /// <summary>Le serveur de jeu : adresse et empreintes de sa clé [INV-153] ; absent tant qu'il n'est pas publié.</summary>
        public RelaisPublie? Relais { get; init; }

        public List<EntreePaquet> Paquets { get; init; } = new();
    }

    /// <summary>
    /// Le serveur de jeu porté par la liste signée (lot L01) : un nom ou une adresse (sans protocole, port ni chemin)
    /// et les empreintes SHA-256 de sa clé publique en base64 (plusieurs pendant un changement de clé).
    /// </summary>
    public sealed record RelaisPublie
    {
        public string Adresse { get; init; } = "";
        public List<string> Empreintes { get; init; } = new();

        private const int LongueurMaxAdresse = 253;
        private const int OctetsEmpreinte = 32;

        public bool EstValide()
        {
            if (Adresse is null || Empreintes is not { Count: > 0 }) return false;
            if (Adresse.Length is 0 or > LongueurMaxAdresse || Uri.CheckHostName(Adresse) == UriHostNameType.Unknown) return false;
            byte[] octets = new byte[OctetsEmpreinte + 4];
            foreach (string? e in Empreintes)
                if (e is null || !Convert.TryFromBase64String(e, octets, out int n) || n != OctetsEmpreinte) return false;
            return true;
        }
    }

    /// <summary>Un paquet dans <c>paquets.json</c> : sa liste est désignée par son empreinte.</summary>
    public sealed record EntreePaquet
    {
        public string Nom { get; init; } = "";
        public string Version { get; init; } = "";

        /// <summary>Chemin de la liste dans le dépôt (<c>listes/&lt;empreinte&gt;.json</c>).</summary>
        public string Liste { get; init; } = "";

        /// <summary>SHA-256 des octets exacts de la liste.</summary>
        public string Empreinte { get; init; } = "";

        /// <summary>Total des fichiers du paquet (octets) : pour la place libre et la barre de progression.</summary>
        public long Taille { get; init; }

        public int Fichiers { get; init; }
    }

    /// <summary>La liste d'un paquet : ses fichiers (chemin, taille, empreinte) et ceux à retirer.</summary>
    public sealed record ListeFichiers
    {
        public int Format { get; init; } = 1;
        public string Paquet { get; init; } = "";
        public string Version { get; init; } = "";
        public DateTimeOffset FabriqueLe { get; init; }
        public List<EntreeFichier> Fichiers { get; init; } = new();

        /// <summary>
        /// Les seuls fichiers que le launcher a le droit d'effacer : ceux qu'une version d'avant
        /// avait posés. Jamais un fichier non listé (il peut être au joueur : UserData, captures).
        /// </summary>
        public List<string> Supprimes { get; init; } = new();
    }

    public sealed record EntreeFichier
    {
        /// <summary>Chemin relatif, barres « / », contrôlé par <see cref="CheminSur"/>.</summary>
        public string Chemin { get; init; } = "";
        public long Taille { get; init; }
        public string Empreinte { get; init; } = "";
    }

    /// <summary>Le fichier <c>.sig</c> : une ou plusieurs signatures détachées des octets exacts.</summary>
    public sealed record FichierSignature
    {
        public int Format { get; init; } = 1;
        public string Algorithme { get; init; } = global::Astresang.Manifeste.Signatures.Algorithme;
        public List<SignatureCle> Signatures { get; init; } = new();
    }

    public sealed record SignatureCle
    {
        /// <summary>Identifiant de la clé (16 premiers caractères du SHA-256 de sa partie publique).</summary>
        public string Cle { get; init; } = "";

        /// <summary>Signature en base64 (r||s, 64 octets).</summary>
        public string Valeur { get; init; } = "";
    }

    /// <summary>La partie publique d'une clé, celle que le launcher connaît (principale ou secours) [S8.3].</summary>
    public sealed record ClePublique
    {
        public string Id { get; init; } = "";
        public string Role { get; init; } = "";

        /// <summary>SubjectPublicKeyInfo en base64.</summary>
        public string Publique { get; init; } = "";
    }

    /// <summary><c>cles-publiques.json</c> : le trousseau de confiance (embarqué dans le launcher).</summary>
    public sealed record FichierTrousseau
    {
        public int Format { get; init; } = 1;
        public List<ClePublique> Cles { get; init; } = new();
    }

    /// <summary>Ce que le launcher retient de la dernière liste acceptée (anti-rejeu).</summary>
    public sealed record EtatAccepte(long Serie, DateTimeOffset FabriqueLe);
}
