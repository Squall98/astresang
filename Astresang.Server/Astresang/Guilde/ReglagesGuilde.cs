using System;
using System.Collections.Generic;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Guilde
{
    /// <summary>Les réglages de la guilde (étape D1b-122), dans le panel ; le code garde la valeur de repli.</summary>
    internal sealed class ReglagesGuilde : IDeclareReglages
    {
        public const string Module = "Guilde";
        public const string MembresMaxReglage = "guilde.membres_max";
        public const string InvitationReglage = "guilde.invitation_secondes";
        public const string NoteMaxReglage = "guilde.note_max";
        public const string NomDeRangMaxReglage = "guilde.nom_de_rang_max";
        public const string RangsMaxReglage = "guilde.rangs_max";
        public const string CandidatureMaxReglage = "guilde.candidature_max";
        public const string EntreesEtAchatsPourTousReglage = "guilde.entrees_et_achats_pour_tous";
        public const string CreationGemmeReglage = "guilde.creation_gemme";
        public const string CreationGemmeObjetReglage = "guilde.creation_gemme_objet";

        private const long InvitationParDefaut = 300, NoteParDefaut = 60, NomDeRangParDefaut = 30, RangsParDefaut = 50, CandidatureParDefaut = 2000;
        private const bool EntreesEtAchatsParDefaut = false; // D1b-237 : les droits des rangs, comme l'officiel
        // Étape D1b-212 (n° 11) : l'officiel Dofus 3 consomme toujours une Guildalogemme à la création.
        private const bool CreationGemmeParDefaut = true;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(MembresMaxReglage, Module,
                "Membres au plus dans une guilde (officiel Dofus 3 : 350 dès le niveau 1 ; le jeu affiche toujours « / 350 »).",
                GuildStore.OfficialMaxMembers, 1, 10_000);
            yield return Reglage.Nombre(InvitationReglage, Module,
                "Secondes pendant lesquelles une invitation de guilde peut être acceptée.", InvitationParDefaut, 10, 86_400);
            yield return Reglage.Nombre(NoteMaxReglage, Module,
                "Caractères au plus dans la note d'un membre (officiel : 60).", NoteParDefaut, 1, 1_000);
            yield return Reglage.Nombre(NomDeRangMaxReglage, Module,
                "Caractères au plus dans le nom d'un rang de guilde.", NomDeRangParDefaut, 1, 200);
            yield return Reglage.Nombre(RangsMaxReglage, Module,
                "Rangs au plus dans une guilde.", RangsParDefaut, 4, 500);
            yield return Reglage.Nombre(CandidatureMaxReglage, Module,
                "Caractères au plus dans le message d'une candidature.", CandidatureParDefaut, 1, 10_000);
            // Étape D1b-122 : avant les droits des rangs, tout membre invitait, traitait les candidatures et achetait
            // un oracle. On ne ferme pas ce qui marchait : oui = comme avant ; non = seulement les rangs qui ont
            // « Gérer les candidatures et invitations » (6) ou « Gérer les achats » (38), comme l'officiel.
            yield return Reglage.OuiNon(EntreesEtAchatsPourTousReglage, Module,
                "Tout membre peut inviter, traiter les candidatures et acheter un oracle (non = seulement les rangs qui en ont le droit, comme l'officiel).",
                EntreesEtAchatsParDefaut);
            yield return Reglage.OuiNon(CreationGemmeReglage, Module,
                "Créer une guilde demande et consomme une Guildalogemme (officiel Dofus 3 : oui ; non = création sans objet).",
                CreationGemmeParDefaut);
            yield return Reglage.Nombre(CreationGemmeObjetReglage, Module,
                "Objet consommé à la création d'une guilde (modèle ; 1575 = Guildalogemme).",
                Handlers.GuildHandler.GuildalogemTemplate, 1, int.MaxValue);
        }

        /// <summary>D1b-212 : la création de guilde consomme-t-elle une gemme (oui au départ, comme l'officiel) ?</summary>
        internal static bool CreationAvecGemme()
        {
            try { return ReglagesServeur.Booleen(CreationGemmeReglage); }
            catch { return CreationGemmeParDefaut; }
        }

        /// <summary>D1b-212 : le modèle de l'objet consommé à la création (repli : la Guildalogemme).</summary>
        internal static int GemmeDeCreation() => Entier(CreationGemmeObjetReglage, Handlers.GuildHandler.GuildalogemTemplate);

        internal static int MembresMax() => Entier(MembresMaxReglage, GuildStore.OfficialMaxMembers);
        internal static TimeSpan DureeInvitation() => TimeSpan.FromSeconds(Entier(InvitationReglage, InvitationParDefaut));
        internal static int NoteMax() => Entier(NoteMaxReglage, NoteParDefaut);
        internal static int NomDeRangMax() => Entier(NomDeRangMaxReglage, NomDeRangParDefaut);
        internal static int RangsMax() => Entier(RangsMaxReglage, RangsParDefaut);
        internal static int CandidatureMax() => Entier(CandidatureMaxReglage, CandidatureParDefaut);

        /// <summary>Inviter, candidatures et achats ouverts à tout membre (oui au départ).</summary>
        internal static bool EntreesEtAchatsPourTous()
        {
            try { return ReglagesServeur.Booleen(EntreesEtAchatsPourTousReglage); }
            catch { return EntreesEtAchatsParDefaut; }
        }

        /// <summary>Sans service de réglages (tests, outil), la valeur de départ.</summary>
        private static int Entier(string cle, long defaut)
        {
            long valeur;
            try { valeur = ReglagesServeur.Entier(cle); }
            catch { valeur = defaut; }
            return (int)Math.Clamp(valeur <= 0 ? defaut : valeur, 1, int.MaxValue);
        }
    }
}
