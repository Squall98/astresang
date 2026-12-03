using System;
using System.Collections.Generic;
using System.Text;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Social
{
    /// <summary>
    /// Les messages de la fenêtre sociale du client 3.6.10.11 (étape D1b-31), lus dans le client avec la
    /// carte et REA (`developpement\D1b-31-…\essais\rea\`). Rien n'est tiré d'une capture : aucune des
    /// 242 captures n'ajoute un contact. Les noms à trois lettres sont ceux de cette version du client.
    ///
    /// Le client range quatre listes (service social, offsets 0xA8 à 0xC0) :
    ///   amis (contacts réciproques)   kqg { f1 répété kqm, f2 enum }       ajout     knn { f2 kqm }
    ///   contacts (à sens unique)       koj { f1 map, f2 répété kpr }        ajout     koh { f1 kpr }
    ///   ignorés (de la session)        rien au chargement                   ajout     kpy { f1 kpw { f1 kph } }
    ///   ennemis (« bloqués »)          koi { f2 répété kph } (f1 non lu)    ajout     knt { f1 kph, f2 kph }
    /// Retraits : contact ou ami → kpi { f1 vrai, f2 lfi } ; ignoré → kox { f1 kov { f1 lfi } } ;
    /// ennemi → knk { f3 kni { f1 lfi } }.
    ///
    /// Ce que le client envoie (FriendsUI.RefreshData et le menu du joueur) :
    ///   knm, kno, kny (vides)  les trois listes, à l'ouverture de la fenêtre puis régulièrement
    ///                          (ce sont les « demandes de fiche » vues 500 fois jusqu'au 16/10)
    ///   koq { f2 lgf }         ajouter en contact         kok { f1 lgf }       ajouter en ennemi
    ///   kpa { f1 lgf, f2 enum } ignorer                   kog { f2 compte }    retirer un contact
    ///   kqd { f1 compte }      retirer un ennemi          kpl { f1 compte }    ne plus ignorer
    /// lgf = { f1 genre, f2 lgd, oneof f3 lgd { f1 pseudo, f3 tag } | f4 lgc { f1 nom du personnage } }.
    ///
    /// Une ligne d'ami (kqm → classe ic du client) : f1 compte, f2 ligue, f7 lfi { pseudo, tag }, f6 état,
    /// f5 kqk = le personnage connecté (absent : hors ligne) { f1 lcf { f1 statut 1 = disponible },
    /// f3 len = alliance, f5 niveau, f6 les = guilde (le bloc de guilde habituel), f8 points de succès,
    /// f9 classe, f10 humeur, f11 id, f12 havre-sac ouvert aux amis, f13 sexe (1 = femme), f14 nom }
    /// (champs de la fenêtre lus par D1b-133, FriendsUI.SetFriendsInfo). Un contact (kpr → classe hy) :
    /// f2 compte, f4 lfi, f5 état, f1 kpp { f2, f3 nom, f4 id, f5 lcf } si on montre le personnage.
    /// Un ennemi ou un ignoré (kph → ib / if) : f1 lfi, f4 compte.
    /// </summary>
    public static class ProtocoleSocial
    {
        // Ce que le client envoie.
        public const string DemandeAmis = "knm";
        public const string DemandeContacts = "kno";
        public const string DemandeEnnemis = "kny";
        public const string AjouterContact = "koq";
        public const string AjouterEnnemi = "kok";
        public const string Ignorer = "kpa";
        public const string RetirerContact = "kog";
        public const string RetirerEnnemi = "kqd";
        public const string NePlusIgnorer = "kpl";

        /// <summary>
        /// La case « masquer mon statut » de la fenêtre Amis (étape D1b-72, <c>FriendsUI</c> → <c>fhf.bezo</c>,
        /// <c>essais\rea\amis.c</c> et <c>social.c</c> du dossier de l'étape) : <c>kon { f1 kol, f2 bool }</c>,
        /// f2 = partager son statut (la case NON cochée) ; case cochée = f2 faux, donc absent.
        /// Le jeu l'envoie aussi à chaque connexion, depuis l'option de compte qu'il garde (fausse d'origine :
        /// <c>kon</c> vide), voir <see cref="ReglagesStatut"/> (étape D1b-100).
        /// </summary>
        public const string PartagerStatut = "kon";

        /// <summary>
        /// La réponse du serveur : <c>knz { f1 bool }</c>, f1 = statut partagé (lu dans le client, étape D1b-100 :
        /// <c>fhk.bfbh</c> → événement <c>cki</c> → <c>FriendsUI.OnShareStatusState</c>, qui met la case
        /// « masquer » à l'inverse de f1).
        /// </summary>
        public const string EtatStatut = "knz";

        /// <summary>knz : l'état du statut retenu par le serveur.</summary>
        public static byte[] EtatDuStatut(bool partage) => Pb.New().VarIfNotZero(1, partage ? 1 : 0).Build();

        /// <summary>
        /// L'état d'une option « me prévenir » renvoyé au jeu (knl, kod, kof, kpe ; étape D1b-133,
        /// <see cref="OptionsSociales"/>) : { f1 bool }.
        /// </summary>
        public static byte[] EtatDeLOption(bool oui) => Pb.New().VarIfNotZero(1, oui ? 1 : 0).Build();

        /// <summary>
        /// « Rejoindre en spectateur » d'un ami en combat (<c>FriendsUI.RequestSpectatorMode</c>) :
        /// <c>kal { f2 personnage }</c>.
        /// </summary>
        public const string RejoindreEnSpectateur = "kal";

        // Ce que le serveur répond.
        public const string ListeAmis = "kqg";
        public const string ListeContacts = "koj";
        public const string ListeEnnemis = "koi";
        public const string AmiAjoute = "knn";
        public const string ContactAjoute = "koh";
        public const string ContactRetire = "kpi";
        public const string EnnemiAjoute = "knt";
        public const string EnnemiRetire = "knk";
        public const string IgnoreAjoute = "kpy";
        public const string IgnoreRetire = "kox";

        /// <summary>Statut « disponible » (lcf.f1) : le client écrit « Disponible » et colore la ligne.</summary>
        public const int StatutDisponible = 1;

        /// <summary>
        /// État du compte dans la ligne (enum lay, f6/f5) : 0 hors ligne, 1 en jeu, 2 en combat (étape D1b-133 :
        /// <c>FriendsUI.BindMutual</c> montre « rejoindre en spectateur » si et seulement si l'état vaut 2 ; tout
        /// ami connecté l'avait). « En ligne » vient de la présence du personnage (kqk), pas de ce champ.
        /// </summary>
        public const int HorsLigne = 0, EnJeu = 1, EnCombat = 2;

        /// <summary>Le personnage connecté d'une ligne : ce que montre la fenêtre (niveau, classe, nom, guilde, succès).</summary>
        /// <param name="Guilde">Le bloc de guilde (<c>GuildProtocol.GuildBlock</c>), null sans guilde.</param>
        public sealed record PersoEnLigne(long Id, string Nom, int Niveau, int Classe, int Sexe,
                                          bool AuCombat = false, byte[]? Guilde = null, int PointsDeSucces = 0);

        private static int Etat(Personne p) => p.Perso == null ? HorsLigne : p.Perso.AuCombat ? EnCombat : EnJeu;

        /// <summary>Une personne d'une liste : son compte (pseudo, tag) et son personnage s'il est en jeu.</summary>
        public sealed record Personne(long Compte, string Pseudo, string Tag, PersoEnLigne? Perso);

        /// <summary>Qui le joueur a tapé ou cliqué : un pseudo de compte avec son tag, ou un nom de personnage.</summary>
        public sealed record Cible(string Nom, string Tag, bool EstUnCompte);

        private static Pb Lfi(Personne p) => Pb.New().Str(1, p.Pseudo ?? "").Str(2, p.Tag ?? "");

        private static Pb Statut() => Pb.New().Var(1, StatutDisponible);

        /// <summary>kqm : une ligne d'ami.</summary>
        public static Pb LigneAmi(Personne p)
        {
            var m = Pb.New().Var(1, p.Compte);
            if (p.Perso is { } perso)
            {
                var k = Pb.New().Msg(1, Statut()).VarIfNotZero(5, perso.Niveau);
                if (perso.Guilde is { Length: > 0 } guilde) k.Bytes(6, guilde);
                m.Msg(5, k
                    .VarIfNotZero(8, perso.PointsDeSucces)
                    .VarIfNotZero(9, perso.Classe)
                    .Var(11, perso.Id)
                    .VarIfNotZero(13, perso.Sexe == 1 ? 1 : 0)
                    .Str(14, perso.Nom ?? ""));
            }
            return m.VarIfNotZero(6, Etat(p)).Msg(7, Lfi(p));
        }

        /// <summary>kpr : une ligne de contact.</summary>
        public static Pb LigneContact(Personne p)
        {
            var m = Pb.New();
            if (p.Perso is { } perso)
            {
                m.Msg(1, Pb.New().VarIfNotZero(2, perso.Niveau).Str(3, perso.Nom ?? "").Var(4, perso.Id).Msg(5, Statut()));
            }
            return m.Var(2, p.Compte).Msg(4, Lfi(p)).VarIfNotZero(5, Etat(p));
        }

        /// <summary>kph : une ligne d'ennemi ou d'ignoré.</summary>
        public static Pb LigneBloque(Personne p) => Pb.New().Msg(1, Lfi(p)).Var(4, p.Compte);

        public static byte[] Amis(IEnumerable<Personne> amis)
        {
            var m = Pb.New();
            foreach (var p in amis) m.Msg(1, LigneAmi(p));
            return m.Build();
        }

        public static byte[] Contacts(IEnumerable<Personne> contacts)
        {
            var m = Pb.New();
            foreach (var p in contacts) m.Msg(2, LigneContact(p));
            return m.Build();
        }

        public static byte[] Ennemis(IEnumerable<Personne> ennemis)
        {
            var m = Pb.New();
            foreach (var p in ennemis) m.Msg(2, LigneBloque(p));
            return m.Build();
        }

        /// <summary>
        /// knn : le client lit la ligne à l'offset 0x20, que la carte du client donne comme le champ 2 (le
        /// .proto tiré du client écrit « bool f2, kqm f3 » ; la classe a deux kqm, en 0x20 et 0x28).
        /// </summary>
        public static byte[] NouvelAmi(Personne p) => Pb.New().Msg(2, LigneAmi(p)).Build();
        public static byte[] NouveauContact(Personne p) => Pb.New().Msg(1, LigneContact(p)).Build();
        public static byte[] Retire(Personne p) => Pb.New().Var(1, 1).Msg(2, Lfi(p)).Build();
        public static byte[] NouvelEnnemi(Personne p) => Pb.New().Msg(1, LigneBloque(p)).Msg(2, LigneBloque(p)).Build();
        public static byte[] EnnemiEnMoins(Personne p) => Pb.New().Msg(3, Pb.New().Msg(1, Lfi(p))).Build();
        public static byte[] NouvelIgnore(Personne p) => Pb.New().Msg(1, Pb.New().Msg(1, LigneBloque(p))).Build();
        public static byte[] IgnoreEnMoins(Personne p) => Pb.New().Msg(1, Pb.New().Msg(1, Lfi(p))).Build();

        // ─── Lire ce que le client envoie ──────────────────────────────────────────────────

        /// <summary>
        /// La cible d'un koq, kok ou kpa : le lgf de son champ <paramref name="champ"/>. Un pseudo de compte
        /// (lgd, champ 2 ou 3 : f1 pseudo, f3 tag ou f2 tag en nombre) ou un nom de personnage (lgc, champ 4).
        /// </summary>
        public static Cible? LireCible(byte[]? message, int champ)
        {
            if (message == null) return null;
            foreach (var f in ProtoMessage.Parse(message).Fields)
            {
                if (f.FieldNumber == champ && f.WireType == 2) return LireLgf(f.BytesValue);
            }
            return null;
        }

        public static Cible? LireLgf(byte[] lgf)
        {
            foreach (var f in ProtoMessage.Parse(lgf).Fields)
            {
                if (f.WireType != 2) continue;
                if (f.FieldNumber is 2 or 3)
                {
                    string nom = "", tag = "";
                    foreach (var g in ProtoMessage.Parse(f.BytesValue).Fields)
                    {
                        if (g.FieldNumber == 1 && g.WireType == 2) nom = Texte(g.BytesValue);
                        else if (g.FieldNumber == 3 && g.WireType == 2) tag = Texte(g.BytesValue);
                        else if (g.FieldNumber == 2 && g.WireType == 0 && tag.Length == 0) tag = g.VarIntValue.ToString();
                    }
                    if (nom.Length > 0) return new Cible(nom.Trim(), tag.Trim(), EstUnCompte: true);
                }
                else if (f.FieldNumber == 4)
                {
                    foreach (var g in ProtoMessage.Parse(f.BytesValue).Fields)
                        if (g.FieldNumber == 1 && g.WireType == 2)
                        {
                            string nom = Texte(g.BytesValue).Trim();
                            if (nom.Length > 0) return new Cible(nom, "", EstUnCompte: false);
                        }
                }
            }
            return null;
        }

        /// <summary>Le nombre du champ <paramref name="champ"/> (le compte de kog, kqd, kpl).</summary>
        public static long LireNombre(byte[]? message, int champ)
        {
            if (message == null) return 0;
            foreach (var f in ProtoMessage.Parse(message).Fields)
                if (f.FieldNumber == champ && f.WireType == 0) return f.VarIntValue;
            return 0;
        }

        private static string Texte(byte[] b)
        {
            try { return Encoding.UTF8.GetString(b); }
            catch (Exception) { return ""; }
        }
    }
}
