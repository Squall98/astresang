using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Emotes
{
    /// <summary>
    /// Les messages des attitudes du client 3.6.10.11 (étape D1b-32). Aucune capture ne joue une
    /// attitude : les codes viennent de la classe du client qui les traite (<c>ern</c>, le « cadre »
    /// des attitudes, et <c>erj</c>, qui envoie la demande), lue dans les assemblies d'interop, puis
    /// de l'essai en jeu (`developpement\D1b-32-…\essais\`).
    ///
    ///   client  khl { f1 attitude, f2 bool, f3 int }   jouer une attitude      (mesuré : clic sur « S'asseoir » = 08 01)
    ///   serveur khn { f1 [attitudes] }                 la liste connue         (EmotesEvent ; 47 ids dans la capture d'entrée)
    ///   serveur khi { f1 attitude, f2 [texte] }        une attitude apprise    (EmoteAddedEvent : le jeu écrit
    ///                                                                             « Vous connaissez une nouvelle attitude : … »)
    ///   serveur khh { f1 acteur, f3 attitude, f6 animation, f7 début }  un acteur joue l'attitude (voir <see cref="Joue"/>)
    ///   serveur khj { f1 attitude }                    une attitude retirée    (EmoteRemovedEvent : « Vous avez désappris… »)
    ///
    /// Les mêmes messages dans la version la plus récente (dofus-unity-rs, protocole
    /// com.ankama.dofus.server.game.protocol.emote) : EmotePlayRequest { emote_id, only_play_emote },
    /// EmotesEvent { emotes_id }, EmoteAddedEvent { emote_id }, EmotePlayEvent { emote_id,
    /// emote_start_time, actor_id, account_id }, EmoteMassivePlayEvent, EmoteRemovedEvent, EmotePlayErrorEvent.
    /// </summary>
    public static class ProtocoleEmotes
    {
        /// <summary>Le joueur clique une attitude (EmotePlayRequest).</summary>
        public const string Demande = "khl";

        /// <summary>La liste des attitudes du personnage (EmotesEvent), à l'entrée en jeu.</summary>
        public const string Liste = "khn";

        /// <summary>Une attitude apprise (EmoteAddedEvent) : le jeu l'ajoute et l'annonce dans le chat.</summary>
        public const string Ajout = "khi";

        /// <summary>
        /// Un acteur de la carte joue une attitude (EmotePlayEvent). Lu dans le client (gestionnaire
        /// <c>ern.bbta</c>, GameAssembly 0x18D77E0, `essais\rea\`) puis prouvé à l'écran le 08/11/2026 :
        /// f1 l'acteur, f3 l'attitude (cherchée dans EmoticonData), f6 le NOM DE L'ANIMATION que le jeu
        /// joue (sans lui, rien ne bouge), f7 l'heure de début (ms). f2, f4, f5 : non utilisés ici (f5
        /// non nul fait passer par une autre file du jeu, à éviter).
        /// </summary>
        public const string Joue = "khh";

        /// <summary>
        /// Les émoticônes (bulles au-dessus de la tête, étape D1b-72, <see cref="Emoticones"/>) : le client envoie
        /// <c>hov { f2 émoticône }</c> (<c>erj.bbso</c>) ; le serveur renvoie <c>hoc</c> (SmileyEvent, <c>ern.dgq</c>).
        /// </summary>
        public const string EmoticoneDemande = "hov", Emoticone = "hoc";

        /// <summary>L'émoticône demandée : f2 (f1 si un autre client l'y met). 0 si rien.</summary>
        public static int LireEmoticone(byte[]? hov)
        {
            if (hov == null) return 0;
            int f1 = 0, f2 = 0;
            try
            {
                foreach (var f in ProtoMessage.Parse(hov).Fields)
                {
                    if (f.WireType != 0) continue;
                    if (f.FieldNumber == 2) f2 = (int)f.VarIntValue;
                    else if (f.FieldNumber == 1) f1 = (int)f.VarIntValue;
                }
            }
            catch (Exception) { }
            return f2 != 0 ? f2 : f1;
        }

        /// <summary>
        /// hoc, lu dans le client (<c>essais\rea\smiley.c</c> du dossier D1b-72) : f1 une case, f2 l'acteur,
        /// f3 le compte, f4 l'émoticône. Avec f3, le jeu pose la bulle sur l'acteur f2 (<c>ern.bbtf</c>) ;
        /// sans f3, sur la case f1 (<c>ern.bbtd</c>). On envoie donc toujours f2, f3 et f4.
        /// </summary>
        public static byte[] ConstruireEmoticone(int emoticone, long acteur, long compte)
            => Pb.New().Var(2, acteur).Var(3, compte > 0 ? compte : acteur).Var(4, emoticone).Build();

        /// <summary>La demande : l'attitude (f1).</summary>
        public static int LireDemande(byte[]? khl)
        {
            if (khl == null) return 0;
            try
            {
                foreach (var f in ProtoMessage.Parse(khl).Fields)
                    if (f.FieldNumber == 1 && f.WireType == 0) return (int)f.VarIntValue;
            }
            catch (Exception) { }
            return 0;
        }

        /// <summary>khn : la liste complète, empaquetée.</summary>
        public static byte[] ConstruireListe(IEnumerable<int> attitudes)
        {
            var ids = attitudes.Where(i => i > 0).Distinct().OrderBy(i => i).Select(i => (long)i).ToList();
            return ids.Count == 0 ? Array.Empty<byte>() : Pb.New().Packed(1, ids).Build();
        }

        /// <summary>khi : une attitude apprise.</summary>
        public static byte[] ConstruireAjout(int attitude) => Pb.New().Var(1, attitude).Build();

        /// <summary>Le message « un acteur joue l'attitude » (champs : <see cref="ConstruireJoue"/>).</summary>
        public static byte[] ConstruireJoue(int attitude, string animation, long acteur, long debutMs)
            => Pb.New().Var(1, acteur).Var(3, attitude).StrIfNotEmpty(6, animation ?? "").VarIfNotZero(7, debutMs).Build();
    }
}
