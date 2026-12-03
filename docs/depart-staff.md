# Départ d'un membre du staff

La procédure écrite [D8], à suivre **avant le premier recrutement** et à chaque départ. Le geste se fait dans le panel : rubrique **L'équipe**, bouton **Départ…**, avec un motif. Il demande le droit `roles.attribuer` et un rang au-dessus de celui qui part ; il se valide à deux, sauf pour le fondateur.

## Ce que le serveur coupe, d'un coup

- toutes ses sessions : site, panel, launcher, jeu (déconnecté s'il joue) ;
- ses appareils de confiance ;
- son rôle : il repasse au niveau 1, donc plus de panel ni de commande du staff ;
- ses exceptions de droits ;
- ses demandes de double validation encore en attente ;
- son compte staff, s'il en a un à part : verrouillé. Son compte joueur, lui, reste actif.

Le geste va au journal du staff (`staff.depart`, avec le motif) et une alerte part dans `#alertes`.

## Ce qui reste à la main

Le panel le rappelle juste après le geste :

1. retirer son rôle sur le Discord du staff (seul le fondateur l'attribue) ;
2. retirer sa clé du VPN d'administration, s'il en a une ;
3. le retirer de la page « L'équipe » du site ;
4. changer les secrets qu'il a pu voir : la liste est dans `outils\secrets\`, chaque secret a sa description.

## Après

Relire ses dernières lignes au journal du staff : ce qu'il a fait pendant ses derniers jours, et les dons qui ont déclenché une alerte. Le journal ne s'efface pas : tout reste lisible après son départ.

Un retour plus tard se fait par un nouveau rôle ; son compte staff verrouillé se débloque par « Mot de passe oublié », et il repose sa 2FA s'il l'a perdue.
