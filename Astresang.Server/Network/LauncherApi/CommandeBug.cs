using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Admin.DiscordDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Network
{
    /// <summary>
    /// <c>.bug &lt;ce qui ne va pas&gt;</c> (étape D1b-243) : la porte la plus simple pour signaler un bug, sans quitter le
    /// jeu ni remplir de formulaire. Le serveur ajoute lui-même ce qu'il faut pour le reproduire (compte, personnage,
    /// niveau, carte et ses coordonnées, case, orientation, combat en cours, heure, version du serveur) et l'envoie au
    /// panel comme un bug complet, directement « À traiter » (<c>POST /api/bugs/declare</c>, DP-48, source <c>jeu</c>).
    /// </summary>
    /// <remarks>
    /// Même interrupteur (<c>bugs_jeu.actif</c>) et même limite par compte et par heure (<c>bugs_jeu.par_heure</c>) que la
    /// touche du mod (<see cref="BugsLanceur"/>), qui reste là pour joindre une capture et le journal du jeu. Phrases dans
    /// <c>datos\textes_bugs_jeu.json</c>. Journal du serveur : « [Bugs] Bug n° N déclaré par .bug (compte C, personnage P,
    /// carte M, case X) ».
    /// </remarks>
    internal sealed class CommandeBug : IDeclareCommandes
    {
        /// <summary>Le texte du joueur est coupé au-delà (le panel garde de toute façon un titre court).</summary>
        internal const int TexteMax = 2000, TitreMax = 80;

        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".bug", ".bug", [".bogue", ".signalerbug", ".reportbug", ".bugreport"], CommandHandler.CategorieJoueurs,
                    ".bug <ce qui ne va pas>", TextesBugsJeu.Get("fr", TextesBugsJeu.CommandeAide), false, ""),
                null,
                TraiterAsync);
        }

        /// <summary>Où en est le personnage, vu par le serveur (jamais ce que dit le client).</summary>
        internal sealed record Lieu(long Personnage, string Nom, int Niveau, long Carte, int Case, int Orientation, bool EnCombat,
                                    long Combat, int? X, int? Y, int? SousZone);

        internal static Func<Lieu?> LieuActuel = LireLieu;

        internal static async Task TraiterAsync(ContexteCommande c)
        {
            string langue = c.Langue;
            if (!OuiNon(ReglagesBugsJeu.Actif, true)) { await c.Repondre(TextesBugsJeu.Get(langue, TextesBugsJeu.Coupe)); return; }

            string texte = (c.Arguments ?? "").Trim();
            if (texte.Length == 0)
            {
                await c.Repondre(TextesBugsJeu.Get(langue, TextesBugsJeu.CommandeUsage, Touche()));
                return;
            }
            if (c.Compte <= 0) { await c.Repondre(TextesBugsJeu.Get(langue, TextesBugsJeu.Session)); return; }

            DateTime maintenant = BugsLanceur.Horloge();
            if (!BugsLanceur.Reserver(c.Compte, maintenant, out int max))
            {
                await c.Repondre(TextesBugsJeu.Get(langue, TextesBugsJeu.Limite, max));
                return;
            }

            var lieu = SansErreur(() => LieuActuel());
            string pseudo = SansErreur(() => BugsLanceur.PseudoDe(c.Compte)) ?? "";
            string envoi = Preparer(c.Compte, c.Personnage, langue, texte, lieu, pseudo, maintenant);

            ReponsePanel reponse;
            try { reponse = await BugsLanceur.Panel.DeclarerAsync(envoi); }
            catch (Exception ex) { Console.WriteLine($"[Bugs] Panel injoignable : {ex.GetType().Name}"); reponse = new ReponsePanel(0, ""); }

            if (reponse.Code is < 200 or >= 300)
            {
                BugsLanceur.Annuler(c.Compte, maintenant);
                if (reponse.Code != 0) Console.WriteLine($"[Bugs] Le panel a refusé le bug de .bug ({reponse.Code}).");
                await c.Repondre(TextesBugsJeu.Get(langue, reponse.Code == 0 ? TextesBugsJeu.PanelAbsent : TextesBugsJeu.PanelRefus));
                return;
            }

            long id = ApiAdmin.Nombre(reponse.Json, "id");
            Console.WriteLine($"[Bugs] Bug n° {id} déclaré par .bug (compte {c.Compte}" +
                              (lieu != null ? $", personnage {lieu.Personnage}, carte {lieu.Carte}, case {lieu.Case}" : "") + ").");
            await c.Repondre(TextesBugsJeu.Get(langue, TextesBugsJeu.CommandeMerci, id));
        }

        /// <summary>Le corps de <c>POST /api/bugs/declare</c> : le texte du joueur, puis ce que le serveur sait.</summary>
        internal static string Preparer(long compte, long personnage, string langue, string texte, Lieu? lieu, string pseudo, DateTime heure)
        {
            texte = texte.Length <= TexteMax ? texte : texte.Substring(0, TexteMax);
            string premiere = texte.Replace("\r", "").Split('\n')[0].Trim();
            string titre = premiere.Length <= TitreMax ? premiere : premiere.Substring(0, TitreMax - 1).TrimEnd() + "…";
            string quand = heure.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

            string ou = lieu == null
                ? TextesBugsJeu.Get(langue, TextesBugsJeu.CommandeLieuInconnu, quand)
                : TextesBugsJeu.Get(langue, TextesBugsJeu.CommandeLieu,
                    lieu.Carte, lieu.X is int x && lieu.Y is int y ? $"[{x},{y}]" : "?", lieu.Case, lieu.EnCombat ? lieu.Combat.ToString(CultureInfo.InvariantCulture) : "-", quand);

            var contexte = new Dictionary<string, object?>
            {
                ["origine"] = "commande .bug",
                ["case"] = lieu?.Case,
                ["orientation"] = lieu?.Orientation,
                ["coordonnees"] = lieu is { X: int cx, Y: int cy } ? $"{cx},{cy}" : null,
                ["sousZone"] = lieu?.SousZone,
                ["niveau"] = lieu?.Niveau,
                ["enCombat"] = lieu?.EnCombat,
                ["combat"] = lieu is { EnCombat: true } ? lieu.Combat : null,
            };
            var envoi = new Dictionary<string, object?>
            {
                ["source"] = BugsLanceur.SourceJeu,
                ["compte"] = compte,
                ["personnage"] = lieu?.Personnage ?? (personnage > 0 ? personnage : null),
                ["nomPersonnage"] = lieu?.Nom is { Length: > 0 } n ? n : null,
                ["carte"] = lieu is { Carte: > 0 } ? lieu.Carte : null,
                ["pseudo"] = pseudo.Length > 0 ? pseudo : null,
                ["versionServeur"] = SansErreur(VersionDuProjet.Actuelle),
                ["heureJeu"] = quand,
                ["langue"] = langue,
                ["categorie"] = lieu is { EnCombat: true } ? "Combat" : "Autre",
                ["titre"] = titre.Length > 0 ? titre : TextesBugsJeu.Get(langue, TextesBugsJeu.CommandeTitreVide),
                ["description"] = texte + "\n\n" + ou,
                ["contexte"] = contexte,
            };
            foreach (string vide in contexte.Where(p => p.Value == null).Select(p => p.Key).ToList()) contexte.Remove(vide);
            foreach (string vide in envoi.Where(p => p.Value == null).Select(p => p.Key).ToList()) envoi.Remove(vide);
            return JsonSerializer.Serialize(envoi);
        }

        private static Lieu? LireLieu()
        {
            if (SessionContext.Actual is not { HasCharacter: true } s) return null;
            var e = s.State;
            MapManager.Maps.TryGetValue(e.MapId, out var carte);
            return new Lieu(e.CharacterId, e.CharacterName ?? "", e.CharacterLevel, e.MapId, e.CellId, e.Orientation, e.IsInFight,
                            e.FightId, carte?.PosX, carte?.PosY, carte?.SubAreaId);
        }

        /// <summary>La touche du mod, telle que réglée (pour le dire au joueur).</summary>
        internal static string Touche()
        {
            try
            {
                string t = ReglagesServeur.Valeur(ReglagesBugsJeu.Touche).Trim();
                return t.Length > 0 ? t : ReglagesBugsJeu.ToucheDefaut;
            }
            catch (Exception) { return ReglagesBugsJeu.ToucheDefaut; }
        }

        internal static bool OuiNon(string cle, bool defaut)
        {
            try { return ReglagesServeur.Booleen(cle); }
            catch (Exception) { return defaut; }
        }

        private static T? SansErreur<T>(Func<T> f)
        {
            try { return f(); }
            catch (Exception) { return default; }
        }
    }

    /// <summary>
    /// Le rappel à l'entrée en jeu (étape D1b-243) : « Un bug ? Tapez .bug … ou appuyez sur Ctrl+F12 ». Une fois par
    /// connexion, quelques secondes après l'entrée (derrière le message d'accueil) ; coupé par <c>bugs_jeu.message_connexion</c>
    /// ou <c>bugs_jeu.actif</c> ; phrase <c>bugs.connexion</c> de <c>datos\textes_bugs_jeu.json</c>.
    /// </summary>
    internal sealed class ModuleRappelBugs : IFournitModules
    {
        internal const int SecondesAvant = 4;

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("RappelBugs", "le rappel « .bug ou Ctrl+F12 » à l'entrée en jeu (D1b-243)", Demarrer);
        }

        private static int _branche;

        private static void Demarrer()
        {
            if (Interlocked.Exchange(ref _branche, 1) == 1) return;
            Accroches.EntreeDansLeMonde += s =>
            {
                if (Interlocked.Exchange(ref EtatModules.De<DejaDit>(s).Fait, 1) == 1) return;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(SecondesAvant));
                        string? texte = Texte(s.State.Language);
                        if (texte == null || !s.IsInWorld) return;
                        await s.SendAsync(ConnectionProtocol.Push(Astresang.Protocol.Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
                    }
                    catch (Exception ex) { Program.LogDebug($"[Bugs] Rappel à l'entrée : {ex.Message}"); }
                });
            };
        }

        /// <summary>La phrase à montrer, ou null quand le rappel est coupé.</summary>
        internal static string? Texte(string? langue)
        {
            if (!CommandeBug.OuiNon(ReglagesBugsJeu.Actif, true) || !CommandeBug.OuiNon(ReglagesBugsJeu.MessageConnexion, true)) return null;
            string t = TextesBugsJeu.Get(langue, TextesBugsJeu.Connexion, CommandeBug.Touche());
            return string.IsNullOrWhiteSpace(t) ? null : t;
        }

        private sealed class DejaDit { public int Fait; }
    }
}
