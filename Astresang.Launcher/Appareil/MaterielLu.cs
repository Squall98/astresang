using System;

namespace Astresang.Launcher.Appareil
{
    /// <summary>
    /// Ce que le launcher lit du matériel, en clair, sur ce PC seulement (étape DL-09). Rien de tout ça ne part
    /// tel quel : <see cref="EmpreinteAppareil"/> n'en envoie que des empreintes (SHA-256 tronqué), et le serveur les
    /// re-chiffre avec sa clé avant de les garder. Une valeur inconnue reste vide.
    /// </summary>
    public sealed record MaterielLu
    {
        /// <summary><c>win</c>, <c>lin</c> ou <c>mac</c> : l'empreinte est pensée par système [S8.14].</summary>
        public string Systeme { get; init; } = "";

        public string SystemeFabricant { get; init; } = "";
        public string SystemeModele { get; init; } = "";
        public string SystemeSerie { get; init; } = "";
        public string SystemeUuid { get; init; } = "";
        public string BiosFabricant { get; init; } = "";
        public string BiosVersion { get; init; } = "";
        public string CarteMereFabricant { get; init; } = "";
        public string CarteMereModele { get; init; } = "";
        public string CarteMereSerie { get; init; } = "";
        public string ProcesseurNom { get; init; } = "";
        public string ProcesseurId { get; init; } = "";
        public int ProcesseurCoeurs { get; init; }
        public string DisqueModele { get; init; } = "";
        public string DisqueSerie { get; init; } = "";

        /// <summary>L'installation du système (Windows : <c>MachineGuid</c> ; Linux : <c>/etc/machine-id</c>).</summary>
        public string Installation { get; init; } = "";

        /// <summary>La valeur d'un champ par son nom (celui des règles de machine virtuelle de <c>appareil.json</c>).</summary>
        public string Champ(string nom) => nom switch
        {
            "systemeFabricant" => SystemeFabricant,
            "systemeModele" => SystemeModele,
            "systemeSerie" => SystemeSerie,
            "systemeUuid" => SystemeUuid,
            "biosFabricant" => BiosFabricant,
            "biosVersion" => BiosVersion,
            "carteMereFabricant" => CarteMereFabricant,
            "carteMereModele" => CarteMereModele,
            "carteMereSerie" => CarteMereSerie,
            "processeurNom" => ProcesseurNom,
            "processeurId" => ProcesseurId,
            "disqueModele" => DisqueModele,
            "disqueSerie" => DisqueSerie,
            "installation" => Installation,
            _ => "",
        };
    }

    /// <summary>Où le launcher lit le matériel (le vrai PC, ou un faux dans les tests).</summary>
    public interface ISourceMateriel
    {
        MaterielLu Lire();
    }

    /// <summary>La source du système en cours : Windows, Linux, sinon rien (le launcher garde alors une valeur tirée au hasard).</summary>
    public static class SourcesMateriel
    {
        public static ISourceMateriel DuSysteme()
        {
            if (OperatingSystem.IsWindows()) return new SourceMaterielWindows();
            if (OperatingSystem.IsLinux()) return new SourceMaterielLinux();
            return new SourceMaterielVide(OperatingSystem.IsMacOS() ? "mac" : "");
        }
    }

    /// <summary>Rien de lisible (système pas encore traité, Mac reporté [S8.14]).</summary>
    public sealed class SourceMaterielVide(string systeme = "") : ISourceMateriel
    {
        public MaterielLu Lire() => new() { Systeme = systeme };
    }
}
