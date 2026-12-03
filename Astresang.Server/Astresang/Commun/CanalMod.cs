using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Astresang.Server.Ajouts.Commun
{
    /// <summary>
    /// Le canal serveur → mod (étape D1b-02) : une seule porte par laquelle le serveur donne au mod
    /// du jeu (AstresangFix) ce qu'il doit savoir, au lieu d'une route par sujet. Le mod lit
    /// <c>GET /astresang/mod/&lt;sujet&gt;.json</c> sur le port HAAPI de sa copie (le même que
    /// <c>/astresang/identite.json</c>), avec <c>AstresangFix\Astresang\Commun\CanalServeur.cs</c>.
    ///
    /// Un module publie un sujet par <see cref="Publier"/> : un nom et ce qui fabrique son JSON (lu à
    /// chaque demande). Sans compte : rien de privé, seulement ce que tout joueur voit dans son jeu.
    /// <c>/astresang/mod/sujets.json</c> donne la version du canal et la liste des sujets.
    /// </summary>
    public static class CanalMod
    {
        public const string Prefixe = "/astresang/mod/";
        public const int Version = 1;

        /// <summary>
        /// Qui est ce serveur : un identifiant tiré à son démarrage, le même tant que le processus vit (étape D1b-201).
        /// Le mod le relit ; s'il change, le serveur a redémarré, la connexion Zaap du jeu est morte avec l'ancien
        /// processus et le jeu ne peut plus entrer sans être relancé par le launcher (<c>LienDuLanceur</c>).
        /// </summary>
        public static readonly string Demarrage = Guid.NewGuid().ToString("N");

        private static readonly Regex NomPermis = new("^[a-z0-9][a-z0-9-]{0,40}$", RegexOptions.Compiled);
        private static readonly ConcurrentDictionary<string, Func<string>> Sujets = new(StringComparer.Ordinal);

        /// <summary>Publie un sujet (remplace celui du même nom). Le nom : minuscules, chiffres, tirets.</summary>
        public static void Publier(string sujet, Func<string> json)
        {
            if (!NomPermis.IsMatch(sujet ?? "") || sujet == "sujets")
                throw new ArgumentException($"Nom de sujet refusé : « {sujet} ».");
            Sujets[sujet!] = json ?? throw new ArgumentNullException(nameof(json));
        }

        /// <summary>Publie un objet, mis en JSON à chaque demande.</summary>
        public static void Publier(string sujet, Func<object> objet)
            => Publier(sujet, (Func<string>)(() => JsonSerializer.Serialize(objet())));

        public static bool Retirer(string sujet) => Sujets.TryRemove(sujet, out _);

        /// <summary>Le JSON d'un chemin, ou null s'il n'est pas au canal. Une erreur du sujet lève.</summary>
        public static string? Lire(string chemin)
        {
            if (chemin == null || !chemin.StartsWith(Prefixe, StringComparison.Ordinal) || !chemin.EndsWith(".json", StringComparison.Ordinal))
                return null;
            string sujet = chemin.Substring(Prefixe.Length, chemin.Length - Prefixe.Length - ".json".Length);
            if (sujet == "sujets")
                return JsonSerializer.Serialize(new { version = Version, sujets = Sujets.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray(), demarrage = Demarrage });
            return NomPermis.IsMatch(sujet) && Sujets.TryGetValue(sujet, out var json) ? json() : null;
        }

        /// <summary>
        /// L'appel unique du serveur HAAPI : faux si le chemin n'est pas au canal (le serveur continue),
        /// sinon la réponse est écrite et fermée.
        /// </summary>
        public static async Task<bool> ServirAsync(string chemin, HttpListenerResponse reponse)
        {
            if (chemin == null || !chemin.StartsWith(Prefixe, StringComparison.Ordinal)) return false;
            try
            {
                string? json;
                try { json = Lire(chemin); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Canal mod] {chemin} : {ex.Message}");
                    reponse.StatusCode = 500;
                    return true;
                }
                if (json == null) { reponse.StatusCode = 404; return true; }
                byte[] corps = Encoding.UTF8.GetBytes(json);
                reponse.StatusCode = 200;
                reponse.ContentType = "application/json; charset=utf-8";
                reponse.ContentLength64 = corps.Length;
                await reponse.OutputStream.WriteAsync(corps, 0, corps.Length);
            }
            finally { reponse.OutputStream.Close(); }
            return true;
        }

        /// <summary>Pour les tests.</summary>
        internal static void Vider() => Sujets.Clear();
    }
}
