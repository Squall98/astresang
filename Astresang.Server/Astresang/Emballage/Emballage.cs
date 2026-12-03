using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Emballage
{
    /// <summary>
    /// Les cadeaux emballés (étape D1b-306) : les règles, sans réseau ni base (testées telles quelles).
    /// </summary>
    /// <remarks>
    /// <para>Les effets, nommés dans le client 3.6.10.11 (énumération <c>ActionId</c> de
    /// <c>Ankama.Dofus.Core.DataCenter</c>) : 1082 <c>ItemGiftOpen</c> « Emballé par : #4 » (sur les 15 cadeaux 13006-13008,
    /// 13141-13152 : les utiliser les ouvre), 1083 <c>ItemGiftPacking</c> (sur les 16 papiers, type 154 : Value = le
    /// cadeau qu'il fait), 1084 <c>ItemGiftContent</c> (#1, le contenu), 1085 <c>ItemGiftQuantity</c> « Quantité : #1 »,
    /// 1086 <c>ItemGiftTarget</c> « Pour : #4 » et 1087 <c>ItemGiftChooseTarget</c> « Écrire un nom » (Étiquette vierge
    /// 13013, Value = 13014 l'Étiquette du cadeau).</para>
    /// <para>À l'officiel on emballe à l'« atelier d'emballage » (compétence 209 <c>WrapGift</c>, textes 108930 et 308668 :
    /// papier + objet, l'étiquette en option). Aucun élément du monde 3.6 ne porte cette compétence (aucun atelier connu,
    /// aucune recette) : l'emballage passe ici par la commande <c>.emballer</c> (supposée, réglable le jour où un atelier
    /// sera posé : <see cref="Emballer"/> ne dépend pas du geste). L'étiquette s'écrit au nom d'un joueur collé à soi
    /// (texte 308672 : « la personne doit être à côté de toi »).</para>
    /// </remarks>
    public static class Emballage
    {
        public const int EffetOuvrir = 1082;
        public const int EffetPapier = 1083;
        public const int EffetContenu = 1084;
        public const int EffetQuantite = 1085;
        public const int EffetPour = 1086;
        public const int EffetEtiquetteVierge = 1087;

        /// <summary>L'Étiquette du cadeau, écrite (Value de 1087 sur l'Étiquette vierge 13013).</summary>
        public const int EtiquetteEcrite = 13014;
        public const int EtiquetteVierge = 13013;

        /// <summary>Le type des papiers et de l'étiquette écrite (« Emballage »).</summary>
        public const int TypeEmballage = 154;

        /// <summary>« Lié au personnage » (981), « lié au compte » (982) : ne se donne pas, ne s'emballe pas.</summary>
        public static readonly HashSet<int> Lies = new() { 981, 982 };

        public enum Refus { Aucun, PasDePapier, PasDObjet, Quantite, ObjetLie, DejaEmballe, EtiquetteVide }

        /// <summary>Le cadeau que fait un papier (1083), ou 0.</summary>
        public static int CadeauDuPapier(IEnumerable<Equipment.ItemEffect> effetsDuPapier)
            => (int)(effetsDuPapier.FirstOrDefault(e => e.Effect == EffetPapier).Value);

        /// <summary>Le nom écrit sur une étiquette (1086), ou null.</summary>
        public static string? NomSurEtiquette(IEnumerable<Equipment.ItemEffect> effets)
        {
            string? t = effets.FirstOrDefault(e => e.Effect == EffetPour).Text;
            return string.IsNullOrWhiteSpace(t) ? null : t;
        }

        /// <summary>
        /// Ce qui empêche d'emballer : le papier doit faire un cadeau, l'objet être là en assez grand nombre, ne pas être
        /// lié, ni être déjà un cadeau, un papier ou une étiquette ; une étiquette donnée doit porter un nom.
        /// </summary>
        public static Refus Verifier(int cadeau, int modeleObjet, int typeObjet, IReadOnlyList<Equipment.ItemEffect>? effetsModele,
                                     int quantiteVoulue, int quantiteDispo, bool etiquetteDonnee, string? nomEtiquette)
        {
            if (cadeau <= 0) return Refus.PasDePapier;
            if (modeleObjet <= 0 || quantiteDispo <= 0) return Refus.PasDObjet;
            if (quantiteVoulue <= 0 || quantiteVoulue > quantiteDispo) return Refus.Quantite;
            var effets = effetsModele ?? Array.Empty<Equipment.ItemEffect>();
            if (effets.Any(e => Lies.Contains(e.Effect))) return Refus.ObjetLie;
            if (typeObjet == TypeEmballage || modeleObjet == EtiquetteVierge
                || effets.Any(e => e.Effect is EffetOuvrir or EffetPapier or EffetEtiquetteVierge))
                return Refus.DejaEmballe;
            if (etiquetteDonnee && string.IsNullOrWhiteSpace(nomEtiquette)) return Refus.EtiquetteVide;
            return Refus.Aucun;
        }

        /// <summary>
        /// Les effets du cadeau : « Emballé par » (le nom de qui emballe), le contenu (Value = le modèle, DiceNum = le
        /// numéro de la fiche du contenu), la quantité, et « Pour » si une étiquette est collée.
        /// </summary>
        public static List<Equipment.ItemEffect> EffetsDuCadeau(string emballeur, int modeleContenu, int quantite,
                                                                long fiche, string? pour)
        {
            var effets = new List<Equipment.ItemEffect>
            {
                new(EffetOuvrir, 0, 0, 0, emballeur),
                new(EffetContenu, modeleContenu, fiche, 0),
                new(EffetQuantite, quantite, 0, 0),
            };
            if (!string.IsNullOrWhiteSpace(pour)) effets.Add(new(EffetPour, 0, 0, 0, pour));
            return effets;
        }

        /// <summary>Le numéro de la fiche du contenu d'un cadeau (DiceNum de 1084), ou 0 : un cadeau vide.</summary>
        public static long FicheDuCadeau(IEnumerable<Equipment.ItemEffect> effets)
            => effets.FirstOrDefault(e => e.Effect == EffetContenu).DiceNum;

        /// <summary>Les effets de l'étiquette écrite : « Pour : nom ».</summary>
        public static List<Equipment.ItemEffect> EffetsEtiquette(string pour) => new() { new(EffetPour, 0, 0, 0, pour) };

        /// <summary>
        /// Le joueur à qui l'étiquette s'adresse : un autre personnage de la carte, sur une case voisine (distance 1) ;
        /// le plus proche d'abord, puis par nom. Null : personne à côté.
        /// </summary>
        public static string? Destinataire(long moi, int maCase, IEnumerable<(long Perso, string Nom, int Case)> surLaCarte,
                                           Func<int, int, int> distance)
            => surLaCarte.Where(p => p.Perso != moi && !string.IsNullOrWhiteSpace(p.Nom) && distance(maCase, p.Case) == 1)
                         .OrderBy(p => p.Nom, StringComparer.OrdinalIgnoreCase)
                         .Select(p => p.Nom).FirstOrDefault();
    }
}
