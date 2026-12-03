using System.Collections.Generic;
using System.Text;
using Astresang.Protocol;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Identite.ChangementClasse
{
    /// <summary>
    /// Les messages de la fenêtre de remodelage du client 3.6 (étape D1b-296), trouvés par REA à l'étape D1b-271
    /// (<c>Astresang\docs\opcodes-v1-systemes.md</c>, intégré en V382, « Changement de classe et relooking ») :
    /// <list type="bullet">
    /// <item><c>kkz</c> { f1 type } (serveur → jeu) : ouvre une fenêtre ; type 4 = la fenêtre de création en mode
    /// « changement de classe », type 3 = le relooking (nom, couleurs, sexe) ;</item>
    /// <item><c>lwe</c> { f1 classe, f2 tête calculée pour (classe, sexe), f3 sexe, f4 visage choisi, f5 nom, f6 couleurs }
    /// (jeu → serveur) : validation du changement de classe. Vu avec le vrai jeu (D1b-296, Osamodas choisi) : f1 2, f2 6,
    /// f4 17 (la tête, numéro de <c>Heads</c>), f5 le nom, 6 couleurs ; f2 n'est donc pas une tête du serveur ;</item>
    /// <item><c>lvq</c> { f1 visage choisi, f2 couleurs, f3 nom, f4 sexe, f5 tête calculée } : validation du relooking ;</item>
    /// <item><c>lwd</c> { f1 résultat (0 = réussi, supposé), f2 texte } (serveur → jeu) : la réponse.</item>
    /// </list>
    /// Aucun de ces quatre codes n'est dans la liste des numéros de champ faux du .proto (D1b-271,
    /// <c>Astresang\datos\v1-systemes\ecarts-proto-3.6.10.10.json</c>).
    /// </summary>
    public static class ProtocoleRemodelage
    {
        public const string OuvrirFenetre = "kkz";
        public const string AvecClasse = "lwe";
        public const string SansClasse = "lvq";
        public const string Resultat = "lwd";
        public const string Modifie = "lwb";

        /// <summary>Types de fenêtre de <c>kkz</c>.</summary>
        public const int FenetreClasse = 4, FenetreRelooking = 3;

        /// <summary>La fenêtre qu'ouvre ce qui attend : la classe si elle est permise, sinon le relooking.</summary>
        public static int FenetrePour(ChangementsPermis permis)
            => permis.HasFlag(ChangementsPermis.Classe) ? FenetreClasse : FenetreRelooking;

        public static byte[] Ouvrir(int type) => Pb.New().Var(1, type).Build();

        /// <summary>
        /// Le personnage modifié (étape D1b-296b, REA <c>fqb.bhqv</c>) : <c>lwb</c> { f1 nom, f2 sexe, f3 classe, f4 tête,
        /// f5 aspect (<c>lhg</c>) }. Le jeu met à jour le personnage puis appelle <c>fqb.bhsf</c>, qui ferme les fenêtres
        /// 12 et 11 (11 = la fenêtre de création ouverte en mode modification par <c>fqb.bhsc</c>) : c'est ce qui la ferme
        /// après « JOUER ». <c>lwd</c> seul ne la ferme pas (<c>fqb.bhqu</c> : met le nom de son f2 et remet la fenêtre de
        /// renommage à zéro).
        /// </summary>
        public static byte[] PersonnageModifie(string nom, int sexe, int classe, int tete, byte[] aspect)
            => Pb.New().Str(1, nom).VarIfNotZero(2, sexe).Var(3, classe).Var(4, tete).Bytes(5, aspect).Build();

        /// <summary>Le nom porté par la réponse réussie (<c>fqb.bhqu</c> le met au personnage).</summary>
        public static byte[] ReponseReussie(string nom) => Pb.New().Str(2, nom).Build();

        /// <summary>La réponse : 0 réussi ; sinon un code de refus et le texte.</summary>
        public static byte[] Reponse(int code, string texte = "")
        {
            var pb = Pb.New();
            if (code != 0) pb.Var(1, code);
            if (!string.IsNullOrEmpty(texte)) pb.Str(2, texte);
            return pb.Build();
        }

        public static ChoixRemodelage LireAvecClasse(byte[] corps)
        {
            int? classe = null, tete = null, sexe = null, visage = null; string? nom = null; List<long>? couleurs = null;
            foreach (var f in ProtoMessage.Parse(corps).Fields)
            {
                switch (f.FieldNumber)
                {
                    case 1 when f.WireType == 0: classe = (int)f.VarIntValue; break;
                    case 2 when f.WireType == 0: tete = (int)f.VarIntValue; break;
                    case 3 when f.WireType == 0: sexe = (int)f.VarIntValue; break;
                    case 4 when f.WireType == 0: visage = (int)f.VarIntValue; break;
                    case 5 when f.WireType == 2: nom = Encoding.UTF8.GetString(f.BytesValue); break;
                    case 6: Couleur(f, ref couleurs); break;
                }
            }
            return new ChoixRemodelage(classe, sexe ?? 0, tete, nom, couleurs, visage);
        }

        public static ChoixRemodelage LireSansClasse(byte[] corps)
        {
            int? tete = null, sexe = null, visage = null; string? nom = null; List<long>? couleurs = null;
            foreach (var f in ProtoMessage.Parse(corps).Fields)
            {
                switch (f.FieldNumber)
                {
                    case 1 when f.WireType == 0: visage = (int)f.VarIntValue; break;
                    case 2: Couleur(f, ref couleurs); break;
                    case 3 when f.WireType == 2: nom = Encoding.UTF8.GetString(f.BytesValue); break;
                    case 4 when f.WireType == 0: sexe = (int)f.VarIntValue; break;
                    case 5 when f.WireType == 0: tete = (int)f.VarIntValue; break;
                }
            }
            return new ChoixRemodelage(null, sexe ?? 0, tete, nom, couleurs, visage);
        }

        /// <summary>Une couleur seule (varint) ou toutes d'un coup (paquet) ; -1 = celle de la classe.</summary>
        private static void Couleur(ProtoField f, ref List<long>? couleurs)
        {
            couleurs ??= new List<long>();
            if (f.WireType == 0) { couleurs.Add(Signe(f.VarIntValue)); return; }
            if (f.WireType != 2) return;
            ulong v = 0; int dec = 0;
            foreach (byte b in f.BytesValue)
            {
                v |= (ulong)(b & 0x7F) << dec;
                if ((b & 0x80) != 0) { dec += 7; continue; }
                couleurs.Add(Signe((long)v));
                v = 0; dec = 0;
            }
        }

        /// <summary>Un int32 négatif voyage sur 10 octets : on le ramène à 32 bits.</summary>
        private static long Signe(long v) => (int)v;
    }
}
