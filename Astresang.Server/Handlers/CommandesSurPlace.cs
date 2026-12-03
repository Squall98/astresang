using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Les commandes du staff pour agir sur place (étape DP-13b, cahier 5.4 « Agir sur place »,
    /// décisions V.8 et S2.2) : monstres, PNJ, la carte, chercher un numéro, soigner.
    /// Les déplacements sont dans <see cref="CommandesLieux"/>, les quêtes dans <see cref="CommandesQuetes"/>.
    ///
    /// Chacune déclare son droit avec elle (registre D1b-02) : la porte des droits, la double
    /// validation et le journal du staff passent avant, dans <see cref="CommandHandler"/>, comme pour
    /// toutes les autres. Les réponses sont en français : ce sont des outils du staff.
    /// </summary>
    internal sealed class CommandesSurPlace : IDeclareCommandes
    {
        public const string CategorieSurPlace = "Sur place : monstres et PNJ";

        public IEnumerable<CommandeDeclaree> Commandes()
        {
            // ─── Monstres ───
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".monstre", ".monstre", [".mob"], CategorieSurPlace, ".monstre <n° du monstre> [nombre, 1 à 8] [grade, 1 à 6]",
                    "Pose un groupe de ce monstre sur ta case (grade 1 si rien n'est dit). Il ne revient pas une fois battu, et disparaît au redémarrage.",
                    false, ""),
                "monstres.poser", MonstreAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".vider", ".vider", [".vidercarte"], CategorieSurPlace, ".vider",
                    "Retire tous les groupes de monstres de la carte ; elle reste vide jusqu'à « .repeupler » ou au redémarrage.",
                    false, ""),
                "monstres.repeupler", ViderAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".repeupler", ".repeupler", [".repop"], CategorieSurPlace, ".repeupler",
                    "Remet les monstres de la carte : ceux d'avant le « .vider », sinon des groupes neufs de la zone.",
                    false, ""),
                "monstres.repeupler", RepeuplerAsync);

            // ─── PNJ ───
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".pnj", ".pnj", [".npc"], CategorieSurPlace,
                    ".pnj [liste] | poser <n° du PNJ> [orientation 0 à 7] | retirer <rang> | deplacer <rang> | tourner <rang> <0 à 7>",
                    "Les PNJ de la carte, pour de bon : poser sur ta case, retirer, déplacer sur ta case, tourner. Retrouvés après un redémarrage (content/npcs/poses-mj.json).",
                    false, ""),
                "pnj.modifier", PnjAsync);

            // ─── La carte, chercher, soigner ───
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".carte", ".carte", [".mapinfo"], CategorieSurPlace, ".carte",
                    "Où l'on est : n° de carte, coordonnées, sous-zone, case, groupes de monstres, PNJ et joueurs présents.",
                    true, ""),
                "cartes.consulter", CarteAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".chercher", ".chercher", [".cherche"], CategorieSurPlace, ".chercher objet | monstre | pnj <mots du nom>",
                    "Trouve le numéro d'un objet, d'un monstre ou d'un PNJ par son nom (20 résultats au plus).",
                    true, ""),
                "cartes.consulter", ChercherAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".soigner", ".soigner", [".heal"], CommandHandler.CategorieProgression, ".soigner",
                    "Rend toute sa vie au personnage (hors combat). Depuis la console : au joueur choisi.",
                    true, ""),
                "soins.hors_combat", SoignerAsync);
        }

        // ─── Aides communes ────────────────────────────────────────────────────────────────────

        internal static string Qui(ContexteCommande c) => $"{GameState.CharacterName} (compte {c.Compte})";

        /// <summary>Un message à ceux de la carte qui ne sont pas en combat (un acteur du jeu de rôle n'a rien à faire dans un combat).</summary>
        internal static Task Diffuser(long mapId, byte[] paquet)
            => SessionRegistry.BroadcastToMapAsync(mapId, paquet, fightId: 0);

        /// <summary>
        /// Recharge la carte pour ceux qui s'y trouvent, à leur case : c'est ainsi qu'un PNJ posé,
        /// retiré ou déplacé, ou un groupe retiré, se voit tout de suite. Essayé en jeu le 04/11/2026 :
        /// le message « un acteur s'en va » (jsd) n'efface pas un groupe de monstres de l'écran, et
        /// renvoyer seulement la liste des acteurs (jss) n'enlève pas ceux qui n'y sont plus ; le
        /// rechargement de la carte, si. Le membre du staff d'abord, dans sa session ; les autres
        /// joueurs de la carte (hors combat) chacun dans la sienne, à leur tour, sans attendre.
        /// </summary>
        internal static async Task RechargerCarteAsync(ContexteCommande c, long carte)
        {
            long moi = GameState.CharacterId;
            if (c.Stream != null) await TeleportHandler.ToMapAsync(c.Stream, carte, GameState.CellId);
            foreach (var s in SessionRegistry.OnMap(carte).Where(s => s.CharacterId != moi && !s.State.IsInFight))
            {
                long perso = s.CharacterId;
                int cellule = s.State.CellId;
                _ = Task.Run(async () =>
                {
                    try { await Admin.FichesPersonnages.EnJeu.Faire(perso, new Admin.FichesPersonnages.OrdrePersonnage("deplacer") { Carte = carte, Cellule = cellule }); }
                    catch (Exception ex) { Console.WriteLine($"[SurPlace] Carte {carte} pas rechargée pour {perso} : {ex.Message}"); }
                });
            }
        }

        internal static async Task<bool> PasEnCombat(ContexteCommande c)
        {
            if (!GameState.IsInFight) return true;
            await c.Repondre($"{c.Commande} : pas pendant un combat.");
            return false;
        }

        internal static string[] Mots(string texte) => (texte ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        internal static bool Entier(string texte, out int n)
            => int.TryParse(texte, NumberStyles.Integer, CultureInfo.InvariantCulture, out n);

        /// <summary>Le nom d'un monstre dans la langue du joueur, ou son numéro.</summary>
        internal static string NomMonstre(MobSpawnManager.MonsterData m, string langue)
        {
            string nom = m.NameId > 0 ? TextesClient.Nom(m.NameId, langue) : "";
            return nom.Length > 0 ? nom : $"monstre {m.Id}";
        }

        // ─── .monstre ──────────────────────────────────────────────────────────────────────────

        internal static async Task MonstreAsync(ContexteCommande c)
        {
            var mots = Mots(c.Arguments);
            if (mots.Length is < 1 or > 3 || !Entier(mots[0], out int id)
                || (mots.Length > 1 && !Entier(mots[1], out _)) || (mots.Length > 2 && !Entier(mots[2], out _)))
            {
                await c.Repondre("Usage : .monstre <n° du monstre> [nombre, 1 à 8] [grade, 1 à 6]. Le n° : .chercher monstre <nom>.");
                return;
            }
            if (!await PasEnCombat(c)) return;

            var datos = MobSpawnManager.GetMonsterData(id);
            if (datos == null || datos.Grades.Count == 0)
            {
                await c.Repondre($"Le monstre {id} n'existe pas. Cherche son numéro : .chercher monstre <nom>.");
                return;
            }

            int nombre = mots.Length > 1 ? int.Parse(mots[1], CultureInfo.InvariantCulture) : 1;
            int grade = mots.Length > 2 ? int.Parse(mots[2], CultureInfo.InvariantCulture) : 1;
            nombre = Math.Clamp(nombre, 1, 8);
            grade = Math.Clamp(grade, 1, Math.Min(datos.Grades.Count, MobSpawnManager.MobMember.MaxWrittenGrades));

            long carte = GameState.MapId;
            var groupe = MobSpawnManager.PoserDelStaff(carte, GameState.CellId,
                Enumerable.Repeat((id, grade - 1), nombre));
            if (groupe == null)
            {
                await c.Repondre($"Le groupe n'a pas pu être posé (monstre {id}).");
                return;
            }

            await Diffuser(carte, ConnectionProtocol.Push(Op.Jsn,
                Pb.New().Msg(1, ConnectionProtocol.MobGroupActor(groupe)).Build()));
            Console.WriteLine($"[SurPlace] {Qui(c)} pose {nombre} × monstre {id} (grade {grade}) sur la carte {carte}, case {groupe.CellId} (groupe {groupe.MobId}).");
            await c.Repondre($"Groupe posé sur ta case ({groupe.CellId}) : {nombre} × {NomMonstre(datos, c.Langue)} (n° {id}), grade {grade}, niveau {groupe.Members[0].Level}. Il ne reviendra pas une fois battu.");
        }

        // ─── .vider / .repeupler ───────────────────────────────────────────────────────────────

        internal static async Task ViderAsync(ContexteCommande c)
        {
            if (!await PasEnCombat(c)) return;
            long carte = GameState.MapId;
            var retires = MobSpawnManager.ViderDelStaff(carte);
            if (retires.Count > 0) await RechargerCarteAsync(c, carte);
            Console.WriteLine($"[SurPlace] {Qui(c)} vide la carte {carte} : {retires.Count} groupe(s).");
            await c.Repondre(retires.Count == 0
                ? "Aucun groupe sur cette carte. Elle restera vide jusqu'à « .repeupler » ou au redémarrage."
                : $"Carte vidée : {retires.Count} groupe(s) retiré(s). Elle reste vide jusqu'à « .repeupler » ou au redémarrage.");
        }

        internal static async Task RepeuplerAsync(ContexteCommande c)
        {
            if (!await PasEnCombat(c)) return;
            long carte = GameState.MapId;
            var (retires, poses) = MobSpawnManager.RepoblarDelStaff(carte);
            if (retires.Count > 0) await RechargerCarteAsync(c, carte);
            else
            {
                foreach (var g in poses.Where(g => g.Members.Count > 0))
                {
                    await Diffuser(carte, ConnectionProtocol.Push(Op.Jsn,
                        Pb.New().Msg(1, ConnectionProtocol.MobGroupActor(g)).Build()));
                }
            }
            Console.WriteLine($"[SurPlace] {Qui(c)} repeuple la carte {carte} : {retires.Count} retiré(s), {poses.Count} posé(s).");
            await c.Repondre(poses.Count == 0
                ? "Carte repeuplée, mais aucun monstre ne vit ici (intérieur, zaap, ou zone sans monstre)."
                : $"Carte repeuplée : {poses.Count} groupe(s) ({poses.Sum(g => g.Members.Count)} monstres).");
        }

        // ─── .pnj ──────────────────────────────────────────────────────────────────────────────

        internal static async Task PnjAsync(ContexteCommande c)
        {
            var mots = Mots(c.Arguments);
            string quoi = mots.Length == 0 ? "liste" : mots[0].ToLowerInvariant();
            long carte = GameState.MapId;

            if (quoi is "liste" or "list")
            {
                await ListerPnjAsync(c, carte);
                return;
            }
            if (!await PasEnCombat(c)) return;

            switch (quoi)
            {
                case "poser" or "add":
                {
                    if (mots.Length < 2 || !Entier(mots[1], out int pnj) || (mots.Length > 2 && !Entier(mots[2], out _)))
                    {
                        await c.Repondre("Usage : .pnj poser <n° du PNJ> [orientation 0 à 7]. Le n° : .chercher pnj <nom>.");
                        return;
                    }
                    int orientation = mots.Length > 2 ? int.Parse(mots[2], CultureInfo.InvariantCulture) : GameState.Orientation;
                    var pose = Npcs.PoserDurable(carte, pnj, GameState.CellId, orientation, Qui(c), out string motif);
                    if (pose == null)
                    {
                        await c.Repondre(motif == "deja-la"
                            ? $"Le PNJ {pnj} est déjà sur ta case."
                            : $"Le PNJ {pnj} n'existe pas. Cherche son numéro : .chercher pnj <nom>.");
                        return;
                    }
                    await RechargerCarteAsync(c, carte);
                    await c.Repondre($"PNJ posé pour de bon : {NomPnj(pnj, c.Langue)} (n° {pnj}), case {pose.Cell}, orientation {pose.Orientation}. Retrouvé après un redémarrage.");
                    return;
                }
                case "retirer" or "remove":
                case "deplacer" or "déplacer" or "move":
                case "tourner" or "turn":
                {
                    var ici = Npcs.OnMap(carte);
                    if (mots.Length < 2 || !Entier(mots[1], out int rang) || rang < 1 || rang > ici.Count)
                    {
                        await c.Repondre(ici.Count == 0
                            ? "Aucun PNJ sur cette carte."
                            : $"Donne le rang du PNJ dans « .pnj liste » (1 à {ici.Count}).");
                        return;
                    }
                    var spawn = ici[rang - 1];
                    if (quoi is "retirer" or "remove")
                    {
                        if (!Npcs.RetirerDurable(carte, spawn, Qui(c))) { await c.Repondre("Ce PNJ n'est plus là."); return; }
                        await RechargerCarteAsync(c, carte);
                        await c.Repondre($"PNJ retiré pour de bon : {NomPnj(spawn.NpcId, c.Langue)} (n° {spawn.NpcId}), case {spawn.Cell}.");
                        return;
                    }

                    int caseCible = spawn.Cell, orientation = spawn.Orientation;
                    if (quoi is "tourner" or "turn")
                    {
                        if (mots.Length < 3 || !Entier(mots[2], out orientation) || orientation is < 0 or > 7)
                        {
                            await c.Repondre("Usage : .pnj tourner <rang> <orientation, 0 à 7>.");
                            return;
                        }
                    }
                    else
                    {
                        caseCible = GameState.CellId;
                        orientation = mots.Length > 2 && Entier(mots[2], out int o) ? o : spawn.Orientation;
                    }

                    if (!Npcs.RetirerDurable(carte, spawn, Qui(c))) { await c.Repondre("Ce PNJ n'est plus là."); return; }
                    var nouveau = Npcs.PoserDurable(carte, spawn.NpcId, caseCible, orientation, Qui(c), out _);
                    await RechargerCarteAsync(c, carte);
                    await c.Repondre(nouveau == null
                        ? $"Le PNJ {spawn.NpcId} a été retiré, mais pas reposé (un autre est déjà sur cette case)."
                        : $"PNJ {(quoi is "tourner" or "turn" ? "tourné" : "déplacé")} pour de bon : {NomPnj(spawn.NpcId, c.Langue)} (n° {spawn.NpcId}), case {nouveau.Cell}, orientation {nouveau.Orientation}.");
                    return;
                }
                default:
                    await c.Repondre("Usage : .pnj [liste] | poser <n°> [orientation] | retirer <rang> | deplacer <rang> | tourner <rang> <0 à 7>.");
                    return;
            }
        }

        private static async Task ListerPnjAsync(ContexteCommande c, long carte)
        {
            var ici = Npcs.OnMap(carte);
            if (ici.Count == 0)
            {
                await c.Repondre($"Aucun PNJ sur la carte {carte}. Pose-en un : .pnj poser <n°>.");
                return;
            }
            await c.Repondre($"{ici.Count} PNJ sur la carte {carte} (le rang sert à .pnj retirer / deplacer / tourner) :");
            for (int i = 0; i < ici.Count; i++)
            {
                var s = ici[i];
                await c.Repondre($"{i + 1}. {NomPnj(s.NpcId, c.Langue)} (n° {s.NpcId}), case {s.Cell}, orientation {s.Orientation}{(s.PoseParMj ? ", posé par le staff" : "")}");
            }
        }

        private static readonly ConcurrentDictionary<int, int> NomsPnj = new();

        /// <summary>Le nom d'un PNJ (NpcTemplates.NameId puis les textes du client), ou son numéro.</summary>
        internal static string NomPnj(int pnj, string langue)
        {
            int cle = NomsPnj.GetOrAdd(pnj, id =>
            {
                try
                {
                    using var cx = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                    cx.Open();
                    using var q = cx.CreateCommand();
                    q.CommandText = "SELECT NameId FROM NpcTemplates WHERE Id = $id;";
                    q.Parameters.AddWithValue("$id", id);
                    return q.ExecuteScalar() is long n ? (int)n : 0;
                }
                catch { return 0; }
            });
            string nom = cle > 0 ? TextesClient.Nom(cle, langue) : "";
            return nom.Length > 0 ? nom : $"PNJ {pnj}";
        }

        // ─── .carte ────────────────────────────────────────────────────────────────────────────

        internal static async Task CarteAsync(ContexteCommande c)
        {
            long carte = GameState.MapId;
            var info = MapManager.GetMapInfo(carte);
            string ou = info == null ? "carte inconnue du monde"
                : $"[{info.PosX}, {info.PosY}], {SousZone(info.SubAreaId, c.Langue)}{(info.Outdoor ? "" : ", intérieur")}";
            var groupes = MobSpawnManager.GetMobsForMap(carte);
            var joueurs = SessionRegistry.OnMap(carte).Select(s => s.State.CharacterName).ToList();
            await c.Repondre($"Carte {carte} : {ou}. Tu es case {GameState.CellId}, orientation {GameState.Orientation}.");
            await c.Repondre($"{groupes.Count} groupe(s) de monstres ({groupes.Sum(g => g.Members.Count)} monstres)"
                             + (MobSpawnManager.VaciadoPorStaff(carte) ? ", carte vidée par le staff" : "")
                             + $", {Npcs.OnMap(carte).Count} PNJ, {joueurs.Count} joueur(s) : {string.Join(", ", joueurs)}.");
        }

        internal static string SousZone(int sousZone, string langue)
        {
            string nom = DatabaseManager.GetSubAreaName(sousZone, langue);
            return string.IsNullOrEmpty(nom) ? $"sous-zone {sousZone}" : nom;
        }

        // ─── .chercher ─────────────────────────────────────────────────────────────────────────

        private const int MaxResultats = 20;

        /// <summary>Les noms déjà lus, par genre et par langue : la première recherche les lit tous une fois.</summary>
        private static readonly ConcurrentDictionary<string, List<(int Id, string Nom)>> Noms = new();

        internal static async Task ChercherAsync(ContexteCommande c)
        {
            var mots = Mots(c.Arguments);
            string genre = mots.Length > 0 ? Genre(mots[0]) : "";
            if (genre.Length == 0 || mots.Length < 2)
            {
                await c.Repondre("Usage : .chercher objet | monstre | pnj <mots du nom>. Exemple : .chercher monstre bouftou.");
                return;
            }

            var cherches = mots.Skip(1).Select(Simplifier).Where(m => m.Length > 0).ToArray();
            var tous = Noms.GetOrAdd($"{genre}/{c.Langue}", _ => Lire(genre, c.Langue));
            var trouves = Trouver(tous, cherches).ToList();
            if (trouves.Count == 0)
            {
                await c.Repondre($"Aucun {genre} ne contient « {string.Join(" ", mots.Skip(1))} ».");
                return;
            }
            await c.Repondre($"{trouves.Count}{(trouves.Count >= MaxResultats ? " premiers" : "")} {genre}(s) :");
            foreach (var (id, nom) in trouves) await c.Repondre($"n° {id} : {nom}");
        }

        /// <summary>Ceux dont le nom contient tous les mots, le plus court d'abord (le nom exact sort en tête).</summary>
        internal static IEnumerable<(int Id, string Nom)> Trouver(IEnumerable<(int Id, string Nom)> tous, string[] cherches)
            => tous.Where(t => { string s = Simplifier(t.Nom); return cherches.All(m => s.Contains(m, StringComparison.Ordinal)); })
                   .OrderBy(t => t.Nom.Length).ThenBy(t => t.Id).Take(MaxResultats);

        private static string Genre(string mot) => Simplifier(mot) switch
        {
            "objet" or "objets" or "item" or "items" => "objet",
            "monstre" or "monstres" or "mob" or "monster" => "monstre",
            "pnj" or "npc" => "pnj",
            _ => "",
        };

        /// <summary>En minuscules et sans accents : « Bouftou », « bouftou » et « bouftoú » se trouvent pareil.</summary>
        internal static string Simplifier(string texte)
        {
            var d = (texte ?? "").Normalize(System.Text.NormalizationForm.FormD);
            var b = new System.Text.StringBuilder(d.Length);
            foreach (char ch in d)
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) b.Append(char.ToLowerInvariant(ch));
            return b.ToString();
        }

        private static List<(int, string)> Lire(string genre, string langue)
        {
            var fuera = new List<(int, string)>();
            if (genre == "monstre")
            {
                foreach (var m in MobSpawnManager.Monstres)
                {
                    string nom = m.NameId > 0 ? TextesClient.Nom(m.NameId, langue) : "";
                    if (nom.Length > 0) fuera.Add((m.Id, nom));
                }
                return fuera;
            }

            string table = genre == "objet" ? "ItemTemplates" : "NpcTemplates";
            try
            {
                using var cx = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                cx.Open();
                using var q = cx.CreateCommand();
                q.CommandText = $"SELECT Id, NameId FROM {table};";
                using var r = q.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(1)) continue;
                    string nom = TextesClient.Nom(r.GetInt64(1), langue);
                    if (nom.Length > 0) fuera.Add((r.GetInt32(0), nom));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SurPlace] {table} illisible : {ex.Message}");
            }
            return fuera;
        }

        // ─── .soigner ──────────────────────────────────────────────────────────────────────────

        internal static async Task SoignerAsync(ContexteCommande c)
        {
            if (!await PasEnCombat(c)) return;
            long manque = VieJoueur.Manquante();
            GameState.VieManquante = 0;
            SessionContext.State.RegenerationStartedUtc = DateTime.UtcNow;
            DatabaseManager.SaveCurrentCharacter();
            if (c.Stream != null)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(c.Stream,
                    ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
            }
            await c.Repondre(manque == 0
                ? $"{GameState.CharacterName} avait déjà toute sa vie."
                : $"{GameState.CharacterName} a toute sa vie (+{manque} PV).");
        }
    }
}
