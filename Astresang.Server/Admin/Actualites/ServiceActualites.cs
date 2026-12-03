using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Reglages;
using Astresang.Server.Securite;

namespace Astresang.Server.Admin.Actualites
{
    /// <summary>Ce qu'on rend après un geste sur une actualité.</summary>
    public sealed record ResultatActualite(bool Ok, string Message = "", Actualite? Actualite = null, string Discord = "");

    /// <summary>
    /// Les actualités et notes de mise à jour (étape DP-18, S7.8, S8.15) : <b>écrites une fois</b> dans le panel, publiées
    /// partout. Le site et le launcher lisent la version détaillée (<see cref="RoutesActualites"/>) ; Discord reçoit, à la
    /// première publication, une <b>version résumée et le lien</b> vers le site, dans le salon des annonces (secret
    /// <c>discord-annonces</c>, DP-02). L'« annonce à tous » du panel y est recopiée aussi (<see cref="AnnonceVersDiscordAsync"/>).
    ///
    /// Discord ne part que si le serveur en a le droit ici (<see cref="EnvoiDiscord.Permis"/> : coupé dans une copie d'essai) :
    /// sinon le texte prêt est gardé avec l'actu (état <see cref="EtatDiscord.NonEnvoye"/>) et dans <see cref="NonEnvoyees"/>.
    /// </summary>
    public static class ServiceActualites
    {
        /// <summary>La plus longue version écrite sur des notes de mise à jour (« V70 », « 1.4.2 »…).</summary>
        public const int VersionMax = 40;

        private static Func<DateTime> _maintenant = () => DateTime.UtcNow;
        private static Func<string, string, Task<bool>> _envoyer = EnvoiDiscord.EnvoyerAsync;
        private static Func<bool> _permis = EnvoiDiscord.Permis;

        public static MagasinActualites? Magasin { get; private set; }

        /// <summary>Ce qui serait parti sur Discord si le serveur en avait le droit ici : la preuve sans rien envoyer.</summary>
        public static List<string> NonEnvoyees { get; } = new();

        public static void Brancher(MagasinActualites? magasin) => Magasin = magasin;

        /// <summary>Pour les tests : un magasin, une heure, un faux Discord.</summary>
        internal static void PourLesTests(MagasinActualites? magasin, Func<DateTime>? maintenant = null,
                                          Func<string, string, Task<bool>>? envoyer = null, Func<bool>? permis = null)
        {
            Magasin = magasin;
            _maintenant = maintenant ?? (() => DateTime.UtcNow);
            _envoyer = envoyer ?? EnvoiDiscord.EnvoyerAsync;
            _permis = permis ?? EnvoiDiscord.Permis;
            lock (NonEnvoyees) NonEnvoyees.Clear();
        }

        private static long Reglage(string cle, long repli)
        {
            try { return ReglagesServeur.Entier(cle); }
            catch (Exception) { return repli; }
        }

        private static bool Oui(string cle, bool repli)
        {
            try { return ReglagesServeur.Booleen(cle); }
            catch (Exception) { return repli; }
        }

        private static string AdresseSite()
        {
            try { return (ReglagesServeur.Valeur(Comptes.ReglagesComptes.AdresseSite) ?? "").Trim().TrimEnd('/'); }
            catch (Exception) { return ""; }
        }

        /// <summary>Discord est-il permis ici (le serveur, puis le réglage) ?</summary>
        public static bool DiscordPermis() => _permis();

        public static int ParPage => (int)Reglage(ReglagesActualites.ParPage, 20);

        // ─── Écrire ─────────────────────────────────────────────────────────────────────────

        /// <summary>Nouveau texte (<paramref name="id"/> 0) ou correction d'un texte existant, publié ou non.</summary>
        public static ResultatActualite Ecrire(long id, string? genre, string? titre, string? resume, string? corps, string? version, string qui)
        {
            if (Magasin is not { } magasin) return new(false, TextesActualites.Fr(TextesActualites.Ferme));
            string g = GenreActualite.Normaliser(genre);
            string t = Nettoyer(titre);
            string r = (resume ?? "").Trim();
            string c = (corps ?? "").Replace("\r\n", "\n").Trim();
            string v = g == GenreActualite.Notes ? Nettoyer(version) : "";

            long titreMax = Reglage(ReglagesActualites.TitreMax, 120), resumeMax = Reglage(ReglagesActualites.ResumeMax, 280),
                 corpsMax = Reglage(ReglagesActualites.CorpsMax, 20000);
            if (t.Length == 0) return new(false, TextesActualites.Fr(TextesActualites.TitreVide));
            if (t.Length > titreMax) return new(false, TextesActualites.Fr(TextesActualites.TitreLong, titreMax));
            if (r.Length > resumeMax) return new(false, TextesActualites.Fr(TextesActualites.ResumeLong, resumeMax));
            if (c.Length == 0) return new(false, TextesActualites.Fr(TextesActualites.CorpsVide));
            if (c.Length > corpsMax) return new(false, TextesActualites.Fr(TextesActualites.CorpsLong, corpsMax));
            if (v.Length > VersionMax) return new(false, TextesActualites.Fr(TextesActualites.VersionLongue, VersionMax));

            if (id <= 0) id = magasin.Creer(g, t, r, c, v, qui, _maintenant());
            else if (!magasin.Modifier(id, g, t, r, c, v, qui, _maintenant())) return new(false, TextesActualites.Fr(TextesActualites.Absente));
            return new(true, "", magasin.Lire(id));
        }

