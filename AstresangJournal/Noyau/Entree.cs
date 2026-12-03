using System;

namespace AstresangJournal.Noyau
{
    /// <summary>Les niveaux d'une ligne du journal, du moins grave au plus grave.</summary>
    public static class Niveaux
    {
        public const string Info = "INFO";
        public const string Etape = "ETAPE";
        public const string Avert = "AVERT";
        public const string Erreur = "ERREUR";
        public const string Exception = "EXCEPTION";
        /// <summary>Le jeu n'affiche plus d'image depuis plus de 5 s (cahier 11.3).</summary>
        public const string Gel = "GEL";

        /// <summary>Une erreur grave réveille le fil d'écriture et force l'écriture sur le disque.</summary>
        public static bool Grave(string niveau) => niveau == Exception || niveau == Gel;

        public static bool EstErreur(string niveau) => niveau == Erreur || niveau == Exception;
    }

    /// <summary>Les catégories d'une ligne (troisième colonne).</summary>
    public static class Categories
    {
        public const string Journal = "journal";
        public const string Lancement = "lancement";
        public const string Fermeture = "fermeture";
        public const string Contexte = "contexte";
        public const string Unity = "unity";
        public const string Jeu = "jeu";
        public const string Reseau = "reseau";
        public const string Mod = "mod";
        public const string Gel = "gel";
    }

    /// <summary>
    /// Un événement en attente d'écriture. Il est fabriqué par le fil qui le produit (fil du jeu,
    /// fil lecteur d'Ankama, MelonLoader) avec des chaînes .NET seulement : le fil d'écriture ne
    /// touche jamais un objet IL2CPP ni Unity.
    /// </summary>
    public sealed class Entree
    {
        public DateTime Heure;
        public string Niveau;
        public string Categorie;
        public string Texte;
        /// <summary>Pile déjà découpée en fonctions (ou null).</summary>
        public string[] Pile;
        /// <summary>Carte où était le joueur (0 = inconnue).</summary>
        public long Carte;
        /// <summary>Clé de regroupement : deux entrées de même clé à la suite sont regroupées.</summary>
        public string Cle;
        /// <summary>Repère du lancement ou de la fermeture à noter dans le résumé (ou null).</summary>
        public string Jalon;
        /// <summary>Le jalon peut être noté plusieurs fois : on garde la dernière heure.</summary>
        public bool JalonDernier;
        /// <summary>Modification du résumé, faite par le fil d'écriture (ou null).</summary>
        public Action<ResumeSession> Effet;
        /// <summary>Entrée sans ligne : seulement l'effet sur le résumé.</summary>
        public bool Silencieuse;
        /// <summary>
        /// Les derniers messages réseau à recopier sous la ligne : 0 = seulement pour une erreur, ceux
        /// arrivés depuis la dernière recopie ; N &gt; 0 = toujours, au moins les N derniers ; -1 = jamais.
        /// </summary>
        public int Messages;

        public static Entree Ligne(DateTime heure, string niveau, string categorie, string texte) =>
            new Entree { Heure = heure, Niveau = niveau, Categorie = categorie, Texte = texte ?? "" };

        /// <summary>Donne une clé de regroupement (pour les lignes fabriquées à la main).</summary>
        public Entree AvecCle(string cle) { Cle = cle; return this; }
    }
}
