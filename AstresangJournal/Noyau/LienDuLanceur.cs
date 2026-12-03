using System;
using System.Text.Json;

namespace AstresangJournal.Noyau
{
    /// <summary>
    /// Astresang (étape D1b-201) : le jeu a-t-il perdu son lien avec le launcher ? Sans Unity ni MelonLoader : compilé
    /// dans AstresangFix (<c>AstresangFix\Astresang\LienDuLanceurJeu.cs</c>) et dans les tests.
    /// </summary>
    /// <remarks>
    /// Le service Zaap (Thrift), qui donne au jeu son jeton à chaque JOUER, vit dans le processus du serveur. Quand le
    /// serveur redémarre, la connexion Zaap du jeu meurt, le jeu ne la rouvre jamais (journal D1b-194 : aucune connexion
    /// Zaap entre le redémarrage et le lancement suivant) et le serveur neuf ne connaît plus ce lancement. Le jeu revient
    /// à l'écran de connexion et son JOUER ne mène plus nulle part. Le serveur dit qui il est (<c>demarrage</c> dans
    /// <c>/astresang/mod/sujets.json</c>, un identifiant par processus) : s'il change, le lien est perdu pour de bon et
    /// il faut relancer le jeu par le launcher. Serveur muet ou ancien serveur sans <c>demarrage</c> : rien.
    /// </remarks>
    public sealed class LienDuLanceur
    {
        private readonly TimeSpan _rappel;
        private string _connu;
        private DateTime _dit = DateTime.MinValue;

        public LienDuLanceur(int rappelSecondes) => _rappel = TimeSpan.FromSeconds(Math.Max(1, rappelSecondes));

        /// <summary>Vrai dès que le serveur a redémarré depuis le lancement du jeu (définitif).</summary>
        public bool Perdu { get; private set; }

        /// <summary>
        /// Prend une lecture de <c>sujets.json</c> (null si le serveur ne répond pas) ; vrai quand il faut le dire au
        /// joueur maintenant (à la perte, puis toutes les <c>rappelSecondes</c>).
        /// </summary>
        public bool Observer(string sujetsJson, DateTime maintenant)
        {
            string lu = Demarrage(sujetsJson);
            if (!Perdu && lu != null)
            {
                if (_connu == null) _connu = lu;
                else if (!string.Equals(_connu, lu, StringComparison.Ordinal)) Perdu = true;
            }
            if (!Perdu || maintenant - _dit < _rappel) return false;
            _dit = maintenant;
            return true;
        }

        /// <summary>L'identifiant du processus du serveur, ou null (muet, illisible, ancien serveur).</summary>
        public static string Demarrage(string sujetsJson)
        {
            if (string.IsNullOrWhiteSpace(sujetsJson)) return null;
            try
            {
                using (var doc = JsonDocument.Parse(sujetsJson))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("demarrage", out var d)
                        && d.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(d.GetString()))
                        return d.GetString();
                }
            }
            catch (JsonException)
            {
            }
            return null;
        }
    }
}