        /// <summary>
        /// Publie sur le site et le launcher ; à la <b>première</b> publication seulement, poste le résumé et le lien sur Discord
        /// (si <paramref name="discord"/>). Une actu remise en ligne après un retrait ne repart pas sur Discord.
        /// </summary>
        public static async Task<ResultatActualite> PublierAsync(long id, string qui, bool discord)
        {
            if (Magasin is not { } magasin) return new(false, TextesActualites.Fr(TextesActualites.Ferme));
            var avant = magasin.Lire(id);
            if (avant == null) return new(false, TextesActualites.Fr(TextesActualites.Absente));
            bool premiere = avant.PublieLe == null;
            magasin.Publier(id, qui, _maintenant());

            string etat = avant.Discord;
            if (premiere && discord)
            {
                var a = magasin.Lire(id)!;
                string texte = TexteDiscord(a);
                etat = await PosterAsync(ReglagesActualites.Discord, texte);
                magasin.NoterDiscord(id, etat, texte, _maintenant());
            }
            return new(true, "", magasin.Lire(id), etat);
        }

        public static ResultatActualite Retirer(long id, string qui)
        {
            if (Magasin is not { } magasin) return new(false, TextesActualites.Fr(TextesActualites.Ferme));
            return magasin.Retirer(id, qui, _maintenant())
                ? new(true, "", magasin.Lire(id))
                : new(false, TextesActualites.Fr(TextesActualites.Absente));
        }

        /// <summary>L'annonce à tous, recopiée dans le salon des annonces du Discord (cahier 5.10, S2.2). Rend l'état de l'envoi.</summary>
        public static Task<string> AnnonceVersDiscordAsync(string texte)
            => PosterAsync(ReglagesActualites.AnnonceDiscord, TextesActualites.Fr(TextesActualites.DiscordAnnonce, texte.Trim()));

        private static async Task<string> PosterAsync(string reglage, string texte)
        {
            if (!Oui(reglage, true)) return EtatDiscord.Coupe;
            if (!_permis())
            {
                lock (NonEnvoyees) NonEnvoyees.Add(texte);
                Console.WriteLine($"[Actualités] Discord coupé ici : le message est gardé sans être envoyé ({texte.Length} caractères).");
                return EtatDiscord.NonEnvoye;
            }
            return await _envoyer(Secrets.DiscordAnnonces, texte) ? EtatDiscord.Envoye : EtatDiscord.Echec;
        }

        // ─── Le résumé ──────────────────────────────────────────────────────────────────────

        /// <summary>L'adresse de l'actu sur le site, ou vide si le réglage <c>comptes.adresse_site</c> ne la donne pas.</summary>
        public static string Lien(Actualite a)
        {
            string site = AdresseSite();
            return site.Length == 0 ? "" : $"{site}/actualites/{a.Id}";
        }

        /// <summary>
        /// Le résumé (Discord, launcher, liste du site) : celui écrit dans le panel, sinon le début du texte, sans les marques
        /// de mise en page, coupé au dernier mot qui tient.
        /// </summary>
        public static string Resume(Actualite a)
        {
            if (a.Resume.Trim().Length > 0) return a.Resume.Trim();
            int max = (int)Reglage(ReglagesActualites.ResumeMax, 280);
            var sb = new StringBuilder();
            foreach (var brute in a.Corps.Split('\n'))
            {
                string ligne = brute.Trim();
                if (ligne.Length == 0) continue;
                if (ligne.StartsWith("## ", StringComparison.Ordinal)) continue;   // un intertitre ne résume rien
                if (ligne.StartsWith("- ", StringComparison.Ordinal)) ligne = ligne[2..];
                // Deux lignes (points de liste surtout) ne se collent pas en une phrase : « · » entre elles, sauf après une ponctuation.
                if (sb.Length > 0) sb.Append(".!?…:;".Contains(sb[^1]) ? " " : " · ");
                sb.Append(ligne);
                if (sb.Length >= max) break;
            }
            string tout = sb.ToString();
            if (tout.Length <= max) return tout;
            string coupe = tout[..max];
            int espace = coupe.LastIndexOf(' ');
            if (espace > max / 2) coupe = coupe[..espace];
            return coupe.TrimEnd(' ', ',', ';', ':', '.') + TextesActualites.Fr(TextesActualites.Suite);
        }

        /// <summary>Le message Discord : titre, résumé, lien vers le site (S7.8). Personne n'est mentionné (<c>EnvoiDiscord.Corps</c>).</summary>
        public static string TexteDiscord(Actualite a)
        {
            string cle = a.Genre == GenreActualite.Notes ? TextesActualites.DiscordNotes : TextesActualites.DiscordActualite;
            string texte = TextesActualites.Fr(cle, a.Titre, Resume(a), a.Version);
            string lien = Lien(a);
            if (lien.Length > 0) texte += TextesActualites.Fr(TextesActualites.DiscordLien, lien);
            return texte;
        }

        private static string Nettoyer(string? s)
            => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        // ─── Ce que voient le panel, le site et le launcher ────────────────────────────────

        public static object VuePanel(Actualite a) => new
        {
            a.Id, a.Genre, a.Titre, a.Resume, a.Corps, a.Version, a.Etat, a.CreeLe, a.CreePar, a.ModifieLe, a.ModifiePar,
            a.PublieLe, a.PubliePar, a.Discord, a.DiscordTexte, a.DiscordLe,
            resumeFait = Resume(a), lien = Lien(a),
        };

        /// <summary>Ce qui est public : rien sur le staff qui a écrit.</summary>
        public static object VuePublique(Actualite a) => new
        {
            a.Id, a.Genre, a.Titre, resume = Resume(a), a.Corps, a.Version, publieLe = a.PublieLe, modifieLe = a.ModifieLe, lien = Lien(a),
        };

        public static List<object> Publiees(string genre, int max)
            => Magasin?.Derniers(Math.Clamp(max, 1, ParPage), true, genre).Select(VuePublique).ToList() ?? new List<object>();
    }
}
