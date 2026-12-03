using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;

namespace Astresang.Server.Identite
{
    /// <summary>
    /// Astresang (étape D1a-21) : l'identité du serveur, servie au mod par HAAPI.
    /// </summary>
    /// <remarks>
    /// <c>GET /astresang/identite.json</c> : titre de la fenêtre, liste des serveurs (nom,
    /// description, illustration de chaque id), textes de l'infobulle d'état, monnaie, noms des
    /// marchands, astuces de chargement. <c>GET /astresang/icone.ico</c> : l'icône de la fenêtre.
    /// C'est la seule source : le mod n'a plus de nom en dur [S3.8, VJ.8]. Les noms viennent des
    /// réglages (<see cref="ReglagesIdentite"/>), les longs textes de <c>datos/identite/textes.json</c>
    /// (relu dès qu'il change, sans redémarrer), les marchands de <c>datos/vendedores_astresang.json</c>
    /// (le même fichier qui les regroupe, <see cref="Vendors"/>).
    /// Le texte du client se remplace par clé (règle 7 d'AGENTS.md) : chaque texte servi porte
    /// la clé qu'il remplace quand elle existe.
    /// </remarks>
    internal static class IdentiteServie
    {
        internal const string Chemin = "/astresang/identite.json";
        internal const string CheminIcone = "/astresang/icone.ico";

        /// <summary>L'objet de la monnaie maison (ex-« Minuscule pièce onirique ») et ses clés de texte.</summary>
        internal const int ObjetMonnaie = 20440, CleNomMonnaie = 777279, CleDescriptionMonnaie = 777280;

        internal static string Dossier => Path.Combine(Astresang.Launcher.Paths.Root, "datos", "identite");

        /// <summary>Le JSON servi au mod.</summary>
        internal static string Json() => Construire(Textes.Lire(Path.Combine(Dossier, "textes.json")),
            DatabaseManager.GetServers().Select(s => (s.Id, s.Name)), MarchandsDuFichier())
            .ToJsonString(new JsonSerializerOptions { WriteIndented = false });

        /// <summary>L'icône de la fenêtre, ou null s'il n'y en a pas.</summary>
        internal static byte[]? Icone()
        {
            string chemin = Path.Combine(Dossier, "icone.ico");
            return File.Exists(chemin) ? File.ReadAllBytes(chemin) : null;
        }

        private static IEnumerable<(int Cle, string Nom)> MarchandsDuFichier()
            => Vendors.All.Where(m => m.NameId != 0 && m.Name.Length > 0).Select(m => (m.NameId, m.Name));

