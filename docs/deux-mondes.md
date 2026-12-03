# Deux mondes : test et officiel (étape D1b-04)

Un seul téléchargement, un seul mod, deux mondes choisis dans la liste des serveurs du jeu.
Le monde de test (« bêta test », numéro 291 = réglage `identite.beta.id`) n'apparaît qu'au staff
et aux bêta-testeurs (droit `beta.tester`).

## Comment ça tourne

- Le monde de test est un **second processus** du même serveur, lancé depuis le même dossier, avec
  son propre fichier d'instance (`instancia-monde-test.json`, choisi par la variable
  `ASTRESANG_INSTANCIA`) : ports de l'officiel + 50, bases dans `bases\monde-test\`, journaux dans
  `logs\monde-test\`, et **l'auth.db de l'officiel** (clé `"auth"`) : mêmes comptes.
- Le jeu parle toujours au serveur de connexion de l'officiel. Il envoie la liste (le monde de test
  seulement si `mondes.test.actif` et le compte le voit) et l'état de chaque monde.
- Choix du monde de test : l'officiel dépose un ticket à usage unique (5 min, empreinte SHA-256)
  dans la table `TicketsMondes` d'auth.db et renvoie le jeu à `mondes.test.hote`:`mondes.test.port` ;
  le monde de test reprend ce ticket.
- « Changer de serveur » depuis le monde de test : l'id de session du retour (kqr) est déposé dans
  la même table (monde 0), et l'officiel le reconnaît une fois (10 min).
- Le mod (`AstresangFix\Astresang\ServeurCourant.cs`) sait sur quel monde on joue (bouton Jouer,
  `ServerSelection.ValidateServerChoice`, et `edc.wmv()`) : `ServeurCourant.EstTest` allume ce qui
  ne doit tourner que sur le test. Patch d'essai : le titre de la fenêtre finit par « · bêta test ».

## Réglages (module Mondes)

| Clé | Défaut | Rôle |
|---|---|---|
| `mondes.test.actif` | non | montrer le monde de test (staff et bêta-testeurs) |
| `mondes.test.hote` | 127.0.0.1 | adresse du monde de test (autre machine : son adresse) |
| `mondes.test.port` | 5605 | port de jeu du monde de test |
| `mondes.officiel.etat` | ouvert | ouvert, maintenance (staff seul), ferme |
| `mondes.test.etat` | ouvert | idem pour le monde de test |

Maintenance : le staff voit la carte ouverte et entre ; les joueurs voient la carte grisée.
Fermé : grisé pour tous, personne n'entre (refus aussi côté serveur, même demandé à la main).

## Le préparer et le lancer

```
python outils/mondes/monde-test.py preparer --racine <dossier du serveur> [--allumer]
outils/mondes/lancer-monde-test.cmd <dossier du serveur>
```

`preparer` copie le monde officiel dans `bases\monde-test\world.db` (jamais par-dessus une base qui
existe), écrit `instancia-monde-test.json` ; `--allumer` (serveur arrêté) allume `mondes.test.actif`
et écrit le port. `--personnages-de <pseudo>` (copie d'atelier seulement) place les personnages d'un
compte sur le monde de test.

## Pièges

- Le mod réécrit tout ce qui vise le port 5555 ou 443 vers le serveur local : le monde de test ne
  doit pas utiliser ces ports, surtout sur une autre machine.
- La liste montre « 0 personnage » sur la carte du monde de test (l'officiel ne lit pas la base du
  test) ; l'écran des personnages, lui, montre ceux du monde de test.
