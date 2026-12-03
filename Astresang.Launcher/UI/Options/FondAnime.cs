using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.UI.Options
{
    /// <summary>
    /// Le fond animé (étape DL-07) : l'illustration avance et recule très lentement (zoom doux et léger glissement),
    /// comme une affiche qui respire. Arrêté = fond fixe, remis à sa place. Rythme et ampleur dans
    /// <c>reglages-lanceur.json</c> (<c>fond.*</c>). Il s'arrête aussi pendant le jeu (rien ne tourne pour rien).
    /// </summary>
    public sealed class FondAnime
    {
        private readonly Control _image;
        private readonly DispatcherTimer _minuterie;
        private readonly ScaleTransform _zoom = new(1, 1);
        private readonly TranslateTransform _glisse = new(0, 0);
        private readonly double _periode;
        private readonly double _ampleur;
        private readonly double _glissement;
        private double _t;

        public FondAnime(Control image, ReglagesLanceur r)
        {
            _image = image;
            _periode = Math.Max(2, r.Nombre("fond.periode_secondes", 40));
            _ampleur = Math.Clamp(r.Nombre("fond.zoom", 0.06), 0, 0.3);
            _glissement = Math.Clamp(r.Nombre("fond.glissement_pixels", 18), 0, 200);
            _image.RenderTransformOrigin = RelativePoint.Center;
            _image.RenderTransform = new TransformGroup { Children = { _zoom, _glisse } };
            _minuterie = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Clamp(r.Nombre("fond.pas_millisecondes", 50), 16, 1000)) };
            _minuterie.Tick += (_, _) => Avancer(_minuterie.Interval.TotalSeconds);
        }

        public bool Actif => _minuterie.IsEnabled;

        /// <summary>Le zoom en cours (1 = fond fixe).</summary>
        public double Zoom => _zoom.ScaleX;

        public void Activer(bool oui)
        {
            if (oui == _minuterie.IsEnabled) return;
            if (oui) _minuterie.Start();
            else
            {
                _minuterie.Stop();
                _t = 0;
                Poser(0);
            }
        }

        /// <summary>Fait avancer l'animation (la minuterie, ou un test sans attendre).</summary>
        public void Avancer(double secondes)
        {
            _t = (_t + secondes) % _periode;
            Poser(_t / _periode);
        }

        private void Poser(double phase)
        {
            double vague = (1 - Math.Cos(2 * Math.PI * phase)) / 2; // 0 → 1 → 0, en douceur
            _zoom.ScaleX = _zoom.ScaleY = 1 + _ampleur * vague;
            _glisse.X = -_glissement * Math.Sin(2 * Math.PI * phase);
        }
    }
}