        /// <summary>Construit l'identité ; à part pour les tests (sans base ni fichiers).</summary>
        internal static JsonObject Construire(Textes textes, IEnumerable<(int Id, string Nom)> serveursDeLaBase,
                                              IEnumerable<(int Cle, string Nom)> marchands)
        {
            int officiel = (int)ReglagesServeur.Entier("identite.officiel.id");
            int beta = (int)ReglagesServeur.Entier("identite.beta.id");
            bool monnaieMaison = ReglagesServeur.Booleen("identite.monnaie_maison.active");

            var serveurs = new JsonArray
            {
                Serveur(officiel, "officiel", ReglagesServeur.Valeur("identite.officiel.nom"),
                        textes.Fr("serveur.officiel.description"), ReglagesServeur.Valeur("identite.officiel.illustration")),
                Serveur(beta, "beta", ReglagesServeur.Valeur("identite.beta.nom"),
                        textes.Fr("serveur.beta.description"), ReglagesServeur.Valeur("identite.beta.illustration")),
            };
            // Un autre serveur de la base garde son nom, avec une description à nous : sans elle,
            // le client n'a rien à montrer pour 22 des ids connus (290-295, 350-355, 909-918, VJ.8).
            foreach (var (id, nom) in serveursDeLaBase)
                if (id != officiel && id != beta)
                    serveurs.Add(Serveur(id, "autre", nom, textes.Fr("serveur.autre.description"), null));

            var etats = new JsonObject();
            foreach (string etat in new[] { "1", "2" }) // 0 (ouvert) : le client dit déjà « En ligne »
                etats[etat] = textes.Fr("serveur.etat." + etat);

            var monnaie = new JsonObject
            {
                ["active"] = monnaieMaison,
                ["objet"] = ObjetMonnaie,
                ["cle_nom"] = CleNomMonnaie,
                ["nom"] = ReglagesServeur.Valeur("identite.monnaie.nom"),
                ["cle_description"] = CleDescriptionMonnaie,
                ["description"] = textes.Fr("monnaie.description"),
            };

            var lesMarchands = new JsonArray();
            foreach (var (cle, nom) in marchands)
                lesMarchands.Add(new JsonObject { ["cle"] = cle, ["nom"] = nom });

            var moments = new HashSet<string>(ReglagesServeur.Valeur("identite.astuces.moments")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                StringComparer.OrdinalIgnoreCase);
            var astuces = new JsonArray();
            foreach (var (_, texte, des) in textes.Astuces())
                if (moments.Contains(des)) astuces.Add(texte);

            return new JsonObject
            {
                ["format"] = "astresang-identite/1",
                ["fenetre"] = new JsonObject
                {
                    ["titre"] = ReglagesServeur.Valeur("identite.fenetre.titre"),
                    ["icone"] = CheminIcone,
                },
                ["serveurs"] = serveurs,
                ["etats"] = etats,
                ["monnaie"] = monnaie,
                ["marchands"] = lesMarchands,
                ["astuces"] = astuces,
            };
        }

        private static JsonObject Serveur(int id, string role, string nom, string description, string? illustration)
        {
            var serveur = new JsonObject
            {
                ["id"] = id,
                ["role"] = role,
                ["nom"] = nom,
                ["description"] = description,
            };
            if (!string.IsNullOrEmpty(illustration)) serveur["illustration"] = illustration;
            return serveur;
        }

        /// <summary>
        /// Les textes de <c>datos/identite/textes.json</c> (format <c>astresang-textes/1</c>, D1a-09),
        /// relus quand le fichier change.
        /// </summary>
        internal sealed class Textes
        {
            private readonly JsonObject _textes;

            private Textes(JsonObject textes) => _textes = textes;

            private static readonly object _verrou = new();
            private static (string Chemin, DateTime Date, Textes Textes)? _cache;

            internal static Textes Depuis(string json)
            {
                var racine = JsonNode.Parse(json) as JsonObject
                    ?? throw new InvalidDataException("textes.json : un objet JSON est attendu.");
                return new Textes(racine["textes"] as JsonObject ?? new JsonObject());
            }

            internal static Textes Lire(string chemin)
            {
                lock (_verrou)
                {
                    DateTime date = File.Exists(chemin) ? File.GetLastWriteTimeUtc(chemin) : DateTime.MinValue;
                    if (_cache is { } c && c.Chemin == chemin && c.Date == date) return c.Textes;
                    var textes = date == DateTime.MinValue ? new Textes(new JsonObject()) : Depuis(File.ReadAllText(chemin));
                    if (date == DateTime.MinValue)
                        Console.WriteLine($"[Identité] {chemin} absent : textes vides.");
                    _cache = (chemin, date, textes);
                    return textes;
                }
            }

            /// <summary>Le texte français d'une clé, ou une chaîne vide.</summary>
            internal string Fr(string cle) => (_textes[cle] as JsonObject)?["fr"]?.GetValue<string>() ?? "";

            /// <summary>Les astuces, dans l'ordre du fichier : clé, texte, moment où elle devient vraie.</summary>
            internal IEnumerable<(string Cle, string Texte, string Des)> Astuces()
            {
                foreach (var (cle, noeud) in _textes)
                {
                    if (!cle.StartsWith("astuce.", StringComparison.Ordinal) || noeud is not JsonObject astuce) continue;
                    string texte = astuce["fr"]?.GetValue<string>() ?? "";
                    if (texte.Length > 0) yield return (cle, texte, astuce["des"]?.GetValue<string>() ?? "");
                }
            }
        }
    }
}
