using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Admin.FichesPersonnages;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Les déplacements du staff (étape DP-13b, cahier 5.4 « Téléportation ») : rejoindre un joueur,
    /// l'amener à soi, aller sur une case, à Incarnam, revenir où l'on était, et les lieux favoris.
    /// <c>.teleport</c> (coordonnées, n° de carte) reste dans <see cref="CommandHandler"/>.
    /// </summary>
    internal sealed class CommandesLieux : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            string dep = CommandHandler.CategorieDeplacements;
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".rejoindre", ".rejoindre", [".goto"], dep, TextesCommandesStaff.Get(TextesCommandesStaff.RejoindreSyntaxe),
                    TextesCommandesStaff.Get(TextesCommandesStaff.RejoindreAide), false, ""),
                "deplacements.soi", RejoindreAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".amener", ".amener", [".bring"], dep, TextesCommandesStaff.Get(TextesCommandesStaff.AmenerSyntaxe),
                    TextesCommandesStaff.Get(TextesCommandesStaff.AmenerAide), false, ""),
                "deplacements.joueur", AmenerAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".case", ".case", [".cellule", ".gocell"], dep, TextesCommandesStaff.Get(TextesCommandesStaff.CaseSyntaxe),
                    TextesCommandesStaff.Get(TextesCommandesStaff.CaseAide), false, ""),
                "deplacements.soi", CaseAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".incarnam", ".incarnam", [".depart"], dep, TextesCommandesStaff.Get(TextesCommandesStaff.IncarnamSyntaxe),
                    TextesCommandesStaff.Get(TextesCommandesStaff.IncarnamAide), true,
                    TextesCommandesStaff.Get(TextesCommandesStaff.IncarnamDroit)),
                "deplacements.soi", IncarnamAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".retour", ".retour", [".back"], dep, TextesCommandesStaff.Get(TextesCommandesStaff.RetourSyntaxe),
                    TextesCommandesStaff.Get(TextesCommandesStaff.RetourAide), false, ""),
                "deplacements.soi", RetourAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".lieu", ".lieu", [".lieux", ".favori"], dep, TextesCommandesStaff.Get(TextesCommandesStaff.LieuSyntaxe),
                    TextesCommandesStaff.Get(TextesCommandesStaff.LieuAide), false, ""),
                "deplacements.soi", LieuAsync);
        }

        // ─── Où l'on était (.retour) ───────────────────────────────────────────────────────────

        /// <summary>La position d'avant le dernier déplacement de staff, par personnage. En mémoire : un redémarrage l'oublie.</summary>
        private static readonly ConcurrentDictionary<long, (long Carte, int Case)> Avant = new();

        /// <summary>Note où est le personnage de la session, avant de le déplacer. <c>.teleport</c> l'appelle aussi.</summary>
        public static void NoterAvant()
        {
            if (GameState.CharacterId > 0 && GameState.MapId > 0)
                Avant[GameState.CharacterId] = (GameState.MapId, GameState.CellId);
        }

        /// <summary>Le déplacement lui-même, après avoir noté d'où l'on part. -1 : la carte n'existe pas.</summary>
        private static async Task<int> AllerAsync(ContexteCommande c, long carte, int cellule)
        {
            if (c.Stream == null) return -1;
            var avant = (GameState.MapId, GameState.CellId);
            int arrivee = await TeleportHandler.ToMapAsync(c.Stream, carte, cellule);
            if (arrivee >= 0 && GameState.CharacterId > 0) Avant[GameState.CharacterId] = avant;
            return arrivee;
        }

        private static string Ou(long carte)
        {
            var info = MapManager.GetMapInfo(carte);
            return info == null ? TextesCommandesStaff.Get(TextesCommandesStaff.OuCarte, carte)
                : TextesCommandesStaff.Get(TextesCommandesStaff.OuPosition, info.PosX, info.PosY, carte);
        }

        // ─── .rejoindre / .amener ──────────────────────────────────────────────────────────────

        private static async Task<GameSession?> Joueur(ContexteCommande c)
        {
            string nom = c.Arguments.Trim();
            if (nom.Length == 0)
            {
                await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.JoueurUsage, c.Commande));
                return null;
            }
            var s = SessionRegistry.FindByName(nom);
            if (s == null || !s.IsInWorld)
            {
                await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.JoueurAbsent, nom));
                return null;
            }
            if (s.CharacterId == GameState.CharacterId)
            {
                await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.JoueurToi));
                return null;
            }
            return s;
        }

        internal static async Task RejoindreAsync(ContexteCommande c)
        {
            if (!await CommandesSurPlace.PasEnCombat(c)) return;
            var s = await Joueur(c);
            if (s == null) return;
            long carte = s.State.MapId;
            int arrivee = await AllerAsync(c, carte, s.State.CellId);
            // Une ligne au journal comme .amener (DP-36) : la fiche de cas du bot la lit.
            if (arrivee >= 0)
                Console.WriteLine($"[SurPlace] {CommandesSurPlace.Qui(c)} rejoint {s.State.CharacterName} sur la carte {carte}, case {arrivee}.");
            await c.Repondre(arrivee < 0
                ? TextesCommandesStaff.Get(TextesCommandesStaff.RejoindreCarte, s.State.CharacterName, carte)
                : TextesCommandesStaff.Get(TextesCommandesStaff.RejoindreFait, s.State.CharacterName, Ou(carte), arrivee, s.State.IsInFight ? TextesCommandesStaff.Get(TextesCommandesStaff.RejoindreEnCombat) : ""));
        }

        internal static async Task AmenerAsync(ContexteCommande c)
        {
            if (!await CommandesSurPlace.PasEnCombat(c)) return;
            var s = await Joueur(c);
            if (s == null) return;
            long carte = GameState.MapId;
            int cellule = GameState.CellId;
            string nom = s.State.CharacterName;
            var r = await EnJeu.Faire(s.CharacterId, new OrdrePersonnage("deplacer") { Carte = carte, Cellule = cellule });
            if (r == null) { await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.AmenerParti, nom)); return; }
            if (!r.Ok) { await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.AmenerRefus, nom, r.Message)); return; }
            Console.WriteLine($"[SurPlace] {CommandesSurPlace.Qui(c)} amène {nom} sur la carte {carte}, case {cellule}.");
            await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.AmenerFait, nom, Ou(carte)));
        }

        // ─── .case / .incarnam / .retour ───────────────────────────────────────────────────────

        internal static async Task CaseAsync(ContexteCommande c)
        {
            if (!CommandesSurPlace.Entier(c.Arguments.Trim(), out int cellule) || cellule is < 0 or > 559)
            {
                await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.CaseUsage));
                return;
            }
            if (!await CommandesSurPlace.PasEnCombat(c)) return;
            int arrivee = await AllerAsync(c, GameState.MapId, cellule);
            await c.Repondre(arrivee < 0 ? TextesCommandesStaff.Get(TextesCommandesStaff.CaseCarte)
                : arrivee != cellule ? TextesCommandesStaff.Get(TextesCommandesStaff.CaseProche, arrivee, cellule)
                : TextesCommandesStaff.Get(TextesCommandesStaff.CaseFait, arrivee));
        }

        internal static async Task IncarnamAsync(ContexteCommande c)
        {
            if (!await CommandesSurPlace.PasEnCombat(c)) return;
            long carte = Reglages.ReglagesDepart.CarteIncarnam;
            int arrivee = await AllerAsync(c, carte, TeleportHandler.MapCentre);
            await c.Repondre(arrivee < 0 ? TextesCommandesStaff.Get(TextesCommandesStaff.IncarnamCarte, carte)
                : TextesCommandesStaff.Get(TextesCommandesStaff.IncarnamFait, GameState.CharacterName, Ou(carte), arrivee));
        }

        internal static async Task RetourAsync(ContexteCommande c)
        {
            if (!await CommandesSurPlace.PasEnCombat(c)) return;
            if (!Avant.TryGetValue(GameState.CharacterId, out var ou))
            {
                await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.RetourRien));
                return;
            }
            int arrivee = await AllerAsync(c, ou.Carte, ou.Case);
            await c.Repondre(arrivee < 0 ? TextesCommandesStaff.Get(TextesCommandesStaff.RetourCarte, ou.Carte)
                : TextesCommandesStaff.Get(TextesCommandesStaff.RetourFait, Ou(ou.Carte), arrivee));
        }

        // ─── .lieu ─────────────────────────────────────────────────────────────────────────────

        internal static async Task LieuAsync(ContexteCommande c)
        {
            string texte = c.Arguments.Trim();
            int espace = texte.IndexOf(' ');
            string premier = (espace < 0 ? texte : texte[..espace]).ToLowerInvariant();
            string reste = espace < 0 ? "" : texte[(espace + 1)..].Trim();

            if (texte.Length == 0 || premier is "liste")
            {
                var lieux = LieuxFavoris.De(c.Compte);
                if (lieux.Count == 0) { await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.LieuAucun)); return; }
                await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.LieuListe, lieux.Count));
                foreach (var l in lieux) await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.LieuLigne, l.Nom, Ou(l.Carte), l.Case));
                return;
            }
            if (premier is "noter" or "enregistrer")
            {
                if (reste.Length is 0 or > 40) { await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.LieuUsage)); return; }
                LieuxFavoris.Noter(c.Compte, reste, GameState.MapId, GameState.CellId);
                await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.LieuNote, reste, Ou(GameState.MapId), GameState.CellId));
                return;
            }
            if (premier is "oublier" or "retirer")
            {
                await c.Repondre(LieuxFavoris.Oublier(c.Compte, reste) ? TextesCommandesStaff.Get(TextesCommandesStaff.LieuOublie, reste) : TextesCommandesStaff.Get(TextesCommandesStaff.LieuAbsent, reste));
                return;
            }

            if (!await CommandesSurPlace.PasEnCombat(c)) return;
            var lieu = LieuxFavoris.De(c.Compte).FirstOrDefault(l => l.Nom.Equals(texte, StringComparison.OrdinalIgnoreCase));
            if (lieu == null) { await c.Repondre(TextesCommandesStaff.Get(TextesCommandesStaff.LieuInconnu, texte)); return; }
            int arrivee = await AllerAsync(c, lieu.Carte, lieu.Case);
            await c.Repondre(arrivee < 0 ? TextesCommandesStaff.Get(TextesCommandesStaff.RetourCarte, lieu.Carte)
                : TextesCommandesStaff.Get(TextesCommandesStaff.LieuFait, lieu.Nom, Ou(lieu.Carte), arrivee));
        }
    }

    /// <summary>
    /// Les lieux favoris de chaque membre du staff (PJ-LIEUX d'Altérya, étape DP-13b), par compte,
    /// dans world.db (table <c>LieuxFavorisStaff</c>, créée au premier usage).
    /// </summary>
    internal static class LieuxFavoris
    {
        public sealed record Lieu(string Nom, long Carte, int Case);

        /// <summary>La base. Les tests mettent la leur.</summary>
        internal static Func<string> Base = () => DatabaseManager.WorldConnectionString;

        private static SqliteConnection Ouvrir()
        {
            var cx = new SqliteConnection(Base());
            cx.Open();
            using var cmd = cx.CreateCommand();
            cmd.CommandText = "CREATE TABLE IF NOT EXISTS LieuxFavorisStaff (Compte INTEGER NOT NULL, Nom TEXT NOT NULL COLLATE NOCASE, " +
                              "Carte INTEGER NOT NULL, Cellule INTEGER NOT NULL, PRIMARY KEY (Compte, Nom));";
            cmd.ExecuteNonQuery();
            return cx;
        }

        public static List<Lieu> De(long compte)
        {
            var fuera = new List<Lieu>();
            using var cx = Ouvrir();
            using var q = cx.CreateCommand();
            q.CommandText = "SELECT Nom, Carte, Cellule FROM LieuxFavorisStaff WHERE Compte = $c ORDER BY Nom COLLATE NOCASE;";
            q.Parameters.AddWithValue("$c", compte);
            using var r = q.ExecuteReader();
            while (r.Read()) fuera.Add(new Lieu(r.GetString(0), r.GetInt64(1), r.GetInt32(2)));
            return fuera;
        }

        public static void Noter(long compte, string nom, long carte, int cellule)
        {
            using var cx = Ouvrir();
            using var q = cx.CreateCommand();
            q.CommandText = "INSERT INTO LieuxFavorisStaff (Compte, Nom, Carte, Cellule) VALUES ($c, $n, $m, $k) " +
                            "ON CONFLICT(Compte, Nom) DO UPDATE SET Carte = $m, Cellule = $k;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$n", nom);
            q.Parameters.AddWithValue("$m", carte);
            q.Parameters.AddWithValue("$k", cellule);
            q.ExecuteNonQuery();
        }

        public static bool Oublier(long compte, string nom)
        {
            using var cx = Ouvrir();
            using var q = cx.CreateCommand();
            q.CommandText = "DELETE FROM LieuxFavorisStaff WHERE Compte = $c AND Nom = $n;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$n", nom);
            return q.ExecuteNonQuery() > 0;
        }
    }
}
