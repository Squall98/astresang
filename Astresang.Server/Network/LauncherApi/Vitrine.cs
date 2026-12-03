using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Admin.OuvertureDuServeur;
using Astresang.Server.Ajouts.Mondes;
using Astresang.Server.Reglages;

namespace Astresang.Server.Network
{
    /// <summary>
    /// La vitrine du launcher (étape DL-07) : <c>GET /api/lanceur/vitrine</c>, sans jeton, ce que l'accueil du
    /// launcher montre à tous [5.4, S8.15] : le serveur répond, son ouverture (fermé, bêta, ouvert), la maintenance
    /// du monde officiel et son message, le nombre de joueurs en jeu (réglable : caché), et le redémarrage prévu
    /// (compte à rebours en secondes). Rien sur un compte ni sur le staff : la route est publique.
    ///
    /// Le launcher sonde cette route à son rythme et ne gèle jamais : serveur muet, il dit « hors ligne ».
    /// Le serveur, lui, ne lit rien de lourd : des réglages en mémoire et la liste des sessions en jeu.
    /// </summary>
    public static class Vitrine
    {
        /// <summary>La route, sous <c>/api/lanceur/</c>.</summary>
        public const string Route = "vitrine";

        /// <summary>Pour les tests : l'état sans serveur (null = le vrai serveur).</summary>
        internal static Func<EtatVitrine>? Essai;

        /// <summary>Ce que dit la vitrine.</summary>
        public sealed record EtatVitrine(
            string Ouverture, bool Maintenance, string Message, int? Joueurs, long Plafond,
            int? RedemarrageSecondes, string MotifRedemarrage)
        {
            /// <summary>D1b-224 (L3) : le nom du monde montré par le launcher (réglage <c>vitrine.nom_du_monde</c>).</summary>
            public string Monde { get; init; } = "";
            /// <summary>D1b-224 (L1) : les liens que le launcher prend quand ses réglages n'en ont pas.</summary>
            public LiensVitrine Liens { get; init; } = new("", "", "", "");
            /// <summary>D1b-224 (L2) : la version du jeu annoncée (celle du client installé).</summary>
            public string Version { get; init; } = "";
        }

        /// <summary>Les liens publics du serveur : le site (<c>comptes.adresse_site</c>, un seul réglage à changer pour l'adresse publique), voter, Discord, mot de passe oublié.</summary>
        public sealed record LiensVitrine(string Site, string Voter, string Discord, string MotDePasseOublie);

        /// <summary>La réponse HTTP (toujours 200 : si on répond, le serveur est en ligne).</summary>
        public static ControlApi.Respuesta Repondre()
            => new(200, JsonSerializer.Serialize(Corps(Essai?.Invoke() ?? Lire())));

        /// <summary>
        /// Le corps JSON : <c>{ enLigne, version, ouverture, maintenance, message, joueurs, plafond, redemarrage }</c>.
        /// <c>joueurs</c> vaut null quand le panel le cache ; <c>redemarrage</c> est null sans redémarrage prévu,
        /// sinon <c>{ dansSecondes, motif }</c>.
        /// </summary>
        public static object Corps(EtatVitrine e) => new
        {
            enLigne = true,
            version = e.Version.Length > 0 ? e.Version : Contract.Version,
            monde = e.Monde,
            liens = new { site = e.Liens.Site, voter = e.Liens.Voter, discord = e.Liens.Discord, motDePasseOublie = e.Liens.MotDePasseOublie },
            ouverture = e.Ouverture,
            maintenance = e.Maintenance,
            message = e.Message,
            joueurs = e.Joueurs,
            plafond = e.Plafond,
            redemarrage = e.RedemarrageSecondes is int s ? new { dansSecondes = s, motif = e.MotifRedemarrage } : null,
        };

