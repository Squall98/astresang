using System.Collections.Generic;
using System.Linq;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.UI.Controle
{
    /// <summary>
    /// Les phrases du contrôle des fichiers du jeu (<c>UI/Controle/textes-controle.fr.json</c>, embarqué et recouvrable à
    /// côté de l'exe). Le joueur ne voit qu'une chose : le refus d'un mod hors liste, avec le nom du fichier et le dossier
    /// où il est [S8.22]. Les signaux discrets n'ont pas de phrase [B6].
    /// </summary>
    public sealed class PhrasesControle
    {
        public const string Fichier = "textes-controle.fr.json";

        private readonly TextesLanceur _t;

        public PhrasesControle(TextesLanceur textes) => _t = textes;

        public static PhrasesControle Charger(string? dossier = null) => new(new TextesLanceur(FichierJson.Charger(Fichier, dossier), "fr"));

        /// <summary>Les phrases en cours (chargées une fois ; remplaçables par les tests).</summary>
        public static PhrasesControle Actuels { get; set; } = Charger();

        public TextesLanceur Textes => _t;

        /// <summary>La phrase du refus : le ou les mods, et les dossiers de mods (« Mods ou Plugins »).</summary>
        public string ModsRefuses(IReadOnlyList<string> mods, IReadOnlyList<string> dossiers)
        {
            string ou = string.Join(_t.T("refus.ouDossiers"), dossiers);
            return mods.Count == 1
                ? _t.T("refus.unMod", mods[0], ou)
                : _t.T("refus.plusieursMods", string.Join(_t.T("refus.separateur"), mods.Select(m => _t.T("refus.nomDeMod", m))), ou);
        }
    }

    /// <summary>
    /// La phrase qu'une étape veut montrer à la place de la phrase du motif quand elle refuse le lancement (le nom d'un mod,
    /// par exemple). L'écran la lit par <see cref="Lire"/> ; sans elle, il garde la phrase du motif.
    /// </summary>
    public static class MessageRefus
    {
        public const string Cle = "message-refus";

        public static void Poser(ContexteLancement c, string message) => c.Extra[Cle] = message;

        public static string? Lire(ContexteLancement c)
            => c.Extra.TryGetValue(Cle, out var m) && m is string s && s.Length > 0 ? s : null;
    }
}
