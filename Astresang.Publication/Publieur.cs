using Astresang.Manifeste;

namespace Astresang.Publication
{
    /// <summary>Un paquet à publier : son nom (dans la liste de <c>publication.json</c>), sa version, son dossier.</summary>
    public sealed record PaquetAPublier(string Nom, string Version, string Dossier);

    public sealed record ResultatPublication(long Serie, ListePaquets Liste, IReadOnlyDictionary<string, RapportNettoyage> Rapports, int ObjetsNeufs);

    /// <summary>
    /// Publier, revenir, vérifier, dans un dépôt local (le même rangement que l'hébergement) [S8.2, S9.19].
    /// Ordre d'écriture : les fichiers d'abord, puis les listes, puis l'historique, et <c>paquets.json</c>
    /// en dernier ; rien n'est écrit si le nettoyage trouve une trace.
    /// </summary>
    public sealed class Publieur
    {
        private readonly ReglagesPublication _r;
        private readonly OptionsManifeste _options;

        /// <summary>
        /// DL-11 : où faire la copie de nettoyage (null = %TEMP%). Sur le même disque que les sources (ReFS), la copie
        /// d'un client de 12 Go se fait par clonage, presque sans place ni temps.
        /// </summary>
        public string? DossierTravail { get; init; }

        /// <summary>DL-11 : fichiers de tiers exemptés (validés par le responsable) ; aucune par défaut.</summary>
        public Exemptions Exemptions { get; init; } = Exemptions.Aucune;

        public Publieur(ReglagesPublication r)
        {
            _r = r;
            _options = r.OptionsManifeste();
        }

        // ─── Lire l'état du dépôt ───────────────────────────────────────────────

        /// <summary>La liste des paquets en ligne, vérifiée (null si le dépôt est neuf).</summary>
        public static ListePaquets? Actuelle(string depot, Trousseau trousseau)
        {
            string json = Path.Combine(depot, Depot.Paquets);
            if (!File.Exists(json)) return null;
            byte[] octets = File.ReadAllBytes(json);
            byte[] sig = LireSig(json);
            trousseau.Exiger(octets, sig, Depot.Paquets);
            return Json.Lire<ListePaquets>(octets);
        }

        private static byte[] LireSig(string fichier)
        {
            string sig = fichier + Depot.ExtensionSignature;
            if (!File.Exists(sig)) throw new ManifesteException(Motifs.Signature, Path.GetFileName(sig));
            return File.ReadAllBytes(sig);
        }

        private ListeFichiers LireListe(string depot, EntreePaquet e, Trousseau t)
        {
            string chemin = CheminSur.Resoudre(depot, e.Liste);
            if (!File.Exists(chemin)) throw new ManifesteException(Motifs.Empreinte, e.Liste);
            return new LecteurManifeste(t, _options).LireListe(e, File.ReadAllBytes(chemin), LireSig(chemin));
        }

        // ─── Publier ────────────────────────────────────────────────────────────

