using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace Astresang.Launcher.Reseau
{
    /// <summary>Où le launcher garde ses petites valeurs (le profil Windows ; un dictionnaire dans les tests).</summary>
    public interface IMagasinPreferences
    {
        string Lire(string cle);
        void Ecrire(string cle, string valeur);
    }

    /// <summary>Le fichier de préférences du profil (<c>lanzador.cfg</c>, une copie a le sien).</summary>
    public sealed class PreferencesDuProfil : IMagasinPreferences
    {
        public string Lire(string cle) => UI.LauncherPreferences.LireValeur(cle);
        public void Ecrire(string cle, string valeur) => UI.LauncherPreferences.EcrireValeur(cle, valeur);
    }

    /// <summary>Pour les tests : en mémoire.</summary>
    public sealed class PreferencesEnMemoire : IMagasinPreferences
    {
        private readonly Dictionary<string, string> _valeurs = new(StringComparer.OrdinalIgnoreCase);
        public string Lire(string cle) { lock (_valeurs) return _valeurs.TryGetValue(cle, out var v) ? v : ""; }
        public void Ecrire(string cle, string valeur) { lock (_valeurs) _valeurs[cle] = valeur; }
    }

    /// <summary>
    /// Ce que le launcher garde d'une connexion : l'empreinte de ce PC (<c>appareil</c>, tirée du matériel depuis
    /// DL-09 par <see cref="Appareil.EmpreinteAppareil"/> ; au hasard une fois si rien n'est lisible) et le jeton de
    /// 30 jours, chiffré par Windows (DPAPI, <see cref="Security.SecretStore"/>). Jamais le mot de passe [S8.18].
    /// </summary>
    public sealed class SessionLanceur
    {
        public const string CleAppareil = "appareilLanceur";
        public const string CleJeton = "jetonLanceur";

        private readonly IMagasinPreferences _magasin;
        private readonly Appareil.EmpreinteAppareil? _materiel;
        private Appareil.ResultatAppareil? _lu;
        private bool _luFait;

        /// <param name="materiel">L'empreinte du matériel (DL-09) ; null : la valeur tirée au hasard, comme avant (tests).</param>
        public SessionLanceur(IMagasinPreferences? magasin = null, Appareil.EmpreinteAppareil? materiel = null)
        {
            _magasin = magasin ?? new PreferencesDuProfil();
            _materiel = materiel;
        }

        /// <summary>Où ces valeurs sont gardées (les comptes mémorisés et l'adresse du serveur y vont aussi, DL-10).</summary>
        public IMagasinPreferences Magasin => _magasin;

        /// <summary>Le matériel lu une fois par lancement du launcher (null : rien de lisible, ou pas demandé).</summary>
        public Appareil.ResultatAppareil? Materiel
        {
            get
            {
                if (!_luFait) { _lu = _materiel?.Calculer(_magasin); _luFait = true; }
                return _lu;
            }
        }

        /// <summary>Le code d'appareil à donner au staff (« Copier mon code d'appareil »), ou vide.</summary>
        public string CodeAppareil => Materiel?.Code ?? "";

        /// <summary>L'empreinte de ce PC : celle du matériel (DL-09), sinon 32 octets tirés une fois (générateur sûr), puis gardés.</summary>
        public string Appareil
        {
            get
            {
                if (Materiel is { } m) return m.Appareil;
                string v = _magasin.Lire(CleAppareil);
                if (v.Length >= 16) return v;
                v = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                _magasin.Ecrire(CleAppareil, v);
                return v;
            }
        }

        /// <summary>Le jeton mémorisé, ou vide.</summary>
        public string JetonMemorise => Security.SecretStore.Unprotect(_magasin.Lire(CleJeton));

        /// <summary>Garde le jeton (chiffré). Ne garde rien si le serveur a dit <c>memoriser: false</c> (staff).</summary>
        public void Memoriser(string jeton) => _magasin.Ecrire(CleJeton, Security.SecretStore.Protect(jeton));

        public void Oublier() => _magasin.Ecrire(CleJeton, "");
    }
}
