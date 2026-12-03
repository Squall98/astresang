using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Objets;

/// <summary>
/// Le kit de départ en objet consommable (étape D1b-242, choix du responsable du projet après D1b-237) : à la création,
/// si <c>kit_depart.actif</c>, le personnage reçoit un objet « Kit de départ » ; l'utiliser donne ce que le panel a mis
/// dedans (<c>kit_depart.contenu</c>, <c>kit_depart.kamas</c>) et le consomme.
/// </summary>
/// <remarks>
/// <para>Le client ne connaît que ses objets : le kit est un objet du client que le jeu de base ne donne nulle part,
/// le « Cadeau panoplie Ankarton » 27318 (type cadeau, utilisable, aucun butin, boutique, recette, quête ni boîte ne le
/// donne : <c>developpement\D1b-242-bourses-et-kit\essais\candidats-kit.txt</c>). Son nom et sa description sont
/// remplacés par clé de texte (le sujet « client » du canal, <c>textes_du_jeu</c>, lu par le mod au démarrage du jeu).</para>
/// <para>L'objet du kit est toujours le kit, même réglage éteint : un kit déjà reçu s'ouvre encore (sinon il
/// redeviendrait le cadeau Ankarton du client). <c>kit_depart.actif</c> ne dit que s'il est donné à la création.</para>
/// <para>L'usage passe par le chemin commun (<c>ItemUseHandler</c>) : l'objet part d'abord (un double clic ne le sert pas
/// deux fois), puis le contenu est donné, et la ligne « objet.utilise » va au journal, comme les autres objets.</para>
/// </remarks>
internal sealed class KitDepart : IDeclareReglages, IDeclareEffetsUsage
{
    public const string CleActif = "kit_depart.actif";
    public const string CleObjet = "kit_depart.objet";
    public const string CleContenu = "kit_depart.contenu";
    public const string CleKamas = "kit_depart.kamas";

    /// <summary>Le « Cadeau panoplie Ankarton » du client, que le jeu de base ne donne nulle part.</summary>
    public const int ObjetParDefaut = 27318;

    /// <summary>Un effet maison, absent du client : « ouvre le kit de départ ».</summary>
    public const int Effet = 990_001;

    public static readonly IReadOnlyList<Equipment.ItemEffect> EffetsDuKit = new[] { new Equipment.ItemEffect(Effet, 0, 0, 0) };

    public IEnumerable<Reglage> Declarer()
    {
        yield return Reglage.OuiNon(CleActif, "Départ",
            "Kit de départ en objet : à la création, le personnage reçoit l'objet « Kit de départ » ; en l'utilisant, il reçoit son contenu (objets et kamas ci-dessous). Non (au départ) : pas de kit en objet, comme l'officiel.",
            false);
        yield return Reglage.Nombre(CleObjet, "Départ",
            "Numéro de l'objet du client qui sert de « Kit de départ » (départ : 27318, un cadeau que le jeu ne donne nulle part, renommé « Kit de départ »). Un kit déjà reçu s'ouvre toujours, même kit éteint.",
            ObjetParDefaut, 1, int.MaxValue);
        yield return new Reglage(CleContenu, "Départ",
            "Contenu du kit de départ : numéro d'objet x quantité, séparés par des virgules (ex. 10207x1,287x10 ; « 287 » seul vaut 1). Vide : seulement les kamas.",
            TypeReglage.Texte, "")
        {
            Verifier = v => LireContenu(v) is { } c && (c.Count > 0 || v.Trim().Length == 0) ? Ecrire(c) : null,
            Attendu = "des numéros d'objets avec leur quantité, ex. 10207x1,287x10",
        };
        yield return Reglage.Nombre(CleKamas, "Départ", "Kamas donnés en ouvrant le kit de départ (0 : aucun).",
            0, 0, 1_000_000_000);
    }

    public IEnumerable<EffetUsage> Effets()
    {
        yield return new EffetUsage(Effet, "ouvre le kit de départ",
            (e, etat, tirage) => Contenu().Count > 0 || Kamas() > 0 ? new Prevision(1) : Prevision.Rien(MessageJeu.PasLesConditions),
            AppliquerAsync);
    }

    // ─── Réglages ───────────────────────────────────────────────────────────────────────

    /// <summary>Pour les tests : des valeurs qui remplacent les réglages (clé → valeur).</summary>
    internal static Func<string, string?>? ReglagesPourTests { get; set; }

    private static string Valeur(string cle, string repli)
    {
        if (ReglagesPourTests?.Invoke(cle) is string v) return v;
        try { return ReglagesServeur.Valeur(cle); } catch { return repli; }
    }

    public static bool Actif() => Valeur(CleActif, "false").Trim().Equals("true", StringComparison.OrdinalIgnoreCase);

    public static int Objet()
        => int.TryParse(Valeur(CleObjet, ObjetParDefaut.ToString(CultureInfo.InvariantCulture)), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out int n) && n > 0 ? n : ObjetParDefaut;

