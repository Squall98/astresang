# Le socle 1b : où se brancher (étape D1b-02)

Les points partagés du serveur et du mod, chacun avec **un seul appel** dans le code d'origine. Une
étape qui ajoute un message, une commande, une transaction ou un patch se branche ici, depuis son
propre fichier, sans retoucher `GameNodeProxy`, `CommandHandler` ni `Class1.cs`.
Code : `Astresang.Server/Astresang/Commun/` et `AstresangFix/Astresang/Commun/`. Tests :
`Astresang.Tests/Astresang/SocleCommunTests.cs`.

## Aiguillage des messages (`Aiguillage.cs`)

- Une classe `IDeclareMessages` (constructeur sans paramètre) rend des
  `RouteMessage(type, rôle, traiter)` ; le serveur la trouve tout seul au premier message.
- Appel unique : dans la boucle de `GameNodeProxy`, juste après le contrôle des ordres sans
  personnage. Une route passe **avant** l'ancienne chaîne ; un code sans route continue comme avant
  (`Issue.PasAMoi`, les paquets non gérés le notent toujours).
- Refus : un message **avant le ticket** (sauf `AvantTicket = true`) et un message « du monde » sans
  personnage (sauf `DansLeMonde = false`) sont refusés et notés comme triches (`Triches.Refuser`,
  qui coupe si ça insiste). Une route qui plante est notée (`aiguillage.erreur`), la connexion reste.
- Deux routes pour le même code : exception au démarrage (erreur de code, pas de silence).
- **Codes partagés** (D1b-14) : `kcr`, `kee`, `kep`, `kla`, `kgi`, `kbl` servent à plusieurs fenêtres
  (coffre, atelier, commission, banque, échange…). Une route avec `Prend = c => <ma fenêtre est
  ouverte>` ne prend le message que si c'est vrai ; plusieurs routes à condition partagent un code
  (la première qui prend gagne, dans l'ordre d'inscription), puis vient la route sans condition, puis
  l'ancienne chaîne. Exemple : `Astresang/Echange/RoutesBanqueEchange.cs` ; HDV et mode marchand
  font pareil pour leurs `kcr` et `kla`.
- `ContexteMessage.EnvoyerAsync` répond au joueur ; `SessionContext` est déjà celui de la session.

## Accroches (`Accroches.cs`)

| Accroche | Appel unique | Pour qui |
|---|---|---|
| `EntreeDansLeMonde` | fin d'`EnterWorldAsync` (`GameNodeProxy`) | tout module qui prépare un joueur connecté |
| `SortieDuMonde` | retour à la liste (`kqq`) et `CerrarSesionAsync` | fermer un échange, une boutique… |
| `ObjetAjoute(personnage, uid, gid, quantité)` | `DatabaseManager.AddItemToInventory`, `AddItemsToInventory`, `InsertCharacterItem` | succès, quêtes, frise des actions |
| `AjouterFiltreVisibilite(nom, (observateur, session) => bool)` | listes d'acteurs de `ConnectionProtocol.BuildMapActors` et `MapLoadHandler` | DP-20 : invisibilité du staff |
| `EtatModules.De<T>(session)` | — (oublié à la sortie du monde et à la fermeture) | l'état d'un module par connexion |

Un abonné qui plante est noté et sauté. Un filtre de visibilité en panne **montre** (il ne cache pas
tout le monde). Pas encore filtrés : les annonces diffusées à la carte (`SessionRegistry.BroadcastToMapAsync`,
arrivée et déplacements) : à faire par DP-20 avec la même règle `Accroches.Voit`.

## Registre des commandes (`RegistreCommandesJeu.cs`)

Voir `docs/commandes-astresang.md` (« Plus simple depuis D1b-02 »). Une `IDeclareCommandes` rend des
`CommandeDeclaree(fiche du catalogue, droit, traiter)`. `CommandHandler` l'aiguille en un appel,
`RegistreCommandes.Droit` lit son droit, le catalogue la montre. Exemple : `.motif`
(`ReglagesCommun.cs`).

## Garde des transactions (`GardeTransactions.cs`, `ObjetsLies.cs`)

Toute transaction qui fait changer un objet ou des kamas de mains (échange D1b-14, HDV D1b-13, mode
marchand D1b-15, banque, coffres D1b-17/18/37, vente aux PNJ D1b-29) :

```csharp
var t = new Transaction(GenreTransaction.Echange, new Partie(compteA, persoA), new Partie(compteB, persoB), objets, kamas);
var v = GardeTransactions.Verifier(t, langueDuJoueur);
if (!v.Permis) { await GardeTransactions.DireAuJoueurAsync(stream, v); return; }
// … écrire en base …
GardeTransactions.Conclure(t);   // publie ObjetChangeDeProprietaire et KamasChangentDeMains
```

1. **Restrictions** (DP-07) : échange, HDV, mode marchand et coffre pour les deux comptes ; le joueur
   lit son motif, l'autre joueur seulement « l'autre joueur ne peut pas ». Banque et vente aux PNJ : non.
2. **Objets liés** : lié au personnage (effet 981) : jamais (sauf vente au PNJ) ; lié au compte
   (982, modèle sans le bit 4 de `m_flags`, 983 avec une vraie date à venir, réglage
   `garde.objets_lies_compte`) : banque et personnages du même compte seulement.
3. **Code PIN** : `GardeTransactions.DemandePin` (vide : rien demandé) ; DL-14 le branche.
4. Base en panne : refusé (rien ne sort).

Les abonnés de `ObjetChangeDeProprietaire` (frise des actions DP-27) ne peuvent pas faire échouer la
transaction : une erreur est notée et sautée.

## Canal serveur → mod (`CanalMod.cs`, mod : `CanalServeur.cs`)

- Serveur : `CanalMod.Publier("sujet", () => objet)` ; servi en `GET /astresang/mod/<sujet>.json` sur
  le HAAPI de la copie (un appel dans `HaapiServer`). `/astresang/mod/sujets.json` : version et liste.
  Sans compte : rien de privé.
- Mod : `CanalServeur.Lire("sujet")` (3 s au plus, gardé pour la session ; hors du fil de l'image).
- Journal du jeu : `[Astresang] Canal : serveur joint (version 1, N sujet(s))`.
- L'identité (`/astresang/identite.json`, D1a-21) garde sa route d'avant.

## Registre des patchs du mod (`RegistrePatchs.cs`)

Relevé dans Harmony à la fin du démarrage du mod (une ligne dans `Class1.cs`), par sujet (fichier de
`AstresangFix/Astresang/`) ; un patch posé à la main dans un `try` se note par `RegistrePatchs.Noter`.
Journal : `[Astresang] Patchs : 34 méthodes du jeu touchées, 6 sujets.` puis une ligne par sujet.
