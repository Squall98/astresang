using System;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Tutoriel
{
    /// <summary>
    /// Étape D1b-217 : la question « tutoriel ou Incarnam directement », en fenêtre Oui / Non du jeu.
    /// </summary>
    /// <remarks>
    /// <para>L'officiel 3.6 n'a pas de fenêtre de choix : il fait naître dans le tutoriel et laisse le quitter par
    /// son bouton. La question est donc posée par Ganymède, dans un dialogue de PNJ du jeu (la fenêtre Oui / Non du
    /// serveur), avec ses propres phrases du client, qui disent exactement le choix :</para>
    /// <code>
    ///   57134  « Bienvenue sur Incarnam ! Je vous propose de suivre un cours très rapide pour vous initier à la
    ///            vie d'aventurier. Leçon n°1 : le combat. Attaquez ce poutch céleste. »
    ///   77747  « Répondre que vous êtes partant. »                 -> le tutoriel continue
    ///   77752  « Se diriger vers la sortie du temple céleste. »   -> Incarnam, avec le kit
    /// </code>
    /// <para>Elle s'ouvre seule à la première arrivée dans la salle de Ganymède (241438721), et à son premier clic
    /// s'il l'avait fermée. Les numéros sont des réglages de repli dans <c>datos/textes_tutoriel.json</c> (clé
    /// <c>dialogue</c>) : rien en dur que la valeur de repli.</para>
    /// </remarks>
    public static class ChoixTutoriel
    {
        public const long PhraseRepli = 57134;
        public const long FaireRepli = 77747;
        public const long PasserRepli = 77752;
        public const long SalleRepli = 241438721;

        public static long Phrase => TextesTutoriel.Nombre("phrase", PhraseRepli);
        public static long Faire => TextesTutoriel.Nombre("reponse_faire", FaireRepli);
        public static long Passer => TextesTutoriel.Nombre("reponse_passer", PasserRepli);
        public static long Salle => TextesTutoriel.Nombre("salle_question", SalleRepli);

        /// <summary>À la première entrée : la phrase dans le chat (où et comment choisir).</summary>
        public static Task ProposerAsync(GameSession s) => Tutoriel.DireAsync(s, Tutoriel.Textes(s, "bienvenue"));

        /// <summary>Faut-il poser la question à ce dialogue ? (Ganymède dans sa salle, question pas encore répondue.)</summary>
        public static bool AOuvrir(LigneTutoriel? ligne, Tutoriel.Mode mode, int pnj, long carte)
            => ligne != null && ligne.Etat == EtatTutoriel.EnCours && mode == Tutoriel.Mode.Choix
               && !ligne.ChoixFait && pnj == Tutoriel.Ganymede && carte == Salle;

        /// <summary>
        /// L'ouverture d'un dialogue de PNJ : si c'est la question du tutoriel, l'envoie (ioc puis ios) et rend vrai.
        /// </summary>
        internal static async Task<bool> OuvrirAsync(NetworkStream stream, Npcs.Spawn npc, long carte)
        {
            var etat = SessionContext.State;
            if (etat.CharacterId <= 0 || etat.IsInFight || etat.MapId != carte) return false;
            if (!AOuvrir(Tutoriel.Magasin.Lire(etat.CharacterId), Tutoriel.ModeActuel, npc.NpcId, carte)) return false;

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ioc, ConnectionProtocol.BuildNpcDialog(carte, npc.ContextualId)));
            etat.OpenDialogueNpcId = npc.NpcId;
            etat.OpenDialogueMapId = carte;
            etat.OpenDialogueMessage = Phrase;
            await NpcHandler.PreguntarAsync(stream, Phrase, new[] { Faire, Passer });
            Console.WriteLine($"[Tutoriel] {etat.CharacterName} : Ganymède demande « tutoriel ou Incarnam directement ».");
            return true;
        }

        /// <summary>À l'arrivée dans la salle de Ganymède : la question s'ouvre seule.</summary>
        internal static async Task OuvrirALArriveeAsync(GameSession s, long carte)
        {
            if (s?.Stream == null || carte != Salle) return;
            var ganymede = Npcs.OnMap(carte).FirstOrDefault(n => n.NpcId == Tutoriel.Ganymede);
            if (ganymede == null) return;
            using (SessionContext.Push(s))
            {
                if (NpcHandler.IsDialogueOpen) return;
                await OuvrirAsync(s.Stream, ganymede, carte);
            }
        }

        /// <summary>Une réponse à la question : vrai si c'était elle (le dialogue est alors traité ici).</summary>
        internal static async Task<bool> RepondreAsync(NetworkStream stream, SessionState etat, long reponse)
        {
            if (etat.OpenDialogueNpcId != Tutoriel.Ganymede || etat.OpenDialogueMessage != Phrase) return false;
            if (reponse != Faire && reponse != Passer) return false;
            var ligne = Tutoriel.Magasin.Lire(etat.CharacterId);
            if (ligne == null || ligne.Etat != EtatTutoriel.EnCours) return false;

            var s = SessionContext.Current;
            Tutoriel.Magasin.Ecrire(etat.CharacterId, ligne.Etat, ligne.KitDonne, questionPosee: true, choixFait: true);
            await NpcHandler.CloseAsync(stream);
            if (reponse == Faire)
            {
                Console.WriteLine($"[Tutoriel] {etat.CharacterName} choisit de faire le tutoriel.");
                ActivityJournal.Current.Write("tutoriel.choix", s.AccountId, details: new { personnage = etat.CharacterId, choix = "faire" });
                await Tutoriel.DireAsync(s, Tutoriel.Textes(s, "reste"));
                return true;
            }

            Console.WriteLine($"[Tutoriel] {etat.CharacterName} choisit d'aller directement à Incarnam.");
            ActivityJournal.Current.Write("tutoriel.choix", s.AccountId, details: new { personnage = etat.CharacterId, choix = "passer" });
            string texte = await Tutoriel.SortirAsync(s, EtatTutoriel.Quitte, "réponse à Ganymède");
            await Tutoriel.DireAsync(s, texte);
            return true;
        }
    }
}
