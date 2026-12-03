Messages réseau des systèmes ajoutés à la V1 (montures, classe, altérations, anomalies, agression, arène, guilde, compagnons), retrouvés dans le client 3.6.10.11 par REA (étape D1b-271).

- `messages.json` : un objet par message (code, nom et statut du nom, sens réseau, rôle, champs avec numéros du client, fonctions du client, écran qui l'affiche, écart avec `protocolo_3.6.10.10.proto`). Version lisible : `docs/opcodes-v1-systemes.md`.
- `cas-bot-messages-v1.json` : fiche de cas du bot testeur (mode sans jeu), 6 demandes, prête à jouer (`campagne <chemin>`).
- `ecarts-proto-3.6.10.10.json` : les 202 messages (sur 2 169) dont le .proto du dépôt a de mauvais numéros de champ.
- `essai-trames.json` : contrôle hors ligne des 6 trames (fabriquées comme le bot, relues, comparées au client).
- Fabriqués par les outils de `developpement\D1b-271-systemes-v1-messages-du-client-par-rea\essais\outils\` (`fabriquer_doc.py`, `essai_trames.py`).
