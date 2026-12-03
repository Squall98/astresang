using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.RechercheDonjon
{
    /// <summary>
    /// Les messages de la fenêtre officielle « Recherche de groupe › Donjons » de Dofus 3.6
    /// (<c>Core.UILogic.GroupSearch.DungeonMatchmaking</c>), décodés dans le client 3.6.10.11 par
    /// l'étape D1b-21 (carte du client, REA ; aucune capture). Détail : <c>docs/recherche-donjon.md</c>.
    /// </summary>
    /// <remarks>
    /// Sûr (lu dans le code qui construit ou lit le message) : la forme de chaque message et qui
    /// l'envoie. Vu à l'écran le 08/11/2026 : <see cref="GroupeTrouve"/> ouvre le popup « Recherche de groupe :
    /// un groupe du donjon a été trouvé pour votre recherche classique » avec « Quitter la file »
    /// (<see cref="Quitter"/>) et « Prêt à entrer » (<see cref="Accepter"/>). Pas encore trouvé : le message
    /// qui ferme ce popup une fois le groupe entré (il reste ouvert).
    /// </remarks>
    public static class ProtocoleRechercheDonjon
    {
        /// <summary>
        /// C→S, lancer la recherche : un seul des trois est rempli. f1 { f1: ids des donjons cochés }
        /// (liste classique, <c>AskJoinClassicSearch</c>) ; f2 { f1 texte, f2 [énumération] } ;
        /// f3 { f1: tranche de niveaux } (mode aléatoire).
        /// </summary>
        public const string Chercher = "kke";

        /// <summary>C→S, vide : « Prêt à entrer » du popup « groupe trouvé » (vu à l'écran).</summary>
        public const string Accepter = "kkl";

        /// <summary>
        /// C→S, f1 { … } envoyé vide : « Quitter » de la fenêtre du groupe trouvé
        /// (<c>DungeonMatchmakingModal.QuitMatchmaking</c>) et « Quitter la file » du popup (vu à l'écran) : refuser le groupe trouvé.
        /// </summary>
        public const string Quitter = "kij";

        /// <summary>C→S, vide : action sans paramètre de la fenêtre (déduit : annuler la recherche).</summary>
        public const string Annuler = "kkm";

        /// <summary>
        /// S→C, le groupe trouvé et l'état de chacun : f1 [ { f1: 1 a accepté / 0 attend, f2: sexe,
        /// f3: classe } ], f2: secondes restantes, f3: déjà répondu (faux : le popup demande),
        /// f4: le donjon (absent : mode aléatoire). Lu par <c>di.mrj</c> dans le client.
        /// </summary>
        public const string GroupeTrouve = "kif";

        /// <summary>
        /// S→C, la recherche aboutit (étape D1b-56, lu dans <c>fgr.beqf</c>) : kjl { f1 { f1: le donjon } }.
        /// Le client ferme le popup (<c>fgr.beqa</c>, champ du popup remis à zéro), passe la fenêtre à
        /// l'état « en donjon » (3) et écrit dans le chat une phrase avec le nom du donjon.
        /// (kjl f2 { f1, f2, f3 : booléens } = autre issue, f3 = un second kji ; pas envoyés.)
        /// </summary>
        public const string Entree = "kjl";

        /// <summary>
        /// S→C, le groupe trouvé ne part pas (étape D1b-56, lu dans <c>fgr.eoo</c>) : kjv { f1: raison 0 à 7 }.
        /// Le client ferme le popup ; raison 0 : une notification et le crochet <c>brq</c>, sans ligne de
        /// chat ; 1 à 7 : une phrase de raison dans le chat (textes chiffrés, sens pas encore lus).
        /// </summary>
        public const string Annulation = "kjv";

        /// <summary>
        /// S→C, on sort de la file (étape D1b-56, lu dans <c>fgr.bepw</c>) : kje { f1: raison, 9 valeurs }.
        /// Raison 0 : pas de ligne de chat ; le client vide sa file, lance le crochet de sortie
        /// (<c>bsa</c>, <c>OnDungeonMatchmakingExitHook</c>) et remet la fenêtre à l'état de repos.
        /// </summary>
        public const string Sortie = "kje";

        /// <summary>Le corps de <see cref="Entree"/> pour ce donjon.</summary>
        public static byte[] EntreeDans(int donjon) => Pb.New().Msg(1, Pb.New().Var(1, donjon)).Build();

        /// <summary>Le corps de <see cref="Annulation"/> (raison 0 : champ absent, valeur par défaut).</summary>
        public static byte[] AnnulationPour(int raison) => Pb.New().VarIfNotZero(1, raison).Build();

        /// <summary>Le corps de <see cref="Sortie"/> (raison 0 : champ absent, sortie sans phrase).</summary>
        public static byte[] SortiePour(int raison) => Pb.New().VarIfNotZero(1, raison).Build();

        /// <summary>
        /// Après un groupe annulé : tous ses joueurs voient le popup se fermer ; ceux qui ne
        /// retournent pas dans la file (les fautifs et leur groupe) en sortent aussi dans la fenêtre.
        /// </summary>
        public static (IReadOnlyList<long> Fermer, IReadOnlyList<long> Sortent) FenetresApresAnnulation(GroupeAnnule a)
            => (a.Controle.Joueurs.ToList(), a.Controle.Joueurs.Where(id => !a.RetournentEnFile.Contains(id)).ToList());

        /// <summary>Les donjons demandés par un <see cref="Chercher"/> en liste classique (vide sinon).</summary>
        public static List<int> DonjonsDemandes(byte[]? kke)
        {
            var ids = new List<int>();
            if (kke == null) return ids;
            foreach (var f in ProtoMessage.Parse(kke).Fields.Where(f => f.FieldNumber == 1 && f.WireType == 2))
            {
                foreach (var g in ProtoMessage.Parse(f.BytesValue).Fields.Where(g => g.FieldNumber == 1))
                {
                    if (g.WireType == 0) ids.Add((int)g.VarIntValue);
                    else if (g.WireType == 2) ids.AddRange(LirePacked(g.BytesValue));
                }
            }
            return ids;
        }

        /// <summary>Si la demande est le mode aléatoire (tranche de niveaux).</summary>
        public static bool EstAleatoire(byte[]? kke)
            => kke != null && ProtoMessage.Parse(kke).Fields.Any(f => f.FieldNumber == 3);

        /// <summary>Le <see cref="GroupeTrouve"/> vu par <paramref name="moi"/>.</summary>
        public static byte[] Controle(Controle c, DateTime maintenant, long moi, Func<long, (int Sexe, int Classe)> qui)
        {
            var pb = Pb.New();
            foreach (long id in c.Joueurs)
            {
                var (sexe, classe) = qui(id);
                pb.Msg(1, Pb.New().VarIfNotZero(1, c.Reponses.TryGetValue(id, out var r) && r == true ? 1 : 0)
                                  .VarIfNotZero(2, sexe).VarIfNotZero(3, classe));
            }
            long secondes = Math.Max(0, (long)Math.Ceiling((c.Echeance - maintenant).TotalSeconds));
            bool repondu = c.Reponses.TryGetValue(moi, out var mienne) && mienne != null;
            return pb.Var(2, secondes).VarIfNotZero(3, repondu ? 1 : 0).Var(4, c.Donjon).Build();
        }

        private static IEnumerable<int> LirePacked(byte[] octets)
        {
            int i = 0;
            while (i < octets.Length)
            {
                ulong v = 0;
                int decalage = 0;
                while (i < octets.Length)
                {
                    byte b = octets[i++];
                    v |= (ulong)(b & 0x7F) << decalage;
                    if ((b & 0x80) == 0) break;
                    decalage += 7;
                }
                yield return (int)v;
            }
        }
    }
}
