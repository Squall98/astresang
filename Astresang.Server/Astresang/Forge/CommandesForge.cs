using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Forge;

/// <summary>
/// <c>.forge</c> (étape D1b-25) : en attendant l'affichage dans la fenêtre de forgemagie (étape D1b-26),
/// le tableau de la forge dans le chat (chances, ligne qui baissera, reliquat, chaleur, exos), les deux
/// cases de la fenêtre, la fabrication du stabilisant, et le stabilisant ou l'orbe posés depuis le sac.
/// </summary>
internal sealed class CommandesForge : IDeclareCommandes
{
    public IEnumerable<CommandeDeclaree> Commandes()
    {
        yield return new CommandeDeclaree(
            new CommandeCatalogue(".forge", ".forge", [".fm"], CommandHandler.CategorieJoueurs,
                ".forge [reliquat oui|non | arret oui|non | stabilisant | stabiliser | orbe]",
                "La forge lisible, à une table de forgemagie : sans mot, les chances de chaque rune, la ligne qui baissera si elle rate, le reliquat et la chaleur de l'objet posé ; « reliquat non » garde le reliquat pour une exo ; « stabilisant » fabrique un stabilisant (niveau 100 du métier, ingrédients du sac) ; « stabiliser » et « orbe » posent un stabilisant ou un orbe régénératif du sac sur l'objet.",
                false, ""),
            null, ForgeAsync);
    }

    private static async Task ForgeAsync(ContexteCommande c)
    {
        if (!ForgeServeur.Active) { await c.Repondre("La forge lisible est coupée sur ce serveur."); return; }
        var mots = (c.Arguments ?? "").Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string mot = mots.Length > 0 ? mots[0] : "";
        string suite = mots.Length > 1 ? mots[1] : "";
        switch (mot)
        {
            case "reliquat":
            case "arret":
            case "arrêt":
            {
                bool? oui = suite is "oui" or "on" or "1" ? true : suite is "non" or "off" or "0" ? false : null;
                if (oui == null) { await c.Repondre($"Écris « .forge {mot} oui » ou « .forge {mot} non »."); return; }
                if (mot == "reliquat") ForgeServeur.Cocher(c.Personnage, reliquat: oui);
                else ForgeServeur.Cocher(c.Personnage, arret: oui);
                await c.Repondre(mot == "reliquat"
                    ? (oui.Value ? "Forge : le reliquat paie les runes qu'il couvre." : "Forge : le reliquat est gardé (pour une exo, par exemple).")
                    : (oui.Value ? "Forge : « Fusionner tout » s'arrête si une ligne baisse." : "Forge : « Fusionner tout » continue même si une ligne baisse."));
                return;
            }
            case "stabilisant":
                await c.Repondre(await FabriquerStabilisantAsync(c));
                return;
            case "stabiliser":
            {
                string? refus = await WorkshopHandler.PoserDepuisLeSacAsync(c.Stream, ReglagesForge.Stabilisant());
                if (refus != null) await c.Repondre("Forge : " + refus + ".");
                return;
            }
            case "orbe":
            {
                var objet = WorkshopHandler.ObjetSurLaTable();
                var modele = objet == null ? null : Forgemagic.TemplateOf(objet.Template);
                if (modele == null) { await c.Repondre("Forge : pose d'abord un objet sur une table de forgemagie."); return; }
                int orbe = ForgeServeur.Orbes.Where(p => p.Value >= modele.Level && Equipment.HowMany(p.Key) > 0)
                                             .OrderBy(p => p.Value).Select(p => p.Key).FirstOrDefault();
                if (orbe == 0) { await c.Repondre($"Forge : il faut un orbe régénératif de niveau {modele.Level} ou plus dans ton sac."); return; }
                string? refus = await WorkshopHandler.PoserDepuisLeSacAsync(c.Stream, orbe);
                if (refus != null) await c.Repondre("Forge : " + refus + ".");
                return;
            }
            default:
            {
                var objet = WorkshopHandler.ObjetSurLaTable();
                var modele = objet == null ? null : Forgemagic.TemplateOf(objet.Template);
                if (objet == null || modele == null) { await c.Repondre("Forge : pose d'abord un objet sur une table de forgemagie, puis écris .forge."); return; }
                foreach (var ligne in ForgeServeur.Tableau(modele, objet.Effects, new HasardSysteme(), ForgeServeur.OptionsActuelles()))
                    await c.Repondre(ligne);
                return;
            }
        }
    }

    /// <summary>Un stabilisant, fabriqué à la table par un forgemage de niveau 100, avec les ingrédients de la recette.</summary>
    private static async Task<string> FabriquerStabilisantAsync(ContexteCommande c)
    {
        var state = SessionContext.State;
        if (state.Workshop is not { Magus: true } table || !SkillManager.TryGet(table.SkillId, out var skill))
            return "Forge : le stabilisant se fabrique à une table de forgemagie.";
        var regles = ReglagesForge.Regles();
        int niveau = state.JobLevel(skill.ParentJobId);
        if (niveau < regles.NivExo && !state.ForgeGod) return $"Forge : niveau {regles.NivExo} du métier requis pour fabriquer un stabilisant (tu es niveau {niveau}).";
        var recette = ReglagesForge.Recette();
        if (recette.Count == 0) return "Forge : la recette du stabilisant n'est pas réglée.";
        var manque = recette.Where(r => Equipment.HowMany(r.Objet) < r.Quantite).ToList();
        if (manque.Count > 0)
            return "Forge : il manque " + string.Join(", ", manque.Select(r => $"{r.Quantite - Equipment.HowMany(r.Objet)} × objet {r.Objet}")) +
                   " (recette : " + string.Join(", ", recette.Select(r => $"{r.Quantite} × {r.Objet}")) + ").";
        foreach (var (objet, quantite) in recette)
            if (!await Equipment.TakeAsync(c.Stream, objet, quantite)) return "Forge : les ingrédients n'ont pas pu être pris.";
        int stabilisant = ReglagesForge.Stabilisant();
        if (!await WorkshopHandler.GiveAsync(c.Stream, stabilisant, 1)) return "Forge : le stabilisant n'a pas pu être rangé dans ton sac.";
        Console.WriteLine($"[Forge] {state.CharacterName} fabrique un stabilisant ({stabilisant}).");
        return "Forge : un stabilisant est dans ton sac. Pose-le sur l'objet (ou .forge stabiliser) : chaleur à 0 et bonus au prochain essai d'exo ou d'over.";
    }
}
