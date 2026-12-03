using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Controle
{
    /// <summary>Un fichier vu dans le dossier du jeu : son nom (jamais le dossier du PC) et son empreinte SHA-256 (ou vide).</summary>
    public sealed record FichierSignale(string Nom, string Empreinte);

    /// <summary>Les sortes de signaux discrets (route <c>v1/controle/signal</c>) : rien n'est dit au joueur [B6].</summary>
    public static class SortesSignal
    {
        public const string OutilDetecte = "outil_detecte";
        public const string FichierInterdit = "fichier_interdit";
        public const string FichierModifie = "fichier_modifie";
    }

    /// <summary>Ce que le serveur a dit des mods du dossier.</summary>
    public sealed record AvisMods(bool Arrive, bool Permis, IReadOnlyList<string> Inconnus, string Message, string Motif)
    {
        /// <summary>Le serveur n'a pas de contrôle (module coupé, 503 <c>controle</c>) ou ne connaît pas la route (404) : on ne refuse pas.</summary>
        public bool SansControle => Motif is "controle" or "route" or "http-404" or "http-405";
    }

    /// <summary>
    /// Le client des routes du contrôle (DP-30, <c>docs\api-launcher.md</c> § 4), avec le jeton du launcher sur CE PC.
    /// Par le même fil que le reste du launcher (<see cref="ITransportLanceur"/>, relais TLS en distant), hors du fil de
    /// l'interface.
    /// </summary>
    public sealed class ClientControle
    {
        private readonly ITransportLanceur _transport;
        private readonly ReglagesControle _r;
        private readonly TimeSpan _delai;

        public ClientControle(ITransportLanceur? transport = null, ReglagesControle? reglages = null, TimeSpan? delai = null)
        {
            _transport = transport ?? new TransportHttp();
            _r = reglages ?? ReglagesControle.Actuels;
            _delai = delai ?? ReglagesLanceur.Actuels.DelaiRequete;
        }

        /// <summary>Les deux listes ; null si le serveur ne les donne pas (muet, ancien, contrôle coupé).</summary>
        public async Task<ListesRecues?> Listes(string jeton, string appareil, CancellationToken annuler = default)
        {
            var r = await Appeler(_r.RouteListes, new Dictionary<string, object?> { ["jeton"] = jeton, ["appareil"] = appareil }, annuler).ConfigureAwait(false);
            return r.Ok ? ListesRecues.Lire(r.Corps) : null;
        }

        /// <summary>Fait juger les mods du dossier par le serveur (il note lui-même un mod inconnu sur la fiche).</summary>
        public async Task<AvisMods> Mods(string jeton, string appareil, IEnumerable<FichierSignale> mods, string idioma, CancellationToken annuler = default)
        {
            var corps = new Dictionary<string, object?>
            {
                ["jeton"] = jeton, ["appareil"] = appareil, ["idioma"] = idioma,
                ["mods"] = mods.Take(_r.ModsParVerification).Select(m => new Dictionary<string, string> { ["nom"] = m.Nom, ["empreinte"] = m.Empreinte }).ToList(),
            };
            var r = await Appeler(_r.RouteMods, corps, annuler).ConfigureAwait(false);
            if (!r.Ok) return new AvisMods(r.Arrivee, true, Array.Empty<string>(), "", r.Motif);

            var inconnus = new List<string>();
            if (r.Corps.TryGetProperty("inconnus", out var l) && l.ValueKind == JsonValueKind.Array)
                foreach (var e in l.EnumerateArray()) if (e.ValueKind == JsonValueKind.String) inconnus.Add(e.GetString() ?? "");
            bool permis = !r.Corps.TryGetProperty("permis", out var p) || p.ValueKind != JsonValueKind.False;
            return new AvisMods(true, permis, inconnus, r.Texte("message"), "");
        }

        /// <summary>Un signal discret, par paquets de <see cref="ReglagesControle.FichiersParSignal"/> ; rend le nombre de paquets reçus.</summary>
        public async Task<int> Signaler(string jeton, string appareil, string sorte, IReadOnlyList<FichierSignale> fichiers, CancellationToken annuler = default)
        {
            int recus = 0;
            for (int i = 0; i < fichiers.Count; i += _r.FichiersParSignal)
            {
                var morceau = fichiers.Skip(i).Take(_r.FichiersParSignal)
                    .Select(f => new Dictionary<string, string> { ["nom"] = ListesRecues.NomSeul(f.Nom), ["empreinte"] = f.Empreinte }).ToList();
                var corps = new Dictionary<string, object?> { ["jeton"] = jeton, ["appareil"] = appareil, ["type"] = sorte, ["fichiers"] = morceau };
                var r = await Appeler(_r.RouteSignal, corps, annuler).ConfigureAwait(false);
                if (r.Ok) recus++;
                else Console.WriteLine($"[Launcher] Contrôle : signal « {sorte} » non reçu ({r.Motif}).");
            }
            return recus;
        }

        private Task<ReponseLanceur> Appeler(string route, Dictionary<string, object?> corps, CancellationToken annuler)
        {
            string json = JsonSerializer.Serialize(corps);
            return Task.Run(async () =>
            {
                var (arrivee, http, texte) = await _transport.Envoyer(HttpMethod.Post, route, json, _delai, annuler).ConfigureAwait(false);
                return ReponseLanceur.Lire(arrivee, http, texte);
            }, annuler);
        }
    }
}
