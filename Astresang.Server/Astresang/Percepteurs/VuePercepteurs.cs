using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Percepteurs
{
    /// <summary>
    /// L'onglet Percepteurs de la fenêtre de guilde (étape D1b-221, DV.168) : ce que le mod du jeu
    /// (<c>AstresangFix\Astresang\OngletPercepteurs.cs</c>) affiche, déjà écrit dans la langue du joueur. Le mod
    /// ne fait que dessiner : liste (zone, position, objets, pods, kamas, XP, état « attaqué ») et un bouton
    /// « Défendre » sur celui qui attend de l'aide.
    /// </summary>
    public sealed record VuePercepteurs
    {
        public sealed record Ligne
        {
            public long Id { get; init; }
            public string Zone { get; init; } = "";
            public string Position { get; init; } = "";
            public long Carte { get; init; }
            public string Detail { get; init; } = "";
            public string Etat { get; init; } = "";
            public bool Attaque { get; init; }
            public bool PeutDefendre { get; init; }
        }

        public bool Guilde { get; init; }
        public string Titre { get; init; } = "";
        public string Onglet { get; init; } = "";
        public string Resume { get; init; } = "";
        public string Vide { get; init; } = "";
        public string Defendre { get; init; } = "";
        public string Fermer { get; init; } = "";
        /// <summary>La réponse au dernier « Défendre » (vide sinon).</summary>
        public string Message { get; init; } = "";
        public List<Ligne> Lignes { get; init; } = new();

        /// <summary>Ce que le mod sait d'un percepteur, tout calculé d'avance (testé sans base).</summary>
        public readonly record struct Entree(Percepteur P, string Zone, int? X, int? Y, int Objets, int Charge,
                                             bool EnAttaque, bool EnCombat, int SecondesRestantes);

        /// <summary>La vue d'une guilde (null : le joueur n'a pas de guilde).</summary>
        public static VuePercepteurs De(string? langue, ReglesPercepteurs? r, IReadOnlyList<Entree>? entrees, string message = "")
        {
            string T(string cle, params object[] v) => TextesPercepteurs.Get(langue, cle, v);
            var vue = new VuePercepteurs
            {
                Guilde = r != null,
                Titre = T("vue_titre"),
                Onglet = T("vue_onglet"),
                Defendre = T("vue_defendre"),
                Fermer = T("vue_fermer"),
                Message = message ?? "",
            };
            if (r == null) return vue with { Vide = T("vue_sans_guilde") };
            var liste = entrees ?? Array.Empty<Entree>();
            var lignes = liste.OrderByDescending(e => e.EnAttaque).ThenBy(e => e.Zone, StringComparer.CurrentCulture)
                .Select(e => new Ligne
                {
                    Id = e.P.Id,
                    Zone = e.Zone,
                    Position = e.X is int x && e.Y is int y ? $"[{x},{y}]" : "",
                    Carte = e.P.Carte,
                    Detail = T("vue_ligne", e.Objets, e.Charge, r.Pods, e.P.Kamas, e.P.Xp),
                    Etat = e.EnCombat ? T("vue_combat") : e.EnAttaque ? T("vue_attente", Math.Max(0, e.SecondesRestantes)) : T("vue_calme"),
                    Attaque = e.EnAttaque,
                    PeutDefendre = e.EnAttaque,
                }).ToList();
            return vue with
            {
                Resume = T("vue_resume", liste.Count, r.MaxParGuilde, r.Pods, r.Prospection, r.Sagesse),
                Vide = liste.Count == 0 ? T("vue_vide") : "",
                Lignes = lignes,
            };
        }

        /// <summary>La vue du personnage de cette session (base, cartes, attaques du moment).</summary>
        internal static VuePercepteurs Actuelle(long personnage, string? langue, string message = "")
        {
            var guilde = GuildStore.GuildOf(personnage);
            if (guilde == null) return De(langue, null, null, message);
            var r = BoostsPercepteurs.PourNiveau(Math.Max(1, guilde.Level));
            var entrees = new List<Entree>();
            foreach (var p in MagasinPercepteurs.DeLaGuilde(guilde.Id))
            {
                var objets = MagasinPercepteurs.Objets(p.Id);
                var pos = MapManager.GetMapInfo(p.Carte);
                var a = AttaquesPercepteurs.AttaqueDe(p.Id);
                int reste = a == null ? 0 : (int)Math.Ceiling((a.FinAttente - DateTime.UtcNow).TotalSeconds);
                entrees.Add(new Entree(p, DatabaseManager.GetSubAreaName(p.SousZone, langue), pos?.PosX, pos?.PosY,
                    objets.Values.Sum(), CollectePercepteurs.Charge(objets, DatabaseManager.GetItemRealWeight),
                    a != null, a != null && a.Combat != 0, reste));
            }
            return De(langue, r, entrees, message);
        }
    }

    /// <summary>
    /// Les routes du mod pour l'onglet Percepteurs, sur le port HAAPI de la copie (comme la forge lisible,
    /// <c>Astresang\Forge\ForgeMod.cs</c>) :
    /// <list type="bullet">
    /// <item><c>GET /astresang/percepteurs/vue.json</c> : la <see cref="VuePercepteurs"/> de la guilde du joueur ;</item>
    /// <item><c>POST /astresang/percepteurs/defendre?id=N</c> : le bouton « Défendre » (comme <c>.percepteur defendre</c>),
    /// la réponse au chat du jeu et dans <c>message</c>, puis la vue.</item>
    /// </list>
    /// Il faut la clé du compte (le jeton de jeu, en-tête <c>apikey</c>) et son personnage dans le monde :
    /// 401 sans clé connue, 404 sans personnage. Journal : « [Percepteurs] Onglet : … ».
    /// </summary>
    public static class PercepteursMod
    {
        public const string Prefixe = "/astresang/percepteurs/";

        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        private static readonly HashSet<long> Annonces = new();

        public static async Task<bool> ServirAsync(HttpListenerRequest req, string path, HttpListenerResponse resp)
        {
            if (!path.StartsWith(Prefixe, StringComparison.Ordinal)) return false;
            int code; string corps;
            try
            {
                long compte = Forge.ForgeMod.Compte(req.Headers["apikey"], req.Headers["Authorization"]);
                long.TryParse(req.QueryString["id"], NumberStyles.Integer, CultureInfo.InvariantCulture, out long id);
                (code, corps) = await RepondreAsync(compte, req.HttpMethod, path.Substring(Prefixe.Length), id);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Percepteurs] Onglet : {ex.Message}");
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

        public static async Task<(int Code, string Json)> RepondreAsync(long compte, string methode, string action, long id)
        {
            if (compte <= 0) return (401, "{\"erreur\":\"cle\"}");
            bool defendre = action == "defendre";
            if (!(action == "vue.json" && methode == "GET") && !(defendre && methode == "POST")) return (404, "{\"erreur\":\"action\"}");
            var session = SessionRegistry.InWorld().FirstOrDefault(s => s.AccountId == compte);
            if (session == null) return (404, "{\"erreur\":\"personnage\"}");
            if (!await session.UnoCadaVez.WaitAsync(TimeSpan.FromSeconds(2))) return (503, "{\"erreur\":\"occupe\"}");
            try
            {
                using (SessionContext.Push(session))
                {
                    string langue = session.State.Language;
                    string message = "";
                    if (defendre)
                    {
                        message = await AttaquesPercepteurs.DefendreAsync(session, id);
                        if (!string.IsNullOrEmpty(message))
                            await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(message)));
                        Console.WriteLine($"[Percepteurs] Onglet : {session.State.CharacterName} clique « Défendre » sur le percepteur {id}.");
                    }
                    lock (Annonces)
                        if (Annonces.Add(compte)) Console.WriteLine($"[Percepteurs] Onglet : le mod de {session.State.CharacterName} lit ses percepteurs.");
                    return (200, Ecrire(VuePercepteurs.Actuelle(session.CharacterId, langue, message)));
                }
            }
            finally { session.UnoCadaVez.Release(); }
        }

        public static string Ecrire(VuePercepteurs vue) => JsonSerializer.Serialize(vue, Json);
    }
}
