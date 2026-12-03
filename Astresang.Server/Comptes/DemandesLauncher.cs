using System;
using System.Collections.Concurrent;
using System.Linq;

namespace Astresang.Server.Comptes
{
    /// <summary>
    /// Une demande « Se connecter avec le site » (DP-15) : le launcher l'ouvre, le navigateur la fait
    /// autoriser par le site, et le launcher l'échange contre son jeton. Rien n'en est écrit en base :
    /// elle vit dix minutes, et son code soixante secondes.
    /// </summary>
    internal sealed class DemandeLauncher
    {
        public string Id { get; init; } = "";
        public string Appareil { get; init; } = "";
        public string NomAppareil { get; init; } = "";
        public string Ip { get; init; } = "";
        public int Port { get; init; }
        public string Etat { get; init; } = "";
        public string Defi { get; init; } = "";
        public DateTime ExpireLe { get; init; }

        // Rempli quand le site autorise : à partir de là, la demande ne sert plus qu'à l'échange.
        public long Compte { get; set; }
        public string CodeEmpreinte { get; set; } = "";
        public DateTime CodeExpireLe { get; set; }
    }

    /// <summary>Les demandes en cours, en mémoire. Un redémarrage du serveur les oublie : le joueur relance.</summary>
    internal sealed class DemandesLauncher
    {
        /// <summary>Au plus, par adresse et en tout : assez pour un foyer, trop peu pour remplir la mémoire.</summary>
        public const int ParIp = 20;
        public const int EnTout = 5000;

        private readonly ConcurrentDictionary<string, DemandeLauncher> _parId = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, string> _parCode = new(StringComparer.Ordinal);

        public bool Ajouter(DemandeLauncher d, DateTime maintenant)
        {
            Nettoyer(maintenant);
            if (_parId.Count >= EnTout) return false;
            if (_parId.Values.Count(x => x.Ip == d.Ip) >= ParIp) return false;
            return _parId.TryAdd(d.Id, d);
        }

        public DemandeLauncher? Lire(string id, DateTime maintenant)
            => _parId.TryGetValue(id ?? "", out var d) && maintenant < d.ExpireLe ? d : null;

        public void PoserCode(DemandeLauncher d, string empreinte) => _parCode[empreinte] = d.Id;

        /// <summary>Prend la demande de ce code et l'efface : un code ne sert qu'une fois, même faux.</summary>
        public DemandeLauncher? Prendre(string empreinteCode)
        {
            if (!_parCode.TryRemove(empreinteCode, out var id)) return null;
            return _parId.TryRemove(id, out var d) ? d : null;
        }

        public void Nettoyer(DateTime maintenant)
        {
            foreach (var (id, d) in _parId)
            {
                if (maintenant < d.ExpireLe && (d.CodeEmpreinte.Length == 0 || maintenant < d.CodeExpireLe)) continue;
                _parId.TryRemove(id, out _);
                if (d.CodeEmpreinte.Length > 0) _parCode.TryRemove(d.CodeEmpreinte, out _);
            }
        }

        public int Nombre => _parId.Count;
    }
}
