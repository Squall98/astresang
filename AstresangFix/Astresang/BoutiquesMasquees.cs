using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (tâche T-acheter, décisions DV.167 et DV.174) : l'entrée « Acheter » disparaît du menu des PNJ dont la
    /// boutique est masquée par le serveur (boutique sans catalogue : cosmétiques fermées, marchands vides).
    /// </summary>
    /// <remarks>
    /// Le menu d'un PNJ ne voyage pas : le serveur n'envoie que le numéro du modèle, le jeu prend les actions du menu dans
    /// ses données (<c>NpcData.actions</c>, une <c>List&lt;uint&gt;</c>, client 3.6.10.11, relu dans
    /// <c>Il2CppAnkama.Dofus.Core.DataCenter.dll</c>). Le serveur publie la liste au canal du mod (sujet
    /// <c>boutiques-masquees</c> : <c>{ actif, pnj: [{ id, actions }] }</c>, <c>BoutiquesVides.PourLeMod</c>). Une fois
    /// la liste reçue et les données du jeu chargées (<c>DataCenterModule.npcsDataRoot</c>), ce patch retire ces actions
    /// de la liste du PNJ, une fois pour la session. Rien n'est retiré si le serveur ne répond pas ou si le réglage
    /// <c>pnj.masquer_boutiques_vides</c> est coupé ; le clic reste de toute façon refusé côté serveur avec une phrase.
    /// Une boutique qui reçoit un catalogue revient au prochain lancement du jeu.
    ///
    /// Journal, une fois : « [Astresang] BoutiquesMasquees : N action(s) retirée(s) sur M PNJ ».
    /// </remarks>
    public static class BoutiquesMasquees
    {
        public const string Sujet = "boutiques-masquees";

        private static volatile Dictionary<int, HashSet<uint>> _liste;
        private static bool _lance;
        private static bool _fait;

        /// <summary>Appelé à chaque image (une ligne dans <c>Class1.OnUpdate</c>) : presque rien tant qu'il n'y a rien à faire.</summary>
        public static void ChaqueImage()
        {
            if (_fait) return;
            if (!_lance)
            {
                _lance = true;
                Task.Run(Lire);
                return;
            }
            var liste = _liste;
            if (liste == null) return;
            try
            {
                if (Appliquer(liste)) _fait = true;
            }
            catch (Exception ex)
            {
                _fait = true;
                Commun.RegistrePatchs.Noter("BoutiquesMasquees", "NpcData.actions", false, ex.Message);
                MelonLogger.Warning($"[Astresang] BoutiquesMasquees : {ex.Message}");
            }
        }

        /// <summary>La liste du serveur, hors du fil de l'image (le serveur peut démarrer après le jeu : 10 essais).</summary>
        private static void Lire()
        {
            for (int essai = 1; essai <= 10; essai++)
            {
                string json = Commun.CanalServeur.Lire(Sujet, frais: true);
                if (json != null)
                {
                    try
                    {
                        _liste = Lister(json);
                    }
                    catch (Exception ex)
                    {
                        MelonLogger.Warning($"[Astresang] BoutiquesMasquees : réponse illisible ({ex.Message}).");
                        _fait = true;
                    }
                    return;
                }
                System.Threading.Thread.Sleep(3000);
            }
            MelonLogger.Msg("[Astresang] BoutiquesMasquees : serveur muet, menus des PNJ laissés tels quels.");
            _fait = true;
        }

        /// <summary>Le JSON du canal en table « modèle de PNJ → actions à retirer » (vide si le réglage est coupé).</summary>
        public static Dictionary<int, HashSet<uint>> Lister(string json)
        {
            var table = new Dictionary<int, HashSet<uint>>();
            using var doc = JsonDocument.Parse(json);
            var racine = doc.RootElement;
            if (racine.TryGetProperty("actif", out var actif) && actif.ValueKind == JsonValueKind.False) return table;
            if (!racine.TryGetProperty("pnj", out var pnj) || pnj.ValueKind != JsonValueKind.Array) return table;
            foreach (var p in pnj.EnumerateArray())
            {
                int id = p.GetProperty("id").GetInt32();
                if (!table.TryGetValue(id, out var actions)) table[id] = actions = new HashSet<uint>();
                foreach (var a in p.GetProperty("actions").EnumerateArray()) actions.Add((uint)a.GetInt32());
            }
            return table;
        }

        /// <summary>Retire les actions des données du jeu. Faux tant que les données des PNJ ne sont pas chargées.</summary>
        private static bool Appliquer(Dictionary<int, HashSet<uint>> liste)
        {
            if (liste.Count == 0)
            {
                Commun.RegistrePatchs.Noter("BoutiquesMasquees", "NpcData.actions", true);
                MelonLogger.Msg("[Astresang] BoutiquesMasquees : aucune boutique masquée par le serveur.");
                return true;
            }
            var racine = Il2CppCore.DataCenter.DataCenterModule.npcsDataRoot;
            var tous = racine?.GetObjects();
            if (tous == null || tous.Count == 0) return false;

            int retirees = 0, pnj = 0;
            for (int i = 0; i < tous.Count; i++)
            {
                var npc = tous[i];
                if (npc == null || !liste.TryGetValue(npc.id, out var aRetirer)) continue;
                var actions = npc.actions;
                if (actions == null) continue;
                int avant = retirees;
                for (int j = actions.Count - 1; j >= 0; j--)
                {
                    if (!aRetirer.Contains(actions[j])) continue;
                    actions.RemoveAt(j);
                    retirees++;
                }
                if (retirees > avant) pnj++;
            }
            Commun.RegistrePatchs.Noter("BoutiquesMasquees", "NpcData.actions", true);
            MelonLogger.Msg($"[Astresang] BoutiquesMasquees : {retirees} action(s) retirée(s) sur {pnj} PNJ ({liste.Count} annoncé(s) par le serveur).");
            return true;
        }
    }
}
