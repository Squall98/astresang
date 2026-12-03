using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.ChatDuJeu
{
    /// <summary>
    /// Les routes <c>/admin/v1/chat/…</c> (cahier 5.7) :
    /// <c>resume</c> et <c>messages</c> (les canaux) avec « Consulter les comptes » ; <c>prives</c> avec
    /// « Lire les messages privés », et chaque lecture est un geste noté au journal du staff. Les listes
    /// (liens, mots, anti-flood, copie Discord) sont des réglages : elles passent par <c>PUT reglages</c>.
    /// </summary>
    internal sealed class RoutesChat
    {
        public const string DroitLire = "comptes.consulter";
        public const string DroitPrives = "messages.lire_prives";

        private readonly ApiAdmin _api;

        public RoutesChat(ApiAdmin api) => _api = api;

        private static Dictionary<string, string> Requete(string texte)
        {
            var valeurs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string morceau in (texte ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = morceau.Split('=', 2);
                if (kv.Length == 2) valeurs[kv[0]] = Uri.UnescapeDataString(kv[1].Replace('+', ' ')).Trim();
            }
            return valeurs;
        }

        private static string T(Dictionary<string, string> q, string nom) => q.TryGetValue(nom, out var v) ? v : "";
        private static long N(Dictionary<string, string> q, string nom) => long.TryParse(T(q, nom), out long n) ? n : 0;

        private static ReponseAdmin Absent() => ReponseAdmin.Erreur(503, "chat", "Le journal du chat n'est pas ouvert sur ce serveur.");

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            string quoi = m.Length > 1 ? m[1] : "";
            if (m.Length != 2) return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
            if (methode != "GET") return ApiAdmin.MauvaiseMethode();
            var q = Requete(d.Requete);

            switch (quoi)
            {
                case "resume":
                    return _api.Lecture(d, DroitLire, _ => Resume());

                case "messages":
                    return _api.Lecture(d, DroitLire, _ => ServiceChat.Magasin is { } mag
                        ? ReponseAdmin.Bien(new { lignes = mag.Chercher(Filtre(q, prives: false)) })
                        : Absent());

                case "prives":
                {
                    var filtre = Filtre(q, prives: true);
                    // Chaque lecture des messages privés est notée, avec ce qui a été cherché [C8, S2.9].
                    string cible = filtre.Compte > 0 ? "compte " + filtre.Compte : filtre.Nom;
                    return await _api.GesteAsync(d, DroitPrives, "chat.lire_prives", cible,
                        new { filtre.Compte, filtre.Nom, filtre.Texte, filtre.Depuis, filtre.Jusqua, filtre.Avant },
                        (_, _) => Task.FromResult(ServiceChat.Magasin is { } mag
                            ? ReponseAdmin.Bien(new { lignes = mag.Chercher(filtre) })
                            : Absent()));
                }

                default:
                    return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
            }
        }

        private static FiltreLignesChat Filtre(Dictionary<string, string> q, bool prives)
        {
            int? canal = int.TryParse(T(q, "canal"), out int c) ? c : null;
            return new FiltreLignesChat(prives, canal, N(q, "compte"), T(q, "nom"), T(q, "texte"), T(q, "etat"),
                T(q, "depuis"), T(q, "jusqua"), N(q, "avant"), (int)Math.Clamp(N(q, "combien") is var n && n > 0 ? n : 100, 1, 500));
        }

        /// <summary>Ce que montre le haut de la page : les chiffres du jour, la copie Discord et les réglages du chat.</summary>
        private static ReponseAdmin Resume()
        {
            var mag = ServiceChat.Magasin;
            var copie = ServiceChat.Copie;
            string depuis = MagasinChat.Date(DateTime.UtcNow.AddHours(-24));
            var reglages = new[]
            {
                ReglagesChat.FloodMessages, ReglagesChat.FloodSecondes, ReglagesChat.FloodPaliers, ReglagesChat.FloodOubliHeures,
                ReglagesChat.LiensBloques, ReglagesChat.LiensAutorises, ReglagesChat.LiensStaff,
                ReglagesChat.FiltreActif, ReglagesChat.FiltreAction, ReglagesChat.FiltreMots,
                ReglagesChat.Alertes, ReglagesChat.AlertesMinutes, ReglagesChat.CanauxServeur,
                ReglagesChat.DiscordCopie, ReglagesChat.DiscordCanaux, ReglagesChat.DiscordSecondes,
            }.ToDictionary(k => k, k => ReglagesServeur.Valeur(k));

            return ReponseAdmin.Bien(new
            {
                ouvert = mag != null,
                lignes = mag?.Compter() ?? 0,
                jour = mag?.CompterEtats(depuis) ?? new Dictionary<string, long>(),
                discord = new
                {
                    permis = JournalDuStaff.EnvoiDiscord.Permis(),
                    staffEnAttente = copie?.EnAttente(DestinationCopie.Staff) ?? 0,
                    publicEnAttente = copie?.EnAttente(DestinationCopie.Public) ?? 0,
                    envoyees = copie?.Envoyees ?? 0,
                    perdues = copie?.Perdues ?? 0,
                    nonEnvoyees = copie?.NonEnvoyees.TakeLast(10).ToList() ?? new List<string>(),
                },
                reglages,
                canaux = new[] { 0, 5, 6 }.Select(n => new { canal = n, nom = CanauxChat.Nom(n) }),
            });
        }
    }
}
