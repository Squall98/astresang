using System;

namespace Astresang.Server.Ajouts.Succes
{
    /// <summary>
    /// Une erreur des succès (étape D1b-135) : notée au journal, jamais rendue à qui appelle. Les succès
    /// sont appelés au milieu d'une fabrication, d'un brisage, d'un niveau gagné et de l'entrée en jeu,
    /// qui doivent finir quoi qu'il leur arrive.
    /// </summary>
    internal static class PannesSucces
    {
        /// <summary>Pour les tests : ce qui vient d'être noté.</summary>
        internal static event Action<string>? Notee;

        internal static void Noter(string moment, Exception erreur)
        {
            string ligne = $"[Succès] Panne ({moment}) : {erreur.GetType().Name} : {erreur.Message}";
            Console.WriteLine(ligne);
            Notee?.Invoke(ligne);
        }
    }
}
