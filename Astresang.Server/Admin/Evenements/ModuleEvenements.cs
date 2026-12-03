using System.Collections.Generic;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Admin.Evenements
{
    /// <summary>
    /// Le module des événements (étape DP-33) : ouvre ses tables dans <c>auth.db</c>, rattrape ce qui était dû pendant que le
    /// serveur était éteint, puis fait tourner le planificateur. Coupé, le panel et le site disent « pas ouverts » et rien n'est
    /// annoncé.
    /// </summary>
    internal sealed class ModuleEvenements : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Evenements",
                "les événements du panel (lancer, programmer, arrêter ; bonus de taux) et le planificateur d'annonces en jeu et sur Discord",
                Demarrer) { Apres = new[] { "Database" } };
        }

        private static void Demarrer()
        {
            var magasin = new MagasinEvenements(Paths.AuthConnectionString);
            ServiceEvenements.Brancher(magasin);
            int enCours = magasin.Evenements(EtatEvenement.EnCours).Count, programmes = magasin.Evenements(EtatEvenement.Programme).Count;
            System.Console.WriteLine($"[Événements] {magasin.CompterEvenements()} événement(s) connus, {enCours} en cours, {programmes} programmé(s) ; "
                                     + $"modèles : {string.Join(", ", ModelesEvenements.Tous.Select(m => m.Cle))}.");
            // Les critères WE et Sc des quêtes, jugés sur l'état des événements du jeu (D1b-272).
            Astresang.World.Quests.QuestCriterion.WorldEventOpen = EvenementsDuJeu.WorldEvent;
            Astresang.World.Quests.QuestCriterion.StaticCriterionMet = EvenementsDuJeu.Statique;
            var jeu = EvenementsDuJeu.Catalogue;
            System.Console.WriteLine($"[Événements] {jeu.Count} événement(s) du jeu : {string.Join(", ", jeu.Select(e => e.Cle))} ; "
                                     + (EvenementsDuJeu.Actif ? "WE et Sc jugés, zones fermées hors dates." : "coupés (réglage evenements.jeu.actif)."));
            ServiceEvenements.Demarrer();
        }
    }
}
