# Frise des actions, gros transferts, doublons (étape DP-27)

Code : `Astresang.Server/Admin/JournalActions/` (namespace `Admin.JournalDesActions`). Tests : `Astresang.Tests/JournalActions/`.

## La frise [S1.18]

- Table `ActionsEnJeu` dans `bases\journaux.db` (rien n'en est effacé ; une ligne annulée garde `RestaureeLe`, rempli par DP-27b).
- Une ligne : date, genre, compte, personnage, IP et appareil (ticket du launcher), compte et personnage receveurs (avec leur IP et appareil), objet (uid, modèle, quantité, effets) ou kamas, `Details` (JSON).
- Sources :
  - **la garde des transactions** (`GardeTransactions.ObjetChangeDeProprietaire` et `KamasChangentDeMains`) : échange, HDV, mode marchand, banque, coffres, vente aux PNJ, une ligne par objet et une pour les kamas ;
  - **`DestroyItemHandler`** : `Detruit`, avec le modèle et les effets lus avant la destruction ;
  - **`CharacterDeletionHandler`** : `PersonnageSupprime`, avec l'instantané du personnage (sa ligne de `Characters` et ses `CharacterItems`) pris juste avant ;
  - **jeter** (poubelle) et **recycler** : n'existent pas encore dans le jeu ; `JournalActions.Noter(GenresAction.Jete | Recycle, …)` est prêt. Idem pour les ogrines (`GenresAction.Ogrines`).
- Lecture : `GET /admin/v1/actions/compte/{n}?depuis=…&jusqua=…` (droit « Consulter les comptes »). La page et « Annuler cette action » : DP-27b.

## Gros transferts [C5, S2.8]

- Des kamas d'un compte à un autre (jamais entre ses propres personnages, ni vers l'HDV ou un PNJ sans receveur).
- Alerte à partir de `securite.gros_transfert_kamas` (5 000 000) **ou** `securite.gros_transfert_pourcent` (25 %) de la fortune de qui donne, comptée juste avant (kamas de ses personnages + banque) ; la part ne joue qu'à partir de `securite.gros_transfert_minimum` (100 000).
- **Renforcée** si le receveur a été créé il y a moins de `securite.gros_transfert_recent_jours` (7) jours ou s'il est orange ou rouge dans les comptes suspects.
- Envoyée par `AlertesDuStaff` (sujet `transferts`) : panel et Discord du staff, chacun avec son interrupteur (`alertes.panel`, `alertes.discord`) ; jamais pour un compte de test ; une copie d'atelier n'envoie rien à Discord. Coupable : `securite.gros_transfert_alerte`.

## Doublons [C2, S4.23]

- Un même uid (unique dans tout le serveur) à deux endroits : sac (`CharacterItems`), banque (`BanqueObjets`), coffre de havre-sac, HDV (`hdv_offres`), coffre de guilde, coffre de maison (liste `Doublons.Lieux`).
- Cherché après chaque objet publié par la garde, et dans toute la base toutes les `doublons.verification_minutes` (30) minutes.
- Les comptes qui ont une copie reçoivent la restriction **`DoublonGele`** (`Admin/Restrictions.cs`) : ni échange, ni HDV, ni mode marchand ; parler et jouer restent permis ; le joueur lit le motif. Alerte du staff (sujet `doublons`). **Rien n'est supprimé ni banni.**
- Le staff débloque : `POST /admin/v1/actions/doublons/{n}/lever` (droit « Sécurité des comptes », geste au journal du staff). Un doublon débloqué pour les mêmes comptes n'est pas regelé ; s'il part chez un nouveau compte, il est regelé.
- Liste : `GET /admin/v1/actions/doublons[?tous=1]` ; recherche immédiate : `POST /admin/v1/actions/doublons/verifier`.
- Les kamas copiés ne se voient pas ainsi (aucun numéro) : non traités.

## Textes

`datos/journal-actions/textes_journal_actions.json` (staff, français) ; le texte vu par le joueur gelé : `datos/comptes/textes_restrictions.json`, clé `restriction.doublon_gele`.

## « Annuler cette action » et mode piratage [S2.7] (étape DP-27b)

- Code : `Admin/JournalActions/Annulation.cs` ; page du panel : `Astresang-Web/Panel/Modules/Frise` (`/r/journaux/frise/{compte}`, lien depuis la fiche du compte).
- Une ligne annulable : un objet ou des kamas partis du compte vers un autre compte (échange, HDV, mode marchand, coffre), un objet détruit, un personnage supprimé. Ce que le compte a reçu, ses mouvements de banque et ses mises en vente ne s'annulent pas.
- Objet : repris s'il est encore chez le receveur ou un compte lié à lui (`ComptesLies`, DP-26) ; sinon recréé (numéro neuf) et le receveur est « à sanctionner ». Kamas : repris au receveur (personnages, puis banque) ; le reste est noté manquant sur sa fiche (table `Manquants` de `journaux.db`). Objet détruit : recréé. Personnage supprimé : remis depuis son instantané, si son numéro et son nom sont libres.
- Tout ce qui revient à la victime arrive dans **sa banque**. Une transaction sur `world.db` ; refus tant qu'un compte concerné est en jeu (le jeu garde le sac en mémoire : l'expulser d'abord) ; chaque ligne annulée est marquée « restaurée » (jamais deux fois).
- Aucune sanction n'est posée toute seule : le résumé dit qui est à sanctionner, le staff le fait depuis la page Sanctions.
- Routes (`comptes.consulter` pour lire, `comptes.securite` pour annuler, geste au journal du staff) : `POST actions/annuler/resume {compte, lignes}`, `POST actions/annuler {compte, lignes}`, `GET|POST actions/compte/{n}/piratage` (`depuis`, `jusqua`), `GET actions/compte/{n}/manquants`.
