using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.World.Content;

namespace Astresang.Server.Ajouts.ZonesQuetes
{
    /// <summary>
    /// La garde des zones fermées par une quête (étape D1b-09, [S4.28, VJ.14]).
    ///
    /// Chaque chemin qui fait changer de carte au joueur de lui-même l'appelle en une ligne avant de
    /// bouger : le bord de la carte et les cases de passage (<c>WorldMoveHandler</c>), le zaap, le
    /// zaapi et les anomalies (<c>ZaapTravelHandler</c>), les portes, échelles et escaliers
    /// (<c>TeleportHandler.UseAsync</c>), les PNJ qui emmènent (bateaux : <c>WorldMoveHandler.TeleportAsync</c>)
    /// et l'ancien message <c>jos</c> (<c>MapChangeHandler</c>). Ne passent pas par elle : le staff
    /// (.teleport, panel), les donjons, le rêve et les raids, qui ont leurs propres règles.
    ///
    /// Le refus est dit au joueur par un message d'information (lqn) et écrit dans la console :
    /// « [Zones] … refusé … ».
    /// </summary>
    public static class GardeZones
    {
        private static string _texteLu = "\u0000";
        private static IReadOnlyList<Verrou> _verrous = Array.Empty<Verrou>();
        private static readonly object Garde = new();

        /// <summary>La liste en vigueur (vide si le réglage est coupé ou illisible).</summary>
        public static IReadOnlyList<Verrou> Verrous
        {
            get
            {
                if (!ReglagesServeur.Booleen(ReglagesZonesQuetes.Actif)) return Array.Empty<Verrou>();
                string texte = ReglagesServeur.Valeur(ReglagesZonesQuetes.Liste) ?? "";
                lock (Garde)
                {
                    if (texte == _texteLu) return _verrous;
                    _texteLu = texte;
                    if (VerrousDeZones.Lire(texte, out var lus, out string erreur))
                    {
                        _verrous = lus;
                        if (lus.Count > 0) Console.WriteLine($"[Zones] {lus.Count} zone(s) fermée(s) : {string.Join(" ; ", lus)}");
                    }
                    else
                    {
                        // Ne devrait pas arriver : le réglage refuse une liste illisible. Tout ouvert plutôt
                        // qu'une liste à moitié lue.
                        _verrous = Array.Empty<Verrou>();
                        Console.WriteLine($"[Zones] Liste illisible ({erreur}) : tout est ouvert.");
                    }
                    return _verrous;
                }
            }
        }

        /// <summary>
        /// Le joueur de cette session peut-il aller sur <paramref name="cible"/> ? Sinon il le lui dit,
        /// l'écrit dans la console et rend faux : l'appelant ne bouge pas le personnage.
        /// </summary>
        public static async Task<bool> PeutEntrerAsync(NetworkStream stream, long cible, string par)
        {
            // La zone d'un événement du jeu fermé (Vulkania hors dates, étape D1b-272) : on n'y entre pas.
            if (Admin.Evenements.EvenementsDuJeu.GardeDesZones && cible != SessionContext.State.MapId
                && Admin.Evenements.EvenementsDuJeu.Bloque(LieuDe(SessionContext.State.MapId), LieuDe(cible)) is { } evenement)
            {
                string langue = SessionContext.State.Language;
                string refus = Admin.Evenements.TextesEvenements.Get(langue, "evenement_jeu.zone_fermee", evenement.Nom(langue));
                Console.WriteLine($"[Zones] {par} {SessionContext.State.MapId} -> {cible} refusé (événement « {evenement.Cle} » fermé) : {refus}");
                await DireAsync(stream, refus);
                return false;
            }

            var verrous = Verrous;
            if (verrous.Count == 0) return true;

            long ici = SessionContext.State.MapId;
            if (cible == ici) return true;

            var faits = new FaitsDeLaSession(cible);
            var verdict = VerrousDeZones.Juger(LieuDe(ici), LieuDe(cible), verrous,
                c => ConditionsDuButin.Repondre(c, faits));

            if (verdict.Note.Length > 0)
                Console.WriteLine($"[Zones] {par} {ici} -> {cible} : {verdict.Note}.");
            if (verdict.Ouvert) return true;

            string phrase = Phrase(verdict.Ferme!, cible, SessionContext.State.Language);
            Console.WriteLine($"[Zones] {par} {ici} -> {cible} refusé ({verdict.Ferme}) : {phrase}");
            await DireAsync(stream, phrase);
            return false;
        }

