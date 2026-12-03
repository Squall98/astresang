# Carte du monde — extraction pour le panel (étape DP-25)

Tire du client 3.6.10.11 (lecture seule) les images de la carte du monde et leur calage, pour la page
« Carte et plan tactique » du panel (`/personnages/{id}/carte`).

## Lancer

```
python outils\carte-du-monde\extraire.py
```
(~15 s la première fois, 1 216 tuiles, ~110 Mo ; ensuite seules les tuiles absentes sont écrites.)
`--verifier` : ne réécrit rien, compte et contrôle les tuiles. Code de sortie 0 = tout est là et à la bonne taille.
Tests (sans UnityPy) : `cd outils\carte-du-monde` puis `"C:\Program Files\Python314\python.exe" -m unittest test_catalogue`.

## Ce qu'il écrit (dans `sortie\`, réglage `sortie`)

| Fichier | Contenu |
|---|---|
| `mondes.json` | Les 40 mondes : nom (français, `I18n\fr.bin`), origine et taille d'une carte en pixels (`WorldMapsDataRoot`), taille totale, échelles et nombre de tuiles par échelle |
| `tuiles\<monde>\<échelle>\<n>.jpg` | Tuiles de 1024 px, numérotées ligne par ligne depuis 1 (dernière colonne et dernière ligne rognées) |
| `rapport.json` | Le contrôle : tuiles du catalogue, vues, écrites, tailles fausses |

Calage : à l'échelle 1, la carte de coordonnées [x, y] commence au pixel `(origineX + x × largeurCarte, origineY + y × hauteurCarte)`.
Vérifié sur Astrub [5, -18] (`developpement\DP-25-…\essais\captures\00-calage-astrub.png`).

## Comment

- `catalogue.py` lit le catalogue Addressables binaire (`Picto\Worldmaps\catalog_1.0.bin`) : chaque GUID du bundle
  a pour clé `worldmaps/<monde>/<échelle>/<n>.jpg` (format décrit en tête du fichier), et la table de textes.
- `extraire.py` ouvre le bundle (`worldmap_assets_.bundle`, ~545 Mo) avec UnityPy 1.25.4 (le `.venv` de
  `missions\client-maison-essai`, chemin dans `reglages.json`).

## Règles

- **Contenu d'Ankama** : `sortie\` ne part jamais dans git, ni sur Internet. Le panel le lit sur le disque
  (réglage `Astresang:Carte:Dossier`) et ne le sert qu'au staff connecté.
- Réglages dans `reglages.json` (client, sortie, langue, échelles à garder — vide = toutes —, qualité JPEG).
