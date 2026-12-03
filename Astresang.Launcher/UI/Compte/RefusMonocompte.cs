using System;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.UI.Compte
{
    /// <summary>
    /// La phrase du launcher quand le serveur refuse un deuxième compte en jeu (étape DL-13) [RF.11, S1.4] : motifs
    /// <c>monocompte-pc</c> et <c>monocompte-ip</c> du ticket de jeu. Elle dit pourquoi, comment déclarer un foyer, et donne
    /// le <b>code d'appareil de ce PC</b> (celui du bouton « Copier mon code d'appareil » d'Options, DL-09) pour que le joueur
    /// le passe au staff. Textes : <c>Donnees/textes-monocompte.fr.json</c> (embarqué, recouvert par celui d'à côté de l'exe).
    /// <see cref="TextesLanceur.Motif"/> passe par ici pour ces deux motifs ; les autres refus gardent <c>motifs.*</c>.
    /// </summary>
    public static class RefusMonocompte
    {
        public const string Fichier = "textes-monocompte.fr.json";
        public const string MotifPc = "monocompte-pc";
        public const string MotifIp = "monocompte-ip";

        private static readonly Lazy<TextesLanceur> Textes = new(() => new TextesLanceur(FichierJson.Charger(Fichier), "fr"));

        /// <summary>
        /// Le code d'appareil de ce PC : celui que la session a gardé dans les préférences du profil au démarrage (aucune
        /// relecture du matériel). Remplaçable par les tests ; vide si inconnu (la phrase se dit alors sans code).
        /// </summary>
        public static Func<string> CodeLocal { get; set; } = () =>
        {
            try { return UI.LauncherPreferences.LireValeur(Appareil.EmpreinteAppareil.CleCode) ?? ""; }
            catch (Exception) { return ""; }
        };

        /// <summary>Ce motif est-il un refus du monocompte ?</summary>
        public static bool Gere(string? motif) => motif == MotifPc || motif == MotifIp;

        /// <summary>La phrase de ce refus, avec le code d'appareil de ce PC s'il est connu.</summary>
        public static string Phrase(string motif, string? code = null, TextesLanceur? textes = null)
        {
            var t = textes ?? Textes.Value;
            string c = (code ?? CodeLocalSur()).Trim();
            string cle = "monocompte." + (motif == MotifIp ? "ip" : "pc") + (c.Length > 0 ? "" : "SansCode");
            return c.Length > 0 ? t.T(cle, c) : t.T(cle);
        }

        private static string CodeLocalSur()
        {
            try { return CodeLocal() ?? ""; }
            catch (Exception) { return ""; }
        }
    }
}
