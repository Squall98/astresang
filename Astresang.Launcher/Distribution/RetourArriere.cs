using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Astresang.Launcher.Distribution
{
    /// <summary>Ce qu'a donné un lancement noté : rien, ou un retour arrière fait (S8.17).</summary>
    public sealed record IssueLancement(int RatesDeSuite, RetourFait? Retour)
    {
        public bool RetourFait => Retour != null;
    }

    /// <summary>
    /// Le retour arrière automatique (S8.17, étape DL-15) : le launcher note chaque lancement du jeu (réussi ou raté, la
    /// lecture du journal est faite par <c>Rapports\</c>) ; après <c>retour_arriere.lancements_rates</c> lancements ratés
    /// <b>de suite</b> (2 au départ) et si une version précédente d'un paquet gardé existe pour la version installée, il y
    /// revient (<see cref="VersionsGardees.Revenir"/>). L'alerte au staff part ensuite par le serveur (rapport
    /// « retour-arriere », fiche « Mise à jour en panne » du panel). Un lancement réussi remet le compte à zéro.
    /// </summary>
    public sealed class RetourArriere
    {
        private readonly string _dossierEtat;
        private readonly ReglagesDistribution _r;

        public RetourArriere(string dossierEtat, ReglagesDistribution r)
        {
            _dossierEtat = dossierEtat;
            _r = r;
            Gardes = new VersionsGardees(dossierEtat, r);
        }

        public VersionsGardees Gardes { get; }

        public ReglagesDistribution Reglages => _r;

        public Func<DateTimeOffset> Horloge { get; init; } = () => DateTimeOffset.UtcNow;

        /// <summary>Ce que le launcher retient des derniers lancements d'une installation.</summary>
        public sealed class SuiviLancements
        {
            public int RatesDeSuite { get; set; }
            public List<Lancement> Derniers { get; set; } = new();

            public sealed class Lancement
            {
                public DateTimeOffset Le { get; set; }
                public bool Rate { get; set; }
                public string Motif { get; set; } = "";
                public string Versions { get; set; } = "";
            }
        }

        private string Chemin(string racine)
        {
            string cle = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(racine).TrimEnd('\\', '/').ToUpperInvariant())))[..16];
            return Path.Combine(_dossierEtat, "lancements", cle + ".json");
        }

        public SuiviLancements Lire(string racine)
        {
            string chemin = Chemin(racine);
            try { return File.Exists(chemin) ? JsonSerializer.Deserialize<SuiviLancements>(File.ReadAllBytes(chemin), Options) ?? new() : new(); }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
        }

        /// <summary>
        /// Note un lancement de <paramref name="racine"/>. Raté : le compte monte ; au seuil, retour à la version gardée
        /// (s'il y en a une pour la version installée) et le compte repart de zéro. Réussi : le compte repart de zéro.
        /// </summary>
        public IssueLancement Noter(string racine, bool rate, string motif)
        {
            var etat = EtatInstallation.Charger(_dossierEtat, racine);
            var s = Lire(racine);
            s.Derniers.Add(new SuiviLancements.Lancement
            {
                Le = Horloge(),
                Rate = rate,
                Motif = motif.Length > 200 ? motif[..200] : motif,
                Versions = string.Join(";", etat.Paquets.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)),
            });
            int garder = Math.Max(1, _r.LancementsGardes);
            if (s.Derniers.Count > garder) s.Derniers.RemoveRange(0, s.Derniers.Count - garder);

            RetourFait? retour = null;
            if (!rate) s.RatesDeSuite = 0;
            else
            {
                s.RatesDeSuite++;
                if (_r.RetourArriereActif && s.RatesDeSuite >= _r.LancementsRates && Gardes.Utilisable(racine, etat) is { } g)
                {
                    retour = Gardes.Revenir(racine, g, etat);
                    s.RatesDeSuite = 0;
                }
            }
            Sauver(racine, s);
            return new IssueLancement(retour == null ? s.RatesDeSuite : _r.LancementsRates, retour);
        }

        private void Sauver(string racine, SuiviLancements s)
        {
            string chemin = Chemin(racine);
            Directory.CreateDirectory(Path.GetDirectoryName(chemin)!);
            File.WriteAllBytes(chemin + ".tmp", JsonSerializer.SerializeToUtf8Bytes(s, Options));
            File.Move(chemin + ".tmp", chemin, overwrite: true);
        }

        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    }
}
