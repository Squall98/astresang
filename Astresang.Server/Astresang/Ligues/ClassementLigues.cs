using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Ligues
{
    /// <summary>
    /// L'onglet « Classement → Kolizéum » du jeu (étape D1b-279b). Les trois demandes de
    /// <c>KoliLadderTabUI.SendAskLadderSearch</c> (lues par REA : <c>egd.xkp</c>) et leurs réponses (<c>egf.eai</c>,
    /// <c>egf.hvx</c>, <c>egf.gft</c>, converties par <c>bo.mor</c>, affichées par <c>SetCommonInfos</c>) :
    /// </summary>
    /// <remarks>
    /// <code>
    ///   iqy { 1: bool*, 2: mode lsg, 3: int, 4: int }        la liste           → iqt { 1: iqx* }
    ///   iqu { 1: int, 2: int, 3: mode lsg, 4: int }          ma ligne (épinglée) → iqw { 1: iqx }
    ///   iqz { 1: int, 2: mode lsg, 3: int, 4: nom }          recherche par nom  → iqv { 1: iqx* }
    ///   iqx { 1: rang, 2: victoires (« lbl_winrate »), 3: ipx, 4: ligue, 5: cote (« lbl_score »), 6: non lu }
    ///   ipx { 2: serveur, 3: classe, 4: nom, 5: sexe, 6: niveau, 7: id (int) ; 1 : non lu }
    /// </code>
    /// Les filtres de classe et de niveau de la demande ne sont pas appliqués (leur sens n'est pas lu) :
    /// la liste rend toute la saison du mode, par cote.
    /// </remarks>
    internal sealed class ClassementLigues : IDeclareMessages
    {
        internal const string Liste = "iqy", MaLigne = "iqu", Recherche = "iqz";
        internal const string RepListe = "iqt", RepMaLigne = "iqw", RepRecherche = "iqv";
        internal const int Taille = 100;

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(Liste, "classement du Kolizéum : la liste", c => RepondreAsync(c, Liste));
            yield return new RouteMessage(MaLigne, "classement du Kolizéum : ma ligne", c => RepondreAsync(c, MaLigne));
            yield return new RouteMessage(Recherche, "classement du Kolizéum : chercher un nom", c => RepondreAsync(c, Recherche));
        }

        /// <summary>Une ligne : la cote et ce qu'il faut du personnage.</summary>
        internal sealed record Ligne(int Rang, CoteKolizeum Cote, string Nom, int Classe, int Sexe, int Niveau);

        /// <summary>Le mode (1 à 3 par camp) d'une valeur lsg (0 = 1 contre 1).</summary>
        internal static int Mode(long lsg) => (int)Math.Clamp(lsg + 1, 1, 3);

        private static async Task RepondreAsync(ContexteMessage c, string op)
        {
            if (!c.Session.HasCharacter) return;
            byte[] corps = ConnectionProtocol.ReadPayload(c.Payload, op) ?? Array.Empty<byte>();
            long id = ConnectionProtocol.RequestId(c.Payload);
            var champs = ProtoMessage.Parse(corps).Fields;
            long Entier(int n) => champs.FirstOrDefault(f => f.FieldNumber == n && f.WireType == 0)?.VarIntValue ?? 0;
            string Texte(int n) => champs.FirstOrDefault(f => f.FieldNumber == n && f.WireType == 2) is { } f
                ? System.Text.Encoding.UTF8.GetString(f.BytesValue) : "";

            byte[] reponse;
            string rep;
            int n;
            switch (op)
            {
                case Liste:
                {
                    var lignes = Lignes(Mode(Entier(2)), null, Taille);
                    reponse = ConstruireListe(lignes);
                    rep = RepListe; n = lignes.Count;
                    break;
                }
                case MaLigne:
                {
                    var moi = Lignes(Mode(Entier(3)), null, int.MaxValue).FirstOrDefault(l => l.Cote.Personnage == c.Session.CharacterId);
                    reponse = moi == null ? Array.Empty<byte>() : Pb.New().Msg(1, Iqx(moi)).Build();
                    rep = RepMaLigne; n = moi == null ? 0 : 1;
                    break;
                }
                default:
                {
                    string nom = Texte(4);
                    var lignes = Lignes(Mode(Entier(2)), nom, Taille);
                    reponse = ConstruireListe(lignes);
                    rep = RepRecherche; n = lignes.Count;
                    break;
                }
            }
            await c.EnvoyerAsync(ConnectionProtocol.Answer(rep, reponse, id));
            Console.WriteLine($"[Ligues] Classement du Kolizéum ({op} → {rep}) : {n} ligne(s) pour {c.Session.CharacterId}.");
        }

        /// <summary>Les lignes de la saison en cours pour un mode, par cote ; <paramref name="nom"/> filtre (contient).</summary>
        internal static List<Ligne> Lignes(int mode, string? nom, int max)
        {
            var donnees = ServiceLigues.Donnees;
            if (donnees == null || !ReglagesServeur.Booleen(ReglagesLigues.Actif)) return new List<Ligne>();
            using var connexion = new SqliteConnection(ServiceLigues.Chaine());
            connexion.Open();
            MagasinLigues.Initialiser(connexion);
            var saison = ServiceLigues.SaisonCourante(donnees, connexion);
            if (saison == null) return new List<Ligne>();
            return Classer(MagasinLigues.Classement(connexion, mode, saison.Id), Personnage, nom, max);
        }

        /// <summary>Le personnage d'une ligne (nom, classe, sexe, niveau) ; remplacé dans les tests.</summary>
        internal static Func<long, (string Nom, int Classe, int Sexe, int Niveau)?> Personnage { get; set; } = id =>
        {
            var p = DatabaseManager.GetCharacterById(id);
            return p == null ? null : (p.Name ?? "", p.Breed, p.Sex, p.Level);
        };

        /// <summary>Rangs (1 = première cote ; à cote égale, le même rang) puis filtre de nom.</summary>
        internal static List<Ligne> Classer(IEnumerable<CoteKolizeum> cotes,
            Func<long, (string Nom, int Classe, int Sexe, int Niveau)?> personnage, string? nom, int max)
        {
            var lignes = new List<Ligne>();
            int position = 0, rang = 0, precedente = int.MinValue;
            foreach (var c in cotes.OrderByDescending(c => c.Cote).ThenBy(c => c.Personnage))
            {
                position++;
                if (c.Cote != precedente) { rang = position; precedente = c.Cote; }
                var p = personnage(c.Personnage);
                if (p == null) continue;
                if (!string.IsNullOrWhiteSpace(nom) && p.Value.Nom.IndexOf(nom.Trim(), StringComparison.OrdinalIgnoreCase) < 0) continue;
                lignes.Add(new Ligne(rang, c, p.Value.Nom, p.Value.Classe, p.Value.Sexe, p.Value.Niveau));
                if (lignes.Count >= max) break;
            }
            return lignes;
        }

        internal static byte[] ConstruireListe(IEnumerable<Ligne> lignes)
        {
            var pb = Pb.New();
            foreach (var l in lignes) pb.Msg(1, Iqx(l));
            return pb.Build();
        }

        internal static Pb Iqx(Ligne l)
        {
            var ipx = Pb.New()
                .VarIfNotZero(2, DatabaseManager.DefaultServerId)
                .VarIfNotZero(3, l.Classe)
                .StrIfNotEmpty(4, l.Nom)
                .VarIfNotZero(5, l.Sexe)
                .VarIfNotZero(6, l.Niveau)
                .VarIfNotZero(7, unchecked((int)l.Cote.Personnage));
            return Pb.New()
                .VarIfNotZero(1, l.Rang)
                .VarIfNotZero(2, l.Cote.Victoires)
                .Msg(3, ipx)
                .VarIfNotZero(4, l.Cote.Ligue)
                .VarIfNotZero(5, l.Cote.Cote);
        }
    }
}
