using System.Collections.Generic;

namespace Astresang.Server.Reglages
{
    /// <summary>
    /// La langue de la console et des journaux du serveur (étape D1a-48) : les lignes sont écrites en
    /// français ; les noms tirés des textes du jeu (noms des défis) se prennent dans la langue choisie ici.
    /// </summary>
    internal sealed class ReglagesJournal : IDeclareReglages
    {
        public const string CleLangueNoms = "journal.langue_noms";

        /// <summary>Valeur de repli : le français, langue de la console.</summary>
        public const string LangueParDefaut = "fr";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.UnParmi(CleLangueNoms, "Journal",
                "Langue des noms tirés des textes du jeu (noms des défis) dans la console et les journaux du serveur.",
                LangueParDefaut, "fr", "en", "es", "de", "pt");
        }

        /// <summary>La langue réglée, ou le français si le réglage est illisible.</summary>
        public static string LangueNoms()
        {
            try
            {
                string v = ReglagesServeur.Valeur(CleLangueNoms);
                return string.IsNullOrWhiteSpace(v) ? LangueParDefaut : v;
            }
            catch
            {
                return LangueParDefaut;
            }
        }
    }
}
