using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.VentePnj
{
    /// <summary>
    /// Étape D1b-215 (décision DV.167) : les boutiques vides sont <b>masquées</b> en V1. Un PNJ dont le modèle porte une
    /// action de boutique (<see cref="Npcs.Trade"/> 1, <see cref="Npcs.TradeCosmetics"/> 11) sans catalogue
    /// (<see cref="NpcShops.CatalogueOf"/> vide) : 12 boutiques de cosmétiques et 5 marchands ordinaires au 25/11.
    /// Le PNJ reste sur sa carte ; seule son action de boutique est masquée. Dès qu'un catalogue existe, l'action revient
    /// d'elle-même (rien n'est écrit : tout se calcule au moment de la question). Réglage <c>pnj.masquer_boutiques_vides</c>.
    /// </summary>
    /// <remarks>
    /// <para><b>Limite mesurée</b> : le menu d'un PNJ ne voyage pas. Le serveur n'envoie que le numéro du modèle
    /// (<c>MapLoadHandler.BuildNpcActorMsg</c> : <c>npcMinimalInfo</c> f4 infobulle, f6 modèle) ; le jeu tire le nom, le
    /// dessin et les actions du menu de ses propres données (<c>NpcData.actions</c>, client 3.6.10.11). Retirer l'entrée du
    /// menu à l'écran demande donc un patch du mod (<c>AstresangFix</c>), à faire avec REA et un essai en jeu : il pourra lire
    /// <see cref="ActionsMontrees"/> / <see cref="Recenser"/>. Côté serveur, l'action masquée n'ouvre plus rien : le clic
    /// reçoit une phrase claire (<c>boutique.cosmetiques_fermee</c> ou <c>boutique.vide</c>) au lieu d'une boutique vide.</para>
    /// </remarks>
    public static class BoutiquesVides
    {
        /// <summary>Les actions du menu qui ouvrent une boutique.</summary>
        public static readonly int[] ActionsDeBoutique = { Npcs.Trade, Npcs.TradeCosmetics };

        /// <summary>Pour les tests : le catalogue d'un PNJ (null : <see cref="NpcShops.CatalogueOf"/>).</summary>
        internal static Func<int, int>? TailleCatalogue { get; set; }

        /// <summary>Pour les tests : le réglage (null : <c>pnj.masquer_boutiques_vides</c>).</summary>
        internal static bool? MasquerForce { get; set; }

        public static bool Actif() => MasquerForce ?? ReglagesBoutiquesVides.Actif();

        /// <summary>Ce PNJ n'a rien à vendre.</summary>
        public static bool SansCatalogue(int npcId)
            => (TailleCatalogue?.Invoke(npcId) ?? NpcShops.CatalogueOf(npcId).Count) == 0;

        /// <summary>Cette action de ce PNJ est-elle masquée (une action de boutique, sans catalogue, réglage allumé) ?</summary>
        public static bool Masquee(int npcId, long action)
            => Actif() && ActionsDeBoutique.Contains((int)action) && SansCatalogue(npcId);

        /// <summary>Les actions du menu à montrer pour ce modèle : toutes, sauf les boutiques masquées.</summary>
        public static int[] ActionsMontrees(Npcs.Template t)
            => t.Actions.Where(a => !Masquee(t.Id, a)).ToArray();

        /// <summary>Les PNJ placés dont une action de boutique est masquée maintenant (modèle, action), triés.</summary>
        public static IReadOnlyList<(int Pnj, int Action)> Recenser(IEnumerable<Npcs.Template>? modeles = null)
        {
            var liste = new List<(int, int)>();
            foreach (var t in modeles ?? Npcs.Templates)
                foreach (int a in t.Actions.Distinct())
                    if (Masquee(t.Id, a)) liste.Add((t.Id, a));
            return liste.OrderBy(x => x.Item1).ThenBy(x => x.Item2).ToList();
        }

        /// <summary>Le sujet du canal du mod (tâche T-acheter) : le patch <c>BoutiquesMasquees</c> du mod le lit pour
        /// retirer l'entrée « Acheter » du menu des PNJ dont la boutique est masquée.</summary>
        public const string SujetMod = "boutiques-masquees";

        /// <summary>
        /// Ce que le mod reçoit (tâche T-acheter) : le réglage, et chaque PNJ masqué avec ses actions de boutique à
        /// retirer de son menu (<c>NpcData.actions</c> du client porte les mêmes numéros que le f1 du <c>iov</c>).
        /// Réglage coupé : liste vide, le mod ne retire rien.
        /// </summary>
        public static object PourLeMod(IEnumerable<Npcs.Template>? modeles = null)
        {
            bool actif = Actif();
            var pnj = actif
                ? Recenser(modeles).GroupBy(x => x.Pnj).Select(g => new PnjMasque(g.Key, g.Select(x => x.Action).ToArray())).ToArray()
                : Array.Empty<PnjMasque>();
            return new { actif, pnj };
        }

        /// <summary>Un PNJ masqué pour le mod : son modèle et ses actions de boutique à retirer.</summary>
        public sealed record PnjMasque(int id, int[] actions);

        /// <summary>La phrase dite au clic sur une action masquée.</summary>
        public static string Phrase(string? langue, long action)
            => TextesVentePnj.Get(langue, action == Npcs.TradeCosmetics ? "boutique.cosmetiques_fermee" : "boutique.vide");
    }

    /// <summary>Publie la liste des boutiques masquées au canal du mod (tâche T-acheter), relue à chaque demande.</summary>
    internal sealed class ModuleBoutiquesVides : Astresang.Server.Reglages.Demarrage.IFournitModules
    {
        public IEnumerable<Astresang.Server.Reglages.Demarrage.ModuleDemarrage> Modules()
        {
            yield return new Astresang.Server.Reglages.Demarrage.ModuleDemarrage("BoutiquesMasquees",
                "boutiques vides masquées : la liste pour le mod du jeu, qui retire « Acheter » du menu (T-acheter)",
                Demarrer);
        }

        private static void Demarrer()
        {
            try { Commun.CanalMod.Publier(BoutiquesVides.SujetMod, () => BoutiquesVides.PourLeMod()); }
            catch (Exception ex) { Console.WriteLine($"[Boutiques] Canal du mod : {ex.Message}"); }
        }
    }

    /// <summary>Le réglage des boutiques vides (D1b-215, DV.167).</summary>
    internal sealed class ReglagesBoutiquesVides : IDeclareReglages
    {
        public const string Masquer = "pnj.masquer_boutiques_vides";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Masquer, "Boutiques des PNJ",
                "Masquer l'action de boutique (achat, cosmétiques) des PNJ qui n'ont aucun catalogue : le PNJ reste, sa boutique revient " +
                "d'elle-même dès qu'un catalogue existe (DV.167).", true);
        }

        internal static bool Actif()
        {
            try { return ReglagesServeur.Booleen(Masquer); }
            catch (Exception) { return true; }
        }
    }
}