        public ResultatPublication Publier(string depot, IReadOnlyList<PaquetAPublier> paquets, ContexteAnonymat anonymat,
                                           Signataire signataire, Trousseau trousseau, DateTimeOffset maintenant)
        {
            if (!trousseau.Connait(signataire.Id)) throw new PublicationException("cle-inconnue", signataire.Id);
            if (paquets.Count == 0) throw new PublicationException("rien-a-publier");
            foreach (PaquetAPublier p in paquets)
            {
                if (!_r.Paquets.Contains(p.Nom)) throw new PublicationException("paquet-inconnu", p.Nom);
                if (string.IsNullOrWhiteSpace(p.Version) || p.Version.Length > 64) throw new PublicationException("version", p.Nom);
                if (!Directory.Exists(p.Dossier)) throw new PublicationException("dossier-absent", p.Nom);
            }
            if (paquets.Select(p => p.Nom).Distinct().Count() != paquets.Count) throw new PublicationException("paquet-double");

            RelaisPublie? relais = RelaisRegle();

            Directory.CreateDirectory(depot);
            ListePaquets? avant = Actuelle(depot, trousseau);
            ExigerHorloge(avant, maintenant);

            string travail = Path.Combine(DossierTravail ?? Path.GetTempPath(), "astresang-publication-" + Guid.NewGuid().ToString("N"));
            try
            {
                // 1. Nettoyer chaque paquet sur une copie, et tout refuser à la moindre trace.
                var nettoyage = new Nettoyage(_r, anonymat, Exemptions);
                var rapports = new Dictionary<string, RapportNettoyage>(StringComparer.Ordinal);
                foreach (PaquetAPublier p in paquets)
                    rapports[p.Nom] = nettoyage.NettoyerDossier(p.Dossier, Path.Combine(travail, p.Nom), _r.Anonymat.PaquetsIntacts.Contains(p.Nom));
                if (rapports.Values.Any(r => !r.Propre))
                    throw new RefusAnonymat(rapports);

                // 2. Les fichiers, rangés par empreinte.
                int neufs = 0;
                var entrees = new Dictionary<string, EntreePaquet>(StringComparer.Ordinal);
                foreach (PaquetAPublier p in paquets)
                {
                    string dossier = Path.Combine(travail, p.Nom);
                    var fichiers = new List<EntreeFichier>();
                    foreach (string f in Directory.EnumerateFiles(dossier, "*", SearchOption.AllDirectories))
                    {
                        string relatif = Path.GetRelativePath(dossier, f).Replace('\\', '/');
                        string empreinte = Empreinte.DeFichier(f);
                        fichiers.Add(new EntreeFichier { Chemin = relatif, Taille = new FileInfo(f).Length, Empreinte = empreinte });
                        if (DeposerObjet(depot, f, empreinte)) neufs++;
                    }
                    fichiers.Sort((a, b) => string.CompareOrdinal(a.Chemin, b.Chemin));

                    ListeFichiers? ancienne = null;
                    EntreePaquet? ancienneEntree = avant?.Paquets.FirstOrDefault(x => x.Nom == p.Nom);
                    if (ancienneEntree != null) ancienne = LireListe(depot, ancienneEntree, trousseau);

                    var liste = new ListeFichiers
                    {
                        Paquet = p.Nom,
                        Version = p.Version,
                        FabriqueLe = maintenant,
                        Fichiers = fichiers,
                        Supprimes = Supprimes(fichiers, ancienne),
                    };
                    entrees[p.Nom] = EcrireListe(depot, liste, signataire);
                }

                // 3. La liste des paquets : les paquets non republiés restent tels quels.
                var tous = new List<EntreePaquet>();
                foreach (EntreePaquet e in avant?.Paquets ?? new())
                    tous.Add(entrees.TryGetValue(e.Nom, out EntreePaquet? neuve) ? neuve : e);
                foreach (var (nom, e) in entrees)
                    if (!tous.Any(x => x.Nom == nom)) tous.Add(e);

                ListePaquets nouvelle = new()
                {
                    Serie = (avant?.Serie ?? 0) + 1,
                    FabriqueLe = maintenant,
                    Adresses = _r.Adresses.Count > 0 ? _r.Adresses.ToList() : avant?.Adresses ?? new(),
                    Relais = relais ?? avant?.Relais,
                    Paquets = tous,
                };
                EcrirePaquets(depot, nouvelle, signataire);
                return new ResultatPublication(nouvelle.Serie, nouvelle, rapports, neufs);
            }
            finally
            {
                try { if (Directory.Exists(travail)) Directory.Delete(travail, recursive: true); } catch (IOException) { }
            }
        }

        /// <summary>
        /// À effacer chez le joueur : tout ce qu'une version d'avant a posé ou déjà retiré, et que la
        /// nouvelle ne pose plus (un joueur qui saute des versions nettoie aussi).
        /// </summary>
        internal static List<string> Supprimes(IReadOnlyList<EntreeFichier> nouveaux, ListeFichiers? ancienne)
        {
            if (ancienne == null) return new();
            var gardes = new HashSet<string>(nouveaux.Select(f => CheminSur.Cle(f.Chemin)), StringComparer.Ordinal);
            var resultat = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string c in ancienne.Supprimes.Concat(ancienne.Fichiers.Select(f => f.Chemin)))
            {
                string cle = CheminSur.Cle(c);
                if (!gardes.Contains(cle)) resultat.TryAdd(cle, c);
            }
            return resultat.Values.OrderBy(c => c, StringComparer.Ordinal).ToList();
        }

        /// <summary>Le relais des réglages (contrôlé avant toute écriture), ou null s'il n'y en a pas.</summary>
        private RelaisPublie? RelaisRegle()
        {
            if (_r.Relais.Adresse.Length == 0 && _r.Relais.Empreintes.Count == 0) return null;
            var relais = new RelaisPublie { Adresse = _r.Relais.Adresse.Trim(), Empreintes = _r.Relais.Empreintes.Select(e => e.Trim()).ToList() };
            return relais.EstValide() ? relais : throw new PublicationException("relais", relais.Adresse);
        }

