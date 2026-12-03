using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Network;

namespace Astresang.Server.Handlers
{
    /// <summary>Ce qu'a donné une commande lancée depuis la console du panel.</summary>
    /// <param name="Motif">Vide si tout va bien ; sinon un code stable (personnage-deconnecte, personnage-ocupe…).</param>
    public sealed record ResultatConsole(bool Ok, IReadOnlyList<string> Lignes, string Motif = "", string Message = "");

    /// <summary>
    /// La console du panel (étape DP-13, cahier 5.4 : « la console du panel lance les mêmes
    /// commandes depuis le web » [S2.2]). Le droit est déjà vérifié par l'API d'administration :
    /// ici, on fait seulement le geste, sur la session du joueur visé, comme s'il l'avait tapé, et
    /// on rend au panel les réponses qu'il aurait lues dans son chat.
    /// </summary>
    public static partial class CommandHandler
    {
        /// <summary>Tant qu'elle n'est pas nulle, les réponses des commandes y vont au lieu du chat.</summary>
        private static readonly AsyncLocal<List<string>?> SortieConsole = new();

        /// <summary>Combien on attend que le joueur ait fini son paquet en cours.</summary>
        private static readonly TimeSpan PlazoConsola = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Lance une commande du catalogue sur le personnage <paramref name="cible"/>, connecté.
        /// Les commandes de combat (.gagner, .annuler) n'ont pas besoin de sa session : elles visent son combat.
        /// </summary>
        /// <param name="interne">Le nom interne (<see cref="Canonique"/>).</param>
        /// <param name="qui">Qui agit, pour les journaux du combat (« Nom (compte n) »).</param>
        public static async Task<ResultatConsole> DepuisConsoleAsync(string interne, string reste, GameSession cible, string qui)
        {
            reste = TraduireMots(interne, reste ?? "");
            string nom = cible.State.CharacterName;

            if (FightStaff.Connait(interne))
            {
                // Sans joueur ni numéro, le combat du personnage choisi dans la console.
                string vise = reste.Trim().Length > 0 ? reste : nom;
                var lignesCombat = await FightStaff.LignesAsync(interne, vise, qui);
                return new ResultatConsole(true, lignesCombat);
            }

            // Les commandes inscrites par leur module (D1b-02) passent aussi, si leur fiche le permet (DP-13b).
            var inscrite = Ajouts.Commun.RegistreCommandesJeu.Trouver(interne);
            if (inscrite != null && !inscrite.Fiche.Console) inscrite = null;
            if (!Uso.ContainsKey(interne) && inscrite == null) return new ResultatConsole(false, [], "commande", TextesCommandesStaff.Get(TextesCommandesStaff.ConsoleInconnue));
            if (cible.Stream == null || !cible.HasCharacter || !cible.IsInWorld)
                return new ResultatConsole(false, [], "personnage-deconnecte", TextesCommandesStaff.Get(TextesCommandesStaff.ConsoleParti, nom));

            if (!await cible.UnoCadaVez.WaitAsync(PlazoConsola))
                return new ResultatConsole(false, [], "personnage-occupe", TextesCommandesStaff.Get(TextesCommandesStaff.ConsoleOccupe, nom));
            var sortie = new List<string>();
            try
            {
                using (SessionContext.Push(cible))
                {
                    if (cible.State.IsInFight)
                        return new ResultatConsole(false, [], "personnage-en-combat", TextesCommandesStaff.Get(TextesCommandesStaff.ConsoleEnCombat, nom));

                    SortieConsole.Value = sortie;
                    if (inscrite != null) await InscriteDepuisConsoleAsync(inscrite, cible, reste, sortie);
                    else await EjecutarAsync(cible.Stream, interne, reste, cible.AccountId);
                }
            }
            finally
            {
                SortieConsole.Value = null;
                cible.UnoCadaVez.Release();
            }
            return new ResultatConsole(true, sortie);
        }

        /// <summary>.gagner ou .annuler sans joueur en jeu choisi : la cible (joueur ou n° de combat) est dans <paramref name="reste"/>.</summary>
        public static async Task<ResultatConsole> CombatDepuisConsoleAsync(string interne, string reste, string qui)
            => FightStaff.Connait(interne)
                ? new ResultatConsole(true, await FightStaff.LignesAsync(interne, reste, qui))
                : new ResultatConsole(false, [], "cible", TextesCommandesStaff.Get(TextesCommandesStaff.ConsoleCible));

        /// <summary>Une commande du registre lancée depuis la console : ses réponses vont au panel.</summary>
        private static async Task InscriteDepuisConsoleAsync(Ajouts.Commun.CommandeDeclaree inscrite, GameSession cible,
                                                             string reste, List<string> sortie)
        {
            var contexte = new Ajouts.Commun.ContexteCommande(cible.Stream!, inscrite.Fiche.Interne, reste, cible.AccountId,
                cible.State.CharacterId, cible.State.Language ?? "fr",
                texte => { sortie.Add(texte); return Task.CompletedTask; });
            try
            {
                await inscrite.Traiter(contexte);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Console] {inscrite.Fiche.Nom} a échoué : {ex}");
                sortie.Add(T("command.failed", inscrite.Fiche.Nom, ex.Message));
            }
        }

        /// <summary>El switch de los comandos, sin la puerta de derechos: quien llama ya la ha pasado.</summary>
        private static async Task EjecutarAsync(System.Net.Sockets.NetworkStream stream, string command, string rest, long accountId)
        {
            const int channel = 0;
            try
            {
                switch (command)
                {
                    case ".kamas": await KamasAsync(stream, rest, channel, accountId); break;
                    case ".level": await LevelAsync(stream, rest, channel, accountId); break;
                    case ".teleport": await TeleportAsync(stream, rest, channel, accountId); break;
                    case ".relative": await RelativeAsync(stream, rest, channel, accountId); break;
                    case ".size": await SizeAsync(stream, rest, channel, accountId); break;
                    case ".item": await ItemAsync(stream, rest, channel, accountId); break;
                    case ".itemset": await ItemSetAsync(stream, rest, channel, accountId); break;
                    case ".receta": await RecipeAsync(stream, rest, channel, accountId); break;
                    case ".oficio": await JobAsync(stream, rest, channel, accountId); break;
                    case ".oficios": await AllJobsAsync(stream, rest, channel, accountId); break;
                    default: await NotifyAsync(stream, TextesCommandesStaff.Get(TextesCommandesStaff.ConsolePasIci, command), channel, accountId); break;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Console] {command} a échoué : {ex}");
                ActivityJournal.Current.Write("command.failed", accountId, GameState.CharacterId,
                    new { command, error = ex.GetType().Name, message = ex.Message, desde = "console" });
                await NotifyAsync(stream, T("command.failed", command, ex.Message), channel, accountId);
            }
        }
    }
}
