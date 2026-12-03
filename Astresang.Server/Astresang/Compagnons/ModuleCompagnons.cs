// Étape D1b-290 : ce que les compagnons écoutent du combat, par FightEvents (pas de ligne dans FightHandler) :
// les coups qu'ils portent (journal « [Compagnons] … inflige … ») et la fin du combat de leur maître (le gain est
// tout à lui, journal « [Compagnons] Fin du combat … ne reçoit rien »).
using Astresang.Server.Handlers;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.Compagnons;

internal sealed class ModuleCompagnons : IFournitModules
{
    public IEnumerable<ModuleDemarrage> Modules()
    {
        yield return new ModuleDemarrage("Compagnons",
            "compagnons : coups portés et gains de fin de combat au journal (D1b-290)",
            Demarrer);
    }

    private static int _branche;

    internal static void Demarrer()
    {
        if (Interlocked.Exchange(ref _branche, 1) == 1) return;
        FightEvents.PierdeVida += (fight, perdida) =>
        {
            try
            {
                var auteur = fight.Buscar(perdida.Autor);
                if (auteur == null || !auteur.EsCompagnon || perdida.Cuanto <= 0) return;
                Compagnons.Coup(fight, auteur, fight.Buscar(perdida.Quien), perdida.Cuanto, perdida.Hechizo);
            }
            catch (Exception ex) { Console.WriteLine($"[Compagnons] coup : {ex.Message}"); }
        };
        FightEvents.AlRepartir += reparto =>
        {
            try { Compagnons.GainDuMaitre(reparto.Combate, reparto.Personaje, reparto.Experiencia, reparto.Kamas); }
            catch (Exception ex) { Console.WriteLine($"[Compagnons] fin du combat : {ex.Message}"); }
        };
        Console.WriteLine("[Compagnons] Prêt.");
    }
}
