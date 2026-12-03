using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin.ProfilPublic;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.FicheJoueur
{
    /// <summary>
    /// La fiche du joueur (« Informations » du menu d'un joueur ; la même s'ouvre depuis les membres de guilde,
    /// d'alliance et les liens du chat) : étape D1b-213, suite du n° 17.
    /// </summary>
    /// <remarks>
    /// Lu dans le client 3.6.10.11 (REA de <c>fhk.bfag</c> et de <c>PlayerInfoBase..ctor</c>) :
    /// <list type="bullet">
    /// <item>le jeu envoie <c>kxh { f1: vue, f2: personnage, f3 }</c> et attend une RÉPONSE (même identifiant de
    /// demande) : sans lui, <c>bfag</c> ne trouve pas la demande en attente et n'ouvre rien ;</item>
    /// <item><c>lad</c> est un oneof : f1 <c>lab { f1: erreur 0-2 }</c> (un texte d'erreur) ou f2 <c>kzy</c> ;</item>
    /// <item><c>kzy { f1: vues (General 0, Equipment 1, Ladder 2), f2: id, f3: date de mise à jour (DateTime.Parse),
    /// f4 kzu, f5 }</c> ;</item>
    /// <item><c>kzu</c> : f1 ornement, f3 classe, f5 titre, f6 en ligne, f7 niveau, f8 aspect, f9 fond, f10 sexe
    /// (0 = homme), f11 nom, f12 aura, f14 aspect avec la tenue.</item>
    /// </list>
    /// Confidentialité : les réglages du profil du site (<c>ProfilConfidentialite</c>) valent aussi ici. Par défaut, ce
    /// que montre l'officiel : nom, classe, niveau (bloc « personnage », visible de tous). L'onglet Équipement ne
    /// s'ouvre que si le réglage <see cref="ReglagesFicheJoueur.OngletEquipement"/> le permet ET que le bloc
    /// « equipement » est visible pour celui qui regarde.
    /// </remarks>
    public static class FicheDuJoueur
    {
        public const int VueGenerale = 0;
        public const int VueEquipement = 1;

        /// <summary>Ce que la fiche montre, une fois la confidentialité appliquée.</summary>
        public sealed record Fiche(long Id, string Nom, int Classe, int Sexe, int Niveau, bool EnLigne, byte[] Aspect,
                                   string MisAJour, IReadOnlyList<int> Vues);

        // ─── La réponse ───────────────────────────────────────────────────────────────────────

        /// <summary>Le corps de <c>lad</c> pour une fiche (oneof f2 = kzy).</summary>
        public static byte[] Corps(Fiche f)
        {
            var kzu = Pb.New()
                .VarIfNotZero(3, f.Classe)
                .VarIfNotZero(6, f.EnLigne ? 1 : 0)
                .VarIfNotZero(7, f.Niveau)
                .BytesIfNotEmpty(8, f.Aspect)
                .VarIfNotZero(10, f.Sexe)
                .StrIfNotEmpty(11, f.Nom)
                .BytesIfNotEmpty(14, f.Aspect);

            var kzy = Pb.New();
            if (f.Vues.Count > 0) kzy.Packed(1, f.Vues.Select(v => (long)v));
            kzy.Var(2, f.Id)
               .Str(3, f.MisAJour)
               .Msg(4, kzu);
            return Pb.New().Msg(2, kzy).Build();
        }

        /// <summary>Le corps de <c>lad</c> quand la fiche ne s'ouvre pas (oneof f1 = lab { f1: code }).</summary>
        public static byte[] Erreur(int code) => Pb.New().Msg(1, Pb.New().VarIfNotZero(1, code)).Build();

        /// <summary>
        /// La date lue par le jeu avec <c>DateTime.Parse</c> : toujours une date ISO (une chaîne vide le ferait planter).
        /// </summary>
        public static string Date(string? iso, DateTime repli)
        {
            var d = DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var lue) ? lue : repli;
            return d.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// La fiche de <paramref name="ch"/> vue par quelqu'un : <paramref name="voit"/> dit si un bloc du profil lui est
        /// visible. Sans le bloc « personnage », ni niveau ni présence en ligne (le nom et la classe se voient déjà en jeu).
        /// </summary>
        public static Fiche Composer(DatabaseManager.DbCharacter ch, Func<string, bool> voit, bool enLigne, byte[] aspect,
                                     bool ongletEquipement, DateTime maintenant)
        {
            bool personnage = voit(BlocsProfil.Personnage);
            var vues = new List<int> { VueGenerale };
            if (ongletEquipement && voit(BlocsProfil.Equipement)) vues.Add(VueEquipement);
            return new Fiche(ch.Id, ch.Name, ch.Breed, ch.Sex, personnage ? ch.Level : 0, personnage && enLigne,
                             aspect ?? Array.Empty<byte>(), Date(ch.LastConnection, maintenant), vues);
        }

        /// <summary>Qui voit quoi : les réglages du profil (et leurs valeurs par défaut si le module n'est pas là).</summary>
        internal static Func<string, bool> Visibilite(DatabaseManager.DbCharacter ch, long compteVisiteur)
        {
            if (ch.AccountId == compteVisiteur) return _ => true;
            var m = ServiceProfil.Magasin;
            if (m == null) return bloc => MagasinProfil.Voit(ServiceProfil.Defaut(bloc), Relation.Inconnu);
            try
            {
                var p = m.Personnage(ch.Name);
                var relation = p != null ? m.RelationDe(p, compteVisiteur) : Relation.Inconnu;
                var audiences = m.AudiencesDe(ch.Id, ServiceProfil.Defaut);
                return bloc => MagasinProfil.Voit(audiences.TryGetValue(bloc, out var a) ? a : ServiceProfil.Defaut(bloc), relation);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Fiche] Réglages du profil illisibles, valeurs par défaut : {ex.Message}");
                return bloc => MagasinProfil.Voit(ServiceProfil.Defaut(bloc), Relation.Inconnu);
            }
        }

        /// <summary>Le personnage demandé dans <c>kxh</c> (f2).</summary>
        public static long PersonnageDemande(byte[]? kxh)
        {
            foreach (var f in ProtoMessage.Parse(kxh ?? Array.Empty<byte>()).Fields)
                if (f.FieldNumber == 2 && f.WireType == 0) return f.VarIntValue;
            return 0;
        }

        // ─── La route ─────────────────────────────────────────────────────────────────────────

        public static async Task DemanderAsync(ContexteMessage c)
        {
            long id = ConnectionProtocol.RequestId(c.Payload);
            long cible = PersonnageDemande(ConnectionProtocol.ReadPayload(c.Payload, Op.Kxh));

            if (!ReglagesFicheJoueur.Active())
            {
                await c.EnvoyerAsync(ConnectionProtocol.Answer(Op.Lad, Erreur(ReglagesFicheJoueur.CodeErreur()), id));
                return;
            }

            var ch = DatabaseManager.GetCharacterById(cible);
            if (ch == null)
            {
                Console.WriteLine($"[Fiche] {c.Session.State.CharacterName} demande la fiche de {cible} : introuvable.");
                await c.EnvoyerAsync(ConnectionProtocol.Answer(Op.Lad, Erreur(ReglagesFicheJoueur.CodeErreur()), id));
                return;
            }

            byte[] aspect;
            try { aspect = BreedLookTable.BuildLook(ch.Breed, ch.Sex, ch.HeadId, null, ch.Id); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Fiche] Aspect de {ch.Name} impossible : {ex.Message}");
                aspect = Array.Empty<byte>();
            }

            bool enLigne = SessionRegistry.FindByCharacterVisible(ch.Id) != null;
            var fiche = Composer(ch, Visibilite(ch, c.Session.AccountId), enLigne, aspect,
                                 ReglagesFicheJoueur.OngletEquipementOuvert(), DateTime.Now);
            Console.WriteLine($"[Fiche] {c.Session.State.CharacterName} ouvre la fiche de {ch.Name} (vues {string.Join(",", fiche.Vues)}).");
            await c.EnvoyerAsync(ConnectionProtocol.Answer(Op.Lad, Corps(fiche), id));
        }
    }

    /// <summary>La route <c>kxh</c> (étape D1b-213).</summary>
    internal sealed class RoutesFicheDuJoueur : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(Op.Kxh, "fiche du joueur : ouvrir", FicheDuJoueur.DemanderAsync);
        }
    }

    /// <summary>Les réglages de la fiche du joueur (module « Profil »).</summary>
    internal sealed class ReglagesFicheJoueur : IDeclareReglages
    {
        public const string Actif = "fiche.active";
        public const string OngletEquipement = "fiche.onglet_equipement";
        public const string ErreurIntrouvable = "fiche.erreur_introuvable";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actif, ReglagesProfil.Module,
                "« Informations » du menu d'un joueur ouvre sa fiche dans le jeu (nom, classe, niveau, selon son profil).", true);
            yield return Reglage.OuiNon(OngletEquipement, ReglagesProfil.Module,
                "Ouvrir l'onglet Équipement de la fiche du joueur, pour ceux à qui son profil le montre (le serveur n'envoie pas encore son contenu).", false);
            yield return Reglage.Nombre(ErreurIntrouvable, ReglagesProfil.Module,
                "Le code d'erreur envoyé au jeu quand la fiche ne s'ouvre pas (0, 1 ou 2 : trois textes du jeu).", 0, 0, 2);
        }

        internal static bool Active() => ReglagesProfil.Oui(Actif, true);

        internal static bool OngletEquipementOuvert() => ReglagesProfil.Oui(OngletEquipement, false);

        internal static int CodeErreur() => (int)Math.Clamp(ReglagesProfil.Entier(ErreurIntrouvable, 0), 0, 2);
    }
}
