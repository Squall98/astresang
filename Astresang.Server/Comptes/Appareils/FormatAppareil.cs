using System;
using System.Linq;

namespace Astresang.Server.Comptes.Appareils
{
    /// <summary>
    /// L'empreinte matérielle envoyée par le nouveau launcher (DL-09) dans le champ <c>appareil</c> du contrat :
    /// <code>m1.&lt;code&gt;.&lt;système&gt;.&lt;vm&gt;.&lt;carte mère&gt;.&lt;processeur&gt;.&lt;disque&gt;.&lt;installation&gt;</code>
    /// Chaque élément est déjà une empreinte côté launcher (jamais le numéro de série en clair) ; vide s'il est inconnu.
    /// Toute autre chaîne (l'ancienne valeur tirée au hasard, un client d'essai) reste opaque, comme avant.
    /// Le même format est écrit par <c>Astresang.Launcher/Appareil/EmpreinteAppareil.cs</c> (un test vérifie l'accord).
    /// </summary>
    public sealed record EmpreinteMaterielle(string Code, string Systeme, bool MachineVirtuelle, string IndiceVm, string[] Elements)
    {
        public const string Version = "m1";
        public const int NombreElements = 4;
        public const int TopeElement = 64;

        /// <summary>Les noms des éléments, dans l'ordre (ceux des colonnes et des notes).</summary>
        public static readonly string[] Noms = { "carteMere", "processeur", "disque", "installation" };

        /// <summary>Combien d'éléments connus (non vides).</summary>
        public int Connus => Elements.Count(e => e.Length > 0);

        /// <summary>La chaîne lue, ou null si ce n'est pas le format matériel (valeur opaque d'avant DL-09).</summary>
        public static EmpreinteMaterielle? Lire(string? appareil)
        {
            if (string.IsNullOrEmpty(appareil) || appareil.Length > 512 || !appareil.StartsWith(Version + ".", StringComparison.Ordinal)) return null;
            var p = appareil.Split('.');
            if (p.Length != 4 + NombreElements) return null;
            string code = p[1], sys = p[2], vm = p[3];
            if (code.Length is < 4 or > 32 || !code.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '-')) return null;
            if (sys.Length is 0 or > 8 || !sys.All(char.IsAsciiLetterLower)) return null;
            bool estVm;
            string indice = "";
            if (vm == "0") estVm = false;
            else if (vm == "1" || vm.StartsWith("1-", StringComparison.Ordinal))
            {
                estVm = true;
                indice = vm.Length > 2 ? vm[2..] : "vm";
                if (indice.Length > 24 || !indice.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')) return null;
            }
            else return null;
            var elements = p.Skip(4).ToArray();
            if (elements.Any(e => e.Length > TopeElement || !e.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) return null;
            if (elements.All(e => e.Length == 0)) return null;
            return new EmpreinteMaterielle(code, sys, estVm, indice, elements);
        }
    }
}