        /// <summary>L'état du vrai serveur. Chaque lecture a son repli : la vitrine ne lève jamais.</summary>
        public static EtatVitrine Lire()
        {
            string ouverture = Admin.OuvertureDuServeur.Ouverture.Etat;
            bool maintenance = false;
            try { maintenance = Mondes.Etat(Mondes.IdOfficiel) == Mondes.Maintenance; } catch (Exception) { }

            string message = Valeur(ReglagesOuverture.Message, "").Trim();
            // Le message du panel ne sert qu'aux refus (fermé, maintenance) : ouvert, on ne le montre pas.
            if (!maintenance && ouverture != ReglagesOuverture.Ferme) message = "";

            int? joueurs = null;
            if (Oui(ReglagesVitrine.JoueursVisibles, true))
            {
                try { joueurs = SessionRegistry.InWorld().Select(s => s.AccountId).Distinct().Count(); }
                catch (Exception) { joueurs = 0; }
            }

            long plafond = 0;
            try { plafond = Math.Max(0, ReglagesServeur.Entier(ReglagesOuverture.Plafond)); } catch (Exception) { }

            int? dans = null;
            string motif = "";
            var plan = PlanificateurRedemarrage.Serveur;
            if (plan?.Reste is TimeSpan reste)
            {
                dans = (int)Math.Ceiling(reste.TotalSeconds);
                motif = plan.Motif;
            }
            return new EtatVitrine(ouverture, maintenance, message, joueurs, plafond, dans, motif)
            {
                Monde = Valeur(ReglagesVitrine.NomDuMonde, "Astresang").Trim(),
                Liens = LiensDuServeur(),
                Version = VersionDuJeu.Annoncee,
            };
        }

        /// <summary>
        /// Les liens du launcher (D1b-224, L1) : le site vient de <c>comptes.adresse_site</c> (le même que les emails),
        /// le mot de passe oublié en est déduit ; voter et Discord ont leur réglage (vide = bouton caché).
        /// Seulement http(s) : le reste est tu.
        /// </summary>
        public static LiensVitrine LiensDuServeur()
        {
            string site = Http(Valeur(Comptes.ReglagesComptes.AdresseSite, "https://127.0.0.1:8891")).TrimEnd('/');
            string chemin = Valeur(ReglagesVitrine.CheminMotDePasseOublie, "compte/mot-de-passe-oublie").Trim().TrimStart('/');
            string oubli = site.Length > 0 && chemin.Length > 0 ? site + "/" + chemin : "";
            return new LiensVitrine(site, Http(Valeur(ReglagesVitrine.LienVoter, "")), Http(Valeur(ReglagesVitrine.LienDiscord, "")), oubli);
        }

        private static string Http(string adresse)
        {
            adresse = (adresse ?? "").Trim();
            return Uri.TryCreate(adresse, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) ? adresse : "";
        }

        private static string Valeur(string cle, string repli)
        {
            try { return ReglagesServeur.Valeur(cle); } catch (Exception) { return repli; }
        }

        private static bool Oui(string cle, bool repli)
        {
            try { return ReglagesServeur.Booleen(cle); } catch (Exception) { return repli; }
        }
    }

    /// <summary>Les réglages de la vitrine du launcher (DL-07), dans le panel comme les autres.</summary>
    internal sealed class ReglagesVitrine : IDeclareReglages
    {
        public const string Module = "Launcher";
        public const string JoueursVisibles = "vitrine.joueurs_visibles";
        public const string NomDuMonde = "vitrine.nom_du_monde";
        public const string LienVoter = "vitrine.lien_voter";
        public const string LienDiscord = "vitrine.lien_discord";
        public const string CheminMotDePasseOublie = "vitrine.chemin_mot_de_passe_oublie";
        public const string VersionJeu = "vitrine.version_jeu";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(JoueursVisibles, Module,
                "Montrer le nombre de joueurs en jeu sur l'accueil du launcher (la route publique « vitrine »). Non : le nombre est caché.",
                true);
            yield return Reglage.Texte(NomDuMonde, Module,
                "Le nom du monde montré par le launcher (accueil, état du serveur).", "Astresang");
            yield return Reglage.Texte(LienVoter, Module,
                "La page de vote, donnée au launcher quand ses réglages n'en ont pas (http ou https). Vide : bouton caché.", "");
            yield return Reglage.Texte(LienDiscord, Module,
                "L'invitation au serveur Discord, donnée au launcher quand ses réglages n'en ont pas (http ou https). Vide : bouton caché.", "");
            yield return Reglage.Texte(CheminMotDePasseOublie, Module,
                "Le chemin de « Mot de passe oublié » sur le site (ajouté à comptes.adresse_site), donné au launcher.", "compte/mot-de-passe-oublie");
            yield return Reglage.Texte(VersionJeu, Module,
                "La version du jeu annoncée au launcher et au panel. Vide : celle du client installé à côté du serveur (fichier version du client).", "");
        }
    }
}
