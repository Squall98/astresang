using System.Net;
using System.Text;
using System.Text.Json;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Forge;

/// <summary>
/// La forge lisible dans la vraie fenêtre (étape D1b-26) : ce que le mod du jeu
/// (<c>AstresangFix\Astresang\ForgeLisible\</c>) lit et coche, sur le port HAAPI de la copie.
/// <list type="bullet">
/// <item><c>GET /astresang/forge/vue.json</c> : la <see cref="VueForge.Vue"/> de l'objet posé sur la table du joueur ;</item>
/// <item><c>POST /astresang/forge/cases?reliquat=oui|non&amp;arret=oui|non&amp;poids=oui|non</c> : les cases de la fenêtre
/// (les mêmes que <c>.forge reliquat</c> et <c>.forge arret</c> ; <c>poids</c> : le mode avancé, D1b-64), puis la vue.</item>
/// </list>
/// </summary>
/// <remarks>
/// Contrairement au canal du mod (<c>CanalMod</c>, rien de privé), c'est la forge d'UN joueur : il faut
/// la clé de son compte (en-tête <c>apikey</c> ou <c>Authorization: Bearer</c> : le jeton de jeu que le
/// launcher donne au jeu par le Zaap, inscrit par <c>ClientLaunchRegistry.RegisterToken</c>), et son personnage dans le monde. Sans clé connue : 401 ; sans personnage : 404.
/// Rien ne s'écrit sur l'objet : la vue relit son état (ligne annoncée comprise) sans le changer.
/// Journal : « [Forge] Fenêtre : … » au premier appel de chaque compte.
/// </remarks>
public static class ForgeMod
{
    public const string Prefixe = "/astresang/forge/";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly HashSet<long> Annonces = new();

    /// <summary>Sert une requête du mod si elle est pour la forge ; faux sinon (le HAAPI continue).</summary>
    public static async Task<bool> ServirAsync(HttpListenerRequest req, string path, HttpListenerResponse resp)
    {
        if (!path.StartsWith(Prefixe, StringComparison.Ordinal)) return false;
        int code; string corps;
        try
        {
            long compte = Compte(req.Headers["apikey"], req.Headers["Authorization"]);
            (code, corps) = await RepondreAsync(compte, req.HttpMethod, path.Substring(Prefixe.Length), req.QueryString["reliquat"], req.QueryString["arret"], req.QueryString["poids"]);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Forge] Fenêtre : {ex.Message}");
            (code, corps) = (500, "{}");
        }
        byte[] octets = Encoding.UTF8.GetBytes(corps);
        resp.StatusCode = code;
        resp.ContentType = "application/json; charset=utf-8";
        resp.ContentLength64 = octets.Length;
        await resp.OutputStream.WriteAsync(octets);
        resp.OutputStream.Close();
        return true;
    }

    /// <summary>Le compte d'une clé du HAAPI (0 : inconnue).</summary>
    public static long Compte(string? apikey, string? authorization)
    {
        foreach (string? brut in new[] { apikey, authorization })
        {
            string cle = brut?.Trim() ?? "";
            if (cle.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) cle = cle.Substring(7).Trim();
            if (cle.Length == 0) continue;
            long compte = ClientLaunchRegistry.ResolveToken(cle);
            if (compte > 0) return compte;
        }
        return 0;
    }

    /// <summary>La réponse pour ce compte : code HTTP et JSON.</summary>
    public static async Task<(int Code, string Json)> RepondreAsync(long compte, string methode, string action, string? reliquat, string? arret, string? poids = null)
    {
        if (compte <= 0) return (401, "{\"erreur\":\"cle\"}");
        bool cases = action == "cases";
        if (!(action == "vue.json" && methode == "GET") && !(cases && methode == "POST")) return (404, "{\"erreur\":\"action\"}");
        if (!ForgeServeur.Active) return (200, Ecrire(VueForge.Vue.Fermee));

        var session = SessionRegistry.InWorld().FirstOrDefault(s => s.AccountId == compte);
        if (session == null) return (404, "{\"erreur\":\"personnage\"}");
        if (!await session.UnoCadaVez.WaitAsync(TimeSpan.FromSeconds(2))) return (503, "{\"erreur\":\"occupe\"}");
        try
        {
            using (SessionContext.Push(session))
            {
                if (cases)
                    ForgeServeur.Cocher(session.State.CharacterId, reliquat: OuiNon(reliquat), arret: OuiNon(arret), poids: OuiNon(poids));
                lock (Annonces)
                    if (Annonces.Add(compte)) Console.WriteLine($"[Forge] Fenêtre : le mod de {session.State.CharacterName} lit la forge.");
                return (200, Ecrire(VueActuelle()));
            }
        }
        finally { session.UnoCadaVez.Release(); }
    }

    /// <summary>La vue de l'objet sur la table du joueur de la session courante.</summary>
    internal static VueForge.Vue VueActuelle()
    {
        var objet = WorkshopHandler.ObjetSurLaTable();
        var modele = objet == null ? null : Forgemagic.TemplateOf(objet.Template);
        var opt = ForgeServeur.OptionsActuelles();
        bool avance = ForgeServeur.CasesDe(SessionContext.State.CharacterId).Poids;
        if (objet == null || modele == null) return VueForge.Vue.Fermee with { UtiliserReliquat = opt.UtiliserReliquat, Arret = opt.ArretSiBaisse, Avance = avance };
        // Le sac du forgemage (le stabilisant et les orbes sont les siens, même sur l'objet d'un client).
        static int DansLeSac(int gid) => Equipment.All.Where(i => i.Template == gid && i.Position == Equipment.Bag).Sum(i => i.Quantity);
        GarderLaLigneAnnoncee(modele, objet, new HasardSysteme());
        return VueForge.De(modele, objet.Effects, new HasardSysteme(), opt, DansLeSac, avance);
    }

    /// <summary>
    /// Un objet arrivé sur la table sans état de forge (objet d'un client en commande, forge lisible allumée
    /// après coup) le reçoit à la première lecture de la vue, comme à la pose (étape D1b-129, INV-335) : sans
    /// lui, chaque relecture tirait une autre ligne annoncée, qu'on pouvait donc choisir en rouvrant la vue.
    /// </summary>
    internal static bool GarderLaLigneAnnoncee(Forgemagic.Template modele, Equipment.Item objet, IHasard hasard)
    {
        var prepare = ForgeServeur.Preparer(modele, objet.Effects, hasard);
        if (prepare == null) return false;
        var commande = SessionContext.State.Workshop?.Commission;
        var proprietaire = commande == null ? SessionContext.Current : SessionRegistry.FindByCharacter(commande.CustomerId);
        return proprietaire != null && CommissionHandler.As(proprietaire, () => Equipment.Rewrite(objet, objet.Quantity, prepare));
    }

    public static string Ecrire(VueForge.Vue vue) => JsonSerializer.Serialize(vue, Json);

    private static bool? OuiNon(string? mot) => mot?.Trim().ToLowerInvariant() switch
    {
        "oui" or "1" or "on" or "true" => true,
        "non" or "0" or "off" or "false" => false,
        _ => null,
    };
}
