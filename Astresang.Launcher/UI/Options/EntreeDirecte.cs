using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.UI.Options
{
    /// <summary>
    /// L'entrée directe [RF.6] côté launcher (étape DL-07) : une étape branchée juste après « arguments ». Elle
    /// retient le personnage lancé (le « dernier personnage », présélectionné la fois suivante) et, si le joueur a
    /// choisi d'entrer directement, donne au jeu son identifiant par une variable d'environnement (nom réglable :
    /// <c>options.variable_entree_directe</c>). Le jeu (mod AstresangFix) lit cette variable pour passer le choix du
    /// serveur et du personnage : sans ce patch, le jeu ouvre simplement le choix du personnage, comme avant.
    /// </summary>
    public sealed class EtapeEntreeDirecte : IEtapeLancement
    {
        public const string NomEtape = "entree-directe";

        private readonly OptionsJoueur _o;
        private readonly ReglagesLanceur _r;
        private readonly Func<long?> _personnage;

        public EtapeEntreeDirecte(OptionsJoueur options, ReglagesLanceur reglages, Func<long?> personnageChoisi)
        {
            _o = options; _r = reglages; _personnage = personnageChoisi;
        }

        public string Nom => NomEtape;

        /// <summary>Le nom de la variable donnée au jeu.</summary>
        public string Variable => _r.Texte("options.variable_entree_directe", "ASTRESANG_ENTREE_DIRECTE");

        public Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
        {
            long? p = _personnage();
            if (p is long id && id > 0)
            {
                _o.DernierPersonnage = id;
                if (_o.EntreeDirecte) c.Environnement[Variable] = id.ToString(CultureInfo.InvariantCulture);
            }
            return Task.FromResult(ResultatEtape.Suite());
        }

        /// <summary>Branche l'étape après « arguments » (sans rien toucher d'autre dans la chaîne).</summary>
        public static ChaineLancement Brancher(ChaineLancement chaine, OptionsJoueur options, ReglagesLanceur reglages, Func<long?> personnageChoisi)
            => chaine.InsererApres(EtapesParDefaut.Arguments, new EtapeEntreeDirecte(options, reglages, personnageChoisi));
    }
}
