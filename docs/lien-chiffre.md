# Le lien chiffré entre le launcher et le serveur

Étape D1a-28. Le jeu parle à `127.0.0.1` ; en mode distant, le relais du launcher (`RemoteRelay`) porte chaque connexion dans une liaison TLS vers le terminal du serveur (`Network/TerminalTls.cs`), qui la rend au bon service sur sa machine.

```
jeu -> 127.0.0.1:<ports de toujours> -> relais du launcher -> TLS -> <serveur>:7443 -> terminal -> 127.0.0.1:<service>
```

- **Un seul port ouvert au réseau** : 7443 (`instancia.json` : `puertos.tls`, suit `desfase`). `ASTRESANG_PUBLIC_BIND=1` n'ouvre plus que lui ; jeu, chat, HAAPI et Zaap restent sur `127.0.0.1` quoi qu'il arrive.
- **Le service se choisit par ALPN** (`LienTls` : `jeu/1`, `chat/1`, `haapi/1`, `zaap/1`) ; rien d'autre ne passe.
- **La vraie adresse du joueur** : `TerminalTls.IpReelle(point)`, à appeler partout où un service lit l'adresse de son client.
- **En local** (launcher et serveur sur le même PC) : pas de relais, tout reste sur `127.0.0.1`, rien ne traverse le réseau. Le chat, lui, est vérifié partout.

## Ce qu'on vérifie : la clé publique

Le launcher et le mod n'acceptent que l'empreinte de la clé publique du serveur : SHA-256 du `SubjectPublicKeyInfo`, en base 64 (celle du `[TLS] Empreinte de la clé publique` du journal du serveur). Ni le nom ni l'autorité ne comptent. Pas d'empreinte, pas de confiance : aucune « confiance au premier contact ».

| Où | D'où vient l'empreinte |
|---|---|
| Serveur sur ce PC | `%APPDATA%\Astresang\tls[-<nombre>].empreinte`, écrit par le serveur à chaque démarrage |
| Serveur distant | `empreintesTls=` dans `lanzador[-<nombre>].cfg`, plusieurs séparées par des virgules |
| Le mod (chat) | `ASTRESANG_TLS_PIN`, passé par le launcher (et par le bot testeur) |

Un refus du launcher : `tls[-<nombre>].refus`, à côté de l'empreinte (le dernier seulement).

## Le certificat

- **Sur le Legion** : un certificat local refait à chaque démarrage autour d'une clé ECDSA P-256 rangée dans les secrets (`astresang/tls-cle-1`, créée seule en développement). Perdre cette clé n'abîme rien : le serveur en refait une, et le launcher de ce PC lit la nouvelle empreinte.
- **À la mise en ligne** : `tls.certificat_pem` et `tls.cle_pem` (réglages), les deux fichiers du vrai certificat gratuit.

## Mettre en ligne (à faire au VPS d'essai)

1. Renouveler le certificat **en gardant la même clé** (`certbot --reuse-key`) : c'est elle qui est épinglée. Un renouvellement ne demande alors rien aux joueurs ; il faut seulement redémarrer le serveur, qui lit les fichiers au démarrage.
2. Préparer une **clé de remplacement** hors du serveur et mettre les deux empreintes dans la liste du launcher : le jour où il faut changer de clé, les launchers déjà installés acceptent la nouvelle.
3. `ASTRESANG_PUBLIC_BIND=1`, et seul le port du terminal ouvert au pare-feu.
4. Distribuer les empreintes avec le launcher : aujourd'hui elles s'écrivent à la main dans ses préférences. À brancher sur la liste signée, avec l'adresse du relais.

## Essayer sur un seul PC

Un launcher en mode distant et son serveur sur le même PC se disputeraient les ports. `"desfase_interno": 1000` dans l'`instancia.json` du **serveur** : ses services écoutent 1000 ports plus loin, le relais garde les ports annoncés, et le jeu ne peut pas contourner le terminal. Scripts : `developpement\D1a-28-lien-launcher-serveur-chiffre\essais\`.

## Le jeu en TLS direct, sans relais

Pas fait : le relais chiffre déjà tout ce qui traverse le réseau. Si un jour le jeu doit parler directement au serveur (sans launcher sur le trajet), plus besoin de remplacer `NetworkStream` partout : le mod force `useSsl` (`TcpConnectionLayer.ConnectAsync`) et le terminal fait le reste. Il faudra lui faire accepter une connexion sans ALPN pour le service de jeu ; non essayé.
