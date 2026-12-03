using System;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.DiscordDuJeu
{
    /// <summary>
    /// Le lien Discord ↔ compte vu de l'espace joueur du site (étape DP-48, décision 2.7), derrière la session du site
    /// (<c>/site/v1/…</c>, branché par une ligne dans <c>Comptes\RoutesSite.cs</c>) :
    /// <list type="bullet">
    /// <item><c>GET discord</c> : le compte est-il lié ? (fin de l'identifiant Discord seulement, date du lien) ;</item>
    /// <item><c>POST discord/code</c> : un code neuf à usage unique, valable <c>discord_bot.minutes_code</c>, à taper avec
    /// <c>/lier</c> sur Discord ; les codes précédents de ce compte tombent ;</item>
    /// <item><c>POST discord/retirer</c> : retire le lien de ce compte.</item>
    /// </list>
    /// Sans le module <c>DiscordBot</c> (coupé ou pas démarré), tout répond 503 « liens ».
    /// </summary>
    public static class RoutesLienSite
    {
        public const string Racine = "discord";

        /// <summary>Pour les tests : un autre magasin (null : celui du module).</summary>
        internal static Func<MagasinLiensDiscord?>? MagasinForce { get; set; }

        public static bool Concerne(string chemin) => chemin == Racine || chemin.StartsWith(Racine + "/", StringComparison.Ordinal);

        private static MagasinLiensDiscord? Magasin() => MagasinForce != null ? MagasinForce() : ModuleDiscord.Liens;

        private static ReponseAdmin Erreur(int code, string motif, string cle) => ReponseAdmin.Erreur(code, motif, TextesDiscord.Get("fr", cle));

        public static ReponseAdmin Repondre(long compte, string methode, string chemin)
        {
            int minutes = (int)Math.Max(1, ReglagesServeur.Entier(ReglagesDiscord.MinutesCode));
            if (Magasin() is not { } liens)
            {
                if (methode == "GET" && chemin == Racine)
                    return ReponseAdmin.Bien(new { ouvert = false, lie = false, discordFin = "", minutes });
                return Erreur(503, "liens", TextesDiscord.LiensFermes);
            }
            try
            {
                switch (methode + " " + chemin)
                {
                    case "GET discord":
                        {
                            string? id = liens.Discord(compte);
                            return ReponseAdmin.Bien(new { ouvert = true, lie = id != null, discordFin = Fin(id), minutes });
                        }
                    case "POST discord/code":
                        {
                            string code = liens.CreerCode(compte, minutes);
                            Console.WriteLine($"[Discord] Code de liaison fabriqué pour le compte {compte} (site).");
                            return ReponseAdmin.Bien(new { bien = true, code, minutes, lie = liens.Discord(compte) != null });
                        }
                    case "POST discord/retirer":
                        {
                            string? id = liens.Discord(compte);
                            if (id == null || !liens.Retirer(id)) return Erreur(404, "lien", TextesDiscord.SiteAucunLien);
                            Console.WriteLine($"[Discord] Compte {compte} délié de Discord (site).");
                            return ReponseAdmin.Bien(new { bien = true, message = TextesDiscord.Get("fr", TextesDiscord.Delie) });
                        }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Discord] Site {methode} {chemin} : {ex.Message}");
                return Erreur(500, "interne", TextesDiscord.Interne);
            }
            return Erreur(404, "route", TextesDiscord.RouteAbsente);
        }

        /// <summary>Les 4 derniers chiffres de l'identifiant Discord : de quoi reconnaître son compte sans tout montrer.</summary>
        internal static string Fin(string? id) => id is { Length: > 4 } ? id[^4..] : "";
    }
}