    public static long Kamas()
        => long.TryParse(Valeur(CleKamas, "0"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? Math.Max(0, n) : 0;

    public static IReadOnlyList<(int Modele, int Quantite)> Contenu() => LireContenu(Valeur(CleContenu, "")) ?? new List<(int, int)>();

    /// <summary>L'objet est-il le kit de départ ?</summary>
    public static bool EstLeKit(int modele) => modele > 0 && modele == Objet();

    /// <summary>
    /// « 10207x1,287x10 » (aussi « 287 », « 287*10 », « 287 x 10 ») ; deux fois le même objet s'additionnent.
    /// Null : un morceau ne se lit pas.
    /// </summary>
    internal static List<(int Modele, int Quantite)>? LireContenu(string? texte)
    {
        var ordre = new List<int>();
        var quantites = new Dictionary<int, long>();
        foreach (string brut in (texte ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] p = brut.Replace(" ", "").Split(new[] { 'x', 'X', '*' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length is < 1 or > 2) return null;
            if (!int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out int modele) || modele <= 0) return null;
            int q = 1;
            if (p.Length == 2 && (!int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out q) || q <= 0)) return null;
            if (!quantites.ContainsKey(modele)) { ordre.Add(modele); quantites[modele] = 0; }
            quantites[modele] = Math.Min(100_000, quantites[modele] + q);
        }
        return ordre.Select(m => (m, (int)quantites[m])).ToList();
    }

    internal static string Ecrire(IEnumerable<(int Modele, int Quantite)> contenu)
        => string.Join(",", contenu.Select(c => $"{c.Modele}x{c.Quantite}"));

    // ─── À la création ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Le kit d'objets de la création (<c>depart.kit</c>), avec l'objet du kit de départ s'il est allumé et qu'il donne
    /// quelque chose. Il suit le même chemin que le trousseau : donné une fois, à la création ou à la sortie du tutoriel.
    /// </summary>
    public static IReadOnlyList<(int Gid, int Slot)> Avec(IReadOnlyList<(int Gid, int Slot)> kit)
    {
        if (!Actif() || (Contenu().Count == 0 && Kamas() <= 0)) return kit;
        int objet = Objet();
        if (kit.Any(k => k.Gid == objet)) return kit;
        return kit.Concat(new[] { (objet, Equipment.Bag) }).ToList();
    }

    // ─── À l'usage ──────────────────────────────────────────────────────────────────────

    private static async Task AppliquerAsync(ContexteUsage c, Equipment.ItemEffect e, long n)
    {
        var moi = SessionContext.State;
        int donnes = 0;
        foreach (var (modele, q) in Contenu())
        {
            if (c.Stream != null && await Handlers.WorkshopHandler.GiveAsync(c.Stream, modele, q))
            {
                c.Messages.Add(MessageJeu.ObjetObtenu(q, modele));
                donnes++;
            }
            else Console.WriteLine($"[Objets] Kit de départ : l'objet {modele} (x{q}) n'a pas pu être donné (modèle inconnu ?).");
        }
        long kamas = Kamas();
        if (kamas > 0) await EffetKamas.DonnerKamasAsync(c, kamas);
        Console.WriteLine($"[Objets] {moi.CharacterName} ouvre le kit de départ ({c.Objet.Template}) : {donnes} sorte(s) d'objets, {kamas} kamas.");
    }

    // ─── Le nom dans le jeu ─────────────────────────────────────────────────────────────

    private static readonly (string Fr, string Es, string En) Nom = ("Kit de départ", "Kit de inicio", "Starter kit");
    private static readonly (string Fr, string Es, string En) Description = (
        "Un coffret offert aux nouveaux aventuriers. Utilisez-le pour recevoir son contenu.",
        "Un cofre ofrecido a los nuevos aventureros. Úsalo para recibir su contenido.",
        "A box given to new adventurers. Use it to receive its contents.");

    /// <summary>Pour les tests : les clés de texte (nom, description) d'un modèle, sans base.</summary>
    internal static Func<int, (long Nom, long Description)?>? ClesPourTests { get; set; }

    /// <summary>
    /// Ajoute au JSON du sujet « client » le nom et la description du kit, par leurs clés de texte (celles du modèle du
    /// client). Le JSON tel quel si l'objet n'a pas de clé lisible.
    /// </summary>
    public static string AvecTextes(string json)
    {
        try
        {
            var cles = ClesPourTests != null ? ClesPourTests(Objet()) : ClesDuModele(Objet());
            if (cles is not (long nom, long description) || JsonNode.Parse(json) is not JsonObject racine) return json;
            if (racine["textes_du_jeu"] is not JsonObject textes)
            {
                textes = new JsonObject();
                racine["textes_du_jeu"] = textes;
            }
            static JsonObject Langues((string Fr, string Es, string En) t) => new() { ["fr"] = t.Fr, ["es"] = t.Es, ["en"] = t.En };
            if (nom > 0) textes[nom.ToString(CultureInfo.InvariantCulture)] = Langues(Nom);
            if (description > 0) textes[description.ToString(CultureInfo.InvariantCulture)] = Langues(Description);
            return racine.ToJsonString();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            return json;
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, (long, long)?> ClesConnues = new();

    private static (long Nom, long Description)? ClesDuModele(int modele) => ClesConnues.GetOrAdd(modele, m =>
    {
        try
        {
            using var cx = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
            cx.Open();
            using var q = cx.CreateCommand();
            q.CommandText = "SELECT Data FROM ItemTemplates WHERE Id = $id;";
            q.Parameters.AddWithValue("$id", m);
            if (q.ExecuteScalar() is not string data || data.Length == 0) return null;
            var d = JsonNode.Parse(data);
            long nom = d?["nameId"]?.GetValue<long>() ?? 0, description = d?["descriptionId"]?.GetValue<long>() ?? 0;
            return nom > 0 ? (nom, description) : null;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Objets] Kit de départ : le modèle {m} est illisible ({ex.Message}).");
            return null;
        }
    });
}
