using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Astresang.Server.Ajouts.AvisRecherche
{
    /// <summary>Une carte où le recherché peut se montrer, avec ses coordonnées.</summary>
    public sealed record CarteAvis(long Carte, int X, int Y);

    /// <summary>
    /// Un avis de recherche (étape D1b-38) : la quête officielle « On recherche X » (catégorie 6 du
    /// catalogue), le monstre recherché, ses deux objectifs (le neutraliser, puis le livrer à la
    /// milice) et les cartes où il peut apparaître.
    /// </summary>
    /// <param name="CarteLivraison">La carte de la milice où on le livre ; 0 quand le catalogue n'en
    /// donne pas (« devant la milice ») : la livraison se fait alors à la capture.</param>
    public sealed record Avis(int Quete, int Monstre, string Nom, int Niveau, int ObjectifCapture, int ObjectifLivraison,
                              long CarteLivraison, int LivraisonX, int LivraisonY,
                              IReadOnlyList<string> Zones, IReadOnlyList<CarteAvis> Cartes);

    /// <summary>
    /// Une affiche de milice : cliquer cet élément de cette carte donne cet avis (étape D1b-104).
    /// <paramref name="Document"/> : le document du client qui porte l'avis (lien « Se mettre en quête ») ;
    /// <paramref name="X"/>, <paramref name="Y"/> : la position de la salle ; <paramref name="Provisoire"/> :
    /// tableau sans portrait, avis donné dans l'ordre faute de mieux.
    /// </summary>
    public sealed record AfficheAvis(long Carte, int Element, int Quete, int Document = 0, int X = 0, int Y = 0,
                                     bool Provisoire = false);

    /// <summary>
    /// Les avis de recherche, lus dans <c>datos/avis_recherche.json</c> (fabriqué par
    /// <c>developpement/D1b-38-avis-de-recherche/essais/faire_avis.py</c>). Aucun avis n'est écrit
    /// dans le code : sans le fichier, il n'y a simplement pas d'avis.
    /// </summary>
    public sealed class CatalogueAvis
    {
        public const string Fichier = "avis_recherche.json";

        public IReadOnlyList<Avis> Tous { get; }
        public IReadOnlyList<AfficheAvis> Affiches { get; }

        private readonly Dictionary<int, Avis> _parQuete;
        private readonly Dictionary<int, List<Avis>> _parMonstre;

        public CatalogueAvis(IEnumerable<Avis> avis, IEnumerable<AfficheAvis>? affiches = null)
        {
            Tous = avis.ToList();
            Affiches = (affiches ?? Array.Empty<AfficheAvis>()).ToList();
            _parQuete = new Dictionary<int, Avis>();
            _parMonstre = new Dictionary<int, List<Avis>>();
            foreach (var a in Tous)
            {
                _parQuete[a.Quete] = a;
                if (!_parMonstre.TryGetValue(a.Monstre, out var l)) _parMonstre[a.Monstre] = l = new List<Avis>();
                l.Add(a);
            }
        }

        public static CatalogueAvis Vide { get; } = new(Array.Empty<Avis>());

        public Avis? DeLaQuete(int quete) => _parQuete.TryGetValue(quete, out var a) ? a : null;

        /// <summary>Les affiches qui donnent cet avis (une par salle de milice ; aucune : seulement par <c>.avis</c>).</summary>
        public IReadOnlyList<AfficheAvis> AffichesDe(int quete) => Affiches.Where(f => f.Quete == quete).ToList();

        public IReadOnlyList<Avis> DuMonstre(int monstre)
            => _parMonstre.TryGetValue(monstre, out var l) ? l : (IReadOnlyList<Avis>)Array.Empty<Avis>();

        /// <summary>Les monstres recherchés, chacun une fois (deux avis peuvent viser le même).</summary>
        public IEnumerable<int> Monstres => _parMonstre.Keys;

        /// <summary>Le catalogue du serveur, lu une fois.</summary>
        public static CatalogueAvis Actuel => _actuel ??= Lire(Astresang.Launcher.Paths.Resolve(Fichier), Console.WriteLine);
        private static CatalogueAvis? _actuel;

        /// <summary>Pour les tests : remplace le catalogue du serveur.</summary>
        internal static void Forcer(CatalogueAvis? catalogue) => _actuel = catalogue;

        /// <summary>Lit le fichier ; un fichier absent ou abîmé donne un catalogue vide (dit au journal).</summary>
        public static CatalogueAvis Lire(string chemin, Action<string>? journal = null)
        {
            if (string.IsNullOrEmpty(chemin) || !File.Exists(chemin))
            {
                journal?.Invoke($"[AvisRecherche] Pas de {Fichier} : aucun avis de recherche.");
                return Vide;
            }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                var racine = doc.RootElement;
                var avis = new List<Avis>();
                if (racine.TryGetProperty("avis", out var liste) && liste.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in liste.EnumerateArray())
                    {
                        int quete = Entier(e, "quete"), monstre = Entier(e, "monstre");
                        int capture = Entier(e, "objectif_capture"), livraison = Entier(e, "objectif_livraison");
                        if (quete == 0 || monstre == 0 || capture == 0 || livraison == 0) continue;
                        int x = 0, y = 0;
                        if (e.TryGetProperty("position_livraison", out var p) && p.ValueKind == JsonValueKind.Array && p.GetArrayLength() == 2)
                        {
                            x = p[0].TryGetInt32(out int px) ? px : 0;
                            y = p[1].TryGetInt32(out int py) ? py : 0;
                        }
                        var zones = new List<string>();
                        if (e.TryGetProperty("zones", out var z) && z.ValueKind == JsonValueKind.Array)
                            foreach (var n in z.EnumerateArray())
                                if (n.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(n.GetString())) zones.Add(n.GetString()!);
                        var cartes = new List<CarteAvis>();
                        if (e.TryGetProperty("cartes", out var c) && c.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var k in c.EnumerateArray())
                            {
                                if (k.ValueKind == JsonValueKind.Number && k.TryGetInt64(out long seule)) cartes.Add(new CarteAvis(seule, 0, 0));
                                else if (k.ValueKind == JsonValueKind.Array && k.GetArrayLength() >= 1 && k[0].TryGetInt64(out long id))
                                    cartes.Add(new CarteAvis(id,
                                        k.GetArrayLength() > 1 && k[1].TryGetInt32(out int cx) ? cx : 0,
                                        k.GetArrayLength() > 2 && k[2].TryGetInt32(out int cy) ? cy : 0));
                            }
                        }
                        avis.Add(new Avis(quete, monstre, Texte(e, "nom"), Entier(e, "niveau"), capture, livraison,
                            Long(e, "carte_livraison"), x, y, zones, cartes));
                    }
                }
                var affiches = new List<AfficheAvis>();
                if (racine.TryGetProperty("affiches", out var aff) && aff.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in aff.EnumerateArray())
                    {
                        long carte = Long(e, "carte");
                        int element = Entier(e, "element"), quete = Entier(e, "quete");
                        bool provisoire = e.TryGetProperty("provisoire", out var pv) && pv.ValueKind == JsonValueKind.True;
                        if (carte != 0 && element != 0 && quete != 0)
                            affiches.Add(new AfficheAvis(carte, element, quete, Entier(e, "document"), Entier(e, "x"), Entier(e, "y"), provisoire));
                    }
                }
                journal?.Invoke($"[AvisRecherche] {avis.Count} avis de recherche, {affiches.Count} affiche(s).");
                return new CatalogueAvis(avis, affiches);
            }
            catch (Exception ex)
            {
                journal?.Invoke($"[AvisRecherche] {Fichier} illisible : {ex.Message}. Aucun avis de recherche.");
                return Vide;
            }
        }

        private static int Entier(JsonElement e, string nom) => e.TryGetProperty(nom, out var v) && v.TryGetInt32(out int n) ? n : 0;
        private static long Long(JsonElement e, string nom) => e.TryGetProperty(nom, out var v) && v.TryGetInt64(out long n) ? n : 0;
        private static string Texte(JsonElement e, string nom)
            => e.TryGetProperty(nom, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    }
}
