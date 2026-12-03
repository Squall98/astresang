using System;
using System.Collections.Generic;
using System.Linq;

namespace Astresang.Server.Admin.ProfilPublic
{
    /// <summary>
    /// Ce que le site montre d'un profil (étape D4-13, S7.5, IV.16) : chaque bloc selon le réglage du joueur et la relation du
    /// visiteur. Un bloc caché ne part jamais du serveur (le site ne reçoit que son nom, pour dire « caché »). La fortune n'est
    /// dans aucune réponse.
    /// </summary>
    public static class ServiceProfil
    {
        public static MagasinProfil? Magasin { get; set; }

        /// <summary>Le défaut de chaque bloc : réglage du serveur (remplaçable par les tests).</summary>
        public static Func<string, string> Defaut { get; set; } = ReglagesProfil.Defaut;

        public static bool Ouvert() => Magasin != null && ReglagesProfil.Oui(ReglagesProfil.Actif, true);

        public static int Taille() => (int)Math.Clamp(ReglagesProfil.Entier(ReglagesProfil.ClassementTaille, 100), 1, 1000);

        /// <summary>Le profil de ce compte est-il caché à tous (compte de test ; staff sauf réglage) ?</summary>
        public static bool Cache(MagasinProfil m, long compte) =>
            m.ComptesDeTest().Contains(compte)
            || (!ReglagesProfil.Oui(ReglagesProfil.StaffVisible, false) && m.ComptesDuStaff().Contains(compte));

        public static string NomRelation(Relation r) => r switch
        {
            Relation.Proprietaire => "proprietaire",
            Relation.Ami => "ami",
            Relation.Guilde => "guilde",
            _ => "inconnu",
        };

        /// <summary>
        /// Le profil vu par <paramref name="visiteur"/> (0 : pas connecté). <paramref name="commeInconnu"/> : le propriétaire regarde
        /// ce qu'un inconnu voit. Null si le personnage n'existe pas ou si son profil est caché.
        /// </summary>
        public static object? Vue(MagasinProfil m, string nom, long visiteur, bool commeInconnu = false)
        {
            var p = m.Personnage(nom);
            if (p == null || Cache(m, p.Compte)) return null;
            var vraie = m.RelationDe(p, visiteur);
            var relation = commeInconnu && vraie == Relation.Proprietaire ? Relation.Inconnu : vraie;
            var audiences = m.AudiencesDe(p.Id, Defaut);
            bool Voit(string bloc) => MagasinProfil.Voit(audiences[bloc], relation);

            var caches = BlocsProfil.Liste.Where(b => !Voit(b)).ToList();
            return new
            {
                nom = p.Nom,
                relation = NomRelation(relation),
                proprietaire = vraie == Relation.Proprietaire,
                commeInconnu = commeInconnu && vraie == Relation.Proprietaire,
                personnage = Voit(BlocsProfil.Personnage) ? new { classe = p.Classe, sexe = p.Sexe, niveau = p.Niveau } : null,
                guilde = Voit(BlocsProfil.Guilde)
                    ? new { membre = p.Guilde != null, nom = p.Guilde != null ? p.GuildeNom : "", niveau = p.Guilde != null ? p.GuildeNiveau : 0 }
                    : null,
                equipement = Voit(BlocsProfil.Equipement)
                    ? m.Equipement(p.Id).Select(o => new { gid = o.Gid, nom = o.Nom, place = o.Position }).ToList()
                    : null,
                succes = Voit(BlocsProfil.Succes) ? new { nombre = m.NombreDeSucces(p.Id) } : null,
                caches,
                // Les réglages ne se montrent qu'au propriétaire.
                audiences = vraie == Relation.Proprietaire ? audiences : null,
            };
        }

        /// <summary>Les personnages du compte et leurs réglages, pour la page « Mon profil public » de l'espace joueur.</summary>
        public static object Miens(MagasinProfil m, long compte) => new
        {
            blocs = BlocsProfil.Liste,
            audiences = Audiences.Liste,
            cache = Cache(m, compte),
            personnages = m.PersonnagesDuCompte(compte).Select(p => new
            {
                id = p.Id, nom = p.Nom, classe = p.Classe, niveau = p.Niveau,
                guilde = p.Guilde != null ? p.GuildeNom : "",
                audiences = m.AudiencesDe(p.Id, Defaut),
            }).ToList(),
        };
    }
}