        private static async Task DireAsync(NetworkStream stream, string phrase)
        {
            try
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(phrase)));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Zones] Message de refus non envoyé : {ex.Message}");
            }
        }

        /// <summary>La phrase dite au joueur : la zone, puis ce qui manque (quête, niveau) si on sait le dire.</summary>
        public static string Phrase(Verrou ferme, long cible, string? langue)
        {
            var lieu = LieuDe(cible);
            string zone = lieu.SousZone != 0 ? DatabaseManager.GetSubAreaName(lieu.SousZone, langue) : "";

            var quetes = VerrousDeZones.QuetesAFinir(ferme.Condition)
                .Select(q => NomDeQuete(q, langue))
                .Where(n => n.Length > 0)
                .ToList();
            int niveau = VerrousDeZones.NiveauDemande(ferme.Condition);

            string debut = zone.Length > 0
                ? TextesZones.Get(langue, "ferme.zone", zone)
                : TextesZones.Get(langue, "ferme");
            if (quetes.Count > 0)
                return debut + " " + TextesZones.Get(langue, "manque.quete", string.Join(TextesZones.Get(langue, "sep"), quetes));
            if (niveau > 0)
                return debut + " " + TextesZones.Get(langue, "manque.niveau", niveau);
            return debut + " " + TextesZones.Get(langue, "manque.autre");
        }

        // ─── Où tombe une carte ───────────────────────────────────────────────

        private static Dictionary<int, int>? _regionDeSousZone;

        public static Lieu LieuDe(long carte)
        {
            int sousZone = MapManager.GetMapInfo(carte)?.SubAreaId ?? 0;
            if (sousZone == 0) sousZone = DatabaseManager.SubAreaOfMap(carte);
            return new Lieu(sousZone, RegionDe(sousZone));
        }

        public static int RegionDe(int sousZone)
        {
            if (sousZone == 0) return 0;
            var table = _regionDeSousZone;
            if (table == null)
            {
                table = LireRegions();
                _regionDeSousZone = table;
            }
            return table.TryGetValue(sousZone, out int region) ? region : 0;
        }

        /// <summary>
        /// La région de chaque sous-zone, du JSON de SubAreaTemplates (sa colonne AreaId est vide).
        /// </summary>
        private static Dictionary<int, int> LireRegions()
        {
            var table = new Dictionary<int, int>();
            try
            {
                using var connection = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                connection.Open();
                var command = connection.CreateCommand();
                command.CommandText = "SELECT Id, Data FROM SubAreaTemplates;";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (reader.IsDBNull(1)) continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(reader.GetString(1));
                        if (doc.RootElement.TryGetProperty("areaId", out var area) && area.TryGetInt32(out int id))
                            table[reader.GetInt32(0)] = id;
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Zones] Régions des sous-zones illisibles : {ex.Message}");
            }
            return table;
        }

        // ─── Le nom des quêtes ────────────────────────────────────────────────

        private static Dictionary<int, long>? _cleDuNom;
        private static readonly ConcurrentDictionary<(int, string), string> NomsLus = new();

        /// <summary>
        /// Le nom d'une quête dans la langue du joueur. Le catalogue du serveur ne garde pas les noms
        /// (il ne lit pas la table des textes) : on prend la clé du nom dans le même fichier, une fois.
        /// </summary>
        public static string NomDeQuete(int quete, string? langue)
        {
            return NomsLus.GetOrAdd((quete, langue ?? "fr"), _ =>
            {
                var cles = _cleDuNom ??= LireClesDesNoms();
                return cles.TryGetValue(quete, out long cle) ? TextesClient.Nom(cle, langue) : "";
            });
        }

        private static Dictionary<int, long> LireClesDesNoms()
        {
            var cles = new Dictionary<int, long>();
            try
            {
                string path = Paths.QuestsJson;
                if (!File.Exists(path)) return cles;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("quests", out var table)) return cles;
                foreach (var entree in table.EnumerateObject())
                {
                    if (!int.TryParse(entree.Name, out int id)) continue;
                    if (entree.Value.TryGetProperty("name", out var nom) && nom.TryGetInt64(out long cle))
                        cles[id] = cle;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Zones] Noms des quêtes illisibles : {ex.Message}");
            }
            return cles;
        }

        // ─── Ce que les conditions demandent, depuis la session ───────────────

        private sealed class FaitsDeLaSession : IFaitsDuButin
        {
            private readonly Astresang.World.Quests.QuestLog? _quetes = Managers.Quests.Log;
            private Dictionary<int, int>? _sac;

            public FaitsDeLaSession(long carte) { Carte = carte; }

            public int Niveau => GameState.CharacterLevel;
            public long Carte { get; }
            public int SousZone => LieuDe(Carte).SousZone;
            public bool MonstreBoss => false;

            public int Quantite(int objet)
            {
                _sac ??= GameState.GetInventoryCopy()
                    .GroupBy(i => i.ItemId)
                    .ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
                return _sac.TryGetValue(objet, out int n) ? n : 0;
            }

            public bool QueteFinie(int quete) => _quetes?.Finished(quete) ?? false;
            public bool QueteEnCours(int quete) => _quetes?.Active(quete) ?? false;
            public bool ObjectifFait(int objectif) => _quetes?.ObjectiveDone(objectif) ?? false;
            public bool ObjectifOuvert(int objectif) => _quetes?.ObjectiveOpen(objectif) ?? false;
            public bool SuccesObtenu(int succes) => Achievements.Log?.Has(succes) ?? false;
            public int NiveauMetier(int metier) => SessionContext.State.JobLevel(metier);
            public bool ArmeDeChasse => false;
        }
    }
}
