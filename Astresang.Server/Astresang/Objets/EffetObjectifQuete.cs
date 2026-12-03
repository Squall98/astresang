using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Effet d'usage 30 (étape D1b-92) : utiliser l'objet ferme l'objectif de quête que porte sa valeur.
    /// </summary>
    /// <remarks>
    /// Les Sacrifices de L'arme fatale (19517-19520) : « En détruisant cet objet, vous assouvirez la faim
    /// de la poupée », valeur de l'effet = objectif 13485 à 13488. L'objet ne sert que si l'objectif attend
    /// dans l'étape en cours (c'est aussi ce que dit son critère Qo=…) ; sinon il reste dans le sac.
    ///
    /// Liste fermée (<c>datos/objets_objectif_quete.json</c>) : l'usage consomme l'objet, et 16 des 327
    /// objets qui portent l'effet 30 sont ensuite demandés par un objectif « apporter » ou « montrer ».
    /// </remarks>
    internal sealed class EffetObjectifQuete : IDeclareEffetsUsage
    {
        public const int FermeObjectif = 30;

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(FermeObjectif, "ferme un objectif de quête",
                (e, etat, t) => Prevoir((int)e.Value, Objectifs.Value, Quests.ObjectifAttend, Documents.Value),
                async (c, e, n) =>
                {
                    if (c.Stream == null) return;
                    bool seRelit = Documents.Value.TryGetValue((int)e.Value, out int document);
                    if (seRelit && c.DocumentsOuverts.Add(document))
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(c.Stream,
                            ConnectionProtocol.Push(Op.Kkt, Pb.New().Var(2, document).Build()));
                    if (!await Quests.FermerObjectifAsync(c.Stream, (int)e.Value) && !seRelit)
                        Console.WriteLine($"[Objets] L'objectif {e.Value} n'attendait plus quand l'objet {c.Objet.Template} a servi.");
                });
        }

        /// <summary>
        /// La règle, pure : l'objectif est-il de la liste, et attend-il ? Sinon rien (l'objet reste).
        /// </summary>
        internal static Prevision Prevoir(int objectif, ISet<int> liste, Func<int, bool> attend,
                                          IReadOnlyDictionary<int, int>? documents = null)
        {
            if (objectif <= 0) return Prevision.Rien(MessageJeu.PasLesConditions);

            // Étape D1b-235 : un objet hors de la liste ferme aussi son objectif quand il attend, mais il RESTE dans le
            // sac (aucune source ne dit qu'il disparaît, et 16 des 327 sont redemandés ensuite) : 311 objectifs de quête
            // ne se fermaient jamais (lot J11, groupe 265).
            if (!liste.Contains(objectif))
                return attend(objectif) ? new Prevision(1, Garde: true) : Prevision.Rien(MessageJeu.PasLesConditions);

            // Un document se relit et reste dans le sac, objectif fait ou pas (étape D1b-127).
            if (documents != null && documents.ContainsKey(objectif)) return new Prevision(1, Garde: true);

            return attend(objectif) ? new Prevision(1) : Prevision.Rien(MessageJeu.PasLesConditions);
        }

        private static readonly Lazy<Dictionary<int, int>> Documents = new(() => LireDocuments(
            Path.Combine(Astresang.Launcher.Paths.Root, "datos", "objets_objectif_quete.json")));

        /// <summary>Objectif → document que son objet ouvre (clé <c>document</c> de la même liste).</summary>
        internal static Dictionary<int, int> LireDocuments(string fichier)
        {
            var documents = new Dictionary<int, int>();
            if (!File.Exists(fichier)) return documents;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
                if (!doc.RootElement.TryGetProperty("objets", out var objets)) return documents;
                foreach (var o in objets.EnumerateArray())
                {
                    if (o.TryGetProperty("objectif", out var v) && v.TryGetInt32(out int id) && id > 0
                        && o.TryGetProperty("document", out var d) && d.TryGetInt32(out int document) && document > 0)
                        documents[id] = document;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException)
            {
                Console.WriteLine($"[Objets] objets_objectif_quete.json illisible, aucun document : {ex.Message}");
                documents.Clear();
            }
            return documents;
        }

        private static readonly Lazy<HashSet<int>> Objectifs = new(() => Lire(
            Path.Combine(Astresang.Launcher.Paths.Root, "datos", "objets_objectif_quete.json")));

        /// <summary>Les objectifs de la liste. Fichier absent ou illisible : aucun (l'effet ne fait rien).</summary>
        internal static HashSet<int> Lire(string fichier)
        {
            var ids = new HashSet<int>();
            if (!File.Exists(fichier)) return ids;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
                if (!doc.RootElement.TryGetProperty("objets", out var objets)) return ids;
                foreach (var o in objets.EnumerateArray())
                {
                    if (o.TryGetProperty("objectif", out var v) && v.TryGetInt32(out int id) && id > 0) ids.Add(id);
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException)
            {
                Console.WriteLine($"[Objets] objets_objectif_quete.json illisible, l'effet 30 ne fait rien : {ex.Message}");
                ids.Clear();
            }
            return ids;
        }
    }
}
