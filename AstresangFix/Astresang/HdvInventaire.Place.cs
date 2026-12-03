namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1b-22, suite du 20/11/2026) : où poser la fenêtre du sac quand elle s'ouvre par-dessus
    /// l'hôtel de vente. Calcul seul, sans Unity ni MelonLoader (les tests du serveur compilent ce fichier tel quel).
    /// </summary>
    /// <remarks>
    /// Coordonnées de l'écran du jeu (x vers la droite). Ordre d'essai : à droite de l'HDV, sinon à gauche, sinon
    /// collé au bord de l'écran du côté où il reste le plus de place (le sac recouvre alors l'HDV le moins possible).
    /// Le sac ne bouge que s'il chevauche l'HDV ; il garde sa hauteur.
    /// </remarks>
    public static class HdvInventairePlace
    {
        /// <summary>
        /// Le décalage horizontal à donner au sac (0 = ne pas bouger). <paramref name="hdvX"/>/<paramref name="hdvL"/> :
        /// bord gauche et largeur de l'HDV ; <paramref name="sacX"/>/<paramref name="sacL"/> : ceux du sac ;
        /// <paramref name="ecranL"/> : largeur de l'écran ; <paramref name="marge"/> : écart voulu entre les deux.
        /// Toute valeur absurde (largeur nulle, nombre invalide) donne 0 : le jeu garde sa place.
        /// </summary>
        public static float Decalage(float hdvX, float hdvL, float sacX, float sacL, float ecranL, float marge)
        {
            if (!Valide(hdvX) || !Valide(hdvL) || !Valide(sacX) || !Valide(sacL) || !Valide(ecranL) || !Valide(marge))
                return 0f;
            if (hdvL <= 0f || sacL <= 0f || ecranL <= 0f) return 0f;
            if (marge < 0f) marge = 0f;

            float hdvFin = hdvX + hdvL, sacFin = sacX + sacL;
            bool chevauche = sacX < hdvFin && sacFin > hdvX;
            if (!chevauche) return 0f;

            float droite = hdvFin + marge;
            if (droite + sacL <= ecranL) return droite - sacX;

            float gauche = hdvX - marge - sacL;
            if (gauche >= 0f) return gauche - sacX;

            // Pas la place d'un côté ni de l'autre : contre le bord qui laisse le plus de place.
            float placeDroite = ecranL - hdvFin, placeGauche = hdvX;
            float x = placeDroite >= placeGauche ? ecranL - sacL : 0f;
            if (x < 0f) x = 0f;
            return x - sacX;
        }

        private static bool Valide(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
    }
}
