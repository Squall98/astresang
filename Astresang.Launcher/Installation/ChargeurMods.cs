using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Astresang.Launcher.Installation
{
    /// <summary>Ce que <see cref="ChargeurMods.Preparer"/> a trouvé et fait.</summary>
    public sealed record EtatChargeur(bool Pret, string Motif, string Loader, string Hostfxr, bool Modifie);

    /// <summary>
    /// Astresang (étape DL-11) : règle le chargeur de mods (MelonLoader 0.7.3) d'une installation [VD.5, cahier 11.5].
    /// MelonLoader veut un chemin <b>absolu</b> vers le <c>hostfxr.dll</c> du .NET 6 portable livré dans <c>dotnet\</c>
    /// (sans lui, il tente de télécharger et d'installer .NET, avec les droits administrateur) : le launcher réécrit donc
    /// <c>UserData\Loader.cfg</c> à l'installation et avant chaque lancement (le dossier du jeu peut avoir été déplacé).
    /// Seules les clés réglées sont touchées : le reste du fichier (fait par MelonLoader) est gardé tel quel.
    /// <c>Loader.cfg</c> n'est dans aucune liste signée : sinon « Réparer » le remettrait à chaque fois.
    /// </summary>
    public static class ChargeurMods
    {
        public static class Motifs
        {
            public const string Pret = "pret";
            public const string DotnetAbsent = "dotnet-absent";
            public const string ChargeurAbsent = "chargeur-absent";
            public const string Disque = "disque";
        }

        public static EtatChargeur Preparer(string racineJeu, ReglagesInstallation? reglages = null)
        {
            var r = reglages ?? ReglagesInstallation.Charger();
            string racine = Path.GetFullPath(racineJeu);
            string loader = Path.Combine(racine, r.FichierLoader.Replace('/', Path.DirectorySeparatorChar));
            string hostfxr = Path.Combine(racine, r.Hostfxr.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(Path.Combine(racine, r.DllRequise))) return new EtatChargeur(false, Motifs.ChargeurAbsent, loader, hostfxr, false);
            if (!File.Exists(hostfxr)) return new EtatChargeur(false, Motifs.DotnetAbsent, loader, hostfxr, false);

            var valeurs = new Dictionary<string, JsonNode?>(r.ReglagesLoader, StringComparer.Ordinal)
            {
                ["loader.hostfxr_path_override"] = hostfxr.Replace('\\', '/'),   // MelonLoader l'écrit avec des « / »
            };
            try
            {
                string avant = File.Exists(loader) ? File.ReadAllText(loader) : "";
                string apres = Fusionner(avant, valeurs);
                if (apres == avant) return new EtatChargeur(true, Motifs.Pret, loader, hostfxr, false);
                Directory.CreateDirectory(Path.GetDirectoryName(loader)!);
                File.WriteAllText(loader + ".tmp", apres, new UTF8Encoding(false));
                File.Move(loader + ".tmp", loader, overwrite: true);
                return new EtatChargeur(true, Motifs.Pret, loader, hostfxr, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new EtatChargeur(false, Motifs.Disque, loader, hostfxr, false);
            }
        }

        /// <summary>
        /// Pose chaque « section.clé = valeur » dans un texte TOML simple (celui de MelonLoader : sections <c>[x]</c> et
        /// lignes <c>clé = valeur</c>) : la ligne existante est remplacée, une clé absente est ajoutée en fin de sa section,
        /// une section absente est ajoutée à la fin. Commentaires et autres lignes restent.
        /// </summary>
        public static string Fusionner(string toml, IReadOnlyDictionary<string, JsonNode?> valeurs)
        {
            var lignes = toml.Replace("\r\n", "\n").Split('\n').ToList();
            if (lignes.Count > 0 && lignes[^1].Length == 0) lignes.RemoveAt(lignes.Count - 1);
            var parSection = valeurs.GroupBy(kv => kv.Key[..Math.Max(0, kv.Key.IndexOf('.'))], StringComparer.Ordinal);
            foreach (var groupe in parSection)
            {
                string section = groupe.Key;
                int debut = lignes.FindIndex(l => l.Trim() == "[" + section + "]");
                if (debut < 0)
                {
                    if (lignes.Count > 0 && lignes[^1].Trim().Length > 0) lignes.Add("");
                    lignes.Add("[" + section + "]");
                    debut = lignes.Count - 1;
                }
                foreach (var (cleComplete, valeur) in groupe)
                {
                    string cle = cleComplete[(section.Length + 1)..];
                    string ligne = cle + " = " + Toml(valeur);
                    int fin = lignes.FindIndex(debut + 1, l => l.TrimStart().StartsWith('['));
                    if (fin < 0) fin = lignes.Count;
                    int existante = -1;
                    for (int i = debut + 1; i < fin; i++)
                    {
                        string t = lignes[i].TrimStart();
                        if (t.StartsWith('#')) continue;
                        int egal = t.IndexOf('=');
                        if (egal > 0 && t[..egal].Trim() == cle) { existante = i; break; }
                    }
                    if (existante >= 0) lignes[existante] = ligne;
                    else
                    {
                        int ou = fin;
                        while (ou > debut + 1 && lignes[ou - 1].Trim().Length == 0) ou--;   // avant les lignes vides de fin de section
                        lignes.Insert(ou, ligne);
                    }
                }
            }
            return string.Join("\n", lignes) + "\n";
        }

        private static string Toml(JsonNode? v)
        {
            if (v is JsonValue jv)
            {
                if (jv.TryGetValue(out bool b)) return b ? "true" : "false";
                if (jv.TryGetValue(out string? s)) return "\"" + s!.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
                if (jv.TryGetValue(out double d)) return d.ToString(CultureInfo.InvariantCulture);
                if (jv.TryGetValue(out JsonElement e))
                    return e.ValueKind switch
                    {
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        JsonValueKind.Number => e.GetRawText(),
                        _ => "\"" + (e.ToString() ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"",
                    };
            }
            return "\"\"";
        }
    }
}
