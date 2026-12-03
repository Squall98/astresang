using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.ProfilPublic
{
    /// <summary>Qui peut voir un bloc du profil public (S7.5) : tout le monde, sa guilde, ses amis, personne.</summary>
    public static class Audiences
    {
        public const string Tous = "tous";
        public const string Guilde = "guilde";
        public const string Amis = "amis";
        public const string Personne = "personne";

        public static readonly string[] Liste = { Tous, Guilde, Amis, Personne };

        public static bool Connue(string? a) => a != null && Liste.Contains(a, StringComparer.Ordinal);
    }

    /// <summary>
    /// Les blocs du profil public (étape D4-13, S7.5, coupé pour la V1 par DV.116 : ni Altérés ni contenu maison).
    /// La fortune (kamas) n'est pas un bloc : elle n'est jamais lue, même si le joueur le voulait.
    /// Les titres viendront quand le serveur les gardera (aucune table aujourd'hui).
    /// </summary>
    public static class BlocsProfil
    {
        public const string Personnage = "personnage";
        public const string Guilde = "guilde";
        public const string Equipement = "equipement";
        public const string Succes = "succes";

        public static readonly string[] Liste = { Personnage, Guilde, Equipement, Succes };

        public static bool Connu(string? b) => b != null && Liste.Contains(b, StringComparer.Ordinal);
    }

    /// <summary>
    /// Les réglages du profil public et des classements (étape D4-13). Valeurs de départ : la note du plan du 21/11
    /// (TRANCHE-SEUL n° 3) : classe, niveau et guilde visibles de tous ; équipement et succès visibles des amis.
    /// </summary>
    internal sealed class ReglagesProfil : IDeclareReglages
    {
        public const string Module = "Profil";

        public const string Actif = "profil.actif";
        public const string ClassementTaille = "profil.classement_taille";
        public const string StaffVisible = "profil.staff_visible";
        public const string VoirProfilJeu = "profil.voir_profil_jeu";
        public const string CheminSite = "profil.chemin_site";
        public const string DefautPrefixe = "profil.defaut_";

        public static readonly IReadOnlyDictionary<string, string> DefautsDeDepart = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [BlocsProfil.Personnage] = Audiences.Tous,
            [BlocsProfil.Guilde] = Audiences.Tous,
            [BlocsProfil.Equipement] = Audiences.Amis,
            [BlocsProfil.Succes] = Audiences.Amis,
        };

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actif, Module, "Ouvrir les classements et les profils publics des joueurs sur le site.", true);
            yield return Reglage.Nombre(ClassementTaille, Module, "Combien de lignes montre chaque classement du site.", 100, 10, 1000);
            yield return Reglage.OuiNon(StaffVisible, Module,
                "Montrer le profil public des comptes du staff (ils restent toujours hors des classements, comme les comptes de test).", false);
            yield return Reglage.OuiNon(VoirProfilJeu, Module,
                "« Voir le profil » du menu d'un joueur, dans le jeu, ouvre son profil sur le site.", true);
            yield return Reglage.Texte(CheminSite, Module,
                "Le chemin du profil sur le site, ajouté à l'adresse du site (réglage comptes.adresse_site), suivi du nom du personnage.", "/profil/");
            foreach (var b in BlocsProfil.Liste)
                yield return Reglage.UnParmi(DefautPrefixe + b, Module,
                    $"Qui voit le bloc « {b} » d'un profil tant que le joueur ne l'a pas changé.", DefautsDeDepart[b], Audiences.Liste);
        }

        // ─── Lecture, avec repli si les réglages ne répondent pas (tests, démarrage) ──────────

        internal static bool Oui(string cle, bool repli)
        {
            try { return ReglagesServeur.Booleen(cle); }
            catch (Exception) { return repli; }
        }

        internal static long Entier(string cle, long repli)
        {
            try { return ReglagesServeur.Entier(cle); }
            catch (Exception) { return repli; }
        }

        internal static string Valeur(string cle, string repli)
        {
            try { return ReglagesServeur.Valeur(cle) ?? repli; }
            catch (Exception) { return repli; }
        }

        /// <summary>L'audience par défaut d'un bloc : le réglage, sinon la valeur de départ, sinon « personne ».</summary>
        internal static string Defaut(string bloc)
        {
            string repli = DefautsDeDepart.TryGetValue(bloc, out var d) ? d : Audiences.Personne;
            string v = Valeur(DefautPrefixe + bloc, repli);
            return Audiences.Connue(v) ? v : repli;
        }
    }
}
