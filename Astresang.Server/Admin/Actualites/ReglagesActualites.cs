using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.Actualites
{
    /// <summary>
    /// Les réglages des actualités (étape DP-18, S7.8). Valeurs de départ prudentes, réglables dans le panel. Discord ne part
    /// de toute façon que si le serveur en a le droit ici (<c>EnvoiDiscord.Permis</c> : coupé dans une copie d'essai).
    /// </summary>
    internal sealed class ReglagesActualites : IDeclareReglages
    {
        public const string Module = "Actualites";

        public const string Discord = "actualites.discord";
        public const string AnnonceDiscord = "actualites.annonce_discord";
        public const string TitreMax = "actualites.titre_max";
        public const string ResumeMax = "actualites.resume_max";
        public const string CorpsMax = "actualites.corps_max";
        public const string ParPage = "actualites.par_page";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Discord, Module,
                "Poster le résumé et le lien de chaque actualité ou note de mise à jour publiée dans le salon des annonces du Discord.", true);
            yield return Reglage.OuiNon(AnnonceDiscord, Module,
                "Recopier aussi dans le salon des annonces du Discord chaque « annonce à tous » faite depuis le panel.", true);
            yield return Reglage.Nombre(TitreMax, Module, "Longueur la plus grande d'un titre d'actualité (caractères).", 120, 20, 300);
            yield return Reglage.Nombre(ResumeMax, Module,
                "Longueur la plus grande du résumé (celui de Discord et du launcher, en caractères). Résumé vide : le début du texte, coupé à cette longueur.",
                280, 80, 1500);
            yield return Reglage.Nombre(CorpsMax, Module, "Longueur la plus grande du texte détaillé d'une actualité (caractères).", 20000, 1000, 100000);
            yield return Reglage.Nombre(ParPage, Module, "Combien d'actualités le site et le launcher reçoivent au plus d'un coup.", 20, 1, 100);
        }
    }
}