        private static void ExigerHorloge(ListePaquets? avant, DateTimeOffset maintenant)
        {
            // L'horloge qui recule ferait une liste que les launchers refusent (anti-rejeu).
            if (avant != null && maintenant <= avant.FabriqueLe) throw new PublicationException("horloge", avant.FabriqueLe.ToString("O"));
        }

        /// <summary>Copie un fichier dans <c>objets/</c> s'il n'y est pas déjà (écrit à côté puis renommé).</summary>
        private static bool DeposerObjet(string depot, string fichier, string empreinte)
        {
            string cible = Path.Combine(depot, Depot.CheminObjet(empreinte).Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(cible))
            {
                if (Empreinte.DeFichier(cible) == empreinte) return false;
                throw new PublicationException("objet-abime", Depot.CheminObjet(empreinte));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(cible)!);
            string tmp = cible + ".tmp";
            File.Copy(fichier, tmp, overwrite: true);
            File.Move(tmp, cible);
            return true;
        }

        private static void EcrireAtomique(string chemin, byte[] octets)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(chemin)!);
            string tmp = chemin + ".tmp";
            File.WriteAllBytes(tmp, octets);
            File.Move(tmp, chemin, overwrite: true);
        }

        private EntreePaquet EcrireListe(string depot, ListeFichiers liste, Signataire signataire)
        {
            LecteurManifeste.Valider(liste, _options.LongueurMaxChemin);
            byte[] octets = Json.Ecrire(liste);
            string empreinte = Empreinte.DeOctets(octets);
            string relatif = Depot.CheminListe(empreinte);
            string chemin = Path.Combine(depot, relatif.Replace('/', Path.DirectorySeparatorChar));
            EcrireAtomique(chemin, octets);
            EcrireAtomique(chemin + Depot.ExtensionSignature, signataire.SignerEnOctets(octets));
            return new EntreePaquet
            {
                Nom = liste.Paquet,
                Version = liste.Version,
                Liste = relatif,
                Empreinte = empreinte,
                Taille = liste.Fichiers.Sum(f => f.Taille),
                Fichiers = liste.Fichiers.Count,
            };
        }

        private static void EcrirePaquets(string depot, ListePaquets liste, Signataire signataire)
        {
            byte[] octets = Json.Ecrire(liste);
            byte[] sig = signataire.SignerEnOctets(octets);
            string historique = Path.Combine(depot, Depot.CheminHistorique(liste.Serie).Replace('/', Path.DirectorySeparatorChar));
            EcrireAtomique(historique, octets);
            EcrireAtomique(historique + Depot.ExtensionSignature, sig);
            string json = Path.Combine(depot, Depot.Paquets);
            EcrireAtomique(json + Depot.ExtensionSignature, sig);
            EcrireAtomique(json, octets);
        }

        // ─── Revenir ────────────────────────────────────────────────────────────

        /// <summary>
        /// Republie le contenu d'une série d'avant sous une série neuve (sinon l'anti-rejeu des launchers
        /// la refuserait) [S8.17]. Chaque liste qui change retire les fichiers que la version actuelle avait
        /// ajoutés. Aucun fichier n'est recopié : ils sont déjà dans <c>objets/</c>.
        /// </summary>
        public ListePaquets Revenir(string depot, long serie, Signataire signataire, Trousseau trousseau, DateTimeOffset maintenant)
        {
            if (!trousseau.Connait(signataire.Id)) throw new PublicationException("cle-inconnue", signataire.Id);
            ListePaquets actuelle = Actuelle(depot, trousseau) ?? throw new PublicationException("depot-vide");
            if (serie >= actuelle.Serie) throw new PublicationException("serie", serie.ToString());
            ExigerHorloge(actuelle, maintenant);

            string chemin = Path.Combine(depot, Depot.CheminHistorique(serie).Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(chemin)) throw new PublicationException("serie-absente", serie.ToString());
            byte[] octets = File.ReadAllBytes(chemin);
            trousseau.Exiger(octets, LireSig(chemin), Depot.CheminHistorique(serie));
            ListePaquets ancienne = Json.Lire<ListePaquets>(octets);

            var paquets = new List<EntreePaquet>();
            foreach (EntreePaquet e in ancienne.Paquets)
            {
                ListeFichiers voulue = LireListe(depot, e, trousseau);
                foreach (EntreeFichier f in voulue.Fichiers) ExigerObjet(depot, f);

                EntreePaquet? courante = actuelle.Paquets.FirstOrDefault(x => x.Nom == e.Nom);
                if (courante == null || courante.Empreinte == e.Empreinte)
                {
                    paquets.Add(e);
                    continue;
                }
                ListeFichiers maintenantListe = LireListe(depot, courante, trousseau);
                var retirer = Supprimes(voulue.Fichiers, maintenantListe);
                var refaite = voulue with
                {
                    FabriqueLe = maintenant,
                    Supprimes = retirer.Concat(voulue.Supprimes)
                                       .Where(c => !voulue.Fichiers.Any(f => CheminSur.Cle(f.Chemin) == CheminSur.Cle(c)))
                                       .DistinctBy(CheminSur.Cle).OrderBy(c => c, StringComparer.Ordinal).ToList(),
                };
                paquets.Add(EcrireListe(depot, refaite, signataire));
            }

            var nouvelle = new ListePaquets
            {
                Serie = actuelle.Serie + 1,
                FabriqueLe = maintenant,
                Adresses = _r.Adresses.Count > 0 ? _r.Adresses.ToList() : actuelle.Adresses,
                // Le serveur est celui d'aujourd'hui : revenir ne ramène pas une ancienne adresse ni une ancienne clé.
                Relais = RelaisRegle() ?? actuelle.Relais,
                RevenuDe = serie,
                Paquets = paquets,
            };
            EcrirePaquets(depot, nouvelle, signataire);
            return nouvelle;
        }

        private static void ExigerObjet(string depot, EntreeFichier f)
        {
            string objet = Path.Combine(depot, Depot.CheminObjet(f.Empreinte).Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(objet) || new FileInfo(objet).Length != f.Taille) throw new PublicationException("objet-absent", f.Chemin);
        }

        // ─── Vérifier ───────────────────────────────────────────────────────────

        /// <summary>
        /// Tout le dépôt : signature de <c>paquets.json</c> et de l'historique, empreinte et signature de
        /// chaque liste, chaque fichier présent avec sa taille (et son empreinte si <paramref name="profond"/>).
        /// Rend la liste des problèmes (vide = bon).
        /// </summary>
        public List<string> Verifier(string depot, Trousseau trousseau, bool profond)
        {
            var problemes = new List<string>();
            ListePaquets? actuelle;
            try { actuelle = Actuelle(depot, trousseau); }
            catch (ManifesteException e) { problemes.Add(e.Motif + ":" + Depot.Paquets); return problemes; }
            if (actuelle == null) { problemes.Add("depot-vide"); return problemes; }

            var listesVues = new HashSet<string>(StringComparer.Ordinal);
            var objetsVus = new HashSet<string>(StringComparer.Ordinal);
            var aVerifier = new List<ListePaquets> { actuelle };

            string dossierHistorique = Path.Combine(depot, Depot.DossierHistorique);
            if (Directory.Exists(dossierHistorique))
                foreach (string h in Directory.EnumerateFiles(dossierHistorique, "*.json"))
                {
                    try
                    {
                        byte[] o = File.ReadAllBytes(h);
                        trousseau.Exiger(o, LireSig(h), Path.GetFileName(h));
                        aVerifier.Add(Json.Lire<ListePaquets>(o));
                    }
                    catch (ManifesteException e) { problemes.Add(e.Motif + ":historique/" + Path.GetFileName(h)); }
                }

            foreach (ListePaquets lp in aVerifier)
                foreach (EntreePaquet e in lp.Paquets)
                {
                    if (!listesVues.Add(e.Empreinte)) continue;
                    ListeFichiers liste;
                    try { liste = LireListe(depot, e, trousseau); }
                    catch (ManifesteException ex) { problemes.Add(ex.Motif + ":" + e.Liste); continue; }
                    foreach (EntreeFichier f in liste.Fichiers)
                    {
                        if (!objetsVus.Add(f.Empreinte)) continue;
                        string objet = Path.Combine(depot, Depot.CheminObjet(f.Empreinte).Replace('/', Path.DirectorySeparatorChar));
                        if (!File.Exists(objet)) { problemes.Add("objet-absent:" + f.Chemin); continue; }
                        if (new FileInfo(objet).Length != f.Taille) { problemes.Add("objet-taille:" + f.Chemin); continue; }
                        if (profond && Empreinte.DeFichier(objet) != f.Empreinte) problemes.Add("objet-empreinte:" + f.Chemin);
                    }
                }
            return problemes;
        }
    }

    /// <summary>La publication refusée par le nettoyage : le rapport dit où (jamais quel nom).</summary>
    public sealed class RefusAnonymat : Exception
    {
        public IReadOnlyDictionary<string, RapportNettoyage> Rapports { get; }
        public RefusAnonymat(IReadOnlyDictionary<string, RapportNettoyage> rapports) : base("anonymat") => Rapports = rapports;
    }
}
