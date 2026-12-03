using System.Text.Json;
using Astresang.Server.Comptes;
using Astresang.Server.Comptes.Appareils;

namespace Astresang.Server.Network
{
    /// <summary>
    /// L'empreinte du PC sur le lien du launcher (étape DL-09) : avant toute route en POST, une machine virtuelle
    /// annoncée par le launcher est notée et signalée au staff (<see cref="ServiceAppareils.VerifierVm"/>) ; si le
    /// réglage <c>appareils.vm_refusee</c> est allumé, la demande est refusée : 403 <c>machine-virtuelle</c> [RF.11].
    /// La reconnaissance tolérante du PC (3 éléments sur 4) se fait dans les comptes, pas ici.
    /// </summary>
    public static class AppareilsLanceur
    {
        public const string MotifVm = "machine-virtuelle";

        /// <summary>Le refus à rendre tout de suite, ou null pour continuer.</summary>
        public static ControlApi.Respuesta? Refus(ServiceComptes s, string appareil, string ip, string idioma = "")
        {
            var (vm, refusee, _) = s.Materiel.VerifierVm(appareil, ip);
            if (!vm || !refusee) return null;
            return new ControlApi.Respuesta(403, JsonSerializer.Serialize(new
            {
                code = MotifVm,
                message = TextesAppareils.Get(idioma, TextesAppareils.JoueurVm),
            }));
        }
    }
}
