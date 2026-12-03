using System;
using System.IO;
using System.Linq;

namespace Astresang.Launcher.Appareil
{
    /// <summary>
    /// Le matériel d'un PC Linux (empreinte pensée par système [S8.14]) : <c>/sys/class/dmi/id</c> (les numéros de
    /// série n'y sont lisibles qu'en administrateur : vides sinon, l'UUID de la carte mère aussi), le processeur
    /// (<c>/proc/cpuinfo</c>) et l'installation (<c>/etc/machine-id</c>). Pas encore essayé sur un vrai PC Linux.
    /// </summary>
    public sealed class SourceMaterielLinux(string racine = "/") : ISourceMateriel
    {
        public MaterielLu Lire()
        {
            string Dmi(string nom) => Fichier(Path.Combine(racine, "sys", "class", "dmi", "id", nom));
            string cpu = Fichier(Path.Combine(racine, "proc", "cpuinfo"), toutLeFichier: true);
            string nomCpu = cpu.Split('\n').FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal)) is { } ligne
                ? ligne[(ligne.IndexOf(':') + 1)..].Trim() : "";
            return new MaterielLu
            {
                Systeme = "lin",
                SystemeFabricant = Dmi("sys_vendor"),
                SystemeModele = Dmi("product_name"),
                SystemeSerie = Dmi("product_serial"),
                SystemeUuid = Dmi("product_uuid"),
                BiosFabricant = Dmi("bios_vendor"),
                BiosVersion = Dmi("bios_version"),
                CarteMereFabricant = Dmi("board_vendor"),
                CarteMereModele = Dmi("board_name"),
                CarteMereSerie = Dmi("board_serial"),
                ProcesseurNom = nomCpu,
                ProcesseurCoeurs = Environment.ProcessorCount,
                Installation = Fichier(Path.Combine(racine, "etc", "machine-id")),
            };
        }

        private static string Fichier(string chemin, bool toutLeFichier = false)
        {
            try
            {
                if (!File.Exists(chemin)) return "";
                string t = File.ReadAllText(chemin);
                return toutLeFichier ? t : t.Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
        }
    }
}
